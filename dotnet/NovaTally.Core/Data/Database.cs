using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace NovaTally.Core.Data;

/// <summary>SQLite-Datenbank: Schema und alle Lese-/Schreibfunktionen (wie <c>novatally/db.py</c>).
///
/// Eine einzige Verbindung, abgesichert durch eine (wiedereintrittsfähige) Sperre, damit Tracker und Server sie
/// gemeinsam nutzen können. Tabellen, Spalten und Werte sind identisch mit Python – NovaTally 1.x liest die Datei
/// weiter, und Datenbanken jedes älteren Schema-Stands werden beim Öffnen ergänzt.</summary>
public sealed class Database : IDisposable
{
    public const string Schema = """
        CREATE TABLE IF NOT EXISTS games (
            id      INTEGER PRIMARY KEY,
            key     TEXT UNIQUE NOT NULL,
            name    TEXT NOT NULL,
            source  TEXT NOT NULL DEFAULT '',
            appid   TEXT,
            path    TEXT,
            ignored INTEGER NOT NULL DEFAULT 0,
            created INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS sessions (
            id      INTEGER PRIMARY KEY,
            game_id INTEGER NOT NULL REFERENCES games(id) ON DELETE CASCADE,
            start   INTEGER NOT NULL,
            end     INTEGER NOT NULL,
            open    INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS idx_sessions_start ON sessions(start);
        CREATE INDEX IF NOT EXISTS idx_sessions_game ON sessions(game_id);
        CREATE TABLE IF NOT EXISTS settings (
            key   TEXT PRIMARY KEY,
            value TEXT
        );
        CREATE TABLE IF NOT EXISTS game_exes (
            game_id   INTEGER NOT NULL REFERENCES games(id) ON DELETE CASCADE,
            exe       TEXT NOT NULL,          -- Dateiname in Kleinbuchstaben, z. B. 'league of legends.exe'
            display   TEXT,                   -- wie Windows ihn meldet, z. B. 'League of Legends.exe'
            last_seen INTEGER,
            PRIMARY KEY (game_id, exe)
        );
        CREATE TABLE IF NOT EXISTS prior_time (
            key      TEXT PRIMARY KEY,        -- Spiel-Schlüssel, z. B. 'steam:730' (auch für noch unbekannte Spiele)
            seconds  INTEGER NOT NULL,        -- vor NovaTally gespielt, ohne die von NovaTally gezählte Zeit
            source   TEXT NOT NULL,           -- woher: 'steam'
            imported INTEGER NOT NULL         -- wann übernommen
        );
        """;

    /// <summary>Tabellen ab 2.1 – nur ergänzt, nichts an den alten geändert: NovaTally 2.0 (und 1.x) öffnet eine so
    /// erweiterte Datei weiter und übersieht die neuen Tabellen einfach.</summary>
    public const string SchemaV21 = """
        CREATE TABLE IF NOT EXISTS game_status (
            game_id  INTEGER PRIMARY KEY REFERENCES games(id) ON DELETE CASCADE,
            status   TEXT NOT NULL,           -- playing, finished, paused, dropped, backlog (siehe GameStatuses)
            finished TEXT,                    -- durchgespielt am (JJJJ-MM-TT), nur bei 'finished'
            changed  INTEGER NOT NULL         -- wann gesetzt
        );
        CREATE TABLE IF NOT EXISTS game_goals (
            game_id      INTEGER PRIMARY KEY REFERENCES games(id) ON DELETE CASCADE,
            weekly_limit INTEGER,             -- Sekunden pro Woche (Mo–So), NULL: kein Limit
            weekly_goal  INTEGER              -- Sekunden pro Woche, NULL: kein Ziel
        );
        """;

    /// <summary>Tabellen ab 2.2 – wie <see cref="SchemaV21"/> nur ergänzt: 2.1 (und älter) öffnet die Datei weiter.</summary>
    public const string SchemaV22 = """
        CREATE TABLE IF NOT EXISTS imported_games (
            game_id   INTEGER PRIMARY KEY REFERENCES games(id) ON DELETE CASCADE,
            source    TEXT NOT NULL,          -- angelegt beim Übernehmen der Spielzeit von: 'steam'
            auto_name TEXT NOT NULL           -- Name, den der Import gesetzt hat; anders als games.name: umbenannt
        );
        CREATE TABLE IF NOT EXISTS game_prices (
            game_id INTEGER PRIMARY KEY REFERENCES games(id) ON DELETE CASCADE,
            cents   INTEGER NOT NULL,         -- Kaufpreis in Cent (0: geschenkt/kostenlos)
            changed INTEGER NOT NULL          -- wann gesetzt
        );
        """;

    /// <summary>Name für ein Steam-Spiel, dessen Namen NovaTally nirgends findet (wird beim nächsten Import ersetzt).</summary>
    public static string FallbackSteamName(string appid) => "Steam-Spiel " + appid;

    /// <summary>Spiele, bei denen von Haus aus nur ein bestimmtes Programm zählt (Name in Kleinbuchstaben → EXE).
    /// League of Legends: Der Client (LeagueClient*.exe) liegt im Spielordner – gezählt wird nur das Match.</summary>
    public static readonly IReadOnlyDictionary<string, string> DefaultOnlyExe = new Dictionary<string, string>
    {
        ["league of legends"] = "league of legends.exe",
    };

    private const string SessionInfoColumns =
        "s.id, s.game_id, s.start, s.end, s.open, g.name, g.appid, g.source, g.icon_v, g.cover_v";

    private readonly object _gate = new();
    private readonly SqliteConnection _conn;
    private SqliteTransaction? _tx;

