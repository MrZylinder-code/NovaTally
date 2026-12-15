using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using NovaTally.Core;
using NovaTally.Core.Desktop;
using NovaTally.Core.Library;
using NovaTally.Core.Tracking;
using NovaTally.Server;

namespace NovaTally.App;

/// <summary>Das echte Windows hinter <see cref="IAppPlatform"/>: Registry, Prozesse, Starten, Meldungen, Browser.</summary>
internal sealed partial class WindowsPlatform : IAppPlatform
{
    private readonly Lazy<GameLibrary> _library = new(() => GameLibrary.ForThisMachine());

    public string? ExePath { get; } = Environment.ProcessPath;

    public IRegistry? Registry { get; } = new WindowsRegistry();

    public string DataDir() => Config.DataDir();

    public string? LegacyDataDir() => Config.LegacyDataDir();

    public IProcessSource? CreateProcessSource() => new WindowsProcessSource();

    public IReadOnlyList<LibraryEntry> ScanLibrary(IReadOnlyList<string> extraFolders) => _library.Value.Scan(extraFolders);

    public (int, int, byte[])? ExtractIcon(string exe) => ExeIcon.Extract(exe);

    public string? TakeEnvironment(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, null);
        return value;
    }

    public void ShowError(string text) =>
        MessageBox.Show(text, Config.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);

    /// <summary>Eigenständig starten (ShellExecute: erbt keine Handles, läuft nach unserem Ende weiter).</summary>
    public void Spawn(IReadOnlyList<string> command)
    {
        var psi = new ProcessStartInfo(command[0])
        {
            UseShellExecute = true,
            Arguments = string.Join(" ", command.Skip(1).Select(Quote)),
            WorkingDirectory = Path.GetDirectoryName(command[0]) ?? "",
        };
        Process.Start(psi)?.Dispose();
    }

    /// <summary>Wie <c>os.startfile(path, arguments=…)</c>: mit UAC-Abfrage, falls der Installer sie braucht.</summary>
    public void LaunchInstaller(string path, string arguments) =>
        Process.Start(new ProcessStartInfo(path, arguments) { UseShellExecute = true })?.Dispose();

    /// <summary>Wie <c>app.open_window</c>: vorhandenes Browserfenster nach vorn – sonst Edge als App-Fenster,
    /// sonst Standardbrowser. Ohne <paramref name="focusExisting"/> immer die Adresse öffnen: Ein von einem früheren
    /// Lauf offenes Fenster hat den Zugriffsschlüssel dieses Laufs nicht.</summary>
    public void OpenInBrowser(string url, bool focusExisting = true)
    {
        if (focusExisting && FocusExistingWindow())
            return;
        var edge = FindEdge();
        if (edge is not null)
        {
            try
            {
                Process.Start(new ProcessStartInfo(edge, $"--app={url}") { UseShellExecute = true })?.Dispose();
                return;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
            }
        }
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
    }

    public void AllowForeground() => AllowSetForegroundWindow(AsfwAny);

    internal static string Quote(string arg) =>
        arg.Length > 0 && arg.IndexOfAny([' ', '\t', '"']) < 0 ? arg : "\"" + arg.Replace("\"", "\\\"") + "\"";

    private static string? FindEdge()
    {
        foreach (var env in new[] { "ProgramFiles(x86)", "ProgramFiles", "LOCALAPPDATA" })
        {
            var baseDir = Environment.GetEnvironmentVariable(env);
            if (string.IsNullOrEmpty(baseDir))
                continue;
            var c = Path.Combine(baseDir, "Microsoft", "Edge", "Application", "msedge.exe");
            if (File.Exists(c))
                return c;
        }
        return null;
    }

    /// <summary>Holt ein schon offenes NovaTally-Browserfenster (Edge/Chrome) nach vorn.</summary>
    internal static bool FocusExistingWindow()
    {
        IntPtr found = IntPtr.Zero;
        try
        {
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd))
                    return true;
                int length = GetWindowTextLengthW(hwnd);
                if (length == 0)
                    return true;
                var title = new char[length + 1];
                var cls = new char[256];
                int n = GetWindowTextW(hwnd, title, title.Length);
                int c = GetClassNameW(hwnd, cls, cls.Length);
                if (TrayText.IsAppWindow(new string(title, 0, Math.Max(0, n)), new string(cls, 0, Math.Max(0, c))))
                {
                    found = hwnd;
                    return false;  // erstes Fenster genügt
                }
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception)  // im Zweifel lieber ein neues Fenster öffnen
        {
            return false;
        }
        if (found == IntPtr.Zero)
            return false;
        ShowWindow(found, IsIconic(found) ? SwRestore : SwShow);
        if (!SetForegroundWindow(found))
            BringWindowToTop(found);
        return true;
    }

    /// <summary>Keine Windows-Fehlerdialoge („Kein Datenträger im Laufwerk“ o. ä.) beim Zugriff auf Laufwerke.</summary>
    internal static void QuietSystemErrors() => SetErrorMode(0x0001 | 0x8000);

    /// <summary>Fährt Windows gerade herunter bzw. meldet sich der Benutzer ab? (<c>SM_SHUTTINGDOWN</c>)</summary>
    internal static bool ShuttingDown() => GetSystemMetrics(0x2000) != 0;

    private const int AsfwAny = -1;
    private const int SwShow = 5, SwRestore = 9;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int dwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BringWindowToTop(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int nIndex);

    [LibraryImport("kernel32.dll")]
    private static partial uint SetErrorMode(uint uMode);
}
