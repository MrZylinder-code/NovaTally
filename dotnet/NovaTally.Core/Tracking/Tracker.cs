using System.Text.Json.Nodes;
using NovaTally.Core.Data;
using NovaTally.Core.Library;

namespace NovaTally.Core.Tracking;

/// <summary>Zuordnung eines Prozesses zu einem Spiel (Python: Tupel <c>(key, name, source, appid, folder)</c>).</summary>
public sealed record TrackerMatch(string Key, string Name, string Source, string? Appid, string? Folder);

/// <summary>Prozess-Abfrage und Sitzungslogik wie <c>novatally/tracker.py</c>.
///
/// Prozessquelle, Bibliothek und Uhr sind austauschbar, damit sich alles unter Linux mit Testdaten prüfen lässt.
/// Alles, was den Zustand ändert, läuft unter einer Sperre: Der Tracker-Thread und der Server (Ausschließen,
/// Zusammenführen …) rufen gleichzeitig auf.</summary>
public sealed class Tracker : ITrackerControl
{
    /// <summary>Wortteile bzw. (mit „.exe“) vollständige Dateinamen von Programmen, die nie als Spiel zählen.</summary>
    public static readonly IReadOnlyList<string> IgnoredExeParts =
    [
        "unins", "setup", "install", "vc_redist", "vcredist", "dxsetup", "dotnet", "crashhandler",
        "crashreport", "crashpad", "bugsplat", "easyanticheat_setup", "uploader", "updater",
        "steamwebhelper", "steam.exe", "epicgameslauncher", "galaxyclient", "ubisoftconnect", "upc.exe",
        "eadesktop", "battle.net", "riotclient",
        // zusätzlich: Overlays und Hilfsprogramme der Launcher
        "gameoverlayui", "steamservice", "steamerrorreporter", "unitycrashhandler", "errorreporter",
        // Anti-Cheat-Dienste laufen teils dauerhaft im Hintergrund
        "vgc.exe", "vgtray", "battleye", "beservice", "easyanticheat.exe",
    ];

    // Einträge mit „.exe“ müssen genau passen (sonst träfe „steam.exe“ auch „…steam.exe“), die übrigen irgendwo.
    private static readonly HashSet<string> IgnoredNames =
        IgnoredExeParts.Where(p => p.EndsWith(".exe", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);

    private static readonly string[] IgnoredParts =
        IgnoredExeParts.Where(p => !p.EndsWith(".exe", StringComparison.Ordinal)).ToArray();

    public static bool IsIgnoredExe(string? exeOrName)
    {
        var baseName = PyOsPath.Basename(exeOrName ?? "").ToLowerInvariant();
        return IgnoredNames.Contains(baseName) || IgnoredParts.Any(p => baseName.Contains(p, StringComparison.Ordinal));
    }

    private sealed class Active(long sessionId, long gameId, double start)
    {
        public long SessionId { get; } = sessionId;
        public long GameId { get; set; } = gameId;
        public double Start { get; } = start;
    }

    private readonly Database _db;
    private readonly IProcessSource _source;
    private readonly Func<IReadOnlyList<string>, IReadOnlyList<LibraryEntry>> _scan;
    private readonly Func<double> _clock;
    private readonly IconFetcher? _icons;
    private readonly Action<string, Exception?> _log;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Active> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Pid, string What), TrackerMatch?> _matchCache = [];
    private readonly HashSet<(string Key, string Exe)> _seenNoted = [];
    private List<(string Prefix, LibraryEntry Entry)> _prefixes = [];
    private Dictionary<string, (string Key, string Name)> _manual = new(StringComparer.Ordinal);
    private Dictionary<string, (string Key, string Name)> _manualNames = new(StringComparer.Ordinal);
    private Dictionary<string, string> _only = new(StringComparer.Ordinal);
    private IReadOnlyList<LibraryEntry> _entries = [];
    private double? _lastScan, _lastTick, _lastHeartbeat;
    private bool _backgroundRescan;  // Folge-Scans laufen neben den Durchläufen (siehe BeginScan)
    private bool _scannedOnce, _scanning;
    private int _scanGeneration;     // zählt ForceRescan: ein vorher begonnener Scan gilt danach nicht als aktuell
    private CancellationTokenSource? _stop;
    private Thread? _thread;

