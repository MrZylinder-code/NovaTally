using System.Globalization;
using System.Text.Json.Nodes;
using NovaTally.Core.Data;

namespace NovaTally.Core;

/// <summary>Auswertungen für die API (wie <c>novatally/stats.py</c>). Zeiten sind Unix-Sekunden, ausgewertet in
/// lokaler Zeit. Sitzungen über Mitternacht (bzw. über Stundengrenzen) werden anteilig aufgeteilt.
///
/// Die Ergebnisse sind JSON-Objekte mit denselben Schlüsseln (snake_case) und Werten wie in NovaTally 1.x (Python) –
/// bis 2.0.0 hat ein Paritätsvergleich das geprüft. Gerechnet wird wie dort mit Gleitkommazahlen; gerundet wird
/// wie Pythons <c>round()</c> (halbe zur geraden Zahl).</summary>
public static partial class Stats
{
    /// <summary>So viele Spiele bekommen eine feste Farbe, der Rest ist „Andere“.</summary>
    public const int TopSlots = 7;
    public const long OtherId = 0;
    public static readonly IReadOnlyList<string> Months =
        ["Jan", "Feb", "Mär", "Apr", "Mai", "Jun", "Jul", "Aug", "Sep", "Okt", "Nov", "Dez"];

    private static readonly int[] Ranges = [7, 30, 90, 365];

    // --------------------------------------------------------------- Hilfen
    /// <summary>Pythons <c>round(x)</c> für Gleitkommazahlen.</summary>
    public static long Round(double x) => (long)Math.Round(x, MidpointRounding.ToEven);

    /// <summary>Zahl so ins JSON, wie Python sie schreibt: ganze Werte als ganze Zahl.</summary>
    internal static JsonNode Num(double x) =>
        x == Math.Floor(x) && Math.Abs(x) < 9e15 ? JsonValue.Create((long)x) : JsonValue.Create(x);

    private static double Now(double? now) => now ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    private static LocalTime Tz(LocalTime? tz) => tz ?? LocalTime.System;

    /// <summary>(Datum, Sekunden) je lokalem Kalendertag.</summary>
    public static IEnumerable<(DateOnly Day, double Seconds)> SplitDays(double start, double end, LocalTime? tz = null)
    {
        var lt = Tz(tz);
        if (end <= start)
            yield break;
        double cur = start;
        while (cur < end)
        {
            var d = lt.DateOf(cur);
            double next = lt.Midnight(d.AddDays(1));
            double stop = Math.Min(end, next);
            yield return (d, stop - cur);
            cur = stop;
        }
    }

    /// <summary>(Stunde 0–23, Sekunden) je lokaler Uhrzeit-Stunde.</summary>
    public static IEnumerable<(int Hour, double Seconds)> SplitHours(double start, double end, LocalTime? tz = null)
    {
        var lt = Tz(tz);
        double cur = start;
        while (cur < end)
        {
            var dt = lt.FromUnix(cur);
            var hourStart = new DateTime(dt.Year, dt.Month, dt.Day, dt.Hour, 0, 0);
            double next = lt.ToUnix(hourStart.AddHours(1));
            double stop = Math.Min(end, next);
            yield return (dt.Hour, stop - cur);
            cur = stop;
        }
    }

    /// <summary>Feste Farbe je Spiel: die 7 Spiele mit der höchsten Gesamtspielzeit → Slot 1–7.</summary>
    public static Dictionary<long, int> ColorSlots(IEnumerable<SessionInfo> sessions)
    {
        var totals = new OrderedDictionary<long, double>();
        foreach (var s in sessions)
            totals[s.GameId] = totals.GetValueOrDefault(s.GameId) + (s.End - s.Start);
        return totals.OrderBy(kv => -kv.Value).ThenBy(kv => kv.Key).Take(TopSlots)
            .Select((kv, i) => (kv.Key, Slot: i + 1)).ToDictionary(x => x.Key, x => x.Slot);
    }

    /// <summary>Wie <see cref="ColorSlots"/>, aber per SQL – ohne alle Sitzungen zu laden.</summary>
    public static Dictionary<long, int> ColorSlotsDb(Database db) =>
        db.TopGameIds(TopSlots).Select((gid, i) => (gid, i + 1)).ToDictionary(x => x.gid, x => x.Item2);

