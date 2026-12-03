using System.Text.Json;
using System.Text.Json.Nodes;
using NovaTally.Core.Data;

namespace NovaTally.Core;

/// <summary>Jahresrückblick „Dein Spielejahr“ (neu in 2.1, ohne Vorbild in 1.x).</summary>
public static partial class Stats
{
    /// <summary>So viele Spiele zeigt der Jahresrückblick in der Bestenliste.</summary>
    public const int YearTop = 5;

    /// <summary>Für welches Jahr der Rückblick gerade „dran“ ist: im Dezember das laufende, im Januar das Vorjahr,
    /// sonst keins (null).</summary>
    public static int? YearlyWindow(DateOnly today) => today.Month switch
    {
        12 => today.Year,
        1 => today.Year - 1,
        _ => null,
    };

    /// <summary>Welches Jahr die Ansicht ohne Angabe zeigt: das Jahr im Zeitfenster, sonst das Vorjahr (falls es dort
    /// Spielzeit gibt), sonst das laufende.</summary>
    public static int DefaultYear(DateOnly today, IReadOnlyCollection<int> yearsWithData) =>
        YearlyWindow(today) ?? (yearsWithData.Contains(today.Year - 1) ? today.Year - 1 : today.Year);

    /// <summary>Jahre mit Spielzeit (lokale Kalendertage), aufsteigend.</summary>
    public static List<int> YearsWithData(Database db, double? now = null, LocalTime? tz = null)
    {
        double t = Now(now);
        var lt = Tz(tz);
        var years = new SortedSet<int>();
        foreach (var ((d, _), sec) in DayMap(db.AllSessions(), t, lt))
            if (sec > 0)
                years.Add(d.Year);
        return years.ToList();
    }

