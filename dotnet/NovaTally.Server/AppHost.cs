using System.Globalization;
using NovaTally.Core;
using NovaTally.Core.Data;
using NovaTally.Core.Desktop;
using NovaTally.Core.Library;
using NovaTally.Core.Tracking;

namespace NovaTally.Server;

/// <summary>Befehlszeile wie <c>app.parse_args</c> (Unbekanntes wird ignoriert wie bei <c>parse_known_args</c>).</summary>
public sealed record AppOptions
{
    public bool Demo { get; init; }
    public bool Headless { get; init; }
    public bool Autostart { get; init; }
    public bool Updated { get; init; }
    public bool Quit { get; init; }
    public int Port { get; init; } = Config.Port;

    public static AppOptions Parse(IReadOnlyList<string> args)
    {
        var o = new AppOptions();
        for (int i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--demo":
                    o = o with { Demo = true };
                    break;
                case "--headless" or "--no-tray":
                    o = o with { Headless = true };
                    break;
                case "--autostart":
                    o = o with { Autostart = true };
                    break;
                case "--updated":
                    o = o with { Updated = true };
                    break;
                case "--quit":
                    o = o with { Quit = true };
                    break;
                case "--port" when i + 1 < args.Count:
                    if (int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
                        o = o with { Port = port };
                    break;
                default:
                    if (args[i].StartsWith("--port=", StringComparison.Ordinal)
                        && int.TryParse(args[i]["--port=".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var p))
                        o = o with { Port = p };
                    break;
            }
        }
        return o;
    }

    /// <summary>Optionen, die ein Neustart (nach Update, Wechsel zur installierten Version) mitnimmt.</summary>
    public List<string> Passthrough()
    {
        var list = new List<string>();
        if (Headless)
            list.Add("--headless");
        if (Demo)
            list.Add("--demo");
        if (Port != Config.Port)
            list.AddRange(["--port", Port.ToString(CultureInfo.InvariantCulture)]);
        return list;
    }
}

/// <summary>Was der Startablauf vom Betriebssystem braucht. Unter Windows füllt <c>NovaTally.App</c> das echt,
/// in Tests ersetzen Fakes alles.</summary>
public interface IAppPlatform
{
    /// <summary>Pfad der laufenden NovaTally.exe (null: nicht als EXE gestartet).</summary>
    string? ExePath { get; }

    /// <summary>Datenordner (Standard: <see cref="Config.DataDir"/>, auch <c>NOVATALLY_DATA</c>).</summary>
    string DataDir();

    /// <summary>Ordner der früheren Version „Spielzeit“ (null: keiner).</summary>
    string? LegacyDataDir();

    /// <summary>Registry für Autostart und Kopie-Erkennung – null ohne Windows.</summary>
    IRegistry? Registry { get; }

    /// <summary>Laufende Prozesse – null: keine Spielerkennung.</summary>
    IProcessSource? CreateProcessSource();

    /// <summary>Bibliothek einlesen (für den Tracker).</summary>
    IReadOnlyList<LibraryEntry> ScanLibrary(IReadOnlyList<string> extraFolders);

    /// <summary>Programmsymbol einer EXE lesen (null: keins).</summary>
    (int, int, byte[])? ExtractIcon(string exe);

    /// <summary>Umgebungsvariable lesen und entfernen (damit gestartete Programme sie nicht erben).</summary>
    string? TakeEnvironment(string name);

    /// <summary>Fehlermeldung zeigen (Windows: Meldungsfenster).</summary>
    void ShowError(string text);

    /// <summary>Neue, eigenständige NovaTally-Instanz starten (nach Update, Wechsel zur Installation).</summary>
    void Spawn(IReadOnlyList<string> command);

    /// <summary>Installer starten (Windows: ShellExecute, ggf. mit UAC-Abfrage).</summary>
    void LaunchInstaller(string path, string arguments);

    /// <summary>Oberfläche ohne eigenes Fenster öffnen (vorhandenes Browserfenster nach vorn, sonst Edge/Browser).</summary>
    /// <param name="focusExisting">Ein schon offenes NovaTally-Browserfenster nach vorn holen, statt die Adresse zu
    /// öffnen. Nur sinnvoll, wenn es eines mit Zugriff gibt (<see cref="ServerContext.PageAuthorized"/>).</param>
    void OpenInBrowser(string url, bool focusExisting = true);

