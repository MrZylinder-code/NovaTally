using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Data;
using NovaTally.Core.Library;

namespace NovaTally.Server;

/// <summary>Was der Server vom Tracker braucht (Lauf 3: echte Umsetzung mit Prozessen).</summary>
public interface ITrackerControl
{
    /// <summary>Hat der Tracker die Bibliothek schon einmal eingelesen? (Python: <c>last_scan is not None</c>)</summary>
    bool HasScanned { get; }

    /// <summary>Die zuletzt eingelesene Bibliothek.</summary>
    IReadOnlyList<LibraryEntry> Entries { get; }

    /// <summary>Sofort einmal prüfen (z. B. nach Ausschließen oder Pausieren).</summary>
    void Tick();

    /// <summary>Bibliothek beim nächsten Durchlauf neu einlesen.</summary>
    void ForceRescan();

    /// <summary>Nach dem Zusammenführen: laufende Sitzungen des alten Schlüssels zählen für den neuen.</summary>
    void Rekey(string oldKey, string newKey);

    /// <summary>Prozess einem Spiel zuordnen → (Schlüssel, Spielname) oder null.</summary>
    (string Key, string Name)? Match(string? name, string exe);
}

/// <summary>Laufende Prozesse (Lauf 3: <c>QueryFullProcessImageName</c>).</summary>
public interface IProcessSource
{
    IEnumerable<(int Pid, string? Name, string? Exe)> Snapshot();
}

/// <summary>Autostart mit Windows (Lauf 3: Run-Schlüssel).</summary>
public interface IAutostart
{
    bool Supported { get; }

    bool IsEnabled();

    void SetEnabled(bool enabled);
}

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

/// <summary>Platzhalter, solange es keinen Autostart gibt (Linux, Demo, Lauf 2).</summary>
public sealed class NoAutostart : IAutostart
{
    public static readonly NoAutostart Instance = new();

    public bool Supported => false;

    public bool IsEnabled() => false;

    public void SetEnabled(bool enabled)
    {
    }
}

/// <summary>Updates über die GitHub-Releases. Installieren kommt mit der Windows-App (Lauf 3).</summary>
public sealed class ReleaseUpdateService(Updater.Fetch? fetch = null, Updater.Resolve? resolve = null, string? mode = null) : IUpdateService
{
    public string Mode() => mode ?? Updater.Mode();

    public JsonObject Check() => Updater.Check(AppInfo.Version, Mode(), fetch, resolve);

    public IReadOnlyList<string>? Install(JsonObject info) =>
        throw new UpdateError("Automatisches Aktualisieren ist bei dieser Installation nicht möglich. " +
                              "Bitte die neue Version unter Releases herunterladen.");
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
