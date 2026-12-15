using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using NovaTally.Core;
using NovaTally.Core.Data;

namespace NovaTally.Tests;

public sealed class DatabaseTests : IDisposable
{
    private readonly TempDb _t = new();
    private Database Db => _t.Db;

    public void Dispose() => _t.Dispose();

    // ------------------------------------------------------------- Grundlagen
    [Fact]
    public void Wal_und_fremdschluessel_sind_an()
    {
        using var con = new SqliteConnection($"Data Source={Db.Path};Pooling=False");
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode";
        Assert.Equal("wal", (string)cmd.ExecuteScalar()!);
        Assert.Equal(1L, Db.All("PRAGMA foreign_keys", r => r.GetInt64(0)).Single());
    }

    [Fact]
    public void Schema_wie_python()
    {
        var cols = Db.All("PRAGMA table_info(games)", r => r.GetString(1));
        Assert.Equal(["id", "key", "name", "source", "appid", "path", "ignored", "created", "only_exe", "icon_v",
                      "cover_v", "merged_into"], cols);
        var tables = Db.All("SELECT name FROM sqlite_master WHERE type='table' ORDER BY name", r => r.GetString(0));
        // ab 2.1 nur ergänzt: neue Tabellen, die alten unverändert
        Assert.Equal(["game_exes", "game_goals", "game_prices", "game_status", "games", "imported_games", "prior_time", "sessions", "settings"], tables);
    }

    // --------------------------------------------------------------- settings
    [Fact]
    public void Einstellungen()
    {
        Assert.Null(Db.GetSettingJson("fehlt"));
        Assert.Equal("x", Db.GetSettingJson("fehlt", "x")!.GetValue<string>());
        Assert.Equal("x", Db.GetSetting("fehlt", "x"));
        Db.SetSetting("theme", "light");
        Assert.Equal("light", Db.GetSetting<string>("theme", ""));
        Db.SetSetting("liste", new List<long> { 3, 1 });
        Assert.Equal([3L, 1L], Db.GetSetting<List<long>>("liste", []));
        Db.SetSetting("liste", 5);  // überschreiben
        Assert.Equal(5, Db.GetSetting<int>("liste", 0));
        Assert.Equal([], Db.GetSetting<List<long>>("liste", []));  // falscher Typ → Vorgabe
        Db.Execute("INSERT INTO settings(key, value) VALUES('kaputt', '{nicht json')");
        Assert.Equal(7, Db.GetSetting<int>("kaputt", 7));
        Db.Execute("INSERT INTO settings(key, value) VALUES('leer', NULL)");
        Assert.Equal("v", Db.GetSettingJson("leer", "v")!.GetValue<string>());
        Db.SetSetting("nichts", (JsonNode?)null);
        Assert.Null(Db.GetSettingJson("nichts", "v"));  // gespeichertes null bleibt null (wie json.loads)
        Assert.Equal("v", Db.GetSetting("nichts", "v"));
        Db.SetSetting("umlaut", "Größe");
        Assert.Equal("Größe", Db.GetSetting<string>("umlaut", ""));
    }

    // ------------------------------------------------------------------ games
    [Fact]
    public void Spiel_anlegen_und_appid_nachtragen()
    {
        var g = Db.GetOrCreateGame("steam:1", "Spiel", "steam");
        Assert.Null(g.Appid);
        Assert.True(Math.Abs(g.Created - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) < 5);
        var again = Db.GetOrCreateGame("steam:1", "Anderer Name", "steam", "1");
        Assert.Equal((g.Id, "Spiel", "1"), (again.Id, again.Name, again.Appid));
        Assert.Equal("1", Db.Game(g.Id)!.Appid);
        Assert.Null(Db.Game(999));
        Assert.Null(Db.GameByKey("gibts:nicht"));
    }

