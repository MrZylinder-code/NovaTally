using System.Text.Json;
using System.Text.Json.Nodes;
using NovaTally.Core.Data;
using NovaTally.Core.Desktop;

namespace NovaTally.Core;

/// <summary>Ziele und Limits pro Woche (neu in 2.1): Wochenlimit gesamt, Wochenlimit und Wochenziel pro Spiel.
/// Woche = Montag 0 Uhr bis Sonntag 24 Uhr, lokale Zeit. Alles optional – ohne Einstellung passiert nichts.</summary>
public static class Goals
{
    /// <summary>Einstellung: Wochenlimit gesamt in Sekunden (0/fehlt: aus).</summary>
    public const string TotalLimitSetting = "weekly_limit_total";

    /// <summary>Einstellung: Tray-Hinweis bei 80 % und beim Überschreiten (Standard aus).</summary>
    public const string NotifySetting = "limit_notify";

    /// <summary>Einstellung: welche Hinweise diese Woche schon kamen (<c>{"week": "JJJJ-MM-TT", "done": [...]}</c>).</summary>
    public const string NotifiedSetting = "limit_notified";

    /// <summary>Ab diesem Anteil am Limit: gelb bzw. Hinweis.</summary>
    public const double WarnRatio = 0.8;

    /// <summary>Höchstwert für Limits und Ziele: eine ganze Woche.</summary>
    public const long MaxSeconds = 7 * 24 * 3600;

    /// <summary>Gespeicherten Wert (Sekunden) lesen: nur ganze Zahlen von 1 bis <see cref="MaxSeconds"/>, sonst null (aus).</summary>
    public static long? Seconds(JsonNode? value) =>
        value is JsonValue v && v.GetValueKind() == JsonValueKind.Number
        && long.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.AllowLeadingSign,
                         System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0 && n <= MaxSeconds
            ? n : null;

    /// <summary>Ampel für ein Limit: <c>ok</c> (unter 80 %), <c>warn</c> (ab 80 %), <c>over</c> (überschritten) – null ohne Limit.</summary>
    public static string? Level(double seconds, long? limit) => limit is not long l || l <= 0 ? null
        : seconds > l ? "over" : seconds >= l * WarnRatio ? "warn" : "ok";

    /// <summary>Montag der Woche, in der <paramref name="today"/> liegt.</summary>
    public static DateOnly WeekStart(DateOnly today) => today.AddDays(-LocalTime.Weekday(today));

    /// <summary>Spielzeit je Spiel in der laufenden Woche (laufende Sitzungen bis jetzt, Sitzungen über Mitternacht
    /// anteilig – eine Nacht von So auf Mo zählt ab Mitternacht zur neuen Woche). Ausgeschlossene Spiele fehlen.</summary>
    public static (DateOnly Week, Dictionary<long, double> PerGame, List<SessionInfo> Sessions) WeekSeconds(
        Database db, double now, LocalTime lt)
    {
        var week = WeekStart(lt.DateOf(now));
        var sessions = db.SessionsSince(lt.Midnight(week));
        var perGame = new Dictionary<long, double>();
        foreach (var s in sessions)
        {
            double end = s.Open ? Math.Max(s.End, now) : s.End;
            foreach (var (d, sec) in Stats.SplitDays(s.Start, end, lt))
                if (d >= week && d < week.AddDays(7))
                    perGame[s.GameId] = perGame.GetValueOrDefault(s.GameId) + sec;
        }
        return (week, perGame, sessions);
    }

    /// <summary>Stand der Woche für Übersicht, Spielseite und Tray.</summary>
    public static JsonObject WeeklyGoals(Database db, double? now = null, LocalTime? tz = null)
    {
        double t = now ?? Database.SystemClock();
        var lt = tz ?? LocalTime.System;
        var (week, perGame, _) = WeekSeconds(db, t, lt);
        double total = 0;
        foreach (var sec in perGame.Values)
            total += sec;
        long? totalLimit = Seconds(db.GetSettingJson(TotalLimitSetting));
        var slots = Stats.ColorSlotsDb(db);
        var games = db.Games().ToDictionary(g => g.Id);
        var list = new List<(double Seconds, string Name, JsonObject Node)>();
        foreach (var (gid, goal) in db.AllGoals())
        {
            if (!games.TryGetValue(gid, out var g))
                continue;  // ausgeschlossen oder zusammengeführt
            double sec = perGame.GetValueOrDefault(gid);
            var info = Stats.GameInfo(g, slots);
            info["seconds"] = Stats.Round(sec);
            info["limit"] = goal.Limit;
            info["goal"] = goal.Goal;
            info["level"] = Level(sec, goal.Limit);
            info["goal_done"] = goal.Goal is long gl ? sec >= gl : null;
            list.Add((sec, g.Name, info));
        }
        var ordered = list.OrderBy(x => -x.Seconds).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(x => (JsonNode?)x.Node);
        return new JsonObject
        {
            ["week"] = LocalTime.Iso(week),
            ["end"] = LocalTime.Iso(week.AddDays(6)),
            ["total"] = new JsonObject { ["seconds"] = Stats.Round(total), ["limit"] = totalLimit, ["level"] = Level(total, totalLimit) },
            ["games"] = new JsonArray(ordered.ToArray()),
            ["active"] = totalLimit is not null || list.Count > 0,
        };
    }

