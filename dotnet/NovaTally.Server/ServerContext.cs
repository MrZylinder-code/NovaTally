using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Data;
using NovaTally.Core.Desktop;
using NovaTally.Core.Library;

namespace NovaTally.Server;

/// <summary>Updates prüfen und installieren.</summary>
public interface IUpdateService
{
    /// <summary><c>setup</c>, <c>exe</c> oder <c>manual</c>.</summary>
    string Mode();

    /// <summary>Neueste Version laut GitHub. Wirft <see cref="UpdateError"/>.</summary>
    JsonObject Check();

    /// <summary>Update ausführen: Befehl für den Neustart der neuen Version – oder null, wenn ein Installer übernimmt
    /// (dann beendet sich NovaTally nur). Wirft <see cref="UpdateError"/>.</summary>
    IReadOnlyList<string>? Install(JsonObject info);
}

/// <summary>Updates über die GitHub-Releases. Installiert wird wie in 1.x über den Installer: Er wird nur mit
/// stimmender Prüfsumme gestartet, still für die installierte Version und mit dem Autostart, wie er gerade
/// eingestellt ist. Ohne <paramref name="launchInstaller"/> (CLI, Linux) gibt es kein automatisches Update.</summary>
public sealed class ReleaseUpdateService(Updater.Fetch? fetch = null, Updater.Resolve? resolve = null, string? mode = null,
                                         Action<string, string>? launchInstaller = null, RunKeyAutostart? autostart = null,
                                         string? tempDir = null) : IUpdateService
{
    public const string ManualMessage = "Automatisches Aktualisieren ist bei dieser Installation nicht möglich. " +
                                        "Bitte die neue Version unter Releases herunterladen.";

    public string Mode() => mode ?? Updater.Mode();

    public JsonObject Check() => Updater.Check(AppInfo.Version, Mode(), fetch, resolve);

    /// <summary>Wie <c>updater.install</c> im Modus „setup“: Installer laden, prüfen, starten – null zurück, denn der
    /// Installer beendet NovaTally und startet es danach selbst wieder.</summary>
    public IReadOnlyList<string>? Install(JsonObject info)
    {
        if (Mode() != "setup" || launchInstaller is null)
            throw new UpdateError(ManualMessage);
        var dir = Path.Combine(tempDir ?? Path.GetTempPath(), "novatally-update-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(dir);
        string path;
        try
        {
            path = Updater.DownloadVerified(info, dir, fetch, kind: "setup");
        }
        catch
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
            throw;
        }
        bool installed = autostart?.IsInstalledCopy() ?? false;
        launchInstaller(path, Updater.SetupArgs(installed, installed && autostart!.IsEnabled()));
        return null;
    }
}

/// <summary>Läuft eine Kopie statt der installierten Version?</summary>
public sealed record CopyInfo(string Running, string Installed);

/// <summary>Alles, was der Server von der App braucht (wie <c>server.AppContext</c>). Was die App (Lauf 3) noch nicht
/// liefert, bleibt null bzw. ein Platzhalter – der Server verhält sich dann wie NovaTally 1.x ohne diese Teile.</summary>
public sealed class ServerContext(Database db, string dataDir, bool demo = false)
{
    private readonly Lock _libraryLock = new();
    private List<LibraryEntry>? _libraryCache;
    private volatile JsonObject? _updateInfo;

    public Database Db { get; } = db;
    public string DataDir { get; } = dataDir;
    public bool Demo { get; } = demo;

    public ITrackerControl? Tracker { get; set; }
    public string? TrackerNote { get; set; }
    public IProcessSource? ProcessSource { get; set; }
    public IAutostart Autostart { get; set; } = NoAutostart.Instance;
    public IUpdateService Updates { get; set; } = new ReleaseUpdateService();
    public GameLibrary Library { get; set; } = GameLibrary.ForThisMachine();

    /// <summary>Zeitzone für Auswertungen und Texte (Standard: die des Rechners).</summary>
    public LocalTime Tz { get; set; } = LocalTime.System;

    /// <summary>Uhr wie <c>time.time()</c> – die der Datenbank, damit alles dieselbe Zeit sieht.</summary>
    public double Now() => Db.Clock();

    /// <summary>Etwas hat sich geändert (z. B. Tray-Symbol aktualisieren).</summary>
    public Action? OnChange { get; set; }

    /// <summary>Beenden und eine neue Version starten (Befehl).</summary>
    public Action<IReadOnlyList<string>>? RequestRestart { get; set; }

    /// <summary>Eigenes Fenster zeigen (zweiter Start).</summary>
    public Action? ShowWindow { get; set; }

    /// <summary>Sauber beenden (Installer/Deinstaller).</summary>
    public Action? RequestQuit { get; set; }

    public CopyInfo? CopyInfo { get; set; }

    /// <summary>Ergebnis der letzten Update-Prüfung.</summary>
    public JsonObject? UpdateInfo
    {
        get => _updateInfo;
        set => _updateInfo = value;
    }

    /// <summary>Zugriffsschlüssel dieser Instanz (<see cref="Instance.NewToken"/>). Gesetzt, verlangt der Server ihn
    /// für <c>/api/*</c> (außer <c>/api/ping</c>) und <c>/art/*</c> – als Kopfzeile oder als Cookie. null: kein
    /// Schutz (Tests, Entwickler-Server der CLI).</summary>
    public string? Token { get; init; }

    /// <summary>Hat sich in diesem Lauf schon eine Seite mit dem Cookie ausgewiesen? Erst dann gibt es ein
    /// Browserfenster, das man nach vorn holen kann – ein von früher offenes hat keinen Zugriff.</summary>
    public bool PageAuthorized => Token is null || _pageAuthorized;

    internal void MarkPageAuthorized() => _pageAuthorized = true;

    private volatile bool _pageAuthorized;

    /// <summary>Steam-Ordner für die Spielzeit von vorher (null: aus der Registry).</summary>
    public string? SteamPath { get; set; }

    /// <summary>Fehler protokollieren (Text, Ausnahme).</summary>
    public Action<string, Exception?> Log { get; set; } = (_, _) => { };

    public IReadOnlyList<LibraryEntry> LibraryEntries()
    {
        var tracker = Tracker;
        if (tracker is not null && tracker.HasScanned)
            return tracker.Entries;
        lock (_libraryLock)
        {
            if (_libraryCache is null)
            {
                var folders = Db.GetSettingJson("extra_folders") is JsonArray arr && arr.Count > 0
                    ? arr.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList()
                    : [];
                _libraryCache = Library.Scan(folders);
            }
            return _libraryCache;
        }
    }

    /// <summary>Für Tests: die Bibliothek fest vorgeben (null: wieder einlesen).</summary>
    public void SetLibraryCache(List<LibraryEntry>? entries)
    {
        lock (_libraryLock)
            _libraryCache = entries;
    }

    public void LibraryChanged()
    {
        SetLibraryCache(null);
        Tracker?.ForceRescan();
    }

    public void Notify()
    {
        try
        {
            OnChange?.Invoke();
        }
        catch (Exception e)
        {
            Log("on_change fehlgeschlagen", e);
        }
    }
}