    [Fact]
    public void Liste_umbenennen_ausblenden()
    {
        var b = Db.GetOrCreateGame("k:b", "beta", "x");
        var a = Db.GetOrCreateGame("k:a", "Alpha", "x");
        var c = Db.GetOrCreateGame("k:c", "Gamma", "x");
        Assert.Equal(["Alpha", "beta", "Gamma"], Db.Games().Select(g => g.Name));  // ohne Groß/klein
        Db.SetIgnored(c.Id, true);
        Assert.Equal(["Alpha", "beta"], Db.Games().Select(g => g.Name));
        Assert.Equal(3, Db.Games(includeIgnored: true).Count);
        Assert.Equal([c.Id], Db.IgnoredGames().Select(g => g.Id));
        Assert.Equal(["k:c"], Db.IgnoredKeys());
        // zusammengeführt gilt, was beim Ziel steht – in beide Richtungen
        var d = Db.GetOrCreateGame("k:d", "Delta", "x");
        Db.MergeGames(d.Id, c.Id);
        Assert.Equal(["k:c", "k:d"], Db.IgnoredKeys().Order());
        var e = Db.GetOrCreateGame("k:e", "Epsilon", "x");
        Db.SetIgnored(e.Id, true);
        Db.MergeGames(e.Id, a.Id);
        Assert.Equal(["k:c", "k:d"], Db.IgnoredKeys().Order());
        Db.RenameGame(b.Id, "Zeta");
        Assert.Equal("Zeta", Db.Game(b.Id)!.Name);
        Assert.Equal(a.Id, Db.Games()[0].Id);
    }

    [Fact]
    public void Bekannte_nicht_spiele_einmalig_ausschliessen()
    {
        var we = Db.GetOrCreateGame("steam:431960", "Wallpaper Engine", "steam", "431960");
        Db.InsertSessions([(we.Id, 1000, 90000)]);
        string[] keys = ["steam:431960", "steam:1070560", "steam:228980"];
        Assert.Equal(["Wallpaper Engine"], Db.AutoExclude(keys));
        Assert.True(Db.Game(we.Id)!.Ignored);
        Assert.Empty(Db.AllSessions());  // zählt nicht mehr in der Statistik
        Assert.Single(Db.AllSessions(includeIgnored: true));
        // Nutzer schließt es bewusst wieder ein -> darf beim nächsten Start nicht erneut passieren
        Db.SetIgnored(we.Id, false);
        Assert.Empty(Db.AutoExclude(keys));
        Assert.False(Db.Game(we.Id)!.Ignored);
        Assert.Equal(["steam:431960"], Db.GetSetting<List<string>>("auto_excluded", []));
    }

    [Fact]
    public void Manuelles_spiel()
    {
        var exe = OperatingSystem.IsWindows() ? @"C:\Spiele\X\Spiel.exe" : "/spiele/x/./Spiel.exe";
        var g = Db.AddManualGame(exe, "Mein Spiel");
        Assert.Equal("exe:" + PyPath.NormPath(exe), g.Key);
        Assert.Equal(("manual", exe), (g.Source, g.Path));
        Db.SetIgnored(g.Id, true);
        var again = Db.AddManualGame(exe, "Neuer Name");
        Assert.Equal((g.Id, "Neuer Name", false), (again.Id, again.Name, again.Ignored));
        Assert.Equal([g.Id], Db.ManualGames().Select(x => x.Id));
    }

    // ------------------------------------------------- welches Programm zählt
    [Fact]
    public void League_of_legends_vorgabe_beim_anlegen()
    {
        var g = Db.GetOrCreateGame("folder:lol", "League of Legends", "riot");
        Assert.Equal("league of legends.exe", g.OnlyExe);
        Assert.Equal(new Dictionary<string, string> { ["folder:lol"] = "league of legends.exe" }, Db.OnlyExeMap());
        Db.SetOnlyExe(g.Id, null);
        Assert.Empty(Db.OnlyExeMap());
        Db.SetOnlyExe(g.Id, "Factorio.EXE");
        Assert.Equal("factorio.exe", Db.Game(g.Id)!.OnlyExe);
        Db.SetOnlyExe(g.Id, "");
        Assert.Null(Db.Game(g.Id)!.OnlyExe);
    }

    [Fact]
    public void Vorgabe_fuer_bestehende_spiele_nur_einmal()
    {
        var g = Db.GetOrCreateGame("folder:alt", "Platzhalter", "riot");
        Db.RenameGame(g.Id, "League of Legends");
        Db.Execute("UPDATE games SET only_exe=NULL WHERE id=?", g.Id);  // wie in einer alten Datenbank
        Assert.Equal(["League of Legends"], Db.ApplyOnlyExeDefaults());
        Assert.Equal("league of legends.exe", Db.Game(g.Id)!.OnlyExe);
        Db.SetOnlyExe(g.Id, null);  // Nutzer will alles zählen
        Assert.Empty(Db.ApplyOnlyExeDefaults());
        Assert.Null(Db.Game(g.Id)!.OnlyExe);
        Assert.Equal([g.Id], Db.GetSetting<List<long>>("only_exe_defaults", []));
    }

