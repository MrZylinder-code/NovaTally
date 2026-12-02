namespace NovaTally.Core;

/// <summary>Pfade und feste Einstellungen (wie <c>novatally/config.py</c>).</summary>
public static class Config
{
    public const string AppName = "NovaTally";

    /// <summary>Früherer Name der App – Daten aus dieser Zeit werden beim ersten Start übernommen.</summary>
    public const string LegacyName = "Spielzeit";

    /// <summary>Wie oft die laufenden Prozesse geprüft werden (Sekunden).</summary>
    public const int PollSeconds = 5;

    /// <summary>Wie oft laufende Sitzungen zwischengespeichert werden (Sekunden).</summary>
    public const int HeartbeatSeconds = 30;

    /// <summary>Kürzere Sitzungen werden verworfen (Sekunden).</summary>
    public const int MinSessionSeconds = 60;

    /// <summary>Wie oft die installierten Spiele neu eingelesen werden (Sekunden).</summary>
    public const int LibraryRescanSeconds = 600;

    /// <summary>Pausen-Erinnerung: wählbare Schwellen in Stunden am Stück (0: aus, Standard).</summary>
    public static readonly IReadOnlyList<int> BreakChoices = [0, 1, 2, 3, 4];

    /// <summary>Lokaler Port für die Oberfläche.</summary>
    public const int Port = 47815;

    public static bool IsWindows => OperatingSystem.IsWindows();

    /// <summary>Datenordner: <c>NOVATALLY_DATA</c>, sonst <c>%APPDATA%\NovaTally</c> bzw. <c>~/.local/share/novatally</c>.
    /// Wird bei Bedarf angelegt.</summary>
    public static string DataDir()
    {
        var dir = Path.GetFullPath(Path.Combine(BaseDir(), IsWindows ? AppName : AppName.ToLowerInvariant()));
        var over = Environment.GetEnvironmentVariable("NOVATALLY_DATA");
        if (!string.IsNullOrEmpty(over))
            dir = Path.GetFullPath(over);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string DbPath() => Path.Combine(DataDir(), "novatally.db");

    /// <summary>Datenordner der früheren Version „Spielzeit“ (null, wenn ein eigener Ordner gesetzt ist).</summary>
    public static string? LegacyDataDir()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NOVATALLY_DATA")))
            return null;
        return Path.Combine(BaseDir(), IsWindows ? LegacyName : LegacyName.ToLowerInvariant());
    }

    /// <summary>Kopiert spielzeit.db (samt WAL-Dateien) als novatally.db, falls es noch keine neue Datenbank gibt.
    /// Die alten Dateien bleiben als Sicherung liegen.</summary>
    public static bool MigrateLegacyDb(string? oldDir, string newDir)
    {
        if (oldDir is null)
            return false;
        string oldDb = Path.Combine(oldDir, "spielzeit.db"), newDb = Path.Combine(newDir, "novatally.db");
        if (File.Exists(newDb) || Directory.Exists(newDb) || !File.Exists(oldDb))
            return false;
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            if (File.Exists(oldDb + suffix))
            {
                File.Copy(oldDb + suffix, newDb + suffix);
                File.SetLastWriteTimeUtc(newDb + suffix, File.GetLastWriteTimeUtc(oldDb + suffix));
            }
        }
        return true;
    }

    /// <summary>Wurzel für Anwendungsdaten: unter Windows <c>%APPDATA%</c>, sonst <c>$XDG_DATA_HOME</c> bzw.
    /// <c>~/.local/share</c> (wie config.py; ein leerer Wert gilt dort als gesetzt).</summary>
    private static string BaseDir()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (IsWindows)
            return Environment.GetEnvironmentVariable("APPDATA") ?? home;
        return Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? Path.Combine(home, ".local", "share");
    }
}
