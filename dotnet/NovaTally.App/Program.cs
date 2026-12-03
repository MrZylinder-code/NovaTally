using System.Text;
using Microsoft.Web.WebView2.Core;
using NovaTally.Core;
using NovaTally.Core.Desktop;
using NovaTally.Core.Tracking;
using NovaTally.Server;

namespace NovaTally.App;

/// <summary>Einstieg von <c>NovaTally.exe</c> – gleiche Optionen wie 1.x (<c>--demo</c>, <c>--headless</c>,
/// <c>--port</c>, <c>--quit</c>, <c>--autostart</c>, <c>--updated</c>). Der Ablauf steckt in <see cref="AppHost"/>.
///
/// Verborgen, nur für die CI: <c>--selfcheck &lt;datei&gt;</c> prüft die Windows-Teile (Prozesse mit Pfad, Tray-Symbol,
/// Autostart-Befehl, Bibliothek, WebView2) und schreibt das Ergebnis in die Datei.</summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        WindowsPlatform.QuietSystemErrors();
        int self = Array.IndexOf(args, "--selfcheck");
        if (self >= 0)
            return SelfCheck(self + 1 < args.Length ? args[self + 1] : "selfcheck.txt");

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var platform = new WindowsPlatform();
        var host = new AppHost(AppOptions.Parse(args), platform, ctx => new TrayShell(ctx));
        try
        {
            return host.Run();
        }
        catch (Exception e)
        {
            host.Log?.Log("Unerwarteter Fehler beim Start", e);
            platform.ShowError("NovaTally konnte nicht starten:\n\n" + e.Message);
            return 1;
        }
    }

    private static int SelfCheck(string outFile)
    {
        var sb = new StringBuilder();
        int rc = 0;
        void Line(string s) => sb.AppendLine(s);
        try
        {
            var procs = new WindowsProcessSource().Snapshot().ToList();
            Line($"Prozesse: {procs.Count}, mit EXE-Pfad: {procs.Count(p => p.Exe is not null)}");
            var self = procs.FirstOrDefault(p => p.Pid == Environment.ProcessId);
            Line($"Eigener Prozess: {self.Name} {self.Exe}");
            if (procs.Count == 0 || self.Exe is null)
                rc = 1;
            foreach (var paused in new[] { false, true })
            {
                using var icon = TrayShell.MakeIcon(paused, 32);
                Line($"Tray-Symbol {(paused ? "pausiert" : "normal")}: {icon.Width}×{icon.Height}");
            }
            var platform = new WindowsPlatform();
            var autostart = new RunKeyAutostart(platform.Registry!, platform.ExePath);
            Line("Autostart-Befehl: " + autostart.Command());
            Line("Autostart an: " + autostart.IsEnabled());
            Line("Installiert: " + (autostart.InstalledExe() ?? "nein"));
            Line($"Bibliothek: {platform.ScanLibrary([]).Count} Spiele erkannt");
            try
            {
                Line("WebView2: " + CoreWebView2Environment.GetAvailableBrowserVersionString());
            }
            catch (Exception e)
            {
                Line("WebView2: fehlt (" + e.GetType().Name + ")");
            }
            Line("Datenordner: " + Config.DataDir());
            Line("Version: " + AppInfo.Version);
        }
        catch (Exception e)
        {
            Line("FEHLER: " + e);
            rc = 1;
        }
        File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(false));
        return rc;
    }
}
