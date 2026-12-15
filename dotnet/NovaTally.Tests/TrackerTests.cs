using System.Diagnostics;
using System.Runtime.InteropServices;
using NovaTally.Core;
using NovaTally.Core.Data;
using NovaTally.Core.Library;
using NovaTally.Core.Tracking;

namespace NovaTally.Tests;

/// <summary>Prozessquelle aus Testdaten (wie <c>FakeSource</c> in den Python-Tests).</summary>
public sealed class FakeSource : IProcessSource
{
    private int _calls;

    public List<(int Pid, string? Name, string? Exe)> Procs { get; set; } = [];

    /// <summary>Wie oft <see cref="Snapshot"/> abgefragt wurde (ein Mal je Tracker-Durchlauf).</summary>
    public int Calls => Volatile.Read(ref _calls);

    public IEnumerable<(int Pid, string? Name, string? Exe)> Snapshot()
    {
        Interlocked.Increment(ref _calls);
        return Procs.ToList();
    }
}

/// <summary>Übertragen aus <c>TrackerTest</c>, <c>SpielprogrammTest</c> und <c>ProzessquelleTest</c> (test_novatally.py).</summary>
public sealed class TrackerTests : IDisposable
{
    private static readonly string Sep = Path.DirectorySeparatorChar.ToString();
    internal static readonly string Games = Sep + "spiele";
    internal static readonly string Hades = Path.Combine(Games, "steamapps", "common", "Hades II");
    internal static readonly string Factorio = Path.Combine(Games, "steamapps", "common", "Factorio");
    internal static readonly string Other = Path.Combine(Games, "Indie");
    internal static readonly string Nested = Path.Combine(Other, "Bonus");
    internal static readonly string Lol = Path.Combine(Games, "Riot Games", "League of Legends");

    internal static readonly List<LibraryEntry> Entries =
    [
        new(Hades, "steam:1145350", "Hades II", "steam", "1145350"),
        new(Factorio, "steam:427520", "Factorio", "steam", "427520"),
        new(Other, "folder:indie", "Indie", "custom", null),
        new(Nested, "folder:bonus", "Bonus", "custom", null),
    ];

    private readonly TempDb _t = new();
    private readonly FakeSource _src = new();
    private readonly Tracker _tr;

    public TrackerTests()
    {
        var entries = Entries.Append(new LibraryEntry(Lol, "folder:lol", "League of Legends", "riot", null)).ToList();
        _tr = new Tracker(Db, _src, scan: _ => entries);
    }

    private Database Db => _t.Db;

    public void Dispose() => _t.Dispose();

    private void RunTicks(double start, double stop, double step = 5)
    {
        for (double t = start; t <= stop; t += step)
            _tr.Tick(t);
    }

    private List<SessionInfo> Sessions() => Db.AllSessions(includeIgnored: true);

    private static string P(params string[] parts) => Path.Combine(parts);

    [Fact]
    public void Start_und_ende()
    {
        _src.Procs = [(100, "Hades2.exe", P(Hades, "Ship", "Hades2.exe"))];
        RunTicks(1000, 1300);
        Assert.Single(Db.OpenSessions());
        _src.Procs = [];
        _tr.Tick(1305);
        var s = Assert.Single(Sessions());
        Assert.Equal((1000L, 1305L, false), (s.Start, s.End, s.Open));
        Assert.Equal("Hades II", s.Name);
        Assert.Equal("1145350", Db.Game(s.GameId)!.Appid);
    }

    [Fact]
    public void Mindestdauer()
    {
        _src.Procs = [(1, "factorio.exe", P(Factorio, "bin", "factorio.exe"))];
        RunTicks(0, 55);
        _src.Procs = [];
        _tr.Tick(59);
        Assert.Empty(Sessions());
    }

    [Fact]
    public void Mehrere_prozesse_eine_sitzung()
    {
        _src.Procs = [(1, "Hades2.exe", P(Hades, "Hades2.exe")), (2, "helper.exe", P(Hades, "tools", "helper.exe"))];
        RunTicks(0, 120);
        _src.Procs = [(2, "helper.exe", P(Hades, "tools", "helper.exe"))];
        RunTicks(125, 200);
        _src.Procs = [];
        _tr.Tick(205);
        var s = Assert.Single(Sessions());
        Assert.Equal(205, s.End - s.Start);
    }

