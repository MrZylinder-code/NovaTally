using System.Text.Json.Nodes;
using NovaTally.Core.Data;

namespace NovaTally.Core;

/// <summary>Zwei Zeiträume vergleichen (2.2).</summary>
public static partial class Stats
{
    /// <summary>So viele Spiele zeigt der Vergleich höchstens (je Zeitraum und in der Gegenüberstellung).</summary>
    public const int CompareTop = 10;

    private sealed class Period
    {
        public required DateOnly From, To;
        public double Total;
        public int Sessions;
        public readonly Dictionary<DateOnly, double> PerDay = [];
        public readonly Dictionary<long, double> PerGame = [];
    }

    /// <summary>Zeitraum A (<paramref name="aFrom"/> bis <paramref name="aTo"/>, je einschließlich, lokale Kalendertage)
    /// gegen Zeitraum B. Sitzungen an den Grenzen zählen anteilig, die laufende bis jetzt. Eine Sitzung über eine Grenze
    /// zählt in jedem Zeitraum, in dem sie liegt, als Sitzung. Spieltage: Tage mit mindestens einer Minute.</summary>
    /// <exception cref="ArgumentException">Ein Zeitraum endet vor seinem Beginn.</exception>
    public static JsonObject Compare(Database db, DateOnly aFrom, DateOnly aTo, DateOnly bFrom, DateOnly bTo,
                                     double? now = null, LocalTime? tz = null)
    {
        if (aTo < aFrom || bTo < bFrom)
            throw new ArgumentException("Ein Zeitraum endet vor seinem Beginn.");
        double t = Now(now);
        var lt = Tz(tz);
        var periods = new[] { new Period { From = aFrom, To = aTo }, new Period { From = bFrom, To = bTo } };
        var bounds = periods.Select(p => (Start: lt.Midnight(p.From), End: lt.Midnight(p.To.AddDays(1)))).ToArray();
        var sessions = db.AllSessions();
        var slots = ColorSlots(sessions);
        foreach (var s in sessions)
        {
            double end = SessionEnd(s, t);
            for (int i = 0; i < periods.Length; i++)
            {
                double from = Math.Max(s.Start, bounds[i].Start), to = Math.Min(end, bounds[i].End);
                if (to <= from)
                    continue;
                var p = periods[i];
                p.Sessions++;
                p.Total += to - from;
                p.PerGame[s.GameId] = p.PerGame.GetValueOrDefault(s.GameId) + (to - from);
                foreach (var (d, sec) in SplitDays(from, to, lt))
                    p.PerDay[d] = p.PerDay.GetValueOrDefault(d) + sec;
            }
        }
        var games = db.Games().ToDictionary(g => g.Id);
        JsonObject Info(long gid) => GameInfo(games[gid], slots);

        JsonObject PeriodJson(Period p)
        {
            int playDays = p.PerDay.Values.Count(x => x >= 60);
            var top = new JsonArray();
            foreach (var (gid, sec) in p.PerGame.Where(kv => games.ContainsKey(kv.Key) && kv.Value > 0)
                         .OrderBy(kv => -kv.Value).ThenBy(kv => kv.Key).Take(CompareTop))
            {
                var info = Info(gid);
                info["seconds"] = Round(sec);
                top.Add(info);
            }
            return new JsonObject
            {
                ["from"] = LocalTime.Iso(p.From),
                ["to"] = LocalTime.Iso(p.To),
                ["days"] = p.To.DayNumber - p.From.DayNumber + 1,
                ["total"] = Round(p.Total),
                ["sessions"] = p.Sessions,
                ["play_days"] = playDays,
                ["per_play_day"] = playDays > 0 ? Round(p.Total / playDays) : 0,
                ["games"] = p.PerGame.Count(kv => kv.Value > 0),
                ["top"] = top,
            };
        }

        var (a, b) = (periods[0], periods[1]);
        var both = new JsonArray();
        foreach (var gid in a.PerGame.Keys.Union(b.PerGame.Keys).Where(games.ContainsKey)
                     .Select(gid => (Id: gid, A: a.PerGame.GetValueOrDefault(gid), B: b.PerGame.GetValueOrDefault(gid)))
                     .Where(x => x.A > 0 || x.B > 0)
                     .OrderBy(x => -Math.Max(x.A, x.B)).ThenBy(x => x.Id).Take(CompareTop))
        {
            var info = Info(gid.Id);
            long sa = Round(gid.A), sb = Round(gid.B);
            info["a"] = sa;
            info["b"] = sb;
            info["diff"] = sa - sb;
            info["pct"] = Pct(sa, sb);
            both.Add(info);
        }
        long ta = Round(a.Total), tb = Round(b.Total);
        return new JsonObject
        {
            ["a"] = PeriodJson(a),
            ["b"] = PeriodJson(b),
            ["diff"] = new JsonObject { ["total"] = ta - tb, ["pct"] = Pct(ta, tb) },
            ["games"] = both,
            ["now"] = Num(t),
        };
    }

    /// <summary>Veränderung von <paramref name="before"/> zu <paramref name="value"/> in Prozent (eine Nachkommastelle);
    /// null, wenn vorher nichts war.</summary>
    public static JsonNode? Pct(long value, long before) =>
        before > 0 ? Num(Math.Round((value - before) * 100.0 / before, 1, MidpointRounding.AwayFromZero)) : null;
}