    [Fact]
    public void Programme_merken()
    {
        Assert.False(Db.RecordExe("folder:x", "a.exe", "A.exe", 100));
        var g = Db.GetOrCreateGame("folder:x", "X", "custom");
        Assert.True(Db.RecordExe("folder:x", "A.exe", "A.exe", 100.9));
        Assert.True(Db.RecordExe("folder:x", "b.exe", null, 300));
        Assert.True(Db.RecordExe("folder:x", "a.exe", "A2.exe", 200));
        Assert.Equal([new GameExe("b.exe", null, 300), new GameExe("a.exe", "A2.exe", 200)], Db.GameExes(g.Id));
    }

    // ------------------------------------------------------- zusammenführen
    [Fact]
    public void Sitzungen_wandern_und_programm_zaehlt_kuenftig_fuers_ziel()
    {
        var old = Db.GetOrCreateGame("folder:old", "Alt", "ggg");
        var neu = Db.GetOrCreateGame("folder:new", "Neu", "ggg");
        Db.AddSession(old.Id, 0, 605);
        Db.AddSession(neu.Id, 10_000, 10_605);
        Db.RecordExe("folder:old", "pathofexile.exe", "PathOfExile.exe", 600);
        Db.RecordExe("folder:new", "pathofexile.exe", "PathOfExile.exe", 500);
        Assert.Equal(1, Db.MergeGames(old.Id, neu.Id));
        Assert.Equal([neu.Id], Db.Games().Select(g => g.Id));  // alter Eintrag ist weg
        Assert.Equal(2, Db.GameSessions(neu.Id).Count);
        Assert.Equal([new GameExe("pathofexile.exe", "PathOfExile.exe", 600)], Db.GameExes(neu.Id));
        Assert.Empty(Db.GameExes(old.Id));
        Assert.Equal(new Dictionary<string, string> { ["folder:old"] = "folder:new" }, Db.AliasMap());
        Assert.Equal(neu.Id, Db.Resolve(old.Id)!.Id);
        Assert.Equal(neu.Id, Db.Resolve(neu.Id)!.Id);
        Assert.Null(Db.Resolve(12345));
        Assert.Equal(neu.Id, Stats.GameDetail(Db, old.Id, 20_000, T.Berlin)!["id"]!.GetValue<long>());
    }

    [Fact]
    public void Keine_ketten()
    {
        var tool = Db.GetOrCreateGame("folder:tool", "Werkzeug", "custom");
        var old = Db.GetOrCreateGame("folder:old", "A", "ggg");
        var neu = Db.GetOrCreateGame("folder:new", "B", "ggg");
        Db.MergeGames(old.Id, neu.Id);
        Db.MergeGames(neu.Id, tool.Id);
        Assert.Equal(tool.Id, Db.Game(old.Id)!.MergedInto);
        Assert.Equal(new Dictionary<string, string> { ["folder:old"] = "folder:tool", ["folder:new"] = "folder:tool" },
                     Db.AliasMap());
        Assert.Throws<KeyNotFoundException>(() => Db.MergeGames(old.Id, tool.Id));  // schon zusammengeführt
        Assert.Throws<KeyNotFoundException>(() => Db.MergeGames(999, tool.Id));
        Assert.Throws<ArgumentException>(() => Db.MergeGames(tool.Id, tool.Id));
    }

    [Fact]
    public void Ueberschneidungen_zaehlen_nicht_doppelt()
    {
        var a = Db.GetOrCreateGame("folder:old", "Launcher-Ordner", "ggg");
        var b = Db.GetOrCreateGame("folder:new", "Spiel", "ggg");
        Db.InsertSessions([(a.Id, 1000, 2000), (a.Id, 5000, 5100)]);
        Db.InsertSessions([(b.Id, 1500, 2500), (b.Id, 1600, 1700), (b.Id, 3000, 3600)]);
        Db.MergeGames(a.Id, b.Id);
        var got = Db.GameSessions(b.Id).AsEnumerable().Reverse().Select(s => (s.Start, s.End));
        Assert.Equal([(1000L, 2500L), (3000L, 3600L), (5000L, 5100L)], got);
    }