    public Tracker(Database db, IProcessSource source, Func<IReadOnlyList<string>, IReadOnlyList<LibraryEntry>>? scan = null,
                   Func<double>? clock = null, double poll = Config.PollSeconds, double heartbeat = Config.HeartbeatSeconds,
                   double rescan = Config.LibraryRescanSeconds, IconFetcher? icons = null, Action<string, Exception?>? log = null,
                   bool backgroundRescan = false)
    {
        _backgroundRescan = backgroundRescan;
        _db = db;
        _source = source;
        _scan = scan ?? (extra => GameLibrary.ForThisMachine().Scan(extra));
        _clock = clock ?? Database.SystemClock;
        Poll = poll;
        Heartbeat = heartbeat;
        Rescan = rescan;
        _icons = icons;
        _log = log ?? ((_, _) => { });
    }

    public double Poll { get; }
    public double Heartbeat { get; }
    public double Rescan { get; }

    public bool HasScanned
    {
        get
        {
            lock (_lock)
                return _lastScan is not null;
        }
    }

    public IReadOnlyList<LibraryEntry> Entries
    {
        get
        {
            lock (_lock)
                return _entries;
        }
    }

    private static string Sep => PyOsPath.Windows ? "\\" : "/";

    // --------------------------------------------------------------- Bibliothek
    public void ForceRescan()
    {
        lock (_lock)
        {
            _lastScan = null;
            _scanGeneration++;
        }
    }

    /// <summary>Zuordnungen neu berechnen (z. B. nachdem „Was zählt als Spielzeit?“ geändert wurde).</summary>
    public void ResetMatches()
    {
        lock (_lock)
            _matchCache.Clear();
    }

    /// <summary>Nach dem Zusammenführen: laufende Sitzung von <paramref name="oldKey"/> unter <paramref name="newKey"/>
    /// weiterführen (nicht neu starten).</summary>
    public void Rekey(string oldKey, string newKey)
    {
        lock (_lock)
        {
            if (!_active.Remove(oldKey, out var a))
                return;
            if (_active.ContainsKey(newKey))  // beide liefen gleichzeitig – die Sitzung des Ziels zählt weiter
                _db.EndSession(a.SessionId, _clock());
            else
            {
                var game = _db.GameByKey(newKey);
                if (game is not null)
                    a.GameId = game.Id;
                _active[newKey] = a;
            }
            _matchCache.Clear();
            // Die weitergeführte bzw. gerade beendete Sitzung kann sich mit Sitzungen des Ziels überschneiden
            _db.UnionOverlaps(_active[newKey].GameId);
        }
    }

    /// <summary>Die Bibliothek von den Platten lesen – das kann dauern (Platte wacht auf, Netzlaufwerk). Ändert nichts
    /// am Zustand und braucht deshalb die Sperre nicht. null: Einlesen fehlgeschlagen.</summary>
    private IReadOnlyList<LibraryEntry>? ReadLibrary()
    {
        try
        {
            var extra = _db.GetSettingJson("extra_folders") is JsonArray arr
                ? arr.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList()
                : [];
            return _scan(extra);
        }
        catch (Exception e)
        {
            _log("Bibliothek konnte nicht gelesen werden", e);
            return null;
        }
    }

    private void LoadLibrary(double now) => ApplyLibrary(ReadLibrary(), now);

    /// <summary>Bibliothek neben den Durchläufen einlesen. Im Durchlauf selbst hielte ein langsamer Scan die Sperre und
    /// die Uhr an: Der nächste Durchlauf sähe eine Lücke wie nach dem Standby und beendete laufende Sitzungen.</summary>
    private void BeginScan(double now)
    {
        _scanning = true;
        int generation = _scanGeneration;
        Task.Run(() =>
        {
            var entries = ReadLibrary();
            lock (_lock)
            {
                try
                {
                    ApplyLibrary(entries, now);
                    if (generation != _scanGeneration)  // inzwischen hat sich etwas geändert: gleich noch einmal
                        _lastScan = null;
                }
                catch (Exception e)  // z. B. Datenbank schon geschlossen; der nächste Durchlauf versucht es wieder
                {
                    _log("Bibliothek konnte nicht übernommen werden", e);
                }
                finally
                {
                    _scanning = false;
                }
            }
        });
    }

