using NovaTally.Core.Library;

namespace NovaTally.Core;

/// <summary>Was der Server vom Tracker braucht (umgesetzt von <see cref="Tracking.Tracker"/>).</summary>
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

/// <summary>Laufende Prozesse (Windows: <see cref="Tracking.WindowsProcessSource"/>).</summary>
public interface IProcessSource
{
    IEnumerable<(int Pid, string? Name, string? Exe)> Snapshot();
}

/// <summary>Autostart mit Windows (Windows: <see cref="Desktop.RunKeyAutostart"/>).</summary>
public interface IAutostart
{
    bool Supported { get; }

    bool IsEnabled();

    void SetEnabled(bool enabled);
}

/// <summary>Platzhalter, solange es keinen Autostart gibt (Linux, Demo).</summary>
public sealed class NoAutostart : IAutostart
{
    public static readonly NoAutostart Instance = new();

    public bool Supported => false;

    public bool IsEnabled() => false;

    public void SetEnabled(bool enabled)
    {
    }
}
