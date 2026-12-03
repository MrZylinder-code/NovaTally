namespace NovaTally.Core;

/// <summary>Name und Version, wie sie die API meldet (<c>/api/ping</c>, <c>/api/status</c>) und das Update vergleicht.</summary>
public static class AppInfo
{
    /// <summary>Bis zum Umstieg auf 2.0.0 dieselbe Version wie <c>novatally/__init__.py</c> (ein Test prüft das);
    /// der C#-Teil erhöht sie nicht (siehe CLAUDE.md), erst Lauf 4 setzt 2.0.0.</summary>
    public const string Version = "1.8.0";

    public const string Name = Config.AppName;
}