    [Fact]
    public void Zwei_spiele_gleichzeitig()
    {
        _src.Procs = [(1, "a.exe", P(Hades, "a.exe")), (2, "f.exe", P(Factorio, "f.exe"))];
        RunTicks(0, 100);
        _src.Procs = [];
        _tr.Tick(105);
        Assert.Equal(["Factorio", "Hades II"], Sessions().Select(s => s.Name).Order());
    }

    [Fact]
    public void Laengster_ordner_gewinnt()
    {
        _src.Procs = [(1, "b.exe", P(Nested, "b.exe"))];
        RunTicks(0, 100);
        _src.Procs = [];
        _tr.Tick(105);
        Assert.Equal(["Bonus"], Sessions().Select(s => s.Name));
    }

    [Fact]
    public void Ordnerpraefix_nicht_teilwort()
    {
        _tr.Tick(0);  // Bibliothek laden
        Assert.Null(_tr.MatchProcess("x.exe", P(Games, "Indie2", "x.exe")));
        Assert.Equal("Indie", _tr.MatchProcess("x.exe", P(Other, "x.exe"))!.Name);
    }

    [Fact]
    public void Ignorierte_exe()
    {
        _src.Procs =
        [
            (1, "UnityCrashHandler64.exe", P(Hades, "UnityCrashHandler64.exe")),
            (2, "setup.exe", P(Factorio, "setup.exe")),
            (3, "unins000.exe", P(Other, "unins000.exe")),
        ];
        RunTicks(0, 200);
        Assert.Empty(Db.OpenSessions());
        Assert.Empty(Db.Games(includeIgnored: true));
    }

    [Fact]
    public void Anti_cheat_dienst_im_spielordner()
    {
        _src.Procs = [(1, "vgc.exe", P(Other, "vgc.exe")), (2, "BEService.exe", P(Other, "BEService.exe"))];
        RunTicks(0, 200);
        Assert.Empty(Db.OpenSessions());
    }

    [Fact]
    public void Ignorierte_namen_genau_oder_als_wortteil()
    {
        Assert.True(Tracker.IsIgnoredExe("steam.exe"));
        Assert.False(Tracker.IsIgnoredExe("supersteam.exe"));  // „.exe“-Einträge passen nur genau
        Assert.True(Tracker.IsIgnoredExe(P(Games, "x", "MyGameSetup.exe")));
        Assert.True(Tracker.IsIgnoredExe("EasyAntiCheat.exe"));
        Assert.False(Tracker.IsIgnoredExe("Hades2.exe"));
        Assert.False(Tracker.IsIgnoredExe(null));
    }

    [Fact]
    public void Unbekannter_prozess()
    {
        _src.Procs = [(1, "notepad.exe", P(Sep + "windows", "notepad.exe")), (2, "x", null)];
        RunTicks(0, 100);
        Assert.Empty(Db.Games(includeIgnored: true));
    }

    [Fact]
    public void Standby_luecke()
    {
        _src.Procs = [(1, "Hades2.exe", P(Hades, "Hades2.exe"))];
        RunTicks(0, 600);
        RunTicks(4200, 4500);  // PC schläft eine Stunde, das Spiel läuft danach weiter
        _src.Procs = [];
        _tr.Tick(4505);
        Assert.Equal([(0L, 600L), (4200L, 4505L)], Sessions().Select(s => (s.Start, s.End)));
    }

    private sealed class FlakySource : IProcessSource
    {
        public bool Broken { get; set; }

        public List<(int Pid, string? Name, string? Exe)> Procs { get; set; } = [];

        public IEnumerable<(int Pid, string? Name, string? Exe)> Snapshot() =>
            Broken ? throw new IOException("Prozessliste nicht lesbar") : Procs.ToList();
    }

    [Fact]
    public void Fehlgeschlagene_durchlaeufe_sind_kein_standby()
    {
        var src = new FlakySource { Procs = [(1, "Hades2.exe", P(Hades, "Hades2.exe"))] };
        var tr = new Tracker(Db, src, scan: _ => Entries);
        for (double t = 0; t <= 100; t += 5)
            tr.Tick(t);
        src.Broken = true;  // über zwei Minuten lang scheitert jeder Durchlauf – der PC lief dabei weiter
        for (double t = 105; t <= 250; t += 5)
            Assert.Throws<IOException>(() => tr.Tick(t));
        src.Broken = false;
        tr.Tick(255);
        src.Procs = [];
        tr.Tick(260);
        Assert.Equal([(0L, 260L)], Sessions().Select(s => (s.Start, s.End)));
    }