    [Fact]
    public void Laufende_sitzung_bleibt_beim_vereinigen_erhalten()
    {
        var g = Db.GetOrCreateGame("folder:x", "X", "custom");
        Db.AddSession(g.Id, 0, 605);
        long open = Db.StartSession(g.Id, 300);
        Db.TouchSessions([open], 900);
        Db.UnionOverlaps(g.Id);
        var s = Assert.Single(Db.GameSessions(g.Id));
        Assert.Equal(new Session(open, g.Id, 0, 900, true), s);
    }

    [Fact]
    public void Zwei_laufende_bleiben_getrennt()
    {
        var g = Db.GetOrCreateGame("folder:x", "X", "custom");
        long a = Db.StartSession(g.Id, 0), b = Db.StartSession(g.Id, 100);
        Db.TouchSessions([a, b], 500);
        Db.UnionOverlaps(g.Id);
        Assert.Equal(2, Db.GameSessions(g.Id).Count);
    }

    [Fact]
    public void Zusammenfuehren_wird_bei_fehler_zurueckgerollt()
    {
        var a = Db.GetOrCreateGame("folder:a", "A", "x");
        var b = Db.GetOrCreateGame("folder:b", "B", "x");
        Db.AddSession(a.Id, 0, 100);
        // Ein Trigger lässt das Verschieben der Programme scheitern
        Db.Execute("CREATE TRIGGER kaputt BEFORE DELETE ON game_exes BEGIN SELECT RAISE(ABORT, 'nein'); END");
        Db.RecordExe("folder:a", "a.exe", null, 1);
        Assert.Throws<SqliteException>(() => Db.MergeGames(a.Id, b.Id));
        Assert.Single(Db.GameSessions(a.Id));
        Assert.Null(Db.Game(a.Id)!.MergedInto);
    }

    // --------------------------------------------------------------- sessions
    [Fact]
    public void Sitzung_starten_heartbeat_beenden()
    {
        var g = Db.GetOrCreateGame("steam:1", "Spiel", "steam");
        long sid = Db.StartSession(g.Id, 1000.7);
        Assert.Equal(new Session(sid, g.Id, 1000, 1000, true), Db.Session(sid));
        Db.TouchSessions([sid], 1500);
        Db.TouchSessions([], 9999);
        Assert.Equal(1500, Db.Session(sid)!.End);
        Assert.True(Db.EndSession(sid, 1600));
        Assert.Equal(new Session(sid, g.Id, 1000, 1600, false), Db.Session(sid));
        Db.TouchSessions([sid], 5000);  // abgeschlossene bleiben unverändert
        Assert.Equal(1600, Db.Session(sid)!.End);
        Assert.False(Db.EndSession(12345, 1));
    }

    [Fact]
    public void Mindestdauer()
    {
        var g = Db.GetOrCreateGame("steam:1", "Spiel", "steam");
        long sid = Db.StartSession(g.Id, 1000);
        Assert.False(Db.EndSession(sid, 1059));
        Assert.Null(Db.Session(sid));
        sid = Db.StartSession(g.Id, 2000);
        Assert.False(Db.EndSession(sid, 1000));  // Ende vor dem Start zählt als 0 s → verworfen
        Assert.Null(Db.Session(sid));
    }

    [Fact]
    public void Absturz_offene_sitzungen_beim_start_schliessen()
    {
        var g = Db.GetOrCreateGame("steam:1", "Spiel", "steam");
        long kurz = Db.StartSession(g.Id, 1000);
        Db.TouchSessions([kurz], 1030);
        long lang = Db.StartSession(g.Id, 2000);
        Db.TouchSessions([lang], 2600);
        Assert.Equal(1, Db.CloseStaleSessions());
        Assert.Null(Db.Session(kurz));
        Assert.Equal(new Session(lang, g.Id, 2000, 2600, false), Db.Session(lang));
        Db.StartSession(g.Id, 3000);
        Db.DeleteOpenSessions();
        Assert.Empty(Db.OpenSessions());
        Assert.Equal(1, Db.SessionCount());
    }