    private void ApplyLibrary(IReadOnlyList<LibraryEntry>? read, double now)
    {
        var entries = read ?? _entries;  // Einlesen fehlgeschlagen: die bisherige Bibliothek bleibt
        _entries = entries;
        _prefixes = entries.Select(e => (PyPath.NormPath(e.Folder).TrimEnd(Sep[0]) + Sep, e))
            .OrderByDescending(pe => pe.Item1.Length).ToList();
        _manual = new(StringComparer.Ordinal);
        _manualNames = new(StringComparer.Ordinal);
        foreach (var g in _db.ManualGames())
        {
            var exeNorm = g.Key["exe:".Length..];
            _manual[exeNorm] = (g.Key, g.Name);
            _manualNames[PyOsPath.Basename(exeNorm).ToLowerInvariant()] = (g.Key, g.Name);
        }
        _matchCache.Clear();
        _lastScan = now;
        _scannedOnce = true;
        _log($"Bibliothek eingelesen: {entries.Count} Spiele, {_manual.Count} manuelle Regeln", null);
    }

    /// <summary>Prozess einem Spiel zuordnen – oder null.</summary>
    public TrackerMatch? MatchProcess(string? name, string? exe)
    {
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(exe))
            {
                var n = PyPath.NormPath(exe);
                if (_manual.TryGetValue(n, out var m))
                    return new TrackerMatch(m.Key, m.Name, "manual", null, exe);
                foreach (var (prefix, e) in _prefixes)
                {
                    if (!n.StartsWith(prefix, StringComparison.Ordinal))
                        continue;
                    // Launcher, Installer & Co. nie zählen – außer der Nutzer hat genau dieses Programm gewählt
                    if (IsIgnoredExe(n) && PyOsPath.Basename(n).ToLowerInvariant() != _only.GetValueOrDefault(e.Key))
                        return null;
                    return new TrackerMatch(e.Key, e.Name, e.Source, e.Appid, e.Folder);
                }
                return null;
            }
            if (!string.IsNullOrEmpty(name) && _manualNames.TryGetValue(name.ToLowerInvariant(), out var mn))
                return new TrackerMatch(mn.Key, mn.Name, "manual", null, null);
            return null;
        }
    }

    (string Key, string Name)? ITrackerControl.Match(string? name, string exe) =>
        MatchProcess(name, exe) is { } m ? (m.Key, m.Name) : null;

    // ------------------------------------------------------------------ Ablauf
    public void Tick() => Tick(null);

    public void Tick(double? at)
    {
        lock (_lock)
        {
            double now = at ?? _clock();
            if (Py.JsonTruthy(_db.GetSettingJson("paused")))
            {
                CloseAllLocked(now);
                _lastTick = now;
                return;
            }
            // Standby/Ruhezustand: große Lücke seit dem letzten Durchlauf
            if (_lastTick is double last && now - last > 3 * Poll + 60)
            {
                _log($"Lücke von {(long)(now - last)} s erkannt (Standby?) – Sitzungen beim letzten Durchlauf beendet", null);
                CloseAllLocked(last);
            }
            // Ab hier gilt der Durchlauf als erfolgt: Scheitert der Rest (Prozessliste, Datenbank), ist das kein Standby.
            _lastTick = now;
            if ((_lastScan is null || now - _lastScan >= Rescan) && !_scanning)
            {
                if (_backgroundRescan && _scannedOnce)
                    BeginScan(now);
                else
                    LoadLibrary(now);  // beim ersten Mal warten: ohne Bibliothek gibt es nichts zuzuordnen
            }

            var found = new Dictionary<string, TrackerMatch>(StringComparer.Ordinal);
            var foundOrder = new List<string>();
            var foundExe = new Dictionary<string, string>(StringComparer.Ordinal);
            var only = _db.OnlyExeMap();   // Spiele, bei denen nur ein bestimmtes Programm zählt
            var alias = _db.AliasMap();    // zusammengeführte Spiele -> Ziel
            foreach (var (oldKey, targetKey) in alias)  // „nur dieses Programm“ des Ziels gilt auch für die alten Ordner
                if (only.TryGetValue(targetKey, out var want) && !only.ContainsKey(oldKey))
                    only[oldKey] = want;
            if (!SameMap(only, _only))
            {
                _only = new Dictionary<string, string>(only, StringComparer.Ordinal);
                _matchCache.Clear();
            }
            foreach (var (pid, name, exe) in _source.Snapshot())
            {
                var ck = (pid, (string.IsNullOrEmpty(exe) ? name : exe) ?? "");
                if (!_matchCache.TryGetValue(ck, out var m))
                {
                    m = MatchProcess(name, exe);
                    _matchCache[ck] = m;
                }
                if (m is null)
                    continue;
                if (alias.TryGetValue(m.Key, out var target))  // z. B. Spiel verschoben und mit dem alten zusammengeführt
                    m = m with { Key = target };
                var display = PyOsPath.Basename((string.IsNullOrEmpty(exe) ? name : exe) ?? "");
                var baseName = display.ToLowerInvariant();
                NoteExe(m.Key, baseName, display, now);
                if (only.TryGetValue(m.Key, out var wanted) && wanted.Length > 0 && baseName != wanted)
                    continue;  // z. B. LeagueClient.exe, wenn nur das Match zählen soll
                if (found.TryAdd(m.Key, m))
                    foundOrder.Add(m.Key);
                if (!string.IsNullOrEmpty(exe))
                    foundExe.TryAdd(m.Key, exe);
            }
            if (_matchCache.Count > 5000)
                _matchCache.Clear();

            var ignored = _db.IgnoredKeys();
            foreach (var key in foundOrder)
            {
                var hit = found[key];
                if (_active.ContainsKey(key) || ignored.Contains(key))
                    continue;
                var game = _db.GetOrCreateGame(hit.Key, hit.Name, hit.Source, hit.Appid, hit.Folder);
                if (game.Ignored)
                    continue;
                long sid = _db.StartSession(game.Id, now);
                _active[key] = new Active(sid, game.Id, now);
                _log("Spiel erkannt: " + game.Name, null);
                if (_icons is not null && game.IconV is null or 0)
                {
                    try
                    {
                        _icons.Request(game.Id, foundExe.GetValueOrDefault(key));
                    }
                    catch (Exception e)  // Symbole sind nur Schmuck
                    {
                        _log("Symbol-Anfrage fehlgeschlagen", e);
                    }
                }
            }
            foreach (var key in _active.Keys.ToList())
                if (!found.ContainsKey(key) || ignored.Contains(key))
                    Close(key, now);

            if (_lastHeartbeat is null || now - _lastHeartbeat >= Heartbeat)
            {
                _db.TouchSessions(_active.Values.Select(a => a.SessionId).ToList(), now);
                _lastHeartbeat = now;
            }
        }
    }

    private static bool SameMap(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

    private void NoteExe(string key, string exe, string display, double now)
    {
        if (exe.Length == 0 || _seenNoted.Contains((key, exe)))
            return;
        try
        {
            if (_db.RecordExe(key, exe, display, now))
                _seenNoted.Add((key, exe));
        }
        catch (Exception e)  // Merken ist nur Komfort
        {
            _log("Programm konnte nicht gemerkt werden", e);
        }
    }

    private void Close(string key, double end)
    {
        _active.Remove(key, out var a);
        bool kept = _db.EndSession(a!.SessionId, end);
        _log($"Sitzung beendet ({key}): {(long)(end - a.Start)} s{(kept ? "" : " – verworfen")}", null);
    }

    private void CloseAllLocked(double end)
    {
        foreach (var key in _active.Keys.ToList())
            Close(key, end);
    }

    /// <summary>Alle laufenden Sitzungen beenden (beim Beenden von NovaTally).</summary>
    public void CloseAll(double? now = null)
    {
        lock (_lock)
            CloseAllLocked(now ?? _clock());
    }

    /// <summary>Schlüssel der gerade gezählten Spiele (für Tests).</summary>
    public IReadOnlyList<string> ActiveKeys()
    {
        lock (_lock)
            return _active.Keys.ToList();
    }

    // ------------------------------------------------------------------ Thread
    /// <summary>Symbole nachholen und den Tracker im Hintergrund alle <see cref="Poll"/> Sekunden laufen lassen.</summary>
    public void Start()
    {
        _icons?.Backfill();
        lock (_lock)
            _backgroundRescan = true;
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        _thread = new Thread(() =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    Tick();
                }
                catch (Exception e)  // der Tracker darf nie sterben
                {
                    _log("Fehler im Tracker", e);
                }
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(Poll));
            }
        }) { IsBackground = true, Name = "Tracker" };
        _thread.Start();
    }

    /// <summary>Thread anhalten und alle Sitzungen beenden.</summary>
    public void Stop()
    {
        _stop?.Cancel();
        _thread?.Join(TimeSpan.FromSeconds(10));
        CloseAll();
    }
}