    private static double SessionEnd(long end, bool open, double now) => open ? Math.Max(end, now) : end;

    private static double SessionEnd(SessionInfo s, double now) => SessionEnd(s.End, s.Open, now);

    /// <summary>{(Datum, game_id): Sekunden} in der Reihenfolge des Entstehens (wie ein Python-Dict).</summary>
    private static OrderedDictionary<(DateOnly, long), double> DayMap(IEnumerable<SessionInfo> sessions, double now, LocalTime lt)
    {
        var output = new OrderedDictionary<(DateOnly, long), double>();
        foreach (var s in sessions)
            foreach (var (d, sec) in SplitDays(s.Start, SessionEnd(s, now), lt))
                output[(d, s.GameId)] = output.GetValueOrDefault((d, s.GameId)) + sec;
        return output;
    }

    private static (int Current, int Longest) Streaks(HashSet<DateOnly> days, DateOnly today)
    {
        if (days.Count == 0)
            return (0, 0);
        int cur = 0;
        var d = days.Contains(today) ? today : today.AddDays(-1);
        while (days.Contains(d))
        {
            cur++;
            d = d.AddDays(-1);
        }
        int longest = 0, run = 0;
        DateOnly? prev = null;
        foreach (var day in days.Order())
        {
            run = prev is DateOnly p && day.DayNumber - p.DayNumber == 1 ? run + 1 : 1;
            longest = Math.Max(longest, run);
            prev = day;
        }
        return (cur, longest);
    }

    private static JsonObject GameInfo(long id, string name, string? appid, string? source, long? icon, long? cover,
                                       IReadOnlyDictionary<long, int> slots) => new()
    {
        ["id"] = id,
        ["name"] = name,
        ["appid"] = appid,
        ["source"] = source,
        ["icon"] = icon,    // Versionen der Logos (art.py) – null: keins vorhanden
        ["cover"] = cover,
        ["slot"] = slots.TryGetValue(id, out var slot) ? slot : null,
    };

    internal static JsonObject GameInfo(Game g, IReadOnlyDictionary<long, int> slots) =>
        GameInfo(g.Id, g.Name, g.Appid, g.Source, g.IconV, g.CoverV, slots);

    internal static JsonObject GameInfo(SessionInfo s, IReadOnlyDictionary<long, int> slots) =>
        GameInfo(s.GameId, s.Name, s.Appid, s.Source, s.IconV, s.CoverV, slots);

    private sealed record Bucket(DateOnly Start, DateOnly End, string Label);

    /// <summary>Liste der Abschnitte des Verlaufs und ihre Einheit (day, week, month).</summary>
    private static (List<Bucket> Buckets, string Unit) Buckets(int? rangeKey, DateOnly today, DateOnly? firstDay)
    {
        var output = new List<Bucket>();
        if (rangeKey is 7 or 30 or 90)
        {
            for (int i = rangeKey.Value - 1; i >= 0; i--)
            {
                var d = today.AddDays(-i);
                output.Add(new Bucket(d, d.AddDays(1), LocalTime.Iso(d)));
            }
            return (output, "day");
        }
        if (rangeKey == 365)
        {
            var monday = today.AddDays(-LocalTime.Weekday(today));
            for (int i = 52; i >= 0; i--)
            {
                var d = monday.AddDays(-7 * i);
                output.Add(new Bucket(d, d.AddDays(7), LocalTime.Iso(d)));
            }
            return (output, "week");
        }
        // Gesamt: Monate seit dem ersten Spieltag
        var first = firstDay ?? today;
        int y = first.Year, m = first.Month;
        if ((today.Year - y) * 12 + today.Month - m < 11)  // mindestens 12 Monate zeigen
        {
            int total = today.Year * 12 + today.Month - 1 - 11;
            (y, m) = (total / 12, total % 12 + 1);
        }
        while (y < today.Year || (y == today.Year && m <= today.Month))
        {
            var start = new DateOnly(y, m, 1);
            var (ny, nm) = m == 12 ? (y + 1, 1) : (y, m + 1);
            output.Add(new Bucket(start, new DateOnly(ny, nm, 1), LocalTime.Iso(start)));
            (y, m) = (ny, nm);
        }
        return (output, "month");
    }