    [Fact]
    public void Nachtragen_bearbeiten_loeschen()
    {
        var g = Db.GetOrCreateGame("steam:1", "Spiel", "steam");
        var h = Db.GetOrCreateGame("steam:2", "Anderes", "steam");
        long sid = Db.AddSession(g.Id, 1000, 2000);
        Db.AddSession(h.Id, 1000, 2000);
        Assert.Null(Db.OverlappingSession(g.Id, 2000, 3000));        // [start, end) – Berührung ist keine
        Assert.Equal(sid, Db.OverlappingSession(g.Id, 1999, 3000)!.Id);
        Assert.Null(Db.OverlappingSession(g.Id, 1500, 1600, sid));    // sich selbst nicht
        Assert.True(Db.UpdateSession(sid, 1100, 2100));
        Assert.Equal((1100L, 2100L), (Db.Session(sid)!.Start, Db.Session(sid)!.End));
        long open = Db.StartSession(g.Id, 5000);
        Assert.False(Db.UpdateSession(open, 1, 2));                   // laufende nicht bearbeiten
        Assert.False(Db.DeleteSession(open));                         // … und nicht löschen
        Assert.True(Db.DeleteSession(sid));
        Assert.False(Db.DeleteSession(sid));
    }

    [Fact]
    public void Sitzungslisten()
    {
        var a = Db.GetOrCreateGame("steam:1", "A", "steam", "1");
        var b = Db.GetOrCreateGame("steam:2", "B", "steam");
        Db.SetArtVersion(a.Id, "icon_v", 3);
        Db.SetArtVersion(a.Id, "cover_v", 5);
        Assert.Throws<ArgumentException>(() => Db.SetArtVersion(a.Id, "name", 1));
        Db.InsertSessions([(a.Id, 100, 200), (b.Id, 300, 400), (a.Id, 500, 900)]);
        long open = Db.StartSession(b.Id, 1000);
        var all = Db.AllSessions();
        Assert.Equal([100L, 300L, 500L, 1000L], all.Select(s => s.Start));
        Assert.Equal(("A", "1", "steam", 3L, 5L), (all[0].Name, all[0].Appid, all[0].Source, all[0].IconV, all[0].CoverV));
        Assert.Equal([1000L, 500L], Db.RecentSessions(2).Select(s => s.Start));
        Assert.Equal([500L, 100L], Db.GameSessions(a.Id).Select(s => s.Start));
        Assert.Equal([open], Db.OpenSessions().Select(s => s.Id));
        Assert.Equal(500, Db.LastClosedSession()!.Start);  // endet zuletzt (900), die laufende zählt nicht
        Db.SetIgnored(b.Id, true);
        Assert.Empty(Db.OpenSessions());
        Assert.Equal([a.Id], Db.TopGameIds(7));
    }

    [Fact]
    public void Top_spiele_bei_gleichstand_nach_id()
    {
        var a = Db.GetOrCreateGame("k:a", "A", "x");
        var b = Db.GetOrCreateGame("k:b", "B", "x");
        var c = Db.GetOrCreateGame("k:c", "C", "x");
        Db.InsertSessions([(c.Id, 0, 100), (b.Id, 0, 100), (a.Id, 0, 50)]);
        Assert.Equal([b.Id, c.Id, a.Id], Db.TopGameIds(7));
        Assert.Equal([b.Id], Db.TopGameIds(1));
    }

    [Fact]
    public void Spiele_ohne_symbol()
    {
        var exe = Db.GetOrCreateGame("exe:/x/a.exe", "A", "manual");
        var path = Db.GetOrCreateGame("steam:1", "B", "steam", "1", "/spiele/b");
        Db.GetOrCreateGame("steam:2", "C", "steam");  // weder Pfad noch EXE
        var ohne = Db.GetOrCreateGame("steam:3", "D", "steam", "3", "/spiele/d");  // nie gespielt
        Db.InsertSessions([(exe.Id, 0, 100), (path.Id, 0, 100)]);
        Assert.Equal([exe.Id, path.Id], Db.GamesWithoutIcon().Select(g => g.Id));
        Db.SetArtVersion(exe.Id, "icon_v", 1);
        Assert.Equal([path.Id], Db.GamesWithoutIcon().Select(g => g.Id));
        Assert.NotEqual(0, ohne.Id);
    }

    // ------------------------------------------- vorher gespielt (z. B. Steam)
    private const double Now = 1_780_000_000;

