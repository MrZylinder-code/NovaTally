using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Data;
using NovaTally.Core.Desktop;
using NovaTally.Core.Library;
using NovaTally.Server;

namespace NovaTally.Tests;

/// <summary>Betriebssystem aus Testdaten: Ordner, Registry, Prozesse; Starts und Meldungen werden nur aufgezeichnet.</summary>
public sealed class FakePlatform : IAppPlatform, IDisposable
{
    public FakePlatform(string? exe = null)
    {
        Root = Directory.CreateTempSubdirectory("novatally-host-").FullName;
        ExePath = exe ?? Path.Combine(Root, "Downloads", "NovaTally.exe");
    }

    public string Root { get; }
    public string? ExePath { get; set; }
    public FakeRegistry? Registry { get; set; } = new();
    public FakeSource? Source { get; set; } = new();
    public List<LibraryEntry> Entries { get; set; } = [.. TrackerTests.Entries];
    public Dictionary<string, string> Env { get; } = [];
    public string? Legacy { get; set; }
    public List<string> Errors { get; } = [];
    public List<IReadOnlyList<string>> Spawned { get; } = [];
    public List<(string Path, string Args)> Installers { get; } = [];
    public List<string> Browser { get; } = [];
    public int ForegroundAllowed { get; private set; }

    IRegistry? IAppPlatform.Registry => Registry;

    public string DataDir()
    {
        var d = Path.Combine(Root, "Daten");
        Directory.CreateDirectory(d);
        return d;
    }

    public string? LegacyDataDir() => Legacy;

    public IProcessSource? CreateProcessSource() => Source;

    public IReadOnlyList<LibraryEntry> ScanLibrary(IReadOnlyList<string> extraFolders) => Entries;

    public (int, int, byte[])? ExtractIcon(string exe) => null;

    public string? TakeEnvironment(string name)
    {
        lock (Env)
            return Env.Remove(name, out var v) ? v : null;
    }

    public void ShowError(string text)
    {
        lock (Errors)
            Errors.Add(text);
    }

    public void Spawn(IReadOnlyList<string> command)
    {
        lock (Spawned)
            Spawned.Add(command);
    }

    public void LaunchInstaller(string path, string arguments)
    {
        lock (Installers)
            Installers.Add((path, arguments));
    }

    public void OpenInBrowser(string url, bool focusExisting = true)
    {
        lock (Browser)
        {
            Browser.Add(url);
            BrowserFocus.Add(focusExisting);
        }
    }

    /// <summary>Zu jedem Eintrag in <see cref="Browser"/>: Durfte ein schon offenes Fenster nach vorn geholt werden?</summary>
    public List<bool> BrowserFocus { get; } = [];

    public void AllowForeground() => ForegroundAllowed++;

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>Tray und Fenster als Attrappe: merkt sich nur, was verlangt wurde.</summary>
public sealed class FakeShell(ShellContext context) : IAppShell
{
    public ShellContext Context { get; } = context;
    public bool? ShowAtStart { get; private set; }
    public int Shown;
    public int Refreshed;

    public void Run(bool showAtStart, CancellationToken stop)
    {
        ShowAtStart = showAtStart;
        stop.WaitHandle.WaitOne();
    }

    public void ShowWindow() => Interlocked.Increment(ref Shown);

    public void Refresh() => Interlocked.Increment(ref Refreshed);
}

/// <summary>Startablauf wie <c>app.main</c> mit Fakes: Einzelinstanz, Port belegt, Autostart, Kopie, Tracker,
/// Neustart nach Update, Selbsttest, Beenden. Jeder Test auf einem eigenen freien Port.</summary>
public sealed class AppHostTests : IDisposable
{
    private readonly FakePlatform _p = new();
    private readonly List<(AppHost Host, Task<int> Run)> _running = [];
    private readonly List<FakeShell> _shells = [];