    /// <summary>Ein Limit für die Tray-Hinweise: <paramref name="What"/> ist „total“ oder „game:&lt;id&gt;“, Name null beim Gesamtlimit.</summary>
    public sealed record LimitItem(string What, string? Name, double Seconds, long Limit);

    /// <summary>Welche Schwelle ist erreicht? 100 (überschritten), 80 (ab 80 %) oder null.</summary>
    public static int? Threshold(double seconds, long limit) =>
        limit <= 0 ? null : seconds > limit ? 100 : seconds >= limit * WarnRatio ? 80 : null;

    /// <summary>Fällige Tray-Hinweise – einmal pro Woche, Limit und Schwelle. Die Schlüssel enthalten den Wert des
    /// Limits: Wer es ändert, bekommt für das neue Limit wieder Hinweise. Ist beim ersten Blick schon überschritten,
    /// kommt nur der Hinweis „überschritten“. <paramref name="stored"/> ist die Einstellung <see cref="NotifiedSetting"/>;
    /// in einer neuen Woche fängt alles von vorn an. Gibt die Texte und den neuen Stand zurück.</summary>
    public static (List<string> Notes, JsonObject State) CheckAlerts(IEnumerable<LimitItem> items, string week, JsonNode? stored)
    {
        var done = new SortedSet<string>(StringComparer.Ordinal);
        if (stored is JsonObject o && o["week"] is JsonValue w && w.GetValueKind() == JsonValueKind.String
            && w.GetValue<string>() == week && o["done"] is JsonArray arr)
        {
            foreach (var x in arr)
                if (x is JsonValue xv && xv.GetValueKind() == JsonValueKind.String)
                    done.Add(xv.GetValue<string>());
        }
        var notes = new List<string>();
        foreach (var it in items)
        {
            var key = $"{it.What}:{it.Limit}:";
            switch (Threshold(it.Seconds, it.Limit))
            {
                case 100 when !done.Contains(key + "100"):
                    notes.Add(OverText(it));
                    done.Add(key + "100");
                    done.Add(key + "80");
                    break;
                case 80 when !done.Contains(key + "80"):
                    notes.Add(WarnText(it));
                    done.Add(key + "80");
                    break;
            }
        }
        var state = new JsonObject { ["week"] = week, ["done"] = new JsonArray(done.Select(d => (JsonNode?)d).ToArray()) };
        return (notes, state);
    }

    public static string WarnText(LimitItem it) => it.Name is null
        ? $"Diese Woche schon {TrayText.FmtDuration(it.Seconds)} gespielt – das sind 80 % deines Wochenlimits von {TrayText.FmtDuration(it.Limit)}."
        : TrayText.Fit("„", it.Name, $"“: diese Woche schon {TrayText.FmtDuration(it.Seconds)} – 80 % des Wochenlimits von {TrayText.FmtDuration(it.Limit)}.",
                       TrayText.NotifyMax);

    public static string OverText(LimitItem it) => it.Name is null
        ? $"Wochenlimit überschritten: diese Woche {TrayText.FmtDuration(it.Seconds)} gespielt (Limit {TrayText.FmtDuration(it.Limit)})."
        : TrayText.Fit("„", it.Name, $"“: Wochenlimit von {TrayText.FmtDuration(it.Limit)} überschritten ({TrayText.FmtDuration(it.Seconds)} diese Woche).",
                       TrayText.NotifyMax);

    /// <summary>Für den Tray (alle 30 s): Hinweise, falls eingeschaltet; merkt sich den Stand in der Datenbank, damit auch
    /// ein Neustart nicht erneut erinnert.</summary>
    public static List<string> TrayNotes(Database db, double now, LocalTime? tz = null)
    {
        if (!Py.JsonTruthy(db.GetSettingJson(NotifySetting, JsonValue.Create(false))))
            return [];
        var goals = WeeklyGoals(db, now, tz);
        var items = new List<LimitItem>();
        if (goals["total"]!["limit"] is JsonNode tl)
            items.Add(new LimitItem("total", null, goals["total"]!["seconds"]!.GetValue<long>(), tl.GetValue<long>()));
        foreach (var g in goals["games"]!.AsArray())
            if (g!["limit"] is JsonNode gl)
                items.Add(new LimitItem($"game:{g["id"]!.GetValue<long>()}", g["name"]!.GetValue<string>(), g["seconds"]!.GetValue<long>(),
                                        gl.GetValue<long>()));
        var stored = db.GetSettingJson(NotifiedSetting);
        var (notes, state) = CheckAlerts(items, goals["week"]!.GetValue<string>(), stored);
        if (stored?.ToJsonString() != state.ToJsonString())
            db.SetSetting(NotifiedSetting, state);
        return notes;
    }
}
