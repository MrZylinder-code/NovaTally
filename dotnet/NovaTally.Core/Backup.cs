using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NovaTally.Core.Data;

namespace NovaTally.Core;

/// <summary>Eine vorhandene Sicherung (neueste zuerst in <see cref="Backup.ListBackups"/>).</summary>
public sealed record BackupInfo(string Name, string Path, double Time, long Size, string Reason);

/// <summary>Automatische Sicherungen der Datenbank (wie <c>novatally/backup.py</c>).
///
/// Einmal am Tag (und vor riskanten Aktionen wie dem Zusammenführen von Spielen) legt NovaTally eine Kopie von
/// novatally.db im Ordner <c>backups</c> neben der Datenbank an. Je Anlass (täglich, manuell, vor dem
/// Zusammenführen …) bleiben die neuesten <see cref="Keep"/> Sicherungen erhalten – viele Zusammenführungen
/// hintereinander verdrängen so nie die täglichen Sicherungen. Bilder (Ordner <c>art</c>) werden nicht gesichert.</summary>
public static partial class Backup
{
    public const int Keep = 14;
    /// <summary>So oft prüft der Hintergrund-Thread, ob die tägliche Sicherung fällig ist.</summary>
    public const int CheckSeconds = 3600;
    /// <summary>Nach dem Start erst etwas warten (Windows-Start nicht ausbremsen).</summary>
    public const int FirstDelaySeconds = 120;

    [GeneratedRegex(@"^novatally-([0-9]{8})-([0-9]{6})(?:-([a-z][a-z0-9-]*?))?(?:-[0-9]+)?\.db$")]
    private static partial Regex NameRe();

    [GeneratedRegex("[^a-z0-9-]")]
    private static partial Regex NotAllowed();

    public static string BackupDir(Database db) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(db.Path))!, "backups");

    /// <summary>Sicherungen, neueste zuerst.</summary>
    public static List<BackupInfo> ListBackups(Database db, LocalTime? tz = null)
    {
        var lt = tz ?? LocalTime.System;
        var folder = BackupDir(db);
        string[] names;
        try
        {
            names = Directory.GetFiles(folder).Select(System.IO.Path.GetFileName).ToArray()!;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        var output = new List<BackupInfo>();
        foreach (var name in names)
        {
            var m = NameRe().Match(name);
            if (!m.Success)
                continue;
            var path = System.IO.Path.Combine(folder, name);
            try
            {
                var size = new FileInfo(path).Length;
                var stamp = DateTime.ParseExact(m.Groups[1].Value + m.Groups[2].Value, "yyyyMMddHHmmss",
                                                CultureInfo.InvariantCulture);
                output.Add(new BackupInfo(name, path, lt.ToUnix(stamp), size, m.Groups[3].Success ? m.Groups[3].Value : ""));
            }
            catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException)
            {
            }
        }
        return output.OrderByDescending(b => b.Time).ThenByDescending(b => b.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>Sicherung jetzt anlegen und alte aufräumen. Gibt den Pfad der neuen Sicherung zurück.</summary>
    public static string MakeBackup(Database db, string reason = "", double? now = null, int keep = Keep, LocalTime? tz = null)
    {
        var lt = tz ?? LocalTime.System;
        double t = now ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        var folder = BackupDir(db);
        Directory.CreateDirectory(folder);
        var suffix = reason.Length > 0 ? "-" + NotAllowed().Replace(reason.ToLowerInvariant(), "") : "";
        var stamp = lt.FromUnix(t).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var path = System.IO.Path.Combine(folder, $"novatally-{stamp}{suffix}.db");
        for (int n = 2; File.Exists(path) || Directory.Exists(path); n++)  // zwei Sicherungen in derselben Sekunde
            path = System.IO.Path.Combine(folder, $"novatally-{stamp}{suffix}-{n}.db");
        db.BackupTo(path);
        db.SetSetting("last_backup", (long)t);
        Prune(db, keep, lt);
        return path;
    }

    /// <summary>Je Anlass nur die neuesten <paramref name="keep"/> Sicherungen behalten.</summary>
    public static void Prune(Database db, int keep = Keep, LocalTime? tz = null)
    {
        var count = new Dictionary<string, int>();
        foreach (var old in ListBackups(db, tz))
        {
            count[old.Reason] = count.GetValueOrDefault(old.Reason) + 1;
            if (count[old.Reason] <= keep)
                continue;
            try
            {
                File.Delete(old.Path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Alte Sicherung konnte nicht gelöscht werden – beim nächsten Mal wieder versuchen
            }
        }
    }

    /// <summary>Ist heute (lokale Zeit) noch keine Sicherung angelegt worden?</summary>
    public static bool Due(Database db, double? now = null, LocalTime? tz = null)
    {
        var lt = tz ?? LocalTime.System;
        double t = now ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        // Python: „if not last“ – fehlt, null, 0 … gilt als nie gesichert. Kein Zahlwert: ebenso (Python bräche ab).
        if (db.GetSettingJson("last_backup") is not JsonValue v || !v.TryGetValue<double>(out var last) || last == 0)
            return true;
        return lt.DateOf(last) != lt.DateOf(t);
    }

    public static string? RunIfDue(Database db, double? now = null, LocalTime? tz = null)
    {
        if (!Due(db, now, tz))
            return null;
        if (db.SessionCount() == 0)
            return null;  // noch nichts zu sichern
        return MakeBackup(db, now: now, tz: tz);
    }

    /// <summary>Hintergrund: prüft stündlich, ob die tägliche Sicherung fällig ist. Fehler stören nichts anderes.</summary>
    public static Task StartDaily(Database db, CancellationToken stop, Action<Exception>? onError = null) => Task.Run(async () =>
    {
        var wait = TimeSpan.FromSeconds(FirstDelaySeconds);
        while (true)
        {
            try
            {
                await Task.Delay(wait, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                RunIfDue(db);
            }
            catch (Exception e)
            {
                onError?.Invoke(e);
            }
            wait = TimeSpan.FromSeconds(CheckSeconds);
        }
    }, CancellationToken.None);
}