    [Fact]
    public void Keine_doppelzaehlung()
    {
        var g = Db.GetOrCreateGame("steam:730", "CS2", "steam", "730");
        Db.AddSession(g.Id, Now - 7200, Now - 3600);        // 1 h von NovaTally gezählt
        var r = Db.ImportPriorTimes("steam", new Dictionary<string, long> { ["steam:730"] = 600 * 60, ["steam:440"] = 1800 }, Now);
        Assert.Equal((2, 2, 1), (r.Apps, r.Stored, r.Known));
        Assert.Equal(9 * 3600, Db.PriorDetail(g.Id)!.Seconds);   // 10 h − 1 h
        Assert.Equal((long)Now, Db.PriorDetail(g.Id)!.Imported);
        Db.AddSession(g.Id, Now - 3000, Now - 1200);        // weiter gespielt, Steam zählt mit
        Db.ImportPriorTimes("steam", new Dictionary<string, long> { ["steam:730"] = 630 * 60 }, Now);  // wiederholt
        Assert.Equal(630 * 60 - 3600 - 1800, Db.PriorDetail(g.Id)!.Seconds);
        Assert.Equal(1, Db.PriorInfo("steam").Count);       // ersetzt, nicht addiert
        Assert.Equal((long)Now, Db.PriorInfo("steam").Last);
        Db.ImportPriorTimes("steam", new Dictionary<string, long> { ["steam:730"] = 60 }, Now);  // weniger als gezählt → 0
        Assert.Null(Db.PriorDetail(g.Id));
        Db.ImportPriorTimes("steam", new Dictionary<string, long> { ["steam:730"] = 100 * 3600 }, Now);
        var d = Stats.GameDetail(Db, g.Id, Now, T.Berlin)!;
        Assert.Equal(3600 + 1800, d["seconds"]!.GetValue<long>());
        var entry = Stats.GamesList(Db, Now).Single(x => x!["id"]!.GetValue<long>() == g.Id)!;
        Assert.Equal(100 * 3600 - 5400, entry["prior"]!.GetValue<long>());
        Assert.Equal(1, Db.ClearPriorTimes("steam"));
        Assert.Equal(new PriorInfo(0, null), Db.PriorInfo("steam"));
    }

    [Fact]
    public void Zusammengefuehrte_steam_eintraege_ziehen_einmal_ab()
    {
        var a = Db.GetOrCreateGame("steam:1", "Spiel (alt)", "steam", "1");
        var b = Db.GetOrCreateGame("steam:2", "Spiel", "steam", "2");
        Db.AddSession(b.Id, Now - 50 * 3600, Now);           // 50 h von NovaTally gezählt
        Db.MergeGames(a.Id, b.Id);
        Db.ImportPriorTimes("steam", new Dictionary<string, long> { ["steam:1"] = 80 * 3600, ["steam:2"] = 30 * 3600 }, Now);
        Assert.Equal(60 * 3600, Db.PriorDetail(b.Id)!.Seconds);   // 110 h − 50 h
        Assert.Equal(new Dictionary<long, long> { [b.Id] = 60 * 3600 }, Db.PriorByGame());
        Assert.Equal(50 * 3600, Db.GameSeconds(b.Id));
        Assert.Equal(0, Db.GameSeconds(a.Id));
    }

    // ------------------------------------------------------------- Sicherung
    [Fact]
    public void Sicherung_ist_vollstaendige_datenbank()
    {
        var g = Db.GetOrCreateGame("steam:1", "Spiel", "steam");
        Db.InsertSessions([(g.Id, 0, 100), (g.Id, 200, 300)]);
        var target = Path.Combine(_t.Dir, "kopie.db");
        File.WriteAllText(target, "alt");  // wird ersetzt
        Db.BackupTo(target);
        Assert.False(File.Exists(target + ".tmp"));
        using var copy = new Database(target);
        Assert.Equal(2, copy.SessionCount());
    }

    [Fact]
    public void Datei_bleibt_nach_schliessen_nicht_gesperrt()
    {
        Db.GetOrCreateGame("steam:1", "Spiel", "steam");
        var path = Db.Path;
        Db.Close();
        File.Move(path, path + ".verschoben");
        File.Move(path + ".verschoben", path);
        _t.Reopen();
        Assert.Single(_t.Db.Games());
    }
}