    /// <summary>Vor dem Bitten der laufenden Instanz: ihr erlauben, ihr Fenster nach vorn zu holen.</summary>
    void AllowForeground();
}

/// <summary>Tray und Fenster. <see cref="Run"/> blockiert (Windows: Nachrichtenschleife), bis <c>stop</c> ausgelöst ist.</summary>
public interface IAppShell
{
    void Run(bool showAtStart, CancellationToken stop);

    /// <summary>Fenster zeigen und nach vorn holen (aus jedem Thread).</summary>
    void ShowWindow();

    /// <summary>Symbol und Tooltip neu (z. B. nach Pause in den Einstellungen; aus jedem Thread).</summary>
    void Refresh();
}

/// <summary>Was die Oberfläche (Tray + Fenster) beim Anlegen bekommt. <paramref name="Url"/> ist die Adresse der
/// Oberfläche, <paramref name="EntryUrl"/> die zum Öffnen (mit dem Zugriffsschlüssel dieser Instanz).</summary>
public sealed record ShellContext(ServerContext Ctx, string Url, string EntryUrl, string DataDir, FileLog Log, IAppPlatform Platform,
                                  Action RequestQuit);

/// <summary>Start und Ende von NovaTally wie <c>app.main</c>: Einzelinstanz (Sperrdatei im Datenordner) → Übernahme
/// „Spielzeit“ → Datenbank → Server (Wunschport, sonst der nächste freie) → Datenbank vorbereiten → Kopie-Erkennung → Tracker → Autostart → Sicherung →
/// Update-Prüfung → Tray/Fenster; beim Beenden Tracker (Sitzungen schließen), Server, Datenbank, ggf. Neustart.
///
/// Plattformneutral (liegt deshalb neben dem Server, nicht in der Windows-App) und mit Fakes testbar.</summary>
public sealed class AppHost(AppOptions options, IAppPlatform platform, Func<ShellContext, IAppShell>? shellFactory = null)
{
    public const string SelftestRestartEnv = "NOVATALLY_SELFTEST_RESTART";

    private readonly CancellationTokenSource _stop = new();
    private readonly ManualResetEventSlim _finished = new();

    /// <summary>Uhr (Tests: fest).</summary>
    public Func<double>? Clock { get; init; }