    [Fact]
    public void Langer_scan_laeuft_nebenher_und_unterbricht_die_sitzung_nicht()
    {
        using var gate = new ManualResetEventSlim(false);
        int calls = 0;
        var more = Entries.Append(new LibraryEntry(Lol, "folder:lol", "League of Legends", "riot", null)).ToList();
        var tr = new Tracker(Db, _src, rescan: 100, backgroundRescan: true, scan: _ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
                return Entries;
            gate.Wait(TimeSpan.FromSeconds(30));  // der zweite Scan hängt, z. B. an einer Platte, die erst aufwacht
            return more;
        });
        _src.Procs = [(1, "Hades2.exe", P(Hades, "Hades2.exe"))];
        for (double t = 0; t <= 300; t += 5)  // ab 100 ist der Scan fällig und hängt; die Durchläufe laufen weiter
            tr.Tick(t);
        var sw = Stopwatch.StartNew();
        while (Volatile.Read(ref calls) < 2 && sw.Elapsed < TimeSpan.FromSeconds(15))
            Thread.Sleep(5);
        Assert.Equal(2, Volatile.Read(ref calls));  // und es wird kein weiterer Scan daneben gestartet
        Assert.Equal(4, tr.Entries.Count);
        Assert.Equal([(0L, true)], Sessions().Select(s => (s.Start, s.Open)));
        gate.Set();
        sw.Restart();
        while (tr.Entries.Count != 5 && sw.Elapsed < TimeSpan.FromSeconds(15))
            Thread.Sleep(5);
        Assert.Equal(5, tr.Entries.Count);
        _src.Procs = [];
        tr.Tick(305);
        Assert.Equal([(0L, 305L)], Sessions().Select(s => (s.Start, s.End)));
    }

    [Fact]
    public void Kleine_verzoegerung_ist_keine_luecke()
    {
        _src.Procs = [(1, "Hades2.exe", P(Hades, "Hades2.exe"))];
        RunTicks(0, 100);
        _tr.Tick(160);  // 60 s Verzögerung < 3×5+60
        _src.Procs = [];
        _tr.Tick(165);
        Assert.Equal([(0L, 165L)], Sessions().Select(s => (s.Start, s.End)));
    }

    [Fact]
    public void Heartbeat_und_absturz()
    {
        _src.Procs = [(1, "Hades2.exe", P(Hades, "Hades2.exe"))];
        RunTicks(0, 95);  // Heartbeats bei 0, 30, 60, 90
        var s = Sessions()[0];
        Assert.Equal((90L, true), (s.End, s.Open));
        // Absturz: kein sauberes Ende. Neustart schließt beim letzten Heartbeat.
        using var db2 = new Database(Db.Path);
        Assert.Equal(1, db2.CloseStaleSessions());
        s = db2.AllSessions()[0];
        Assert.Equal((0L, 90L, false), (s.Start, s.End, s.Open));
    }

    [Fact]
    public void Absturz_kurze_sitzung_wird_verworfen()
    {
        _src.Procs = [(1, "Hades2.exe", P(Hades, "Hades2.exe"))];
        RunTicks(0, 40);  // letzter Heartbeat bei 30 -> zu kurz
        Assert.Equal(0, Db.CloseStaleSessions());
        Assert.Empty(Sessions());
    }

    [Fact]
    public void Pause()
    {
        _src.Procs = [(1, "Hades2.exe", P(Hades, "Hades2.exe"))];
        RunTicks(0, 100);
        Db.SetSetting("paused", true);
        RunTicks(105, 300);
        Assert.Empty(Db.OpenSessions());
        Assert.Equal([(0L, 105L)], Sessions().Select(s => (s.Start, s.End)));
        Db.SetSetting("paused", false);
        RunTicks(305, 400);
        Assert.Single(Db.OpenSessions());
    }

    [Fact]
    public void Ausgeblendetes_spiel()
    {
        _src.Procs = [(1, "Hades2.exe", P(Hades, "Hades2.exe"))];
        RunTicks(0, 100);
        long gid = Sessions()[0].GameId;
        Db.SetIgnored(gid, true);
        RunTicks(105, 300);
        Assert.Empty(Db.OpenSessions());
        Assert.Single(Sessions());       // alte Sitzung bleibt, keine neue
        Assert.Empty(Db.AllSessions());  // ...aber nicht in der Statistik
    }

    [Fact]
    public void Manuelles_spiel()
    {
        var exe = P(Sep + "irgendwo", "MeinSpiel", "game.exe");
        Db.AddManualGame(exe, "Mein Spiel");
        _tr.ForceRescan();
        _src.Procs = [(7, "game.exe", exe)];
        RunTicks(0, 100);
        _src.Procs = [];
        _tr.Tick(105);
        Assert.Equal(["Mein Spiel"], Sessions().Select(s => s.Name));
        // Prozess ohne lesbaren Pfad: Zuordnung über den Dateinamen
        _src.Procs = [(8, "game.exe", null)];
        RunTicks(200, 300);
        Assert.Single(Db.OpenSessions());
    }

    [Fact]
    public void Stop_schliesst_sitzungen()
    {
        _src.Procs = [(1, "Hades2.exe", P(Hades, "Hades2.exe"))];
        RunTicks(0, 100);
        _tr.CloseAll(150);
        Assert.Equal([(150L, false)], Sessions().Select(s => (s.End, s.Open)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Zusammenfuehren_fuehrt_laufende_sitzung_weiter(bool beideLiefen)
    {
        // wie Python (gleiche Werte mit novatally.tracker nachgerechnet): eine Sitzung 0–205 für das Ziel
        var tr = new Tracker(Db, _src, scan: _ => Entries, clock: () => 100);
        _src.Procs = [(1, "b.exe", P(Nested, "b.exe"))];
        if (beideLiefen)
            _src.Procs.Add((2, "i.exe", P(Other, "i.exe")));
        for (double t = 0; t <= 100; t += 5)
            tr.Tick(t);
        var bonus = Db.GameByKey("folder:bonus")!;
        var indie = Db.GetOrCreateGame("folder:indie", "Indie", "custom");
        Db.MergeGames(bonus.Id, indie.Id);
        tr.Rekey("folder:bonus", "folder:indie");
        tr.Rekey("gibt:es-nicht", "folder:indie");  // nichts zu tun
        Assert.Equal(["folder:indie"], tr.ActiveKeys());
        for (double t = 105; t <= 200; t += 5)  // Prozess im alten Ordner zählt über den Alias für das Ziel weiter
            tr.Tick(t);
        _src.Procs = [];
        tr.Tick(205);
        var s = Assert.Single(Db.AllSessions());
        Assert.Equal((0L, 205L, indie.Id), (s.Start, s.End, s.GameId));
    }

    [Fact]
    public void Bibliothek_kaputt_behaelt_die_alte()
    {
        int calls = 0;
        var tr = new Tracker(Db, _src, scan: _ => ++calls == 1 ? Entries : throw new IOException("kaputt"), rescan: 100);
        tr.Tick(0);
        Assert.True(tr.HasScanned);
        tr.Tick(200);  // Fehler beim Einlesen: die bisherige Bibliothek bleibt
        Assert.Equal(2, calls);
        Assert.Equal(4, tr.Entries.Count);
        _src.Procs = [(1, "Hades2.exe", P(Hades, "Hades2.exe"))];
        tr.Tick(205);
        Assert.Single(Db.OpenSessions());
    }

    [Fact]
    public void Zusatzordner_gehen_an_die_bibliothek()
    {
        List<string>? seen = null;
        var tr = new Tracker(Db, _src, scan: extra => { seen = extra.ToList(); return []; });
        Db.SetSetting("extra_folders", new List<string> { "D:/Spiele", "E:/Mehr" });
        Assert.False(tr.HasScanned);
        tr.Tick(0);
        Assert.Equal(["D:/Spiele", "E:/Mehr"], seen);
    }

    // ------------------------------------------------------------ Spielprogramm (SpielprogrammTest)
    [Fact]
    public void League_of_legends_zaehlt_nur_matches()
    {
        (int, string?, string?)[] client =
        [
            (10, "LeagueClient.exe", P(Lol, "LeagueClient.exe")),
            (11, "LeagueClientUx.exe", P(Lol, "LeagueClientUx.exe")),
        ];
        var match = (20, "League of Legends.exe", P(Lol, "Game", "League of Legends.exe"));
        _src.Procs = [.. client];                 // Lobby, Warteschlange, Champion-Auswahl
        RunTicks(0, 600);
        _src.Procs = [.. client, match];          // Match: 25 Minuten
        RunTicks(605, 2105);
        _src.Procs = [.. client];                 // zurück in der Lobby
        RunTicks(2110, 2700);
        _src.Procs = [];
        _tr.Tick(2705);
        Assert.Equal([("League of Legends", 605L, 2110L)], Db.AllSessions().Select(s => (s.Name, s.Start, s.End)));
        var game = Db.GameByKey("folder:lol")!;
        Assert.Equal("league of legends.exe", game.OnlyExe);  // Vorgabe greift automatisch
        Assert.Equal(new HashSet<string> { "leagueclient.exe", "leagueclientux.exe", "league of legends.exe" },
                     Db.GameExes(game.Id).Select(e => e.Exe).ToHashSet());
    }

    [Fact]
    public void Alle_programme_zaehlen_wieder()
    {
        _src.Procs = [(10, "LeagueClient.exe", P(Lol, "LeagueClient.exe"))];
        RunTicks(0, 30);
        var game = Db.GameByKey("folder:lol")!;
        Db.SetOnlyExe(game.Id, null);  // Nutzer: „Alle Programme im Spielordner“
        RunTicks(35, 300);
        _src.Procs = [];
        _tr.Tick(305);
        Assert.Equal([(35L, 305L)], Db.AllSessions().Select(s => (s.Start, s.End)));
    }

    [Fact]
    public void Eigene_wahl_fuer_anderes_spiel()
    {
        Db.GetOrCreateGame("steam:427520", "Factorio", "steam", "427520");
        Db.SetOnlyExe(Db.GameByKey("steam:427520")!.Id, "Factorio.exe");
        var launcher = (1, "launcher.exe", P(Factorio, "launcher.exe"));
        var spiel = (2, "factorio.exe", P(Factorio, "bin", "factorio.exe"));  // Groß/klein egal
        _src.Procs = [launcher];
        RunTicks(0, 300);
        Assert.Empty(Db.OpenSessions());
        _src.Procs = [launcher, spiel];
        RunTicks(305, 600);
        Assert.Single(Db.OpenSessions());
    }

    [Fact]
    public void Gewaehltes_programm_zaehlt_auch_wenn_es_sonst_ignoriert_wuerde()
    {
        var game = Db.GetOrCreateGame("folder:indie", "Indie", "custom");
        Db.SetOnlyExe(game.Id, "GameLauncher_Setup.exe");
        _src.Procs = [(1, "GameLauncher_Setup.exe", P(Other, "GameLauncher_Setup.exe"))];
        RunTicks(0, 100);
        Assert.Single(Db.OpenSessions());
    }

    // ------------------------------------------------------------ Symbol (test_art.py)
    [Fact]
    public void Tracker_holt_symbol_beim_spielstart()
    {
        var root = _t.Dir;
        var folder = Path.Combine(root, "Grinding Gear Games", "Path of Exile");
        Directory.CreateDirectory(folder);
        var exe = Path.Combine(folder, "PathOfExile.exe");
        File.WriteAllBytes(exe, "MZ"u8.ToArray());
        var calls = new List<string>();
        var fetcher = new IconFetcher(Db, p => { calls.Add(p); return ArtTests.FakeIcon(); }, background: false);
        var src = new FakeSource { Procs = [(1, "PathOfExile.exe", exe)] };
        var tr = new Tracker(Db, src, scan: _ => [new LibraryEntry(folder, "folder:poe", "Path of Exile", "ggg", null)], icons: fetcher);
        tr.Tick(1000);
        var game = Db.GameByKey("folder:poe")!;
        Assert.Equal([exe], calls);
        Assert.NotNull(game.IconV);
        Assert.True(File.Exists(Art.IconPath(Db, game.Id)));
        tr.Tick(1005);
        tr.CloseAll(1100);
        tr.Tick(1200);  // neuer Start: hat schon ein Symbol
        Assert.Single(calls);
        var running = (System.Text.Json.Nodes.JsonObject)Stats.GamesList(Db, 1300)[0]!;
        Assert.Equal(game.IconV, running["icon"]!.GetValue<long>());
        Assert.Null(running["cover"]);
    }

    [Fact]
    public void Symbol_fehler_stoert_den_tracker_nicht()
    {
        var fetcher = new IconFetcher(Db, _ => throw new IOException("kaputt"), background: false);
        var tr = new Tracker(Db, _src, scan: _ => Entries, icons: fetcher);
        _src.Procs = [(1, "Hades2.exe", P(Hades, "Hades2.exe"))];
        tr.Tick(0);
        Assert.Single(Db.OpenSessions());
    }

    // ------------------------------------------------------------ Thread
    [Fact]
    public void Thread_laeuft_und_stop_schliesst()
    {
        double now = 1000;
        var clock = () => Volatile.Read(ref now);
        var tr = new Tracker(Db, _src, scan: _ => Entries, clock: clock, poll: 0.02);
        _src.Procs = [(1, "Hades2.exe", P(Hades, "Hades2.exe"))];
        tr.Start();
        var sw = Stopwatch.StartNew();
        while (Db.OpenSessions().Count == 0 && sw.Elapsed < TimeSpan.FromSeconds(15))
            Thread.Sleep(20);
        Assert.Single(Db.OpenSessions());
        // in Schritten unter der Standby-Schwelle (3 × Poll + 60 s) vorrücken und nach jedem Schritt zwei Durchläufe
        // abwarten (der zweite hat sicher die neue Zeit gesehen): sonst sähe der Thread eine „Lücke“ und beendete
        // die Sitzung bei 1000
        for (int t = 1050; t <= 1200; t += 50)
        {
            Volatile.Write(ref now, t);
            int seen = _src.Calls;
            var wait = Stopwatch.StartNew();
            while (_src.Calls < seen + 2 && wait.Elapsed < TimeSpan.FromSeconds(15))
                Thread.Sleep(5);
        }
        tr.Stop();
        Assert.Empty(Db.OpenSessions());
        Assert.Equal([(1000L, 1200L)], Db.AllSessions().Select(s => (s.Start, s.End)));
    }

    [Fact]
    public void Gleichzeitige_aufrufe_aus_server_und_thread()
    {
        _src.Procs = [(1, "Hades2.exe", P(Hades, "Hades2.exe")), (2, "b.exe", P(Nested, "b.exe"))];
        var errors = new List<Exception>();
        var threads = Enumerable.Range(0, 3).Select(i => new Thread(() =>
        {
            try
            {
                for (int k = 0; k < 200; k++)
                {
                    _tr.Tick(k * 5);
                    _tr.MatchProcess("x.exe", P(Other, "x.exe"));
                    if (k % 50 == 0)
                        _tr.ForceRescan();
                }
            }
            catch (Exception e)
            {
                lock (errors)
                    errors.Add(e);
            }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        Assert.Empty(errors);
    }

    // ------------------------------------------------------------ echte Prozessquelle (nur Windows)
    [Fact]
    public void Echte_prozessquelle_liefert_pfade()
    {
        if (!OperatingSystem.IsWindows())
            return;  // unter Linux nichts zu prüfen
        var src = new WindowsProcessSource();
        var procs = src.Snapshot().ToList();
        Assert.NotEmpty(procs);
        int withExe = procs.Count(p => p.Exe is not null);
        Console.WriteLine($"{procs.Count} Prozesse, {withExe} mit EXE-Pfad");
        var self = procs.Single(p => p.Pid == Environment.ProcessId);
        Assert.NotNull(self.Exe);
        Assert.True(File.Exists(self.Exe), self.Exe);
        Assert.EndsWith(".exe", self.Name, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.GetFileName(self.Exe), self.Name);
        Assert.Contains(procs, p => p.Exe is not null && p.Exe.EndsWith(@"\explorer.exe", StringComparison.OrdinalIgnoreCase)
                                                   || p.Name == "System");
        Gleichzeitig(src);
        Assert.True(RuntimeInformation.IsOSPlatform(OSPlatform.Windows));
    }

    /// <summary>Weitere Abrufe aus dem Zwischenspeicher, gleichzeitig aus mehreren Threads (wie test_gleichzeitige_abfragen).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void Gleichzeitig(WindowsProcessSource src)
    {
        var errors = new List<Exception>();
        var threads = Enumerable.Range(0, 3).Select(_ => new Thread(() =>
        {
            try
            {
                for (int k = 0; k < 5; k++)
                    Assert.NotEmpty(src.Snapshot());
            }
            catch (Exception e)
            {
                lock (errors)
                    errors.Add(e);
            }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        Assert.Empty(errors);
    }
}