    /// <summary>Rückblick auf ein Kalenderjahr (lokale Zeit). Sitzungen über Silvester (und über Mitternacht) werden
    /// anteilig auf die Tage verteilt; die längste Sitzung zählt zum Jahr, in dem sie begann, mit ihrer ganzen Dauer.
    /// Laufende Sitzungen zählen bis jetzt.</summary>
    public static JsonObject YearlyReview(Database db, int year, double? now = null, LocalTime? tz = null)
    {
        double t = Now(now);
        var lt = Tz(tz);
        var first = new DateOnly(year, 1, 1);
        var next = first.AddYears(1);
        var prevFirst = first.AddYears(-1);
        var sessions = db.AllSessions();
        var slots = ColorSlots(sessions);
        var games = db.Games().ToDictionary(g => g.Id);

        var perGame = new OrderedDictionary<long, double>();
        var perMonth = new double[12];
        var perMonthGame = Enumerable.Range(0, 12).Select(_ => new OrderedDictionary<long, double>()).ToArray();
        var perWeekday = new double[7];
        var perDay = new Dictionary<DateOnly, double>();
        double previous = 0;
        foreach (var ((d, gid), sec) in DayMap(sessions, t, lt))
        {
            if (first <= d && d < next)
            {
                perGame[gid] = perGame.GetValueOrDefault(gid) + sec;
                perMonth[d.Month - 1] += sec;
                perMonthGame[d.Month - 1][gid] = perMonthGame[d.Month - 1].GetValueOrDefault(gid) + sec;
                perWeekday[LocalTime.Weekday(d)] += sec;
                perDay[d] = perDay.GetValueOrDefault(d) + sec;
            }
            else if (prevFirst <= d && d < first)
                previous += sec;
        }
        double total = 0;
        foreach (var x in perMonth)
            total += x;

        JsonObject? Info(long gid, double sec)
        {
            if (!games.TryGetValue(gid, out var g))
                return null;
            var info = GameInfo(g, slots);
            info["seconds"] = Round(sec);
            return info;
        }

        // ---- Bestenliste
        var top = new JsonArray();
        foreach (var (gid, sec) in perGame.OrderBy(kv => -kv.Value).ThenBy(kv => kv.Key))
        {
            if (sec > 0 && Info(gid, sec) is { } info)
                top.Add(info);
            if (top.Count == YearTop)
                break;
        }

        // ---- Monate mit ihrem meistgespielten Spiel
        var months = new JsonArray();
        for (int m = 0; m < 12; m++)
        {
            JsonObject? best = null;
            foreach (var (gid, sec) in perMonthGame[m].OrderBy(kv => -kv.Value).ThenBy(kv => kv.Key))
            {
                if (sec > 0 && (best = Info(gid, sec)) is not null)
                    break;
            }
            months.Add(new JsonObject
            {
                ["start"] = LocalTime.Iso(new DateOnly(year, m + 1, 1)),
                ["seconds"] = Round(perMonth[m]),
                ["top"] = best,
            });
        }

        // ---- Sitzungen, die im Jahr begannen; längste davon
        int sessionCount = 0;
        JsonObject? longest = null;
        double longestSeconds = 0;
        foreach (var s in sessions)
        {
            var d = lt.DateOf(s.Start);
            if (d < first || d >= next)
                continue;
            sessionCount++;
            double dur = SessionEnd(s, t) - s.Start;
            if (longest is null || dur > longestSeconds)
            {
                longestSeconds = dur;
                longest = new JsonObject { ["seconds"] = Num(dur), ["start"] = s.Start, ["game"] = GameInfo(s, slots) };
            }
        }

        // ---- Neu entdeckt: erste Sitzung überhaupt in diesem Jahr
        var firstStart = new Dictionary<long, long>();
        foreach (var s in sessions)
            firstStart[s.GameId] = firstStart.TryGetValue(s.GameId, out var f) ? Math.Min(f, s.Start) : s.Start;
        var discovered = new JsonArray();
        foreach (var (gid, start) in firstStart
                     .Where(kv => { var d = lt.DateOf(kv.Value); return first <= d && d < next; })
                     .OrderBy(kv => -perGame.GetValueOrDefault(kv.Key)).ThenBy(kv => kv.Value))
        {
            if (Info(gid, perGame.GetValueOrDefault(gid)) is { } info)
            {
                info["first"] = start;
                discovered.Add(info);
            }
        }

        // ---- Serien, aktivster Monat und Wochentag
        var played = perDay.Where(kv => kv.Value >= 60).Select(kv => kv.Key).ToHashSet();
        int? bestMonth = total > 0 ? Array.IndexOf(perMonth, perMonth.Max()) : null;
        int? bestWeekday = total > 0 ? Array.IndexOf(perWeekday, perWeekday.Max()) : null;

        return new JsonObject
        {
            ["year"] = year,
            ["total"] = Round(total),
            ["previous"] = previous > 0 ? Round(previous) : null,  // null: im Vorjahr keine Spielzeit
            ["games"] = perGame.Values.Count(sec => sec > 0),
            ["sessions"] = sessionCount,
            ["active_days"] = played.Count,
            ["days"] = next.DayNumber - first.DayNumber,
            ["longest_streak"] = LongestRun(played),
            ["longest_session"] = longest,
            ["top"] = top,
            ["months"] = months,
            ["best_month"] = bestMonth,
            ["weekdays"] = new JsonArray(perWeekday.Select(x => (JsonNode?)Round(x)).ToArray()),
            ["best_weekday"] = bestWeekday,  // 0 = Montag
            ["discovered"] = discovered,
        };
    }

    /// <summary>Längste Folge aufeinanderfolgender Tage.</summary>
    public static int LongestRun(IEnumerable<DateOnly> days)
    {
        int longest = 0, run = 0;
        DateOnly? prev = null;
        foreach (var day in days.Distinct().Order())
        {
            run = prev is DateOnly p && day.DayNumber - p.DayNumber == 1 ? run + 1 : 1;
            longest = Math.Max(longest, run);
            prev = day;
        }
        return longest;
    }

    /// <summary>Jahresrückblick automatisch zeigen? Nur eingeschaltet, im Zeitfenster (Dezember für das laufende,
    /// Januar für das Vorjahr), mit Spielzeit im Jahr und wenn dieses Jahr noch nicht gesehen.
    /// <paramref name="lastSeen"/> ist die Einstellung <c>last_yearly_seen</c> (zuletzt gesehenes Jahr als Zahl).</summary>
    public static bool YearlyDue(JsonObject review, JsonNode? lastSeen, DateOnly today, bool enabled = true)
    {
        int year = review["year"]!.GetValue<int>();
        if (!enabled || YearlyWindow(today) != year || review["total"]!.GetValue<long>() <= 0)
            return false;
        return SeenYear(lastSeen) is not int seen || seen < year;
    }

    /// <summary>Gespeichertes Jahr aus <c>last_yearly_seen</c> – null, wenn keins oder keine ganze Zahl.</summary>
    public static int? SeenYear(JsonNode? value) =>
        value is JsonValue v && v.GetValueKind() == JsonValueKind.Number
        && int.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.AllowLeadingSign,
                        System.Globalization.CultureInfo.InvariantCulture, out var y) ? y : null;
}