    /// <summary>Verzögerung des Selbsttests „Neustart wie nach Update“ (1.x: 3 s).</summary>
    public TimeSpan SelftestDelay { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Erste automatische Update-Prüfung nach dem Start (1.x: 20 s).</summary>
    public TimeSpan AutoCheckDelay { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Wie lange nach <c>--updated</c> auf das Ende der alten Instanz gewartet wird (1.x: 30 × 0,5 s).</summary>
    public TimeSpan UpdatedPortWait { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>So viele Ports ab dem Wunschport werden probiert, wenn dort schon die Instanz eines anderen
    /// Benutzers dieses PCs läuft.</summary>
    public const int PortTries = 20;

    /// <summary>Update-Dienst (Tests: nachgebildete Release-API).</summary>
    public Func<RunKeyAutostart?, IUpdateService>? UpdateServiceFactory { get; init; }

    public FileLog? Log { get; private set; }
    public ServerContext? Context { get; private set; }
    public Tracker? Tracker { get; private set; }
    public NovaTallyServer? Server { get; private set; }
    public bool ShowAtStart { get; private set; }
    public bool FirstRun { get; private set; }
    public IReadOnlyList<string>? RestartCommand { get; private set; }

    /// <summary>Server läuft und alles ist vorbereitet (für Tests).</summary>
    public ManualResetEventSlim Ready { get; } = new();

    /// <summary>Sauber beenden (aus jedem Thread).</summary>
    public void RequestQuit()
    {
        try
        {
            _stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public int Run()
    {
        var folder = platform.DataDir();
        if (options.Demo)
        {
            folder = Path.Combine(folder, "demo");
            Directory.CreateDirectory(folder);
        }
        var log = Log = new FileLog(Path.Combine(folder, "novatally.log"));
        log.Info($"{Config.AppName} {AppInfo.Version} startet (Daten: {folder})");
        int port = options.Port;

        // Die laufende Instanz dieses Benutzers nach vorn holen. Ohne Schlüssel: eine Version bis 2.3.1.
        int AlreadyRunning(int at, string? token)
        {
            log.Info("NovaTally läuft bereits – zeige nur das Fenster");
            if (!options.Headless && !options.Autostart)
            {
                platform.AllowForeground();
                if (!Instance.RequestShow(at, token))
                    platform.OpenInBrowser(Instance.EntryUrl(at, token), focusExisting: token is null);
            }
            return 0;
        }

        // Angaben der Instanz, die gerade die Sperre hält. Sie schreibt sie erst, wenn ihr Server läuft – kurz warten.
        InstanceInfo? RunningInfo()
        {
            InstanceInfo? info = null;
            for (int i = 0; i < 20 && (info = Instance.ReadInfo(folder)) is null; i++)
                Thread.Sleep(250);
            return info;
        }

        if (options.Quit)
        {
            // Die Angaben gelten nur, solange die Instanz läuft, die sie geschrieben hat – solange also jemand die
            // Sperre hält. Ist sie frei, sind sie der Rest eines Absturzes: Den Port kann inzwischen das Programm
            // eines anderen Benutzers halten, und dorthin darf der Schlüssel nicht gehen.
            InstanceInfo? running = null;
            using (var free = Instance.TryLock(folder))
            {
                if (free is null)
                    running = RunningInfo();
                else
                    Instance.DeleteInfo(folder);
            }
            // Ohne Angaben: eine Version bis 2.3.1 – die läuft, wenn überhaupt, am Wunschport und kennt keinen Schlüssel
            bool stopped = Instance.RequestQuitRunning(running?.Port ?? port, running?.Token);
            log.Info("Beenden angefordert: " + (stopped ? "beendet" : "lief nicht"));
            return 0;
        }

        // ---- Einzelinstanz: Die Sperrdatei im Datenordner gehört genau einer Instanz dieses Benutzers. Sie wird zuerst
        //      geprüft, bevor die Datenbank verändert wird.
        var instanceLock = Instance.TryLock(folder);
        if (options.Updated)
        {
            log.Info($"Neustart nach Update auf Version {AppInfo.Version}");
            // Die alte Instanz beendet sich gerade: Ab 2.3.2 hält sie die Sperre, bis 2.3.1 nur den Port
            bool OldStillRuns() => instanceLock is null || (Instance.PortInUse(port) && !Instance.Probe(port, 1.0).Auth);
            var until = DateTime.UtcNow + UpdatedPortWait;
            while (DateTime.UtcNow < until && OldStillRuns())
            {
                Thread.Sleep(500);
                instanceLock ??= Instance.TryLock(folder);
            }
        }
        if (instanceLock is null)
        {
            if (RunningInfo() is { } mine)
                return AlreadyRunning(mine.Port, mine.Token);
            log.Info("NovaTally läuft bereits (startet oder beendet sich gerade)");
            return 0;
        }
        using var heldLock = instanceLock;
        Instance.DeleteInfo(folder);  // Rest eines Absturzes: Die Angaben gelten nicht mehr

        // ---- Version bis 2.3.1 ohne Sperrdatei: Sie hält den Wunschport und meldet sich ohne „auth“. Ist der Port
        //      belegt, aber die Antwort kam nicht binnen 1 s (ausgelasteter PC), noch einmal geduldiger fragen – sonst
        //      würde die Datenbank der laufenden Instanz geöffnet.
        var probe = Instance.Probe(port, 1.0);
        if (!probe.NovaTally && Instance.PortInUse(port))
            probe = Instance.Probe(port, 3.0);
        if (probe is { NovaTally: true, Auth: false })
            return AlreadyRunning(port, null);

        // ---- Daten der früheren Version „Spielzeit“ übernehmen (nur wenn keine alte Version mehr schreibt: Der Port
        //      ist frei, oder ihn hält die NovaTally-Instanz eines anderen Benutzers)
        if (!options.Demo && (probe.Auth || !Instance.PortInUse(port)))
        {
            try
            {
                if (Config.MigrateLegacyDb(platform.LegacyDataDir(), folder))
                    log.Info("Daten der früheren Version „Spielzeit“ übernommen");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.Log("Alte Daten konnten nicht übernommen werden", e);
            }
        }

        // ---- Server. Tracker wird erst danach eingehängt.
        var db = new Database(Path.Combine(folder, "novatally.db"));
        if (Clock is { } clock)
            db.Clock = clock;
        var registry = options.Demo ? null : platform.Registry;
        var autostart = registry is not null && platform.ExePath is not null
            ? new RunKeyAutostart(registry, platform.ExePath, log: log.Info)
            : null;
        string token = Instance.NewToken();
        var ctx = Context = new ServerContext(db, folder, options.Demo)
        {
            Log = (text, e) => log.Log(text, e),
            Library = GameLibrary.ForThisMachine((t, e) => log.Log(t, e)),
            Token = token,
        };
        ctx.Autostart = autostart is not null ? autostart : NoAutostart.Instance;
        var updateRegistry = platform.Registry is not null && platform.ExePath is not null
            ? new RunKeyAutostart(platform.Registry, platform.ExePath)
            : null;  // für die Installer-Argumente: auch im Demo-Modus die echte Installation fragen
        ctx.Updates = UpdateServiceFactory?.Invoke(updateRegistry)
                      ?? new ReleaseUpdateService(launchInstaller: platform.LaunchInstaller, autostart: updateRegistry);
        NovaTallyServer? started = null;
        for (int candidate = port; started is null && candidate < port + PortTries; candidate++)
        {
            try
            {
                started = NovaTallyServer.Start(ctx, candidate);
            }
            catch (IOException)
            {
                // Die eigene Instanz schließt die Sperrdatei aus. Hält eine NovaTally-Instanz ab 2.3.2 den Port, gehört
                // sie einem anderen Benutzer dieses PCs (Loopback teilen sich alle): dann den nächsten Port nehmen.
                var who = candidate == port ? Instance.Probe(candidate, 3.0) : new PortProbe(true, true);
                if (who is { NovaTally: true, Auth: true })
                    continue;
                db.Close();
                if (who.NovaTally)  // eine Version bis 2.3.1 hat den Port inzwischen belegt
                    return AlreadyRunning(port, null);
                platform.ShowError($"Port {port} ist von einem anderen Programm belegt. NovaTally kann nicht starten.\n\n" +
                                   "Läuft vielleicht noch die frühere Version „Spielzeit“? Dann bitte über ihr Tray-Symbol beenden.");
                return 1;
            }
        }
        if (started is null)
        {
            db.Close();
            platform.ShowError($"NovaTally hat keinen freien Port gefunden ({port} bis {port + PortTries - 1}) und kann nicht starten.");
            return 1;
        }
        var server = Server = started;
        if (server.Port != port)
            log.Info($"Port {port} gehört der NovaTally-Instanz eines anderen Benutzers – nehme {server.Port}");
        port = server.Port;
        string entryUrl = Instance.EntryUrl(port, token);
        try
        {
            Instance.WriteInfo(folder, new InstanceInfo(port, token));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // NovaTally läuft trotzdem; nur ein zweiter Start und „--quit“ finden diese Instanz dann nicht
            log.Log("Angaben zur laufenden Instanz konnten nicht geschrieben werden", e);
        }
        log.Info("Server läuft auf " + server.Url);
        _ = Task.Run(() => Updater.CleanupTemp());

        // ---- Datenbank aufräumen bzw. Demo-Daten
        FirstRun = db.GetSettingJson("first_run_done") is null;
        foreach (var line in Instance.PrepareDatabase(db, options.Demo, Clock?.Invoke()))
            log.Info(line);

        // ---- Läuft eine Kopie statt der installierten Version?
        if (updateRegistry is not null)
        {
            var other = RunKeyAutostart.StrayCopy(platform.ExePath, updateRegistry.InstalledExe());
            if (other is not null)
            {
                ctx.CopyInfo = new CopyInfo(platform.ExePath!, other);
                log.Info($"Es läuft eine Kopie ({platform.ExePath}) – installiert ist {other}");
            }
            else if (updateRegistry.SyncInstalledVersion(AppInfo.Version))
                log.Info($"Version unter „Apps & Features“ auf {AppInfo.Version} aktualisiert");
        }

        // ---- Tracker
        Tracker? tracker = null;
        IProcessSource? source = null;
        string? note = null;
        if (options.Demo)
            note = "Demo-Modus: Es wird nichts erfasst.";
        else
        {
            source = platform.CreateProcessSource();
            if (source is null)
            {
                note = "Die Spielerkennung ist nur unter Windows verfügbar.";
                log.Warning(note);
            }
            else
            {
                var icons = new IconFetcher(db, platform.ExtractIcon, log: (t, e) => log.Log(t, e));
                tracker = Tracker = new Tracker(db, source, platform.ScanLibrary, clock: Clock, icons: icons,
                                                log: (t, e) => log.Log(t, e));
            }
        }
        ctx.Tracker = tracker;
        ctx.TrackerNote = note;
        ctx.ProcessSource = source;
        tracker?.Start();

        var stop = _stop.Token;
        if (platform.TakeEnvironment(SelftestRestartEnv) is { Length: > 0 })
        {
            // Nur für den automatischen Test: verhält sich wie ein Update-Neustart, ohne etwas herunterzuladen
            var exe = platform.ExePath;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(SelftestDelay, stop);
                    if (exe is not null)
                        ctx.RequestRestart?.Invoke([exe, "--updated"]);
                }
                catch (OperationCanceledException)
                {
                }
            });
        }

        if (autostart is not null)
        {
            try
            {
                autostart.ApplyAtStart(FirstRun);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                log.Log("Autostart konnte nicht gesetzt werden", e);
            }
        }
        db.SetSetting("first_run_done", true);

        // Fenster beim Start zeigen? Beim Windows-Start (Autostart) nicht – außer beim allerersten Mal.
        ShowAtStart = !options.Headless && (!options.Autostart || FirstRun);

        // ---- Tägliche Sicherung der Datenbank
        if (!options.Demo)
            _ = Backup.StartDaily(db, stop, e => log.Log("Sicherung fehlgeschlagen", e));

        // ---- Optional: beim Start nach Updates suchen (standardmäßig aus)
        if (!options.Demo && db.GetSetting("update_auto", false))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(AutoCheckDelay, stop);
                    var info = ctx.UpdateInfo = ctx.Updates.Check();
                    if (Py.JsonTruthy(info["newer"]))
                        log.Info("Update verfügbar: " + info["latest"]);
                }
                catch (UpdateError e)
                {
                    log.Info("Update-Prüfung: " + e.Message);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception e)
                {
                    log.Log("Update-Prüfung fehlgeschlagen", e);
                }
            });
        }