    public Database(string path)
    {
        Path = path;
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,        // Schließen gibt die Datei wirklich frei (Sicherungen, Tests unter Windows)
            DefaultTimeout = 10,    // wie sqlite3.connect(timeout=10)
        };
        _conn = new SqliteConnection(cs.ToString());
        lock (_gate)
        {
            _conn.Open();
            Execute("PRAGMA journal_mode=WAL");
            Execute("PRAGMA synchronous=NORMAL");
            Execute("PRAGMA foreign_keys=ON");
            Execute(Schema);
            Execute(SchemaV21);
            Execute(SchemaV22);
            Migrate();
            RepairMergedExtras();
        }
    }

    public string Path { get; }

    /// <summary>Uhr für Zeitstempel, die die Datenbank selbst setzt (<c>created</c>, Import) – wie <c>time.time()</c>.
    /// Der Server (und die Parität) können sie auf eine feste Uhrzeit stellen.</summary>
    public Func<double> Clock { get; set; } = SystemClock;

    /// <summary>Unix-Zeit in Sekunden mit Bruchteil, wie Pythons <c>time.time()</c>.</summary>
    public static double SystemClock() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    /// <summary>Ältere Datenbanken um neue Spalten ergänzen.</summary>
    private void Migrate()
    {
        var cols = All("PRAGMA table_info(games)", r => r.GetString(r.GetOrdinal("name"))).ToHashSet();
        if (!cols.Contains("only_exe"))
            // Nur dieses Programm (Dateiname, klein) zählt als Spielzeit – NULL: alle Programme im Spielordner
            Execute("ALTER TABLE games ADD COLUMN only_exe TEXT");
        foreach (var col in new[] { "icon_v", "cover_v" })  // Logo-Versionen (siehe art.py), NULL: kein Bild
            if (!cols.Contains(col))
                Execute($"ALTER TABLE games ADD COLUMN {col} INTEGER");
        if (!cols.Contains("merged_into"))
            // Zusammengeführt: Die Sitzungen gehören jetzt diesem Spiel; der Eintrag bleibt nur, damit der
            // Tracker das Programm wiedererkennt und dem Ziel zuordnet.
            Execute("ALTER TABLE games ADD COLUMN merged_into INTEGER");
    }

    /// <summary>NovaTally 2.0 kennt Status und Ziele nicht und lässt sie beim Zusammenführen am alten Eintrag
    /// hängen. Beim Öffnen wandern sie nach derselben Regel wie in <see cref="MergeGames"/> zum Ziel.</summary>
    private void RepairMergedExtras()
    {
        const string merged = "SELECT id FROM games WHERE merged_into IS NOT NULL AND merged_into <> 0";
        if (Scalar($"SELECT (SELECT COUNT(*) FROM game_status WHERE game_id IN ({merged})) + " +
                   $"(SELECT COUNT(*) FROM game_goals WHERE game_id IN ({merged})) + " +
                   $"(SELECT COUNT(*) FROM game_prices WHERE game_id IN ({merged}))") == 0)
            return;
        InTransaction(() =>
        {
            Execute("INSERT INTO game_status(game_id, status, finished, changed) " +
                    "SELECT g.merged_into, s.status, s.finished, s.changed FROM game_status s JOIN games g ON g.id = s.game_id " +
                    "WHERE g.merged_into IS NOT NULL AND g.merged_into <> 0 ORDER BY s.changed DESC ON CONFLICT(game_id) DO NOTHING");
            Execute($"DELETE FROM game_status WHERE game_id IN ({merged})");
            Execute("INSERT INTO game_goals(game_id, weekly_limit, weekly_goal) " +
                    "SELECT g.merged_into, x.weekly_limit, x.weekly_goal FROM game_goals x JOIN games g ON g.id = x.game_id " +
                    "WHERE g.merged_into IS NOT NULL AND g.merged_into <> 0 " +
                    "ON CONFLICT(game_id) DO UPDATE SET weekly_limit=COALESCE(game_goals.weekly_limit, excluded.weekly_limit), " +
                    "weekly_goal=COALESCE(game_goals.weekly_goal, excluded.weekly_goal)");
            Execute($"DELETE FROM game_goals WHERE game_id IN ({merged})");
            // Preis (2.2): wie beim Zusammenführen – der des Ziels, sonst der zuletzt gesetzte
            Execute("INSERT INTO game_prices(game_id, cents, changed) " +
                    "SELECT g.merged_into, p.cents, p.changed FROM game_prices p JOIN games g ON g.id = p.game_id " +
                    "WHERE g.merged_into IS NOT NULL AND g.merged_into <> 0 ORDER BY p.changed DESC ON CONFLICT(game_id) DO NOTHING");
            Execute($"DELETE FROM game_prices WHERE game_id IN ({merged})");
            return 0;
        });
    }

    // ------------------------------------------------------------------ intern
    private SqliteCommand Command(string sql, object?[] args)
    {
        var cmd = _conn.CreateCommand();
        cmd.Transaction = _tx;
        // Platzhalter wie in Python (?) – Microsoft.Data.Sqlite bindet nach Namen, daher ?1, ?2, …
        if (args.Length > 0)
        {
            var sb = new System.Text.StringBuilder(sql.Length + 8);
            int n = 0;
            foreach (var c in sql)
            {
                sb.Append(c);
                if (c == '?')
                    sb.Append(++n);
            }
            if (n != args.Length)
                throw new ArgumentException($"SQL erwartet {n} Werte, übergeben: {args.Length}");
            sql = sb.ToString();
            for (int i = 0; i < args.Length; i++)
                cmd.Parameters.AddWithValue("?" + (i + 1), ToDb(args[i]));
        }
        cmd.CommandText = sql;
        return cmd;
    }

    private static object ToDb(object? v) => v switch
    {
        null => DBNull.Value,
        bool b => b ? 1L : 0L,
        int i => (long)i,
        _ => v,
    };

    internal List<T> All<T>(string sql, Func<SqliteDataReader, T> map, params object?[] args)
    {
        lock (_gate)
        {
            using var cmd = Command(sql, args);
            using var r = cmd.ExecuteReader();
            var list = new List<T>();
            while (r.Read())
                list.Add(map(r));
            return list;
        }
    }

    internal T? One<T>(string sql, Func<SqliteDataReader, T> map, params object?[] args) where T : class
    {
        lock (_gate)
        {
            using var cmd = Command(sql, args);
            using var r = cmd.ExecuteReader();
            return r.Read() ? map(r) : null;
        }
    }

    /// <summary>SQL ausführen, Zahl der geänderten Zeilen zurück (wie <c>cursor.rowcount</c>).</summary>
    internal int Execute(string sql, params object?[] args)
    {
        lock (_gate)
        {
            using var cmd = Command(sql, args);
            return cmd.ExecuteNonQuery();
        }
    }

    private long Insert(string sql, params object?[] args)
    {
        lock (_gate)
        {
            Execute(sql, args);
            using var cmd = Command("SELECT last_insert_rowid()", []);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    private long Scalar(string sql, params object?[] args)
    {
        lock (_gate)
        {
            using var cmd = Command(sql, args);
            var v = cmd.ExecuteScalar();
            return v is null or DBNull ? 0 : Convert.ToInt64(v, System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Alles in einer Transaktion (BEGIN … COMMIT, bei Fehler ROLLBACK).</summary>
    private T InTransaction<T>(Func<T> body)
    {
        lock (_gate)
        {
            _tx = _conn.BeginTransaction(deferred: true);
            try
            {
                var result = body();
                _tx.Commit();
                return result;
            }
            catch
            {
                _tx.Rollback();
                throw;
            }
            finally
            {
                _tx.Dispose();
                _tx = null;
            }
        }
    }

    private static long? NLong(SqliteDataReader r, string col)
    {
        int i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : r.GetInt64(i);
    }

    private static string? NString(SqliteDataReader r, string col)
    {
        int i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : r.GetString(i);
    }

    private static long Long(SqliteDataReader r, string col) => r.GetInt64(r.GetOrdinal(col));

    private static string Str(SqliteDataReader r, string col) => r.GetString(r.GetOrdinal(col));

    internal static Game ReadGame(SqliteDataReader r) => new()
    {
        Id = Long(r, "id"),
        Key = Str(r, "key"),
        Name = Str(r, "name"),
        Source = Str(r, "source"),
        Appid = NString(r, "appid"),
        Path = NString(r, "path"),
        Ignored = Long(r, "ignored") != 0,
        Created = Long(r, "created"),
        OnlyExe = NString(r, "only_exe"),
        IconV = NLong(r, "icon_v"),
        CoverV = NLong(r, "cover_v"),
        MergedInto = NLong(r, "merged_into"),
    };

    private static Session ReadSession(SqliteDataReader r) =>
        new(Long(r, "id"), Long(r, "game_id"), Long(r, "start"), Long(r, "end"), Long(r, "open") != 0);

    private static SessionInfo ReadSessionInfo(SqliteDataReader r)
    {
        int ig = -1;
        for (int i = 0; i < r.FieldCount; i++)
            if (r.GetName(i) == "ignored")
                ig = i;
        return new SessionInfo
        {
            Id = Long(r, "id"),
            GameId = Long(r, "game_id"),
            Start = Long(r, "start"),
            End = Long(r, "end"),
            Open = Long(r, "open") != 0,
            Name = Str(r, "name"),
            Appid = NString(r, "appid"),
            Source = Str(r, "source"),
            IconV = NLong(r, "icon_v"),
            CoverV = NLong(r, "cover_v"),
            Ignored = ig >= 0 && r.GetInt64(ig) != 0,
        };
    }

    public void Dispose() => Close();

    public void Close()
    {
        lock (_gate)
        {
            _conn.Close();
            _conn.Dispose();
        }
    }

    // --------------------------------------------------------------- settings
    /// <summary>Wert einer Einstellung (JSON wie in Python). Fehlt sie, ist sie NULL oder kein gültiges JSON:
    /// <paramref name="fallback"/>. Ein gespeichertes JSON-<c>null</c> ergibt null (wie <c>json.loads</c>).</summary>
    public JsonNode? GetSettingJson(string key, JsonNode? fallback = null)
    {
        var raw = One("SELECT value FROM settings WHERE key=?", r => r.IsDBNull(0) ? new Box(null) : new Box(r.GetString(0)), key);
        if (raw?.Value is null)
            return fallback;
        try
        {
            return JsonNode.Parse(raw.Value);
        }
        catch (JsonException)
        {
            return fallback;
        }
    }

    /// <summary>Einstellung typisiert lesen. Fehlt sie, ist sie null oder passt nicht zum Typ: <paramref name="fallback"/>.</summary>
    public T GetSetting<T>(string key, T fallback)
    {
        var node = GetSettingJson(key);
        if (node is null)
            return fallback;
        try
        {
            var v = node.Deserialize<T>();
            return v is null ? fallback : v;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return fallback;
        }
    }

    public void SetSetting(string key, JsonNode? value) =>
        Execute("INSERT INTO settings(key, value) VALUES(?, ?) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
                key, PyJson.Dumps(value));  // gleicher Text wie json.dumps in NovaTally 1.x

    public void SetSetting<T>(string key, T value) => SetSetting(key, JsonSerializer.SerializeToNode(value));

    private sealed record Box(string? Value);

    // ------------------------------------------------------------------ games
    public Game GetOrCreateGame(string key, string name, string source, string? appid = null, string? path = null)
    {
        lock (_gate)
        {
            var row = GameByKey(key);
            if (row is not null)
            {
                if (!string.IsNullOrEmpty(appid) && string.IsNullOrEmpty(row.Appid))
                {
                    Execute("UPDATE games SET appid=? WHERE id=?", appid, row.Id);
                    row = row with { Appid = appid };
                }
                if (!string.IsNullOrEmpty(path) && string.IsNullOrEmpty(row.Path))
                {
                    // z. B. beim Steam-Import ohne Ordner angelegt, jetzt installiert: Ordner fürs Programmsymbol
                    Execute("UPDATE games SET path=? WHERE id=?", path, row.Id);
                    row = row with { Path = path };
                }
                return row;
            }
            DefaultOnlyExe.TryGetValue((name ?? "").ToLowerInvariant(), out var onlyExe);
            long id = Insert("INSERT INTO games(key, name, source, appid, path, created, only_exe) VALUES(?,?,?,?,?,?,?)",
                             key, name, source, appid, path, (long)Math.Floor(Clock()), onlyExe);
            return Game(id)!;
        }
    }

    // ------------------------------------------------- welches Programm zählt
    /// <summary>{key: exe} für Spiele, bei denen nur ein bestimmtes Programm zählt.</summary>
    public Dictionary<string, string> OnlyExeMap() =>
        All("SELECT key, only_exe FROM games WHERE only_exe IS NOT NULL", r => (r.GetString(0), r.GetString(1)))
            .ToDictionary(x => x.Item1, x => x.Item2);

    public void SetOnlyExe(long gameId, string? exe)
    {
        var v = (exe ?? "").ToLowerInvariant();
        Execute("UPDATE games SET only_exe=? WHERE id=?", v.Length == 0 ? null : v, gameId);
    }

    /// <summary>Vorgaben (z. B. League of Legends) einmalig auf bestehende Spiele anwenden – eigene Wahl bleibt.</summary>
    public List<string> ApplyOnlyExeDefaults()
    {
        var done = new HashSet<long>(GetSetting<List<long>?>("only_exe_defaults", null) ?? []);
        var changed = new List<string>();
        foreach (var g in All("SELECT id, name, only_exe FROM games", r => (Id: r.GetInt64(0), Name: r.GetString(1),
                     OnlyExe: r.IsDBNull(2) ? null : r.GetString(2))))
        {
            if (DefaultOnlyExe.TryGetValue((g.Name ?? "").ToLowerInvariant(), out var exe) && !done.Contains(g.Id))
            {
                if (g.OnlyExe is null)
                {
                    SetOnlyExe(g.Id, exe);
                    changed.Add(g.Name!);
                }
                done.Add(g.Id);
            }
        }
        SetSetting("only_exe_defaults", done.Order().ToList());
        return changed;
    }

    /// <summary>Merkt sich, welches Programm bei einem Spiel lief. False, wenn es das Spiel noch nicht gibt.</summary>
    public bool RecordExe(string key, string exe, string? display, double now)
    {
        lock (_gate)
        {
            var row = GameByKey(key);
            if (row is null)
                return false;
            Execute("INSERT INTO game_exes(game_id, exe, display, last_seen) VALUES(?,?,?,?) " +
                    "ON CONFLICT(game_id, exe) DO UPDATE SET display=excluded.display, last_seen=excluded.last_seen",
                    row.Id, exe.ToLowerInvariant(), display, (long)now);
            return true;
        }
    }

    public List<GameExe> GameExes(long gameId) =>
        All("SELECT exe, display, last_seen FROM game_exes WHERE game_id=? ORDER BY last_seen DESC",
            r => new GameExe(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetInt64(2)),
            gameId);

    public Game? Game(long gameId) => One("SELECT * FROM games WHERE id=?", ReadGame, gameId);

    public Game? GameByKey(string key) => One("SELECT * FROM games WHERE key=?", ReadGame, key);

    public List<Game> Games(bool includeIgnored = false)
    {
        var sql = "SELECT * FROM games WHERE merged_into IS NULL";
        if (!includeIgnored)
            sql += " AND ignored=0";
        return All(sql + " ORDER BY name COLLATE NOCASE", ReadGame);
    }

    public List<Game> IgnoredGames() =>
        All("SELECT * FROM games WHERE ignored=1 AND merged_into IS NULL ORDER BY name COLLATE NOCASE", ReadGame);

    /// <summary>Schlüssel aller ausgeschlossenen Spiele. Für ein zusammengeführtes Spiel gilt, was beim Ziel steht:
    /// Dort landet das Ausschließen, und dorthin zählt der Tracker.</summary>
    public HashSet<string> IgnoredKeys() =>
        All("SELECT g.key FROM games g LEFT JOIN games t ON t.id = g.merged_into WHERE COALESCE(t.ignored, g.ignored)=1",
            r => r.GetString(0)).ToHashSet();

    public void RenameGame(long gameId, string name) => Execute("UPDATE games SET name=? WHERE id=?", name, gameId);

    public void SetIgnored(long gameId, bool ignored) =>
        Execute("UPDATE games SET ignored=? WHERE id=?", ignored ? 1 : 0, gameId);

    /// <summary>Bekannte Nicht-Spiele einmalig ausschließen (der Nutzer kann sie danach wieder einschließen).</summary>
    public List<string> AutoExclude(IEnumerable<string> keys)
    {
        var done = new HashSet<string>(GetSetting<List<string>?>("auto_excluded", null) ?? [], StringComparer.Ordinal);
        var changed = new List<string>();
        foreach (var key in keys)
        {
            if (done.Contains(key))
                continue;
            var row = GameByKey(key);
            if (row is not null)
            {
                if (!row.Ignored)
                {
                    SetIgnored(row.Id, true);
                    changed.Add(row.Name);
                }
                done.Add(key);
            }
        }
        SetSetting("auto_excluded", done.Order(StringComparer.Ordinal).ToList());
        return changed;
    }

    public Game AddManualGame(string exe, string name)
    {
        var key = "exe:" + PyPath.NormPath(exe);
        lock (_gate)
        {
            var row = GameByKey(key);
            if (row is not null)
            {
                Execute("UPDATE games SET name=?, ignored=0 WHERE id=?", name, row.Id);
                return Game(row.Id)!;
            }
            return GetOrCreateGame(key, name, "manual", null, exe);
        }
    }

    public List<Game> ManualGames() => All("SELECT * FROM games WHERE source='manual'", ReadGame);

    // ------------------------------------------------------- zusammenführen
    /// <summary>{key eines zusammengeführten Spiels: key des Ziels} – für den Tracker.</summary>
    public Dictionary<string, string> AliasMap() =>
        All("SELECT g.key, t.key AS target FROM games g JOIN games t ON t.id = g.merged_into " +
            "WHERE g.merged_into IS NOT NULL", r => (r.GetString(0), r.GetString(1)))
            .ToDictionary(x => x.Item1, x => x.Item2);

    /// <summary>Zusammengeführte Spiele auf ihr Ziel abbilden (null, wenn es das Spiel nicht gibt).</summary>
    public Game? Resolve(long gameId)
    {
        var g = Game(gameId);
        if (g?.MergedInto is long target && target != 0)
            g = Game(target);
        return g;
    }

    /// <summary>Alle Sitzungen und gesehenen Programme von source zu target verschieben.
    ///
    /// Der Eintrag von source bleibt als Verweis erhalten (merged_into), damit das Programm künftig für target
    /// zählt. Gibt die Zahl der verschobenen Sitzungen zurück.</summary>
    /// <exception cref="ArgumentException">source und target sind dasselbe Spiel (Python: ValueError).</exception>
    /// <exception cref="KeyNotFoundException">Ein Spiel fehlt oder ist schon zusammengeführt (Python: LookupError).</exception>
    public int MergeGames(long sourceId, long targetId)
    {
        if (sourceId == targetId)
            throw new ArgumentException("Ein Spiel kann nicht mit sich selbst zusammengeführt werden.");
        lock (_gate)
        {
            Game? src = Game(sourceId), dst = Game(targetId);
            if (src is null || dst is null || src.MergedInto is not (null or 0) || dst.MergedInto is not (null or 0))
                throw new KeyNotFoundException("Spiel nicht gefunden");
            return InTransaction(() =>
            {
                int moved = Execute("UPDATE sessions SET game_id=? WHERE game_id=?", targetId, sourceId);
                Execute("INSERT INTO game_exes(game_id, exe, display, last_seen) " +
                        "SELECT ?, exe, display, last_seen FROM game_exes WHERE game_id=? " +
                        "ON CONFLICT(game_id, exe) DO UPDATE SET last_seen=MAX(COALESCE(last_seen, 0), " +
                        "COALESCE(excluded.last_seen, 0))", targetId, sourceId);
                Execute("DELETE FROM game_exes WHERE game_id=?", sourceId);
                // Status: Der des Ziels bleibt; hat das Ziel keinen, übernimmt es den der Quelle
                Execute("INSERT INTO game_status(game_id, status, finished, changed) " +
                        "SELECT ?, status, finished, changed FROM game_status WHERE game_id=? " +
                        "ON CONFLICT(game_id) DO NOTHING", targetId, sourceId);
                Execute("DELETE FROM game_status WHERE game_id=?", sourceId);
                // Ziele/Limits: je Wert der des Ziels, fehlt er, der der Quelle
                Execute("INSERT INTO game_goals(game_id, weekly_limit, weekly_goal) " +
                        "SELECT ?, weekly_limit, weekly_goal FROM game_goals WHERE game_id=? " +
                        "ON CONFLICT(game_id) DO UPDATE SET weekly_limit=COALESCE(game_goals.weekly_limit, excluded.weekly_limit), " +
                        "weekly_goal=COALESCE(game_goals.weekly_goal, excluded.weekly_goal)", targetId, sourceId);
                Execute("DELETE FROM game_goals WHERE game_id=?", sourceId);
                // Kaufpreis: der des Ziels; hat das Ziel keinen, der der Quelle
                Execute("INSERT INTO game_prices(game_id, cents, changed) SELECT ?, cents, changed FROM game_prices " +
                        "WHERE game_id=? ON CONFLICT(game_id) DO NOTHING", targetId, sourceId);
                Execute("DELETE FROM game_prices WHERE game_id=?", sourceId);
                UnionOverlapsCore(targetId);
                // Was schon auf source zeigte, zeigt jetzt direkt auf target (keine Ketten)
                Execute("UPDATE games SET merged_into=? WHERE merged_into=?", targetId, sourceId);
                Execute("UPDATE games SET merged_into=? WHERE id=?", targetId, sourceId);
                return moved;
            });
        }
    }

    /// <summary>Überschneidende Sitzungen eines Spiels vereinigen (z. B. nachdem der Tracker eine laufende Sitzung
    /// nach dem Zusammenführen weitergeführt hat).</summary>
    public void UnionOverlaps(long gameId) => InTransaction(() =>
    {
        UnionOverlapsCore(gameId);
        return 0;
    });

    private sealed class Span
    {
        public long Id, Start, End;
        public bool Open;
    }

    /// <summary>Sich überschneidende Sitzungen eines Spiels zu einer zusammenfassen – sonst zählte z. B. die Zeit
    /// doppelt, in der Launcher-Ordner und Spielordner (zwei Einträge) gleichzeitig liefen.
    ///
    /// Trifft eine abgeschlossene auf eine laufende Sitzung, bleibt die laufende erhalten (der Tracker kennt ihre
    /// ID). Zwei laufende Sitzungen bleiben getrennt; die überzählige beendet der Tracker und vereinigt dann.</summary>
    private void UnionOverlapsCore(long gameId)
    {
        var rows = All("SELECT id, start, end, open FROM sessions WHERE game_id=? ORDER BY start, id",
                       r => new Span { Id = r.GetInt64(0), Start = r.GetInt64(1), End = r.GetInt64(2), Open = r.GetInt64(3) != 0 },
                       gameId);
        Span? cur = null;
        foreach (var r in rows)
        {
            if (cur is not null && r.Start < cur.End && !(cur.Open && r.Open))
            {
                var (keep, drop) = r.Open ? (r, cur) : (cur, r);
                (keep.Start, keep.End) = (cur.Start, Math.Max(cur.End, r.End));
                Execute("UPDATE sessions SET start=?, end=? WHERE id=?", keep.Start, keep.End, keep.Id);
                Execute("DELETE FROM sessions WHERE id=?", drop.Id);
                cur = keep;
            }
            else if (cur is null || r.End >= cur.End)
                cur = r;
        }
    }

    // ----------------------------------------------------------------- status
    public GameStatusInfo? GetStatus(long gameId) =>
        One("SELECT status, finished FROM game_status WHERE game_id=?",
            r => new GameStatusInfo(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1)), gameId);

    /// <summary>{game_id: Status} aller Spiele mit Status.</summary>
    public Dictionary<long, GameStatusInfo> AllStatuses() =>
        All("SELECT game_id, status, finished FROM game_status",
            r => (r.GetInt64(0), new GameStatusInfo(r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2))))
            .ToDictionary(x => x.Item1, x => x.Item2);

    /// <summary>Laufende Spiele (nicht ausgeschlossen) mit Status: (game_id, Status, wann gesetzt, Beginn der ältesten
    /// laufenden Sitzung) – für <see cref="GameStatuses.ApplyAuto"/>.</summary>
    public List<(long GameId, string Status, long Changed, long SessionStart)> RunningWithStatus() => All(
        "SELECT st.game_id, st.status, st.changed, MIN(s.start) FROM game_status st " +
        "JOIN sessions s ON s.game_id = st.game_id AND s.open=1 JOIN games g ON g.id = st.game_id " +
        "WHERE g.ignored=0 GROUP BY st.game_id, st.status, st.changed ORDER BY st.game_id",
        r => (r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3)));

    /// <summary>Status setzen (null: keiner). Das Datum gilt nur für „durchgespielt“.</summary>
    /// <exception cref="ArgumentException">Unbekannter Status.</exception>
    public void SetStatus(long gameId, string? status, string? finished, double now)
    {
        if (status is null)
        {
            Execute("DELETE FROM game_status WHERE game_id=?", gameId);
            return;
        }
        if (!GameStatuses.IsValid(status))
            throw new ArgumentException("Unbekannter Status: " + status, nameof(status));
        Execute("INSERT INTO game_status(game_id, status, finished, changed) VALUES(?,?,?,?) " +
                "ON CONFLICT(game_id) DO UPDATE SET status=excluded.status, finished=excluded.finished, changed=excluded.changed",
                gameId, status, status == GameStatuses.Finished ? finished : null, (long)now);
    }

    // ----------------------------------------------------------- Ziele/Limits
    public GameGoals? GetGoals(long gameId) =>
        One("SELECT weekly_limit, weekly_goal FROM game_goals WHERE game_id=?",
            r => new GameGoals(r.IsDBNull(0) ? null : r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1)), gameId);

    /// <summary>{game_id: Ziele} aller Spiele mit Limit oder Ziel.</summary>
    public Dictionary<long, GameGoals> AllGoals() =>
        All("SELECT game_id, weekly_limit, weekly_goal FROM game_goals",
            r => (r.GetInt64(0), new GameGoals(r.IsDBNull(1) ? null : r.GetInt64(1), r.IsDBNull(2) ? null : r.GetInt64(2))))
            .ToDictionary(x => x.Item1, x => x.Item2);

    /// <summary>Wochenlimit und -ziel (Sekunden) setzen; beide null: Eintrag weg.</summary>
    public void SetGoals(long gameId, long? weeklyLimit, long? weeklyGoal)
    {
        if (weeklyLimit is null && weeklyGoal is null)
            Execute("DELETE FROM game_goals WHERE game_id=?", gameId);
        else
            Execute("INSERT INTO game_goals(game_id, weekly_limit, weekly_goal) VALUES(?,?,?) " +
                    "ON CONFLICT(game_id) DO UPDATE SET weekly_limit=excluded.weekly_limit, weekly_goal=excluded.weekly_goal",
                    gameId, weeklyLimit, weeklyGoal);
    }

    // -------------------------------------------------------------- Kaufpreis
    /// <summary>Kaufpreis in Cent (null: nicht gesetzt).</summary>
    public long? GetPrice(long gameId) =>
        One("SELECT cents FROM game_prices WHERE game_id=?", r => (object)r.GetInt64(0), gameId) as long?;

    /// <summary>{game_id: Cent} aller Spiele mit Kaufpreis.</summary>
    public Dictionary<long, long> AllPrices() =>
        All("SELECT game_id, cents FROM game_prices", r => (r.GetInt64(0), r.GetInt64(1))).ToDictionary(x => x.Item1, x => x.Item2);

    /// <summary>Kaufpreis in Cent setzen (null: entfernen).</summary>
    /// <exception cref="ArgumentOutOfRangeException">Negativ.</exception>
    public void SetPrice(long gameId, long? cents, double now)
    {
        if (cents is null)
        {
            Execute("DELETE FROM game_prices WHERE game_id=?", gameId);
            return;
        }
        ArgumentOutOfRangeException.ThrowIfNegative(cents.Value);
        Execute("INSERT INTO game_prices(game_id, cents, changed) VALUES(?,?,?) " +
                "ON CONFLICT(game_id) DO UPDATE SET cents=excluded.cents, changed=excluded.changed", gameId, cents.Value, (long)now);
    }

    // --------------------------------------------------------------- sessions
    public long StartSession(long gameId, double now) =>
        Insert("INSERT INTO sessions(game_id, start, end, open) VALUES(?,?,?,1)", gameId, (long)now, (long)now);

    /// <summary>Heartbeat: Ende der offenen Sitzungen auf jetzt setzen.</summary>
    public void TouchSessions(IEnumerable<long> sessionIds, double now)
    {
        lock (_gate)
            foreach (var sid in sessionIds)
                Execute("UPDATE sessions SET end=? WHERE id=? AND open=1", (long)now, sid);
    }

    /// <summary>Sitzung schließen; zu kurze Sitzungen werden gelöscht. Gibt true zurück, wenn sie bleibt.</summary>
    public bool EndSession(long sessionId, double end)
    {
        lock (_gate)
        {
            var row = Session(sessionId);
            if (row is null)
                return false;
            long e = Math.Max((long)end, row.Start);
            if (e - row.Start < Config.MinSessionSeconds)
            {
                Execute("DELETE FROM sessions WHERE id=?", sessionId);
                return false;
            }
            Execute("UPDATE sessions SET end=?, open=0 WHERE id=?", e, sessionId);
            return true;
        }
    }

    /// <summary>Beim Programmstart: offene Sitzungen beim letzten Heartbeat beenden.</summary>
    public int CloseStaleSessions()
    {
        lock (_gate)
        {
            Execute("DELETE FROM sessions WHERE open=1 AND end - start < ?", Config.MinSessionSeconds);
            return Execute("UPDATE sessions SET open=0 WHERE open=1");
        }
    }

    public void DeleteOpenSessions() => Execute("DELETE FROM sessions WHERE open=1");

    public Session? Session(long sessionId) => One("SELECT * FROM sessions WHERE id=?", ReadSession, sessionId);

    /// <summary>Eine andere Sitzung desselben Spiels, die sich mit [start, end) überschneidet – sonst null.</summary>
    public Session? OverlappingSession(long gameId, double start, double end, long? excludeId = null) =>
        One("SELECT * FROM sessions WHERE game_id=? AND start < ? AND end > ? AND id IS NOT ? LIMIT 1", ReadSession,
            gameId, (long)end, (long)start, excludeId);

    public long AddSession(long gameId, double start, double end) =>
        Insert("INSERT INTO sessions(game_id, start, end, open) VALUES(?,?,?,0)", gameId, (long)start, (long)end);

    public bool UpdateSession(long sessionId, double start, double end) =>
        Execute("UPDATE sessions SET start=?, end=? WHERE id=? AND open=0", (long)start, (long)end, sessionId) > 0;

    public bool DeleteSession(long sessionId) => Execute("DELETE FROM sessions WHERE id=? AND open=0", sessionId) > 0;

    /// <summary>Viele Sitzungen auf einmal (Demo-Daten).</summary>
    public void InsertSessions(IEnumerable<(long GameId, long Start, long End)> rows) => InTransaction(() =>
    {
        foreach (var (gameId, start, end) in rows)
            Execute("INSERT INTO sessions(game_id, start, end, open) VALUES(?,?,?,0)", gameId, start, end);
        return 0;
    });

    public void SetArtVersion(long gameId, string column, long? value)
    {
        if (column is not ("icon_v" or "cover_v"))
            throw new ArgumentException(column, nameof(column));
        Execute($"UPDATE games SET {column}=? WHERE id=?", value, gameId);
    }

    /// <summary>IDs der Spiele mit der meisten Spielzeit (nicht ausgeschlossen) – absteigend, bei Gleichstand nach ID.</summary>
    public List<long> TopGameIds(int limit) =>
        All("SELECT s.game_id, SUM(s.end - s.start) AS t FROM sessions s JOIN games g ON g.id = s.game_id " +
            "WHERE g.ignored=0 GROUP BY s.game_id ORDER BY t DESC, s.game_id LIMIT ?", r => r.GetInt64(0), limit);

    // ------------------------------------------- vorher gespielt (z. B. Steam)
    /// <summary>Von NovaTally gezählte Zeit eines Spiels (alle Sitzungen, laufende bis zum letzten Heartbeat).</summary>
    public long GameSeconds(long gameId) =>
        Scalar("SELECT COALESCE(SUM(end - start), 0) AS t FROM sessions WHERE game_id=?", gameId);

    private readonly record struct PriorGroup(long? Id, string? Key);

    /// <summary>Spielzeit von vorher übernehmen (wiederholbar: ersetzt alle Werte dieser Quelle).
    ///
    /// Gespeichert wird max(0, Zeit laut Quelle − von NovaTally gezählte Zeit), damit nichts doppelt zählt:
    /// Die Quelle (Steam) zählt auch alles mit, was NovaTally seit der Installation erfasst hat.</summary>
    public PriorImportResult ImportPriorTimes(string source, IReadOnlyDictionary<string, long> secondsByKey, double? now = null)
    {
        long stamp = (long)(now ?? Clock());
        var rows = new List<(string Key, long Seconds)>();
        int known = 0;
        lock (_gate)
        {
            // Zusammengeführte Einträge teilen sich ein Ziel: dessen gezählte Zeit nur einmal abziehen
            var groups = new OrderedDictionary<PriorGroup, List<(string Key, long Seconds, bool Known)>>();
            foreach (var (key, seconds) in secondsByKey)
            {
                var game = GameByKey(key);
                var target = game is null ? null : Resolve(game.Id);
                var gk = target is null ? new PriorGroup(null, key) : new PriorGroup(target.Id, null);
                if (!groups.TryGetValue(gk, out var list))
                    groups.Add(gk, list = []);
                list.Add((key, seconds, game is not null));
            }
            foreach (var (gk, items) in groups)
            {
                long rest = gk.Id is long id ? GameSeconds(id) : 0;
                foreach (var (key, seconds, isKnown) in items.OrderBy(x => -x.Seconds).ThenBy(x => x.Key, StringComparer.Ordinal))
                {
                    long sub = Math.Min(rest, seconds);
                    rest -= sub;
                    if (seconds - sub > 0)
                    {
                        rows.Add((key, seconds - sub));
                        known += isKnown ? 1 : 0;
                    }
                }
            }
            InTransaction(() =>
            {
                Execute("DELETE FROM prior_time WHERE source=?", source);
                foreach (var (key, seconds) in rows)
                    Execute("INSERT OR REPLACE INTO prior_time(key, seconds, source, imported) VALUES(?,?,?,?)",
                            key, seconds, source, stamp);
                return 0;
            });
        }
        return new PriorImportResult(secondsByKey.Count, rows.Count, known);
    }

    public int ClearPriorTimes(string source) => Execute("DELETE FROM prior_time WHERE source=?", source);

    /// <summary>Schlüssel, für die der Import einen Spiel-Eintrag anlegen oder dessen Namen auffrischen könnte:
    /// übernommene Zeit ohne Spiel, und vom Import angelegte Spiele, die noch ihren automatischen Namen tragen.</summary>
    public List<string> ImportCandidates(string source) => All(
        "SELECT p.key FROM prior_time p LEFT JOIN games g ON g.key = p.key WHERE p.source=? AND g.id IS NULL " +
        "UNION SELECT g.key FROM imported_games i JOIN games g ON g.id = i.game_id " +
        "WHERE i.source=? AND g.name = i.auto_name ORDER BY 1", r => r.GetString(0), source, source);

    /// <summary>Spiel-Einträge für übernommene Zeit anlegen (Quelle = <paramref name="source"/>). Bestehende Spiele
    /// bleiben, wie sie sind – nur ein vom Import angelegtes, nicht umbenanntes Spiel bekommt einen besseren Namen,
    /// wenn <see cref="ImportedGame.NameKnown"/>. Gibt die Zahl der neu angelegten Spiele zurück.</summary>
    public int AddImportedGames(string source, IEnumerable<ImportedGame> games) => InTransaction(() =>
    {
        int added = 0;
        foreach (var g in games)
        {
            var row = GameByKey(g.Key);
            if (row is null)
            {
                var created = GetOrCreateGame(g.Key, g.Name, source, g.Appid);
                Execute("INSERT OR REPLACE INTO imported_games(game_id, source, auto_name) VALUES(?,?,?)", created.Id, source, g.Name);
                added++;
                continue;
            }
            if (!g.NameKnown || row.Name == g.Name)
                continue;
            // Nur, wenn der Name noch der vom Import ist: Umbenennungen des Nutzers bleiben
            if (Execute("UPDATE imported_games SET auto_name=? WHERE game_id=? AND auto_name=?", g.Name, row.Id, row.Name) > 0)
                Execute("UPDATE games SET name=? WHERE id=?", g.Name, row.Id);
        }
        return added;
    });

    /// <summary>Vom Import angelegte Spiele löschen, die nichts mehr tragen: keine übernommene Zeit, keine
    /// Sitzungen, kein Status, keine Ziele, kein Preis, kein eigenes Bild, nicht ausgeschlossen, nicht umbenannt,
    /// nicht zusammengeführt. Gibt die Zahl der gelöschten Spiele zurück.</summary>
    public int RemoveUnusedImportedGames(string source) => InTransaction(() =>
    {
        var ids = All(
            "SELECT g.id FROM imported_games i JOIN games g ON g.id = i.game_id WHERE i.source=? " +
            "AND g.name = i.auto_name AND g.ignored=0 AND g.merged_into IS NULL AND g.icon_v IS NULL AND g.cover_v IS NULL " +
            "AND NOT EXISTS (SELECT 1 FROM prior_time p WHERE p.key = g.key) " +
            "AND NOT EXISTS (SELECT 1 FROM sessions s WHERE s.game_id = g.id) " +
            "AND NOT EXISTS (SELECT 1 FROM game_exes x WHERE x.game_id = g.id) " +
            "AND NOT EXISTS (SELECT 1 FROM game_status st WHERE st.game_id = g.id) " +
            "AND NOT EXISTS (SELECT 1 FROM game_goals gg WHERE gg.game_id = g.id) " +
            "AND NOT EXISTS (SELECT 1 FROM games m WHERE m.merged_into = g.id)" + ExtraKeepConditions,
            r => r.GetInt64(0), source);
        foreach (var id in ids)
            Execute("DELETE FROM games WHERE id=?", id);  // imported_games folgt per ON DELETE CASCADE
        return ids.Count;
    });

    /// <summary>Weitere Daten, die ein vom Import angelegtes Spiel behalten (ab 2.2: Kaufpreis).</summary>
    private const string ExtraKeepConditions = " AND NOT EXISTS (SELECT 1 FROM game_prices gp WHERE gp.game_id = g.id)";

    public PriorInfo PriorInfo(string source) =>
        One("SELECT COUNT(*) AS n, MAX(imported) AS last FROM prior_time WHERE source=?",
            r => new PriorInfo(r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1)), source)!;

    /// <summary>{game_id: Sekunden vorher} – zusammengeführte Spiele zählen beim Ziel.</summary>
    public Dictionary<long, long> PriorByGame()
    {
        var output = new Dictionary<long, long>();
        foreach (var (id, merged, seconds) in All(
                     "SELECT g.id, g.merged_into, p.seconds FROM prior_time p JOIN games g ON g.key = p.key",
                     r => (r.GetInt64(0), r.IsDBNull(1) ? 0 : r.GetInt64(1), r.GetInt64(2))))
        {
            long gid = merged != 0 ? merged : id;
            output[gid] = output.GetValueOrDefault(gid) + seconds;
        }
        return output;
    }

    /// <summary>Vorher gespielt für ein Spiel samt zusammengeführter Einträge – null, wenn nichts.</summary>
    public PriorDetail? PriorDetail(long gameId)
    {
        var row = One("SELECT COALESCE(SUM(p.seconds), 0) AS seconds, MAX(p.imported) AS imported FROM prior_time p " +
                      "JOIN games g ON g.key = p.key WHERE g.id=? OR g.merged_into=?",
                      r => new PriorDetail(r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1)), gameId, gameId);
        return row is not null && row.Seconds != 0 ? row : null;
    }

    /// <summary>Konsistente Kopie der Datenbank (auch während NovaTally schreibt) – atomar nach path.</summary>
    public void BackupTo(string path)
    {
        var tmp = path + ".tmp";
        lock (_gate)
        {
            using var dest = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = tmp,
                Pooling = false,
            }.ToString());
            dest.Open();
            _conn.BackupDatabase(dest);
        }
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Gespielte Spiele ohne Programmsymbol, deren EXE sich finden lassen könnte.</summary>
    public List<Game> GamesWithoutIcon() => All(
        "SELECT * FROM games g WHERE g.icon_v IS NULL AND g.ignored=0 AND g.merged_into IS NULL " +
        "AND (g.key LIKE 'exe:%' OR g.path IS NOT NULL) " +
        "AND EXISTS (SELECT 1 FROM sessions s WHERE s.game_id=g.id) ORDER BY g.id", ReadGame);

    public long SessionCount() => Scalar("SELECT COUNT(*) AS n FROM sessions");

    /// <summary>Alle Sitzungen mit Spielinfos, älteste zuerst.</summary>
    public List<SessionInfo> AllSessions(bool includeIgnored = false)
    {
        var sql = $"SELECT {SessionInfoColumns}, g.ignored FROM sessions s JOIN games g ON g.id = s.game_id";
        if (!includeIgnored)
            sql += " WHERE g.ignored=0";
        return All(sql + " ORDER BY s.start", ReadSessionInfo);
    }

    /// <summary>Sitzungen (nicht ausgeschlossen), die nach <paramref name="since"/> enden oder noch laufen.</summary>
    public List<SessionInfo> SessionsSince(double since) => All(
        $"SELECT {SessionInfoColumns} FROM sessions s JOIN games g ON g.id = s.game_id WHERE g.ignored=0 " +
        "AND (s.end > ? OR s.open=1) ORDER BY s.start", ReadSessionInfo, (long)Math.Floor(since));

    public List<SessionInfo> RecentSessions(int limit = 300) => All(
        $"SELECT {SessionInfoColumns} FROM sessions s JOIN games g ON g.id = s.game_id WHERE g.ignored=0 " +
        "ORDER BY s.start DESC LIMIT ?", ReadSessionInfo, limit);

    public List<Session> GameSessions(long gameId) => All(
        "SELECT id, game_id, start, end, open FROM sessions WHERE game_id=? ORDER BY start DESC", ReadSession, gameId);

    public List<SessionInfo> OpenSessions() => All(
        $"SELECT {SessionInfoColumns} FROM sessions s JOIN games g ON g.id = s.game_id " +
        "WHERE s.open=1 AND g.ignored=0 ORDER BY s.start", ReadSessionInfo);

    public SessionInfo? LastClosedSession() => One(
        $"SELECT {SessionInfoColumns} FROM sessions s JOIN games g ON g.id = s.game_id " +
        "WHERE s.open=0 AND g.ignored=0 ORDER BY s.end DESC LIMIT 1", ReadSessionInfo);
}