    public void Dispose()
    {
        foreach (var (host, run) in _running)
        {
            host.RequestQuit();
            run.Wait(TimeSpan.FromSeconds(20));
        }
        _p.Dispose();
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static string Args(AppOptions o) => o.Port.ToString();

    private AppHost Host(AppOptions o, FakePlatform? p = null, bool shell = true, Func<RunKeyAutostart?, IUpdateService>? updates = null) =>
        new(o, p ?? _p, shell ? ctx => { var s = new FakeShell(ctx); lock (_shells) _shells.Add(s); return s; } : null)
        {
            Clock = () => 1_800_000_000,
            SelftestDelay = TimeSpan.FromMilliseconds(200),
            UpdatedPortWait = TimeSpan.FromSeconds(15),
            UpdateServiceFactory = updates,
        };

    private (AppHost Host, Task<int> Run) Start(AppOptions o, FakePlatform? p = null, bool shell = true,
                                                Func<RunKeyAutostart?, IUpdateService>? updates = null)
    {
        var host = Host(o, p, shell, updates);
        var run = Task.Run(host.Run);
        var sw = Stopwatch.StartNew();
        while (!host.Ready.Wait(50))
        {
            if (run.IsCompleted)
                throw new InvalidOperationException("Start endete vorzeitig: " + run.Result);
            if (sw.Elapsed > TimeSpan.FromSeconds(30))
                throw new TimeoutException("Start dauert zu lange");
        }
        _running.Add((host, run));
        return (host, run);
    }

    private static int Finish(Task<int> run)
    {
        Assert.True(run.Wait(TimeSpan.FromSeconds(20)), "beendet sich nicht");
        return run.Result;
    }

    /// <summary>Angaben der Instanz, die für diesen Benutzer (Datenordner) auf dem Port läuft.</summary>
    private static InstanceInfo? Info(FakePlatform p, int port) =>
        new[] { p.DataDir(), Path.Combine(p.DataDir(), "demo") }.Select(Instance.ReadInfo).FirstOrDefault(i => i?.Port == port);

    private (HttpStatusCode Status, JsonNode? Json) Api(int port, string path, string? body = null) =>
        Api(port, path, body, Info(_p, port)?.Token);

    private static (HttpStatusCode Status, JsonNode? Json) Api(int port, string path, string? body, string? token)
    {
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) };
        var m = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, $"http://127.0.0.1:{port}{path}");
        m.Headers.Add("X-NovaTally", "1");
        if (token is not null)
            m.Headers.Add(Instance.TokenHeader, token);
        if (body is not null)
            m.Content = new StringContent(body, Encoding.UTF8, "application/json");
        var r = client.Send(m);
        var text = r.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        return (r.StatusCode, text.Length > 0 && text[0] is '{' or '[' ? JsonNode.Parse(text) : null);
    }

    private static void WaitFor(Func<bool> cond, string what)
    {
        var sw = Stopwatch.StartNew();
        while (!cond())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(15))
                throw new TimeoutException("Wartet vergeblich auf: " + what);
            Thread.Sleep(30);
        }
    }

    private object? RunValue() => _p.Registry!.Value(RunKeyAutostart.Hkcu, RunKeyAutostart.RunKey, "NovaTally");

    [Fact]
    public void Optionen_wie_python()
    {
        var o = AppOptions.Parse(["--demo", "--no-tray", "--autostart", "--updated", "--port", "1234", "--unbekannt", "x"]);
        Assert.Equal((true, true, true, true, false, 1234), (o.Demo, o.Headless, o.Autostart, o.Updated, o.Quit, o.Port));
        Assert.Equal(["--headless", "--demo", "--port", "1234"], o.Passthrough());
        Assert.Equal(Config.Port, AppOptions.Parse(["--port", "quatsch"]).Port);
        Assert.Equal(5, AppOptions.Parse(["--port=5"]).Port);
        Assert.Empty(AppOptions.Parse([]).Passthrough());
        Assert.True(AppOptions.Parse(["--quit"]).Quit);
    }

    [Fact]
    public void Erster_start_zeigt_fenster_schaltet_autostart_ein_und_zaehlt()
    {
        int port = FreePort();
        _p.Source!.Procs = [(100, "Hades2.exe", Path.Combine(TrackerTests.Hades, "Hades2.exe"))];
        var (host, run) = Start(new AppOptions { Port = port });
        Assert.True(host.FirstRun);
        Assert.True(host.ShowAtStart);
        WaitFor(() => _shells.Count == 1 && _shells[0].ShowAtStart is not null, "Fenster");
        Assert.True(_shells[0].ShowAtStart);
        Assert.Equal($"\"{_p.ExePath}\" --autostart", RunValue());  // Standard: mit Windows starten
        var status = Api(port, "/api/status").Json!;
        Assert.True(status["tracking"]!.GetValue<bool>());
        Assert.Null(status["tracker_note"]);
        WaitFor(() => host.Context!.Db.OpenSessions().Count == 1, "Sitzung");
        Assert.True(Api(port, "/api/settings").Json!["autostart"]!.GetValue<bool>());
        Assert.True(Api(port, "/api/settings").Json!["autostart_supported"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.OK, Api(port, "/api/window/show", "{}").Status);
        Assert.Equal(1, _shells[0].Shown);
        Assert.Equal(HttpStatusCode.OK, Api(port, "/api/settings", "{\"paused\": true}").Status);
        Assert.True(_shells[0].Refreshed >= 1);  // Tray sofort aktualisieren
        Api(port, "/api/settings", "{\"paused\": false}");
        // Autostart über die API aus und wieder an: ändert den Run-Schlüssel
        Api(port, "/api/settings", "{\"autostart\": false}");
        Assert.Null(RunValue());
        Api(port, "/api/settings", "{\"autostart\": true}");
        Assert.NotNull(RunValue());
        Assert.Equal(HttpStatusCode.OK, Api(port, "/api/quit", "{}").Status);
        Assert.Equal(0, Finish(run));
        Assert.False(Instance.PortInUse(port));
        using var db = new Database(Path.Combine(_p.DataDir(), "novatally.db"));
        Assert.Empty(db.OpenSessions());  // beim Beenden geschlossen
        Assert.True(db.GetSetting("first_run_done", false));
        Assert.Contains("NovaTally wird beendet", File.ReadAllText(host.Log!.Path));
    }

    [Fact]
    public void Spaeterer_autostart_ohne_fenster_und_ohne_einschalten()
    {
        int port = FreePort();
        var (h1, r1) = Start(new AppOptions { Port = port });
        h1.RequestQuit();
        Finish(r1);
        _p.Registry!.DeleteValue(RunKeyAutostart.Hkcu, RunKeyAutostart.RunKey, "NovaTally");  // Nutzer hat ihn abgeschaltet
        var (h2, r2) = Start(new AppOptions { Port = port, Autostart = true });
        Assert.False(h2.FirstRun);
        Assert.False(h2.ShowAtStart);
        Assert.Null(RunValue());  // bleibt aus
        h2.RequestQuit();
        Finish(r2);
        var (h3, r3) = Start(new AppOptions { Port = port });
        Assert.True(h3.ShowAtStart);  // normaler Start: Fenster
        h3.RequestQuit();
        Finish(r3);
    }

    [Fact]
    public void Erster_start_per_autostart_zeigt_trotzdem_das_fenster()
    {
        var (h, r) = Start(new AppOptions { Port = FreePort(), Autostart = true });
        Assert.True(h.ShowAtStart);
        h.RequestQuit();
        Finish(r);
    }

    [Fact]
    public void Zweiter_start_holt_das_fenster_und_fasst_nichts_an()
    {
        int port = FreePort();
        var (first, _) = Start(new AppOptions { Port = port });
        long written = new FileInfo(first.Context!.Db.Path).Length;
        var second = Host(new AppOptions { Port = port });  // derselbe Benutzer: derselbe Datenordner
        Assert.Equal(0, second.Run());
        Assert.Equal(1, _shells[0].Shown);
        Assert.Single(_shells);
        Assert.Equal(1, _p.ForegroundAllowed);
        Assert.Empty(_p.Browser);
        Assert.Null(second.Context);  // die Datenbank der laufenden Instanz wurde nicht geöffnet
        Assert.Equal(written, new FileInfo(first.Context.Db.Path).Length);
        // headless bzw. Autostart: nichts zeigen
        Assert.Equal(0, Host(new AppOptions { Port = port, Headless = true }).Run());
        Assert.Equal(0, Host(new AppOptions { Port = port, Autostart = true }).Run());
        Assert.Equal(1, _shells[0].Shown);
        // auch mit einem anderen Wunschport: Es zählt der Datenordner, nicht der Port
        Assert.Equal(0, Host(new AppOptions { Port = FreePort() }).Run());
        Assert.Equal(2, _shells[0].Shown);
    }

    [Fact]
    public void Zweiter_benutzer_bekommt_eine_eigene_instanz_und_keinen_zugriff()
    {
        // Zwei Windows-Konten per Benutzerwechsel: Loopback und damit der Port sind für beide derselbe
        int port = FreePort();
        _p.Source!.Procs = [(100, "Hades2.exe", Path.Combine(TrackerTests.Hades, "Hades2.exe"))];
        var (a, runA) = Start(new AppOptions { Port = port });
        using var p2 = new FakePlatform();
        p2.Source!.Procs = [(200, "factorio.exe", Path.Combine(TrackerTests.Factorio, "factorio.exe"))];
        var (b, runB) = Start(new AppOptions { Port = port }, p2);
        int portB = b.Server!.Port;
        Assert.Equal(port, a.Server!.Port);
        Assert.InRange(portB, port + 1, port + AppHost.PortTries - 1);
        Assert.Contains($"Port {port} gehört der NovaTally-Instanz eines anderen Benutzers", File.ReadAllText(b.Log!.Path));
        Assert.Equal(2, _shells.Count);
        Assert.Equal(Instance.UrlFor(portB), _shells[1].Context.Url);

        // jeder zählt seine eigenen Spiele in seine eigene Datenbank
        WaitFor(() => a.Context!.Db.OpenSessions().Count == 1 && b.Context!.Db.OpenSessions().Count == 1, "Sitzungen beider Benutzer");
        Assert.Equal(["Hades II"], a.Context!.Db.Games().Select(g => g.Name));
        Assert.Equal(["Factorio"], b.Context!.Db.Games().Select(g => g.Name));

        // B kommt mit seinem Schlüssel an seine Daten, an die von A weder mit seinem noch ohne
        var (infoA, infoB) = (Info(_p, port)!, Info(p2, portB)!);
        Assert.NotEqual(infoA.Token, infoB.Token);
        Assert.Equal(HttpStatusCode.OK, Api(portB, "/api/games", null, infoB.Token).Status);
        Assert.Equal(HttpStatusCode.Forbidden, Api(port, "/api/games", null, infoB.Token).Status);
        Assert.Equal(HttpStatusCode.Forbidden, Api(port, "/api/games", null, null).Status);
        Assert.Equal(HttpStatusCode.Forbidden, Api(port, "/api/quit", "{}", infoB.Token).Status);

        // ein zweiter Start von B zeigt Bs Fenster, „--quit“ beendet nur Bs Instanz
        Assert.Equal(0, Host(new AppOptions { Port = port }, p2).Run());
        Assert.Equal((0, 1), (_shells[0].Shown, _shells[1].Shown));
        Assert.Equal(0, Host(new AppOptions { Port = port, Quit = true }, p2).Run());
        Assert.Equal(0, Finish(runB));
        Assert.Null(Instance.ReadInfo(p2.DataDir()));
        Assert.False(runA.IsCompleted);
        Assert.Equal(HttpStatusCode.OK, Api(port, "/api/status").Status);
        // „--quit“ ohne eigene laufende Instanz lässt die des anderen in Ruhe
        Assert.Equal(0, Host(new AppOptions { Port = port, Quit = true }, p2).Run());
        Assert.False(runA.IsCompleted);
    }

    [Fact]
    public void Version_bis_231_auf_dem_port_gilt_als_die_eigene()
    {
        // 2.3.1 und älter kennen weder Sperrdatei noch Schlüssel: Wie bisher nur deren Fenster holen, nichts anfassen
        using var old = new ServerFixture(demo: false, fill: false);
        int shown = 0;
        old.Ctx.ShowWindow = () => shown++;
        var second = Host(new AppOptions { Port = old.Port });
        Assert.Equal(0, second.Run());
        Assert.Equal((1, 1), (shown, _p.ForegroundAllowed));
        Assert.Null(second.Context);
        Assert.False(File.Exists(Path.Combine(_p.DataDir(), "novatally.db")));
    }

    [Fact]
    public void Reste_eines_absturzes_stoeren_den_start_nicht()
    {
        int port = FreePort();
        Instance.WriteInfo(_p.DataDir(), new InstanceInfo(FreePort(), Instance.NewToken()));  // Angaben ohne laufende Instanz
        var (h, run) = Start(new AppOptions { Port = port, Headless = true });
        var info = Instance.ReadInfo(_p.DataDir())!;
        Assert.Equal(port, info.Port);
        Assert.Equal(HttpStatusCode.OK, Api(port, "/api/status", null, info.Token).Status);
        h.RequestQuit();
        Finish(run);
        Assert.Null(Instance.ReadInfo(_p.DataDir()));
        // Jeder Start hat seinen eigenen Schlüssel: Was ein offen gebliebenes Browserfenster noch an den Port schickt,
        // ist nach dem Neustart wertlos
        var (h2, run2) = Start(new AppOptions { Port = port, Headless = true });
        Assert.NotEqual(info.Token, Instance.ReadInfo(_p.DataDir())!.Token);
        Assert.Equal(HttpStatusCode.Forbidden, Api(port, "/api/status", null, info.Token).Status);
        h2.RequestQuit();
        Finish(run2);
    }

    [Fact]
    public void Zweiter_start_ohne_fenster_der_ersten_oeffnet_den_browser()
    {
        int port = FreePort();
        Start(new AppOptions { Port = port, Headless = true });
        Assert.Equal(0, Host(new AppOptions { Port = port }).Run());
        string entry = Instance.EntryUrl(port, Info(_p, port)!.Token);
        Assert.Equal([entry], _p.Browser);  // mit Schlüssel: sonst bliebe die Seite leer
        Assert.Equal([false], _p.BrowserFocus);  // der zweite Start weiß von keinem Fenster mit Zugriff: neu öffnen
    }

    [Fact]
    public void Browser_modus_holt_nur_ein_fenster_mit_zugriff_nach_vorn()
    {
        // Ohne eigenes Fenster (WebView2 fehlt) zeigt NovaTally die Oberfläche im Browser. Ein Browserfenster von
        // einem früheren Lauf – etwa das, in dem gerade „Aktualisieren“ geklickt wurde – hat den Schlüssel dieses
        // Laufs nicht: Es nach vorn zu holen, zeigte nur „Kein Zugriff“. Also die Adresse mit Schlüssel neu öffnen.
        int port = FreePort();
        Start(new AppOptions { Port = port }, shell: false);
        string entry = Instance.EntryUrl(port, Info(_p, port)!.Token);
        WaitFor(() => _p.Browser.Count == 1, "Fenster beim Start");
        Assert.Equal(0, Host(new AppOptions { Port = port }).Run());  // zweiter Start = Klick auf das Symbol
        Assert.Equal([entry, entry], _p.Browser);
        Assert.Equal([false, false], _p.BrowserFocus);
        // Hat sich eine Seite mit dem Cookie ausgewiesen, gibt es ein Fenster, das man nach vorn holen kann
        using (var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, UseCookies = false }))
        {
            var m = new HttpRequestMessage(HttpMethod.Get, Instance.UrlFor(port) + "api/status");
            m.Headers.Add("X-NovaTally", "1");
            m.Headers.Add("Cookie", $"{Instance.CookieName(port)}={Info(_p, port)!.Token}");
            Assert.Equal(HttpStatusCode.OK, client.Send(m).StatusCode);
        }
        Assert.Equal(0, Host(new AppOptions { Port = port }).Run());
        Assert.Equal([false, false, true], _p.BrowserFocus);
    }

    [Fact]
    public async Task Beenden_schickt_den_schluessel_nicht_an_einen_fremden_port()
    {
        // Nach einem Absturz (Stromausfall) liegen noch Angaben im Datenordner; den Port hält inzwischen ein anderes
        // Programm, etwa das eines anderen Benutzers. „--quit“ (auch vom Setup) darf ihm den Schlüssel nicht verraten.
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try
        {
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            string token = Instance.NewToken();
            Instance.WriteInfo(_p.DataDir(), new InstanceInfo(port, token));
            var received = Task.Run(() =>
            {
                using var client = l.AcceptTcpClient();
                client.ReceiveTimeout = 5000;
                var buffer = new byte[4096];
                int n = client.GetStream().Read(buffer);
                return Encoding.ASCII.GetString(buffer, 0, n);
            });
            Assert.Equal(0, Host(new AppOptions { Port = port, Quit = true }).Run());
            string request = await received.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Contains("POST /api/quit", request);
            Assert.DoesNotContain(token, request);
            Assert.DoesNotContain(Instance.TokenHeader, request);
            Assert.Null(Instance.ReadInfo(_p.DataDir()));
        }
        finally
        {
            l.Stop();
        }
    }

    [Fact]
    public void Port_von_anderem_programm_belegt()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try
        {
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            Assert.Equal(1, Host(new AppOptions { Port = port }).Run());
            Assert.Contains("belegt", Assert.Single(_p.Errors));
        }
        finally
        {
            l.Stop();
        }
    }

    [Fact]
    public void Beenden_per_option()
    {
        int port = FreePort();
        var (_, run) = Start(new AppOptions { Port = port });
        Assert.Equal(0, Host(new AppOptions { Port = port, Quit = true }).Run());
        Assert.Equal(0, Finish(run));
        Assert.Equal(0, Host(new AppOptions { Port = port, Quit = true }).Run());  // läuft nicht: auch gut
    }

    [Fact]
    public void Demo_ohne_tracker_autostart_und_kopie()
    {
        int port = FreePort();
        _p.Registry!.Add(RunKeyAutostart.Hkcu, RunKeyAutostart.SetupKey, ("InstallDir", Path.Combine(_p.Root, "Programme")));
        var (h, run) = Start(new AppOptions { Port = port, Demo = true });
        Assert.Null(h.Tracker);
        Assert.Equal("Demo-Modus: Es wird nichts erfasst.", Api(port, "/api/status").Json!["tracker_note"]!.GetValue<string>());
        Assert.Null(RunValue());
        Assert.False(Api(port, "/api/settings").Json!["autostart_supported"]!.GetValue<bool>());
        Assert.True(File.Exists(Path.Combine(_p.DataDir(), "demo", "novatally.db")));
        Assert.True(File.Exists(Path.Combine(_p.DataDir(), "demo", "novatally.log")));
        Assert.True(Api(port, "/api/overview?range=30").Json!["games"]!.GetValue<int>() > 0);
        h.RequestQuit();
        Finish(run);
    }

    [Fact]
    public void Ohne_prozessquelle_ein_hinweis()
    {
        _p.Source = null;
        _p.Registry = null;
        int port = FreePort();
        var (h, run) = Start(new AppOptions { Port = port, Headless = true });
        Assert.Null(h.Tracker);
        Assert.Contains("nur unter Windows", Api(port, "/api/status").Json!["tracker_note"]!.GetValue<string>());
        Assert.False(Api(port, "/api/settings").Json!["autostart_supported"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.Conflict, Api(port, "/api/window/show", "{}").Status);  // headless: kein Fenster
        h.RequestQuit();
        Finish(run);
    }

    [Fact]
    public void Ohne_tray_und_fenster_oeffnet_der_browser()
    {
        int port = FreePort();
        var (h, run) = Start(new AppOptions { Port = port }, shell: false);
        WaitFor(() => _p.Browser.Count == 1, "Browser beim Start");
        Assert.Equal(HttpStatusCode.OK, Api(port, "/api/window/show", "{}").Status);
        Assert.Equal(2, _p.Browser.Count);
        h.RequestQuit();
        Finish(run);
    }

    [Fact]
    public void Neustart_nach_update_mit_denselben_optionen()
    {
        int port = FreePort();
        var (h, run) = Start(new AppOptions { Port = port, Demo = true });
        h.Context!.RequestRestart!(["C:/neu/NovaTally.exe", "--updated"]);
        Assert.Equal(0, Finish(run));
        Assert.Equal(["C:/neu/NovaTally.exe", "--updated", "--demo", "--port", port.ToString()], Assert.Single(_p.Spawned));
        Assert.False(Instance.PortInUse(port));  // Port schon frei, wenn die neue Version startet
    }

    [Fact]
    public void Selbsttest_neustart_wie_in_1x()
    {
        int port = FreePort();
        _p.Env[AppHost.SelftestRestartEnv] = "1";
        var (_, run) = Start(new AppOptions { Port = port, Demo = true, Headless = true });
        Assert.Equal(0, Finish(run));
        Assert.Equal([_p.ExePath!, "--updated", "--headless", "--demo", "--port", port.ToString()], Assert.Single(_p.Spawned));
        Assert.Empty(_p.Env);  // Variable entfernt: die neue Instanz erbt sie nicht

        // die neue Instanz: wartet auf den Port, protokolliert den Neustart und läuft dann normal
        var (h2, r2) = Start(new AppOptions { Port = port, Demo = true, Headless = true, Updated = true });
        var log = File.ReadAllText(h2.Log!.Path);
        Assert.Single(log.Split('\n'), l => l.Contains("Neustart nach Update auf Version " + AppInfo.Version));
        Assert.Empty(_p.Browser);  // nach einem Update kein Browserfenster
        h2.RequestQuit();
        Finish(r2);
        Assert.Single(_p.Spawned);
    }

    [Fact]
    public void Kopie_wird_erkannt_und_wechselt_zur_installation()
    {
        var installDir = Path.Combine(_p.Root, "Programme", "NovaTally");
        Directory.CreateDirectory(installDir);
        var installed = Path.Combine(installDir, "NovaTally.exe");
        File.WriteAllBytes(installed, "MZ"u8.ToArray());
        _p.Registry!.Add(RunKeyAutostart.Hkcu, RunKeyAutostart.SetupKey, ("InstallDir", installDir), ("InstallerAutostart", 0));
        int port = FreePort();
        var (h, run) = Start(new AppOptions { Port = port });
        Assert.NotNull(h.Context!.CopyInfo);
        var copy = Api(port, "/api/status").Json!["copy"]!;
        Assert.Equal(_p.ExePath, copy["running"]!.GetValue<string>());
        Assert.Equal(installed, copy["installed"]!.GetValue<string>());
        Assert.Null(RunValue());  // per Setup installiert: der Installer hat entschieden (aus)
        Assert.Equal(HttpStatusCode.OK, Api(port, "/api/copy/switch", "{}").Status);
        Assert.Equal(0, Finish(run));
        Assert.Equal([installed, "--port", port.ToString()], Assert.Single(_p.Spawned));
    }

    [Fact]
    public void Installierte_version_aktualisiert_apps_und_features()
    {
        var installDir = Path.Combine(_p.Root, "Programme");
        Directory.CreateDirectory(installDir);
        _p.ExePath = Path.Combine(installDir, "NovaTally.exe");
        File.WriteAllBytes(_p.ExePath, "MZ"u8.ToArray());
        _p.Registry!.Add(RunKeyAutostart.Hkcu, RunKeyAutostart.SetupKey, ("InstallDir", installDir), ("InstallerAutostart", 1));
        _p.Registry.Add(RunKeyAutostart.Hkcu, RunKeyAutostart.UninstallKey, ("DisplayVersion", "1.7.0"));
        var (h, run) = Start(new AppOptions { Port = FreePort(), Headless = true });
        Assert.Null(h.Context!.CopyInfo);
        Assert.Equal(AppInfo.Version, _p.Registry.Value(RunKeyAutostart.Hkcu, RunKeyAutostart.UninstallKey, "DisplayVersion"));
        h.RequestQuit();
        Finish(run);
    }

    [Fact]
    public void Daten_von_spielzeit_werden_uebernommen()
    {
        var old = Path.Combine(_p.Root, "Spielzeit");
        Directory.CreateDirectory(old);
        using (var db = new Database(Path.Combine(old, "spielzeit.db")))
        {
            var g = db.GetOrCreateGame("steam:1", "Altes Spiel", "steam");
            db.InsertSessions([(g.Id, 1000, 5000)]);
        }
        _p.Legacy = old;
        int port = FreePort();
        var (h, run) = Start(new AppOptions { Port = port, Headless = true });
        Assert.Equal(["Altes Spiel"], h.Context!.Db.AllSessions().Select(s => s.Name));
        h.RequestQuit();
        Finish(run);
    }

    // ------------------------------------------------------------ Update installieren
    private static Func<RunKeyAutostart?, IUpdateService> Releases(FakePlatform p, Updater.Fetch fetch) =>
        a => new ReleaseUpdateService(fetch, _ => throw new IOException("kein Netz"), "setup", p.LaunchInstaller, a, p.Root);

    [Fact]
    public void Update_mit_richtiger_pruefsumme_startet_den_installer()
    {
        var installDir = Path.Combine(_p.Root, "Programme");
        Directory.CreateDirectory(installDir);
        _p.ExePath = Path.Combine(installDir, "NovaTally.exe");
        File.WriteAllBytes(_p.ExePath, "MZ"u8.ToArray());
        _p.Registry!.Add(RunKeyAutostart.Hkcu, RunKeyAutostart.SetupKey, ("InstallDir", installDir), ("InstallerAutostart", 1));
        int port = FreePort();
        var (_, run) = Start(new AppOptions { Port = port }, updates: Releases(_p, UpdaterTests.FakeRelease()));
        _p.Registry.SetString(RunKeyAutostart.Hkcu, RunKeyAutostart.RunKey, "NovaTally", "x");  // Autostart an
        var check = Api(port, "/api/update/check").Json!;
        Assert.True(check["newer"]!.GetValue<bool>());
        Assert.True(check["installable"]!.GetValue<bool>());
        var r = Api(port, "/api/update/install", "{}");
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.True(r.Json!["installer"]!.GetValue<bool>());
        var (path, args) = Assert.Single(_p.Installers);
        Assert.EndsWith(Updater.SetupName, path);
        Assert.Equal(UpdaterTests.Setup, File.ReadAllBytes(path));
        Assert.StartsWith("novatally-update-", Path.GetFileName(Path.GetDirectoryName(path)));
        Assert.Equal("/SILENT /NORESTART /STARTAPP=1 /MERGETASKS=\"autostart\"", args);
        Assert.Equal(0, Finish(run));  // NovaTally beendet sich, der Installer startet es neu
        Assert.Empty(_p.Spawned);
    }

    [Fact]
    public void Update_nicht_installiert_mit_assistent_und_autostart_aus()
    {
        int port = FreePort();
        var (_, run) = Start(new AppOptions { Port = port }, updates: Releases(_p, UpdaterTests.FakeRelease()));
        Api(port, "/api/update/check");
        Assert.Equal(HttpStatusCode.OK, Api(port, "/api/update/install", "{}").Status);
        Assert.Equal("", Assert.Single(_p.Installers).Args);  // nicht per Setup installiert: normaler Assistent
        Finish(run);
    }

    [Fact]
    public void Update_mit_falscher_pruefsumme_startet_nichts()
    {
        var good = UpdaterTests.FakeRelease();
        Updater.Fetch bad = url => url.EndsWith("NovaTally-Setup.exe.sha256", StringComparison.Ordinal)
            ? Encoding.ASCII.GetBytes(new string('a', 64) + "  NovaTally-Setup.exe")
            : good(url);
        int port = FreePort();
        var (h, run) = Start(new AppOptions { Port = port }, updates: Releases(_p, bad));
        Api(port, "/api/update/check");
        var r = Api(port, "/api/update/install", "{}");
        Assert.Equal(HttpStatusCode.InternalServerError, r.Status);
        Assert.Contains("Prüfsumme stimmt nicht", r.Json!["error"]!.GetValue<string>());
        Assert.Empty(_p.Installers);
        Assert.Empty(Directory.EnumerateDirectories(_p.Root, "novatally-update-*"));  // nichts liegen gelassen
        Assert.False(run.IsCompleted);  // läuft weiter
        h.RequestQuit();
        Finish(run);
    }

    [Fact]
    public void Ohne_installer_kein_automatisches_update()
    {
        var svc = new ReleaseUpdateService(UpdaterTests.FakeRelease(), mode: "manual");
        Assert.Throws<UpdateError>(() => svc.Install(new JsonObject()));
        var noLauncher = new ReleaseUpdateService(UpdaterTests.FakeRelease(), mode: "setup");
        Assert.Throws<UpdateError>(() => noLauncher.Install(new JsonObject()));
    }

    [Fact]
    public void Protokoll_wird_begrenzt()
    {
        var path = Path.Combine(_p.Root, "x.log");
        var log = new FileLog(path, maxBytes: 300);
        for (int i = 0; i < 20; i++)
            log.Info("Zeile " + i + new string('x', 40));
        log.Log("Fehler", new InvalidOperationException("kaputt"));
        Assert.True(new FileInfo(path).Length <= 600);
        Assert.True(File.Exists(path + ".1"));
        Assert.True(File.Exists(path + ".2"));
        Assert.False(File.Exists(path + ".3"));
        Assert.Contains("ERROR novatally: Fehler", File.ReadAllText(path));
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d,\d{3} INFO novatally: Zeile", File.ReadAllText(path + ".2"));
    }
}
