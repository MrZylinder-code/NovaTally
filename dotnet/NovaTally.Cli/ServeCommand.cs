using System.Globalization;
using NovaTally.Core;
using NovaTally.Core.Data;
using NovaTally.Server;

namespace NovaTally.Cli;

/// <summary><c>NovaTally.Cli serve [--demo] [--headless] [--port N]</c> – Server und Oberfläche,
/// ohne Tray, Fenster und Tracker (die kommen mit der Windows-App, Lauf 3). Ablauf wie <c>app.main</c>: Einzelinstanz
/// prüfen, alte Daten übernehmen, Server starten (belegter Port = Sperre), Datenbank vorbereiten, Sicherung.
///
/// Versteckte Optionen nur für Tests: <c>--now &lt;unix&gt;</c> (feste Uhrzeit),
/// <c>--release-api &lt;url&gt;</c> (Antwort der GitHub-API von woanders), <c>--steam &lt;ordner&gt;</c> (Steam-Ordner).</summary>
internal static class ServeCommand
{
    public static int Run(string[] args)
    {
        bool demo = false, quit = false;
        int port = Config.Port;
        double? now = null;
        string? releaseApi = null, steam = null, token = null;
        for (int i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--demo":
                    demo = true;
                    break;
                case "--headless" or "--no-tray" or "--autostart" or "--updated":
                    break;  // ohne Tray und Fenster ohnehin „headless“
                case "--quit":
                    quit = true;
                    break;
                case "--port":
                    port = int.Parse(Next() ?? "", CultureInfo.InvariantCulture);
                    break;
                case "--now":
                    now = double.Parse(Next() ?? "", CultureInfo.InvariantCulture);
                    break;
                case "--release-api":
                    releaseApi = Next();
                    break;
                case "--token":  // Zugriffsschlüssel verlangen wie die App (für tools/ui_check.py)
                    token = Next();
                    break;
                case "--steam":
                    steam = Next();
                    break;
            }  // Unbekanntes wird wie bei parse_known_args ignoriert
        }

        var folder = Config.DataDir();
        if (demo)
        {
            folder = Path.Combine(folder, "demo");
            Directory.CreateDirectory(folder);
        }
        void Log(string text, Exception? e = null) =>
            Console.Error.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{(e is null ? "" : ": " + e)}");
        Log($"{Config.AppName} {AppInfo.Version} startet (Daten: {folder})");

        if (quit)
        {
            var running = Instance.ReadInfo(folder);  // die App schreibt Port und Schlüssel, dieser Server nicht
            Log("Beenden angefordert: " + (Instance.RequestQuitRunning(running?.Port ?? port, running?.Token) ? "beendet" : "lief nicht"));
            return 0;
        }
        // Einzelinstanz: zuerst prüfen, bevor die Datenbank verändert wird. Die Sperrdatei teilt sich dieser Server mit
        // der App (sie kann auf einem anderen Port laufen); er selbst verlangt keinen Schlüssel und weicht nicht aus.
        using var instanceLock = Instance.TryLock(folder);
        if (instanceLock is null || Instance.Ping(port, 1.0))
        {
            Log("NovaTally läuft bereits");
            return 0;
        }
        Instance.DeleteInfo(folder);  // Rest eines Absturzes der App: Die Angaben gelten nicht mehr
        if (!demo && !Instance.PortInUse(port))
        {
            try
            {
                if (Config.MigrateLegacyDb(Config.LegacyDataDir(), folder))
                    Log("Daten der früheren Version „Spielzeit“ übernommen");
            }
            catch (IOException e)
            {
                Log("Alte Daten konnten nicht übernommen werden", e);
            }
        }

        var db = new Database(Path.Combine(folder, "novatally.db"));
        if (now is double fixedNow)
            db.Clock = () => fixedNow;
        var ctx = new ServerContext(db, folder, demo)
        {
            TrackerNote = demo ? "Demo-Modus: Es wird nichts erfasst."
                : "Die Spielerkennung folgt mit der Windows-App (NovaTally 2.0).",
            SteamPath = steam,
            Log = Log,
            Token = token,
        };
        if (releaseApi is not null)
            ctx.Updates = new ReleaseUpdateService(url => Updater.HttpFetch(url == Updater.LatestApi ? releaseApi : url));

        NovaTallyServer server;
        try
        {
            server = NovaTallyServer.Start(ctx, port);
        }
        catch (IOException)
        {
            db.Close();
            if (Instance.Ping(port))
            {
                Log("NovaTally läuft bereits");
                return 0;
            }
            Console.Error.WriteLine($"Port {port} ist von einem anderen Programm belegt. NovaTally kann nicht starten.");
            return 1;
        }
        Log($"Server läuft auf {server.Url}");
        _ = Task.Run(() => Updater.CleanupTemp());

        foreach (var line in Instance.PrepareDatabase(db, demo, now))
            Log(line);
        db.SetSetting("first_run_done", true);

        var stop = new CancellationTokenSource();  // bewusst nicht entsorgt: ProcessExit kann noch nach dem Ende kommen
        ctx.RequestQuit = () => stop.Cancel();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.Cancel();

        if (!demo)
            _ = Backup.StartDaily(db, stop.Token, e => Log("Sicherung fehlgeschlagen", e));
        if (!demo && db.GetSetting("update_auto", false))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(20), stop.Token);
                    ctx.UpdateInfo = ctx.Updates.Check();
                }
                catch (UpdateError e)
                {
                    Log("Update-Prüfung: " + e.Message);
                }
                catch (OperationCanceledException)
                {
                }
            });
        }

        stop.Token.WaitHandle.WaitOne();
        Log("NovaTally wird beendet");
        server.Dispose();
        db.Close();
        return 0;
    }
}
