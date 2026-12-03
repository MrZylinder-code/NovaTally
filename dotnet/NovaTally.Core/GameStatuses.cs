using System.Globalization;
using System.Text.Json.Nodes;
using NovaTally.Core.Data;

namespace NovaTally.Core;

/// <summary>Status eines Spiels (neu in 2.1): Spiele ich gerade, Durchgespielt, Pausiert, Abgebrochen, Backlog –
/// oder keiner (Standard, keine Zeile in <c>game_status</c>).</summary>
public static class GameStatuses
{
    public const string Playing = "playing";
    public const string Finished = "finished";
    public const string Paused = "paused";
    public const string Dropped = "dropped";
    public const string Backlog = "backlog";

    public static readonly IReadOnlyList<string> All = [Playing, Finished, Paused, Dropped, Backlog];

    /// <summary>Einstellung: Wer ein Spiel mit Status Backlog/Pausiert startet, spielt es wieder (Standard an).</summary>
    public const string AutoSetting = "status_auto";

    public static bool IsValid(string? status) => status is not null && All.Contains(status);

    /// <summary>Neuer Status, wenn ein Spiel gerade läuft – null: bleibt, wie er ist. Nur Backlog und Pausiert
    /// werden zu „Spiele ich gerade“; Durchgespielt (z. B. nochmal reinschauen) und Abgebrochen bleiben.</summary>
    public static string? AutoStatus(string? current) => current is Backlog or Paused ? Playing : null;

    /// <summary>Datum „durchgespielt“ prüfen: JJJJ-MM-TT, gültig, nicht vor 2000 und nicht nach heute.</summary>
    public static bool ValidFinishedDate(string? value, DateOnly today) =>
        value is { Length: 10 }
        && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
        && d.Year >= 2000 && d <= today;

    /// <summary>Laufende Spiele mit Status Backlog/Pausiert auf „Spiele ich gerade“ setzen – nur, wenn die
    /// Einstellung an ist. Gibt die IDs der geänderten Spiele zurück. Aufgerufen vom Tray (alle 30 s) und von der
    /// Oberfläche (<c>/api/status</c>), nicht vom Tracker selbst.</summary>
    public static List<long> ApplyAuto(Database db, double now)
    {
        if (!Py.JsonTruthy(db.GetSettingJson(AutoSetting, JsonValue.Create(true))))
            return [];
        var changed = new List<long>();
        var statuses = db.AllStatuses();
        foreach (var gid in db.OpenSessions().Select(s => s.GameId).Distinct())
        {
            if (statuses.TryGetValue(gid, out var st) && AutoStatus(st.Status) is { } next)
            {
                db.SetStatus(gid, next, null, now);
                changed.Add(gid);
            }
        }
        return changed;
    }
}
