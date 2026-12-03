using NovaTally.Core.Desktop;

namespace NovaTally.Tests;

/// <summary>Autostart und Kopie-Erkennung (übertragen aus KopienTest in test_novatally.py, dazu die Fälle aus
/// <c>app.main</c> und <c>autostart.py</c>) – mit einer Test-Registry.</summary>
public sealed class AutostartTests
{
    private const string Hkcu = RunKeyAutostart.Hkcu;
    private const string Installed = @"C:\Program Files\NovaTally\NovaTally.exe";
    private const string Copy = @"C:\Users\x\Downloads\NovaTally.exe";

    private readonly FakeRegistry _reg = new();
    private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase) { Installed, Copy };

    private RunKeyAutostart A(string? exe = Copy) => new(_reg, exe, _files.Contains);

    private void Install(string dir = @"C:\Program Files\NovaTally", object? installerAutostart = null)
    {
        _reg.Add(Hkcu, RunKeyAutostart.SetupKey, ("InstallDir", dir));
        if (installerAutostart is not null)
            _reg.Add(Hkcu, RunKeyAutostart.SetupKey, ("InstallerAutostart", installerAutostart));
    }

    private object? Run(string name = "NovaTally") => _reg.Value(Hkcu, RunKeyAutostart.RunKey, name);

    [Fact]
    public void Kopie_erkennen()
    {
        Assert.Equal(Installed, RunKeyAutostart.StrayCopy(Copy, Installed));
        Assert.Null(RunKeyAutostart.StrayCopy(Installed, Installed));                       // die installierte selbst
        Assert.Null(RunKeyAutostart.StrayCopy(@"c:/program files/novatally/NOVATALLY.EXE", Installed));  // Groß/klein, Trenner
        Assert.Null(RunKeyAutostart.StrayCopy(@"C:\Program Files\NovaTally\.\NovaTally.exe", Installed));
        Assert.Null(RunKeyAutostart.StrayCopy(Copy, null));                                 // nichts installiert (portabel)
        Assert.Null(RunKeyAutostart.StrayCopy(null, Installed));
    }

    [Fact]
    public void Autostart_zeigt_immer_auf_installation()
    {
        Assert.Equal(Installed, RunKeyAutostart.AutostartTarget(Copy, Installed));      // Kopie übernimmt NICHT
        Assert.Equal(Installed, RunKeyAutostart.AutostartTarget(Installed, Installed));
        Assert.Equal(Copy, RunKeyAutostart.AutostartTarget(Copy, null));                // rein portabel: diese EXE
    }

    [Fact]
    public void Installierte_exe_aus_der_registry()
    {
        var a = A();
        Assert.Null(a.InstalledExe());
        Assert.False(a.IsInstalledCopy());
        Install(@"C:\Program Files\NovaTally\");
        Assert.Equal(Installed, a.InstalledExe());
        Assert.False(a.IsInstalledCopy());
        Assert.True(A(Installed).IsInstalledCopy());
        _files.Remove(Installed);  // Ordner noch eingetragen, Datei aber weg
        Assert.Null(a.InstalledExe());
    }

    [Fact]
    public void Ein_und_ausschalten()
    {
        var a = A();
        Assert.False(a.IsEnabled());
        a.SetEnabled(true);
        Assert.True(a.IsEnabled());
        Assert.Equal($"\"{Copy}\" --autostart", Run());
        Install();
        a.SetEnabled(true);
        Assert.Equal($"\"{Installed}\" --autostart", Run());  // Ziel ist die Installation, auch aus der Kopie
        a.SetEnabled(false);
        Assert.Null(Run());
        Assert.False(a.IsEnabled());
        a.SetEnabled(false);  // schon aus: kein Fehler
    }

    [Fact]
    public void Reparieren_nur_wenn_an_und_falsch()
    {
        var a = A(Installed);
        Install();
        a.Repair();
        Assert.Null(Run());  // aus bleibt aus
        _reg.SetString(Hkcu, RunKeyAutostart.RunKey, "NovaTally", "\"D:\\Alt\\NovaTally.exe\" --autostart");
        a.Repair();
        Assert.Equal($"\"{Installed}\" --autostart", Run());
        _reg.SetString(Hkcu, RunKeyAutostart.RunKey, "NovaTally", $"\"{Installed.ToUpperInvariant()}\" --AUTOSTART");
        a.Repair();  // nur Groß/klein anders: unverändert lassen
        Assert.Equal($"\"{Installed.ToUpperInvariant()}\" --AUTOSTART", Run());
    }

    [Fact]
    public void Alter_eintrag_von_spielzeit_wird_entfernt()
    {
        var a = A();
        Assert.False(a.RemoveLegacy());
        _reg.SetString(Hkcu, RunKeyAutostart.RunKey, "Spielzeit", "\"C:\\Spielzeit\\Spielzeit.exe\"");
        Assert.True(a.RemoveLegacy());
        Assert.Null(Run("Spielzeit"));
        Assert.False(a.RemoveLegacy());
    }

    [Fact]
    public void Installer_wahl()
    {
        Assert.Null(A().InstallerChoice());
        Install();
        Assert.Null(A().InstallerChoice());  // installiert, aber ohne Wert
        Install(installerAutostart: 1);
        Assert.True(A().InstallerChoice());
        Install(installerAutostart: 0);
        Assert.False(A().InstallerChoice());
    }

    [Fact]
    public void Beim_start_erster_lauf_schaltet_ein()
    {
        A().ApplyAtStart(firstRun: true);
        Assert.Equal($"\"{Copy}\" --autostart", Run());
    }

    [Fact]
    public void Beim_start_spaeter_wird_nur_repariert()
    {
        A().ApplyAtStart(firstRun: false);
        Assert.Null(Run());  // abgeschaltet bleibt abgeschaltet
    }

    [Fact]
    public void Beim_start_nach_spielzeit_einschalten()
    {
        _reg.SetString(Hkcu, RunKeyAutostart.RunKey, "Spielzeit", "x");
        A().ApplyAtStart(firstRun: false);
        Assert.Null(Run("Spielzeit"));
        Assert.NotNull(Run());
    }

    [Fact]
    public void Beim_start_entscheidet_der_installer()
    {
        Install(installerAutostart: 0);
        A(Installed).ApplyAtStart(firstRun: true);
        Assert.Null(Run());  // Installer: kein Autostart – NovaTally schaltet ihn nicht ein
        _reg.SetString(Hkcu, RunKeyAutostart.RunKey, "NovaTally", "\"D:\\Alt\\NovaTally.exe\" --autostart");
        A(Installed).ApplyAtStart(firstRun: false);
        Assert.Equal("\"D:\\Alt\\NovaTally.exe\" --autostart", Run());  // auch nicht reparieren (wie 1.x)
    }

    [Fact]
    public void Version_unter_apps_und_features()
    {
        var a = A(Installed);
        Assert.False(a.SyncInstalledVersion("2.0.0"));  // nicht per Setup installiert
        _reg.Add(Hkcu, RunKeyAutostart.UninstallKey, ("DisplayVersion", "1.8.0"));
        Assert.True(a.SyncInstalledVersion("2.0.0"));
        Assert.Equal("2.0.0", _reg.Value(Hkcu, RunKeyAutostart.UninstallKey, "DisplayVersion"));
        Assert.False(a.SyncInstalledVersion("2.0.0"));
        _reg.ReadOnly = true;
        Assert.False(a.SyncInstalledVersion("2.0.1"));  // keine Rechte: kein Absturz
    }

    [Fact]
    public void Eigener_wertname_fuer_tests()
    {
        var a = new RunKeyAutostart(_reg, Copy, _files.Contains) { ValueName = "NovaTally-Test" };
        a.SetEnabled(true);
        Assert.NotNull(Run("NovaTally-Test"));
        Assert.Null(Run());
        Assert.True(a.Supported);
    }
}
