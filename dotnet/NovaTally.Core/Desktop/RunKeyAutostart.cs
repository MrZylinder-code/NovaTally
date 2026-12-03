using NovaTally.Core.Library;

namespace NovaTally.Core.Desktop;

/// <summary>Autostart über <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c> und Erkennung der installierten
/// Version wie <c>novatally/autostart.py</c>. Registry, Pfad der laufenden EXE und Dateiprüfung sind austauschbar.
///
/// NovaTally 2.0 läuft immer als echte <c>NovaTally.exe</c> (wie die „frozen“ EXE von 1.x); einen Start aus dem
/// Quellcode gibt es nicht mehr.</summary>
public sealed class RunKeyAutostart(IRegistry registry, string? currentExe, Func<string, bool>? fileExists = null,
                                    Action<string>? log = null) : IAutostart
{
    public const string Hkcu = "HKEY_CURRENT_USER";
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Vom Installer angelegt: <c>InstallDir</c>, <c>InstallerAutostart</c>.</summary>
    public const string SetupKey = @"Software\NovaTally";

    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{38FBF82F-2686-499D-BAED-00986B4A6DB2}_is1";

    /// <summary>Autostart-Eintrag der früheren Version „Spielzeit“.</summary>
    public const string LegacyValue = Config.LegacyName;

    private readonly Func<string, bool> _fileExists = fileExists ?? File.Exists;
    private readonly Action<string> _log = log ?? (_ => { });

    /// <summary>Name des Werts im Run-Schlüssel (Standard „NovaTally“).</summary>
    public string ValueName { get; init; } = Config.AppName;

    public bool Supported => true;

    public string? CurrentExe { get; } = currentExe;

    /// <summary><c>os.path.normcase</c> unter Windows: Kleinschreibung und Backslashes.</summary>
    public static string NormCase(string path) => path.Replace('/', '\\').ToLowerInvariant();

    private static string AbsNorm(string path) => NormCase(PyPath.NtNormPath(path));

    /// <summary>Läuft eine andere NovaTally.exe als die installierte? Dann der Pfad der installierten, sonst null.</summary>
    public static string? StrayCopy(string? currentExe, string? installed)
    {
        if (string.IsNullOrEmpty(installed) || string.IsNullOrEmpty(currentExe))
            return null;
        return AbsNorm(currentExe) == AbsNorm(installed) ? null : installed;
    }

    /// <summary>Welche EXE soll mit Windows starten? Gibt es eine Installation, immer die installierte – damit eine
    /// zufällig gestartete Kopie (z. B. aus „Downloads“) den Autostart nicht übernimmt.</summary>
    public static string? AutostartTarget(string? currentExe, string? installed) =>
        string.IsNullOrEmpty(installed) ? currentExe : installed;

    private string? ReadString(string path, string name)
    {
        using var key = registry.Open(Hkcu, path);
        return key?.GetValue(name) as string;
    }

    /// <summary>Pfad der per Setup installierten NovaTally.exe – oder null (nicht installiert bzw. Datei fehlt).</summary>
    public string? InstalledExe()
    {
        var folder = ReadString(SetupKey, "InstallDir");
        if (string.IsNullOrEmpty(folder))
            return null;
        // wie Path(folder) / "NovaTally.exe": Trenner des Ordners übernehmen (unter Windows immer „\“)
        char sep = OperatingSystem.IsWindows() || folder.Contains('\\') ? '\\' : '/';
        var exe = folder.TrimEnd('\\', '/') + sep + "NovaTally.exe";
        if (sep == '\\')
            exe = exe.Replace('/', '\\');
        return _fileExists(exe) ? exe : null;
    }

    /// <summary>Ist die laufende EXE die per Setup installierte?</summary>
    public bool IsInstalledCopy()
    {
        var installed = InstalledExe();
        return installed is not null && StrayCopy(CurrentExe, installed) is null;
    }

    /// <summary>Befehl, der beim Windows-Start ausgeführt wird.</summary>
    public string Command() => $"\"{AutostartTarget(CurrentExe, InstalledExe())}\" --autostart";

    /// <summary>Eingetragener Befehl oder null.</summary>
    public string? Current() => ReadString(RunKey, ValueName);

    public bool IsEnabled() => Current() is not null;

    public void SetEnabled(bool enabled)
    {
        if (enabled)
            registry.SetString(Hkcu, RunKey, ValueName, Command());
        else
            registry.DeleteValue(Hkcu, RunKey, ValueName);
        _log("Autostart " + (enabled ? "eingeschaltet" : "ausgeschaltet"));
    }

    /// <summary>Autostart-Wahl im Installer: true/false – oder null, wenn nicht per Setup installiert.</summary>
    public bool? InstallerChoice()
    {
        using var key = registry.Open(Hkcu, SetupKey);
        if (key is null)
            return null;
        return key.GetValue("InstallerAutostart") switch
        {
            null => null,
            int i => i != 0,
            long l => l != 0,
            string s => s.Length > 0,  // wie Pythons bool() auf den gelesenen Wert
            byte[] b => b.Length > 0,
            _ => true,
        };
    }

    /// <summary>Entfernt den Autostart-Eintrag der früheren Version „Spielzeit“. True, wenn es ihn gab.</summary>
    public bool RemoveLegacy()
    {
        bool removed;
        try
        {
            removed = registry.DeleteValue(Hkcu, RunKey, LegacyValue);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        if (removed)
            _log($"Alten Autostart-Eintrag „{LegacyValue}“ entfernt");
        return removed;
    }

    /// <summary>Ist Autostart an, zeigt aber auf einen anderen Pfad, wird er korrigiert – auf die installierte Version,
    /// falls es eine gibt, sonst auf diesen Start.</summary>
    public void Repair()
    {
        var cur = Current();
        if (cur is not null && NormCase(cur) != NormCase(Command()))
            SetEnabled(true);
    }

    /// <summary>Versionsnummer unter „Apps &amp; Features“ aktuell halten. True, wenn geändert.</summary>
    public bool SyncInstalledVersion(string version)
    {
        using (var key = registry.Open(Hkcu, UninstallKey))
        {
            if (key is null)
                return false;  // nicht per Setup für diesen Benutzer installiert
            if (key.GetValue("DisplayVersion") as string == version)
                return false;
        }
        try
        {
            registry.SetString(Hkcu, UninstallKey, "DisplayVersion", version);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Beim Start (nicht im Demo-Modus) wie <c>app.main</c>: alten Eintrag entfernen; per Setup installiert →
    /// der Installer hat entschieden; beim ersten Start (oder nach „Spielzeit“) einschalten; sonst nur reparieren.</summary>
    public void ApplyAtStart(bool firstRun)
    {
        bool hadLegacy = RemoveLegacy();
        if (InstallerChoice() is not null)
            return;
        if (firstRun || hadLegacy)
            SetEnabled(true);  // Standard: mit Windows starten (abschaltbar)
        else
            Repair();
    }
}