        ctx.RequestQuit = RequestQuit;
        ctx.RequestRestart = cmd =>
        {
            // Nach einem Update bzw. beim Wechsel zur Installation: sauber beenden, danach startet die neue Version
            RestartCommand = [.. cmd, .. options.Passthrough()];
            RequestQuit();
        };

        IAppShell? shell = null;
        if (!options.Headless && shellFactory is not null)
        {
            try
            {
                shell = shellFactory(new ShellContext(ctx, Instance.UrlFor(port), entryUrl, folder, log, platform, RequestQuit));
            }
            catch (Exception e)
            {
                log.Log("Tray und Fenster nicht verfügbar", e);
            }
        }
        if (shell is not null)
        {
            ctx.ShowWindow = shell.ShowWindow;
            ctx.OnChange = shell.Refresh;
        }
        else if (!options.Headless)
            ctx.ShowWindow = () => platform.OpenInBrowser(entryUrl, ctx.PageAuthorized);

        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        Ready.Set();
        try
        {
            if (shell is not null)
                shell.Run(ShowAtStart, stop);
            else
            {
                if (ShowAtStart && !options.Updated)
                    platform.OpenInBrowser(entryUrl, ctx.PageAuthorized);
                stop.WaitHandle.WaitOne();
            }
        }
        catch (Exception e)
        {
            log.Log("Fehler in Tray/Fenster – NovaTally wird beendet", e);
        }
        finally
        {
            RequestQuit();
            log.Info("NovaTally wird beendet");
            try
            {
                tracker?.Stop();
            }
            catch (Exception e)
            {
                log.Log("Tracker ließ sich nicht sauber beenden", e);
            }
            server.Dispose();  // Port sofort freigeben (wichtig für den Neustart nach einem Update)
            db.Close();
            Instance.DeleteInfo(folder);
            heldLock.Dispose();  // erst jetzt darf die nächste Instanz (Neustart nach Update) an die Daten
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            _finished.Set();
        }
        if (RestartCommand is { Count: > 0 } restart)
        {
            log.Info("Starte neue Version: " + string.Join(" ", restart));
            try
            {
                platform.Spawn(restart);
            }
            catch (Exception e)
            {
                log.Log("Neue Version konnte nicht gestartet werden", e);
            }
        }
        return 0;
    }

    /// <summary>Prozess wird beendet (z. B. Abmelden ohne Fenster): Sitzungen noch sauber schließen.</summary>
    private void OnProcessExit(object? sender, EventArgs e)
    {
        RequestQuit();
        _finished.Wait(TimeSpan.FromSeconds(5));
    }
}
