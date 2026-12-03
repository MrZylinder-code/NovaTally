using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace NovaTally.Core.Tracking;

/// <summary>Echte Prozessquelle (Windows) wie <c>tracker.PsutilSource</c>: Prozessliste über
/// <see cref="Process.GetProcesses()"/>, EXE-Pfad über <c>QueryFullProcessImageName</c> – nicht über
/// <c>MainModule</c>, das bei geschützten und 32/64-Bit-fremden Prozessen scheitert. Pfade werden pro PID
/// zwischengespeichert. Tracker und Einstellungen („Programm hinzufügen“) fragen gleichzeitig ab, daher gesperrt.</summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsProcessSource : IProcessSource
{
    private readonly Dictionary<int, (string Name, string? Exe)> _cache = [];
    private readonly Lock _lock = new();

    public IEnumerable<(int Pid, string? Name, string? Exe)> Snapshot()
    {
        lock (_lock)
            return SnapshotLocked();
    }

    private List<(int Pid, string? Name, string? Exe)> SnapshotLocked()
    {
        var output = new List<(int, string?, string?)>();
        var alive = new HashSet<int>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                int pid;
                string name;
                try
                {
                    pid = p.Id;
                    name = p.ProcessName;
                }
                catch (Exception)  // gerade beendet
                {
                    continue;
                }
                // psutil nennt den Dateinamen mit „.exe“ (außer System/Idle)
                if (pid > 4)
                    name += ".exe";
                alive.Add(pid);
                string? exe;
                if (_cache.TryGetValue(pid, out var cached) && cached.Name == name)
                    exe = cached.Exe;
                else
                {
                    exe = ImagePath(pid);
                    _cache[pid] = (name, exe);
                }
                if (exe is not null)
                    name = Path.GetFileName(exe);
                output.Add((pid, name, exe));
            }
        }
        foreach (var pid in _cache.Keys.Where(k => !alive.Contains(k)).ToList())
            _cache.Remove(pid);
        return output;
    }

    /// <summary>Vollständiger Pfad der EXE eines Prozesses – oder null (keine Rechte, beendet …).</summary>
    public static string? ImagePath(int pid)
    {
        if (pid <= 4)
            return null;  // Leerlauf, System
        var h = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (h == IntPtr.Zero)
            return null;
        try
        {
            var buffer = new char[32768];
            int size = buffer.Length;
            unsafe
            {
                fixed (char* p = buffer)
                    return QueryFullProcessImageNameW(h, 0, p, ref size) && size > 0 ? new string(buffer, 0, size) : null;
            }
        }
        finally
        {
            CloseHandle(h);
        }
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, char* lpExeName, ref int lpdwSize);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr hObject);
}