    /// <summary>Zeitraum wie Python: <c>int(range_key)</c> (Leerraum, Vorzeichen und Unterstriche zwischen Ziffern
    /// erlaubt), nur 7/30/90/365 – alles andere ist „all“ (null).</summary>
    internal static int? ParseRange(string? rangeKey)
    {
        if (rangeKey is null || !IntPattern().IsMatch(rangeKey))
            return null;
        return long.TryParse(rangeKey.Trim().Replace("_", ""), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
                             out var v) && Array.IndexOf(Ranges, (int)Math.Clamp(v, -1, 366)) >= 0 ? (int)v : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*[+-]?[0-9]+(?:_[0-9]+)*\s*$")]
    private static partial System.Text.RegularExpressions.Regex IntPattern();

    // ------------------------------------------------------------- Übersicht
    public static JsonObject Overview(Database db, string? rangeKey = "30", double? now = null, LocalTime? tz = null)
    {
        double t = Now(now);
        var lt = Tz(tz);
        int? range = ParseRange(rangeKey);

        var sessions = db.AllSessions();
        var games = db.Games().ToDictionary(g => g.Id);
        var slots = ColorSlots(sessions);
        var days = DayMap(sessions, t, lt);
        var today = lt.DateOf(t);
        var weekStart = today.AddDays(-LocalTime.Weekday(today));
        var monthStart = new DateOnly(today.Year, today.Month, 1);

        var perDay = new OrderedDictionary<DateOnly, double>();
        foreach (var ((d, _), sec) in days)
            perDay[d] = perDay.GetValueOrDefault(d) + sec;
        var playedDays = perDay.Where(kv => kv.Value >= 60).Select(kv => kv.Key).ToHashSet();
        DateOnly? firstDay = perDay.Count > 0 ? perDay.Keys.Min() : null;

        double kToday = 0, kWeek = 0, kMonth = 0, kTotal = 0;
        foreach (var (d, sec) in perDay)
        {
            if (d == today) kToday += sec;
            if (d >= weekStart) kWeek += sec;
            if (d >= monthStart) kMonth += sec;
            kTotal += sec;
        }
        var (curStreak, bestStreak) = Streaks(playedDays, today);
        JsonObject? longest = null;
        double longestSeconds = 0;
        foreach (var s in sessions)
        {
            double dur = SessionEnd(s, t) - s.Start;
            if (longest is null || dur > longestSeconds)
            {
                longestSeconds = dur;
                longest = new JsonObject { ["seconds"] = Num(dur), ["start"] = s.Start, ["game"] = GameInfo(s, slots) };
            }
        }

        // ---- Verlauf
        var (buckets, unit) = Buckets(range, today, firstDay);
        var rangeStart = buckets[0].Start;
        var bucketIndex = new Dictionary<DateOnly, int>();
        for (int i = 0; i < buckets.Count; i++)
            for (var d = buckets[i].Start; d < buckets[i].End; d = d.AddDays(1))
                bucketIndex[d] = i;
        var values = buckets.Select(_ => new Dictionary<long, double>()).ToList();
        var rangeGames = new OrderedDictionary<long, double>();
        foreach (var ((d, gid), sec) in days)
        {
            if (!bucketIndex.TryGetValue(d, out var i))
                continue;
            long series = slots.ContainsKey(gid) ? gid : OtherId;
            values[i][series] = values[i].GetValueOrDefault(series) + sec;
            rangeGames[gid] = rangeGames.GetValueOrDefault(gid) + sec;
        }
        var present = values.SelectMany(v => v.Where(kv => kv.Value > 0).Select(kv => kv.Key)).ToHashSet();
        var seriesIds = new List<long>();
        var seriesJson = new JsonArray();
        foreach (var (gid, slot) in slots.OrderBy(kv => kv.Value))
        {
            if (present.Contains(gid) && games.TryGetValue(gid, out var g))
            {
                seriesIds.Add(gid);
                seriesJson.Add(new JsonObject { ["id"] = gid, ["name"] = g.Name, ["slot"] = slot });
            }
        }
        if (present.Contains(OtherId))
        {
            seriesIds.Add(OtherId);
            seriesJson.Add(new JsonObject { ["id"] = OtherId, ["name"] = "Andere", ["slot"] = null });
        }
        var bucketJson = new JsonArray();
        for (int i = 0; i < buckets.Count; i++)
        {
            var vals = new JsonArray();
            foreach (var sid in seriesIds)
                vals.Add(Round(values[i].GetValueOrDefault(sid)));
            bucketJson.Add(new JsonObject { ["start"] = buckets[i].Label, ["values"] = vals });
        }
        var history = new JsonObject { ["unit"] = unit, ["series"] = seriesJson, ["buckets"] = bucketJson };

        var topList = new JsonArray();
        foreach (var (gid, sec) in rangeGames.OrderBy(kv => -kv.Value).Take(8))  // stabil wie sorted()
        {
            if (games.TryGetValue(gid, out var g) && sec > 0)
            {
                var info = GameInfo(g, slots);
                info["seconds"] = Round(sec);
                topList.Add(info);
            }
        }
        double rangeTotal = 0;
        foreach (var sec in rangeGames.Values)
            rangeTotal += sec;

        // ---- Tageszeit im Zeitraum
        var hours = new double[24];
        double rangeStartTs = lt.Midnight(rangeStart);
        foreach (var s in sessions)
        {
            double end = SessionEnd(s, t);
            if (end <= rangeStartTs)
                continue;
            foreach (var (h, sec) in SplitHours(Math.Max(s.Start, rangeStartTs), end, lt))
                hours[h] += sec;
        }

        // ---- Heatmap: 53 Wochen, beginnend an einem Montag
        var heatStart = today.AddDays(-364);
        heatStart = heatStart.AddDays(-LocalTime.Weekday(heatStart));
        var heat = new JsonArray();
        for (var d = heatStart; d <= today; d = d.AddDays(1))
            heat.Add(Round(perDay.GetValueOrDefault(d)));

        int rangeDays = today.DayNumber - rangeStart.DayNumber + 1;
        int activeDays = playedDays.Count(d => rangeStart <= d && d <= today);
        return new JsonObject
        {
            ["range"] = range is int r ? JsonValue.Create(r) : JsonValue.Create("all"),
            ["kpis"] = new JsonObject
            {
                ["today"] = Round(kToday), ["week"] = Round(kWeek), ["month"] = Round(kMonth), ["total"] = Round(kTotal),
            },
            ["games"] = sessions.Select(s => s.GameId).Distinct().Count(),
            ["sessions"] = sessions.Count,
            ["streak"] = new JsonObject { ["current"] = curStreak, ["longest"] = bestStreak },
            ["longest_session"] = longest,
            ["range_total"] = Round(rangeTotal),
            ["range_days"] = rangeDays,
            ["active_days"] = activeDays,
            ["history"] = history,
            ["top"] = topList,
            ["hours"] = new JsonArray(hours.Select(h => (JsonNode?)Round(h)).ToArray()),
            ["heatmap"] = new JsonObject { ["start"] = LocalTime.Iso(heatStart), ["days"] = heat },
            ["today"] = LocalTime.Iso(today),
        };
    }

    // ------------------------------------------------------------- Spiele
    private sealed class Agg
    {
        public double Seconds, Last;
        public int Sessions;
        public long First;
    }

    public static JsonArray GamesList(Database db, double? now = null)
    {
        double t = Now(now);
        var sessions = db.AllSessions();
        var slots = ColorSlots(sessions);
        var agg = new Dictionary<long, Agg>();
        foreach (var s in sessions)
        {
            if (!agg.TryGetValue(s.GameId, out var a))
                agg[s.GameId] = a = new Agg { First = s.Start };
            double end = SessionEnd(s, t);
            a.Seconds += end - s.Start;
            a.Sessions++;
            a.Last = Math.Max(a.Last, end);
            a.First = Math.Min(a.First, s.Start);
        }
        var prior = db.PriorByGame();  // „vorher gespielt“ (z. B. Steam) – nur Anzeige, zählt nicht in seconds
        var statuses = db.AllStatuses();
        var prices = db.AllPrices();
        var output = new JsonArray();
        foreach (var g in db.Games())
        {
            var info = GameInfo(g, slots);
            if (agg.TryGetValue(g.Id, out var a))
            {
                info["seconds"] = Round(a.Seconds);
                info["sessions"] = a.Sessions;
                info["last"] = Num(a.Last);
                info["first"] = a.First;
            }
            else
            {
                info["seconds"] = 0;
                info["sessions"] = 0;
                info["last"] = null;
                info["first"] = null;
            }
            info["prior"] = prior.GetValueOrDefault(g.Id);
            info["status"] = statuses.TryGetValue(g.Id, out var st) ? st.Status : null;
            Prices.Fill(info, prices.TryGetValue(g.Id, out var c) ? c : null,
                        (agg.TryGetValue(g.Id, out var played) ? played.Seconds : 0) + prior.GetValueOrDefault(g.Id));
            output.Add(info);
        }
        return output;
    }

    /// <summary>Spielseite; null, wenn es das Spiel nicht gibt. Zusammengeführte Spiele zeigen ihr Ziel.</summary>
    public static JsonObject? GameDetail(Database db, long gameId, double? now = null, LocalTime? tz = null)
    {
        double t = Now(now);
        var lt = Tz(tz);
        var g = db.Resolve(gameId);
        if (g is null)
            return null;
        var slots = ColorSlotsDb(db);
        var sessions = db.GameSessions(g.Id);
        var durations = sessions.Select(s => SessionEnd(s.End, s.Open, t) - s.Start).ToList();
        double total = 0;
        foreach (var d in durations)
            total += d;
        var today = lt.DateOf(t);
        var months = new List<(int Y, int M)>();
        int y = today.Year, m = today.Month;
        for (int i = 0; i < 12; i++)
        {
            months.Add((y, m));
            (y, m) = m == 1 ? (y - 1, 12) : (y, m - 1);
        }
        months.Reverse();
        var perMonth = new Dictionary<(int, int), double>();
        foreach (var s in sessions)
            foreach (var (d, sec) in SplitDays(s.Start, SessionEnd(s.End, s.Open, t), lt))
                perMonth[(d.Year, d.Month)] = perMonth.GetValueOrDefault((d.Year, d.Month)) + sec;

        var info = GameInfo(g, slots);
        info["key"] = g.Key;
        info["path"] = g.Path;
        info["ignored"] = g.Ignored;
        info["only_exe"] = g.OnlyExe;
        info["exes"] = new JsonArray(db.GameExes(g.Id).Select(e => (JsonNode?)new JsonObject
        {
            ["exe"] = e.Exe,
            ["display"] = string.IsNullOrEmpty(e.Display) ? e.Exe : e.Display,
            ["last_seen"] = e.LastSeen,
        }).ToArray());
        info["seconds"] = Round(total);
        var prior = db.PriorDetail(g.Id);  // vorher gespielt (Steam), getrennt von seconds
        info["prior"] = prior is null ? null : new JsonObject { ["seconds"] = prior.Seconds, ["imported"] = prior.Imported };
        var status = db.GetStatus(g.Id);
        info["status"] = status?.Status;
        info["finished"] = status?.Finished;
        Prices.Fill(info, db.GetPrice(g.Id), total + (prior?.Seconds ?? 0));
        var goals = db.GetGoals(g.Id);
        info["weekly_limit"] = goals?.Limit;
        info["weekly_goal"] = goals?.Goal;
        info["week_seconds"] = Round(Goals.WeekSeconds(db, t, lt).PerGame.GetValueOrDefault(g.Id));
        info["session_count"] = sessions.Count;
        info["average"] = sessions.Count > 0 ? Round(total / sessions.Count) : 0;
        info["longest"] = durations.Count > 0 ? Round(durations.Max()) : 0;
        info["first"] = sessions.Count > 0 ? sessions.Min(s => s.Start) : null;
        info["last"] = sessions.Count > 0 ? Num(sessions.Max(s => SessionEnd(s.End, s.Open, t))) : null;
        info["months"] = new JsonArray(months.Select(ym => (JsonNode?)new JsonObject
        {
            ["start"] = LocalTime.Iso(new DateOnly(ym.Y, ym.M, 1)),
            ["seconds"] = Round(perMonth.GetValueOrDefault((ym.Y, ym.M))),
        }).ToArray());
        info["sessions_list"] = new JsonArray(sessions.Select(s => (JsonNode?)new JsonObject
        {
            ["id"] = s.Id,
            ["start"] = s.Start,
            ["end"] = Num(SessionEnd(s.End, s.Open, t)),
            ["open"] = s.Open,
        }).ToArray());
        return info;
    }

    public static JsonArray SessionsList(Database db, int limit = 300, double? now = null)
    {
        double t = Now(now);
        var slots = ColorSlotsDb(db);
        var output = new JsonArray();
        foreach (var s in db.RecentSessions(limit))
        {
            output.Add(new JsonObject
            {
                ["id"] = s.Id,
                ["start"] = s.Start,
                ["end"] = Num(SessionEnd(s, t)),
                ["open"] = s.Open,
                ["game"] = GameInfo(s, slots),
            });
        }
        return output;
    }

    /// <summary>Laufende Spiele und die zuletzt beendete Sitzung (null, wenn es keine gibt).</summary>
    public static (JsonArray Running, JsonObject? Last) StatusRunning(Database db, double? now = null)
    {
        _ = Now(now);  // wie in Python: now wird angenommen, aber nicht gebraucht
        var slots = ColorSlotsDb(db);
        var running = new JsonArray();
        foreach (var s in db.OpenSessions())
        {
            var info = GameInfo(s, slots);
            info["start"] = s.Start;
            info["session_id"] = s.Id;
            running.Add(info);
        }
        var last = db.LastClosedSession();
        JsonObject? lastInfo = null;
        if (last is not null)
        {
            lastInfo = GameInfo(last, slots);
            lastInfo["start"] = last.Start;
            lastInfo["end"] = last.End;
        }
        return (running, lastInfo);
    }

    // ---------------------------------------------------------- Wochenrückblick
    /// <summary>Rückblick auf die Vorwoche (Mo–So, lokale Zeit): Gesamtzeit, Top 3, Vergleich zur Woche davor.
    ///
    /// Sitzungen über Mitternacht werden anteilig auf die Tage verteilt – eine Nacht von So auf Mo zählt also
    /// nur bis Mitternacht zur Vorwoche.</summary>
    public static JsonObject WeeklyReview(Database db, double? now = null, LocalTime? tz = null)
    {
        double t = Now(now);
        var lt = Tz(tz);
        var today = lt.DateOf(t);
        var thisMonday = today.AddDays(-LocalTime.Weekday(today));
        var start = thisMonday.AddDays(-7);
        var before = start.AddDays(-7);
        var sessions = db.AllSessions();
        var slots = ColorSlots(sessions);
        var perGame = new OrderedDictionary<long, double>();
        var perDay = new double[7];
        double previous = 0;
        foreach (var ((d, gid), sec) in DayMap(sessions, t, lt))
        {
            if (start <= d && d < thisMonday)
            {
                perGame[gid] = perGame.GetValueOrDefault(gid) + sec;
                perDay[d.DayNumber - start.DayNumber] += sec;
            }
            else if (before <= d && d < start)
                previous += sec;
        }
        var games = db.Games().ToDictionary(g => g.Id);
        var top = new JsonArray();
        foreach (var (gid, sec) in perGame.OrderBy(kv => -kv.Value).ThenBy(kv => kv.Key))
        {
            if (games.TryGetValue(gid, out var g) && sec > 0)
            {
                var info = GameInfo(g, slots);
                info["seconds"] = Round(sec);
                top.Add(info);
            }
            if (top.Count == 3)
                break;
        }
        double total = 0;
        foreach (var x in perDay)
            total += x;
        return new JsonObject
        {
            ["week"] = LocalTime.Iso(start),
            ["end"] = LocalTime.Iso(thisMonday.AddDays(-1)),
            ["total"] = Round(total),
            ["previous"] = Round(previous),
            ["days"] = new JsonArray(perDay.Select(x => (JsonNode?)Round(x)).ToArray()),
            ["active_days"] = perDay.Count(x => x >= 60),
            ["games"] = perGame.Values.Count(sec => sec > 0),
            ["top"] = top,
        };
    }

    /// <summary>Rückblick zeigen? Nur eingeschaltet, mit Spielzeit in der Vorwoche und wenn diese Woche noch nicht
    /// gesehen. <paramref name="lastSeen"/> ist die gespeicherte Einstellung (ISO-Datum der zuletzt gesehenen Woche).</summary>
    public static bool WeeklyDue(JsonObject review, JsonNode? lastSeen, bool enabled = true)
    {
        if (!enabled || review["total"]!.GetValue<long>() <= 0)
            return false;
        if (lastSeen is not JsonValue v || !v.TryGetValue<string>(out var seen))
            return true;
        return string.CompareOrdinal(seen, review["week"]!.GetValue<string>()) < 0;
    }
}
