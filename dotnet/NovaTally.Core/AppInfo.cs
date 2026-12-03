namespace NovaTally.Core;

/// <summary>Name und Version, wie sie die API meldet (<c>/api/ping</c>, <c>/api/status</c>) und das Update vergleicht.</summary>
public static class AppInfo
{
    /// <summary>Die eine Quelle der Version: Daraus setzt <c>dotnet/Directory.Build.props</c> Datei- und Produktversion
    /// der EXE, und <c>tools/version.ps1</c> liest sie für Installer und Release. <c>novatally/__init__.py</c> (nur noch
    /// für die Parität) trägt dieselbe Version – ein Test prüft das.</summary>
    public const string Version = "2.0.0";

    public const string Name = Config.AppName;
}
