using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Data;
using static NovaTally.Tests.T;

namespace NovaTally.Tests;

public sealed class StatsTests : IDisposable
{
    private readonly TempDb _t = new("s.db");
    private Database Db => _t.Db;

    public void Dispose() => _t.Dispose();

    /// <summary>Ganzzahl aus dem JSON, egal ob als int oder long abgelegt.</summary>
    private static long N(JsonNode? n) => long.Parse(n!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

    private static List<long> Longs(JsonNode? arr) => arr!.AsArray().Select(N).ToList();

    // ------------------------------------------------------ Tage und Stunden
    [Fact]
    public void Split_mitternacht()
    {
        var parts = Stats.SplitDays(Ts(2026, 3, 9, 23), Ts(2026, 3, 10, 1, 30), Berlin).ToList();
        Assert.Equal([("2026-03-09", 3600L), ("2026-03-10", 5400L)],
                     parts.Select(p => (LocalTime.Iso(p.Day), Stats.Round(p.Seconds))));
    }

    [Fact]
    public void Split_mehrere_tage()
    {
        var parts = Stats.SplitDays(Ts(2026, 3, 9, 22), Ts(2026, 3, 11, 2), Berlin);
        Assert.Equal([7200L, 86400L, 7200L], parts.Select(p => Stats.Round(p.Seconds)));
        Assert.Empty(Stats.SplitDays(100, 100, Berlin));
        Assert.Empty(Stats.SplitDays(200, 100, Berlin));
    }

    [Fact]
    public void Split_stunden()
    {
        var parts = Stats.SplitHours(Ts(2026, 3, 9, 23, 30), Ts(2026, 3, 10, 1, 15), Berlin);
        Assert.Equal([(23, 1800L), (0, 3600L), (1, 900L)], parts.Select(p => (p.Hour, Stats.Round(p.Seconds))));
    }

    /// <summary>Referenz: Python mit TZ=Europe/Berlin (Sommerzeitbeginn 29.03.2026: Tag hat 23 Stunden).</summary>
    [Fact]
    public void Sommerzeitbeginn()
    {
        double s = Ts(2026, 3, 28, 23), e = Ts(2026, 3, 29, 5);
        Assert.Equal([("2026-03-28", 3600.0), ("2026-03-29", 14400.0)],
                     Stats.SplitDays(s, e, Berlin).Select(p => (LocalTime.Iso(p.Day), p.Seconds)));
        Assert.Equal([(23, 3600.0), (0, 3600.0), (1, 3600.0), (3, 3600.0), (4, 3600.0)], Stats.SplitHours(s, e, Berlin));
        Assert.Equal(23 * 3600, Berlin.Midnight(new DateOnly(2026, 3, 30)) - Berlin.Midnight(new DateOnly(2026, 3, 29)));
    }

    /// <summary>Sommerzeitende 25.10.2026: die doppelte Stunde 2 Uhr zählt zweimal zur Stunde 2.</summary>
    [Fact]
    public void Sommerzeitende()
    {
        double s = Ts(2026, 10, 24, 23), e = Ts(2026, 10, 25, 5);
        Assert.Equal([("2026-10-24", 3600.0), ("2026-10-25", 21600.0)],
                     Stats.SplitDays(s, e, Berlin).Select(p => (LocalTime.Iso(p.Day), p.Seconds)));
        Assert.Equal([(23, 3600.0), (0, 3600.0), (1, 3600.0), (2, 7200.0), (3, 3600.0), (4, 3600.0)],
                     Stats.SplitHours(s, e, Berlin));
        Assert.Equal([(23, 3600.0), (0, 3600.0), (1, 1800.5)], Stats.SplitHours(s, s + 3600 * 2.5 + 0.5, Berlin));
    }

    [Fact]
    public void Runden_wie_python()
    {
        Assert.Equal([0L, 2L, 2L, 4L, -2L, 3L], new[] { 0.5, 1.5, 2.5, 3.5, -2.5, 2.6 }.Select(Stats.Round));
    }

    // ------------------------------------------------------------- Übersicht
    [Fact]
    public void Overview_mitternacht_und_serie()
    {
        var g = Db.GetOrCreateGame("steam:1", "Spiel", "steam", "1");
        double now = Ts(2026, 3, 12, 12);
        Db.InsertSessions([
            (g.Id, L(Ts(2026, 3, 9, 23)), L(Ts(2026, 3, 10, 1, 30))),
            (g.Id, L(Ts(2026, 3, 11, 20)), L(Ts(2026, 3, 11, 21))),
            (g.Id, L(Ts(2026, 3, 12, 9)), L(Ts(2026, 3, 12, 9, 45))),
        ]);
        var o = Stats.Overview(Db, "7", now, Berlin);
        var days = o["history"]!["buckets"]!.AsArray().ToDictionary(b => b!["start"]!.GetValue<string>(),
                                                                       b => Longs(b!["values"]).Sum());
        Assert.Equal(3600, days["2026-03-09"]);
        Assert.Equal(5400, days["2026-03-10"]);
        Assert.Equal(2700, days["2026-03-12"]);
        Assert.Equal(2700, N(o["kpis"]!["today"]));
        Assert.Equal(3600 + 5400 + 3600 + 2700, N(o["kpis"]!["total"]));
        Assert.Equal((4L, 4L), (N(o["streak"]!["current"]), N(o["streak"]!["longest"])));
        Assert.Equal(N(o["kpis"]!["total"]), Longs(o["hours"]).Sum());
        Assert.Equal(3600, Longs(o["hours"])[23]);
        Assert.Equal(4, o["heatmap"]!["days"]!.AsArray().Count % 7);  // Montag bis heute (Donnerstag)
        Assert.Equal(9000, N(o["longest_session"]!["seconds"]));
        Assert.Equal(7, N(o["range"]));
        Assert.Equal(("2026-03-12", 7L, 4L), (o["today"]!.GetValue<string>(), N(o["range_days"]), N(o["active_days"])));
        Assert.Equal((1L, 3L), (N(o["games"]), N(o["sessions"])));
        Assert.Equal("day", o["history"]!["unit"]!.GetValue<string>());
        var top = Assert.Single(o["top"]!.AsArray())!;
        Assert.Equal((g.Id, 15300L, 1L), (N(top["id"]), N(top["seconds"]), N(top["slot"])));
    }

    [Fact]
    public void Farben_folgen_dem_spiel()
    {
        var ids = Enumerable.Range(0, 9).Select(i => Db.GetOrCreateGame($"steam:{i}", $"Spiel {i}", "steam").Id).ToList();
        double now = Ts(2026, 3, 12, 12);
        var rows = new List<(long, long, long)>();
        for (int i = 0; i < ids.Count; i++)  // Spiel 0 hat am meisten Gesamtzeit
            rows.Add((ids[i], L(Ts(2025, 6, 1, 10)) + i * 100000, L(Ts(2025, 6, 1, 10)) + i * 100000 + (20 - i) * 3600));
        rows.Add((ids[8], L(Ts(2026, 3, 11, 10)), L(Ts(2026, 3, 11, 18))));  // Spiel 8 dominiert die letzte Woche
        Db.InsertSessions(rows);
        var o7 = Stats.Overview(Db, "7", now, Berlin);
        var oall = Stats.Overview(Db, "all", now, Berlin);
        var slotsAll = oall["history"]!["series"]!.AsArray().ToDictionary(s => N(s!["id"]), s => s!["slot"]?.GetValue<int>());
        foreach (var s in o7["history"]!["series"]!.AsArray())
            if (N(s!["id"]) != 0)
                Assert.Equal(slotsAll[N(s["id"])], s["slot"]?.GetValue<int>());
        Assert.Contains("Andere", oall["history"]!["series"]!.AsArray().Select(s => s!["name"]!.GetValue<string>()));
        Assert.Equal(8, oall["history"]!["series"]!.AsArray().Count);  // 7 Farben + Andere
        Assert.Equal("all", oall["range"]!.GetValue<string>());
        Assert.Equal(Stats.ColorSlots(Db.AllSessions()), Stats.ColorSlotsDb(Db));
    }

    [Theory]
    [InlineData("7", 7)]
    [InlineData(" 30 ", 30)]
    [InlineData("+90", 90)]
    [InlineData("3_65", 365)]
    [InlineData("365", 365)]
    [InlineData("all", null)]
    [InlineData("12", null)]
    [InlineData("_7", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Zeitraum_wie_python_int(string? input, int? expected) => Assert.Equal(expected, Stats.ParseRange(input));

    [Fact]
    public void Leere_datenbank()
    {
        double now = Ts(2026, 3, 12, 12);
        var o = Stats.Overview(Db, "all", now, Berlin);
        Assert.Null(o["longest_session"]);
        Assert.Equal(12, o["history"]!["buckets"]!.AsArray().Count);  // mindestens 12 Monate
        Assert.Equal("2025-04-01", o["history"]!["buckets"]![0]!["start"]!.GetValue<string>());
        Assert.Empty(o["history"]!["series"]!.AsArray());
        Assert.Equal((0L, 0L), (N(o["streak"]!["current"]), N(o["streak"]!["longest"])));
        Assert.Empty(Stats.GamesList(Db, now));
        Assert.Empty(Stats.SessionsList(Db, 300, now));
        var (running, last) = Stats.StatusRunning(Db, now);
        Assert.Empty(running);
        Assert.Null(last);
        Assert.Null(Stats.GameDetail(Db, 1, now, Berlin));
    }

    [Fact]
    public void Offene_sitzung_zaehlt_live()
    {
        var g = Db.GetOrCreateGame("steam:1", "Spiel", "steam");
        long sid = Db.StartSession(g.Id, 1000);
        var (running, last) = Stats.StatusRunning(Db, 1600);
        Assert.Equal(1000, N(running[0]!["start"]));
        Assert.Equal(sid, N(running[0]!["session_id"]));
        var detail = Stats.GameDetail(Db, g.Id, 1600, Berlin)!;
        Assert.Equal(600, N(detail["seconds"]));
        Assert.Equal(1600, N(detail["last"]));
        Assert.True(detail["sessions_list"]![0]!["open"]!.GetValue<bool>());
        Assert.Null(last);
        Assert.False(Db.DeleteSession(sid));  // laufende Sitzungen nicht löschbar
        var gl = Assert.Single(Stats.GamesList(Db, 1600))!;
        Assert.Equal((600L, 1L, 1600L, 1000L, 0L), (N(gl["seconds"]), N(gl["sessions"]), N(gl["last"]), N(gl["first"]),
                                                     N(gl["prior"])));
        var sl = Assert.Single(Stats.SessionsList(Db, 300, 1600.5))!;
        Assert.Equal(1600.5, sl["end"]!.GetValue<double>());
    }

    [Fact]
    public void Spieldetails()
    {
        var g = Db.GetOrCreateGame("steam:1", "Spiel", "steam", "1", "/spiele/x");
        Db.RecordExe("steam:1", "spiel.exe", null, 5);
        double now = Ts(2026, 3, 12, 12);
        Db.InsertSessions([
            (g.Id, L(Ts(2026, 1, 31, 23)), L(Ts(2026, 2, 1, 1))),   // über den Monatswechsel
            (g.Id, L(Ts(2026, 3, 1, 10)), L(Ts(2026, 3, 1, 10, 30))),
        ]);
        var d = Stats.GameDetail(Db, g.Id, now, Berlin)!;
        Assert.Equal(("steam:1", "/spiele/x", false, 9000L, 2L, 4500L, 7200L), (d["key"]!.GetValue<string>(),
            d["path"]!.GetValue<string>(), d["ignored"]!.GetValue<bool>(), N(d["seconds"]), N(d["session_count"]),
            N(d["average"]), N(d["longest"])));
        Assert.Equal("spiel.exe", d["exes"]![0]!["display"]!.GetValue<string>());  // ohne Anzeigename: Dateiname
        var months = d["months"]!.AsArray();
        Assert.Equal(12, months.Count);
        Assert.Equal("2025-04-01", months[0]!["start"]!.GetValue<string>());
        Assert.Equal([3600L, 3600L, 1800L], months.Skip(9).Select(m => N(m!["seconds"])));
        Assert.Null(d["prior"]);
        Assert.Null(d["only_exe"]);
        Assert.Equal(L(Ts(2026, 3, 1, 10)), N(d["sessions_list"]![0]!["start"]));  // neueste zuerst
    }

    // ------------------------------------------------------ Wochenrückblick
    private static readonly double Mittwoch = Ts(2026, 12, 2, 12);  // Rückblick auf Mo 23.11. bis So 29.11.

    private Dictionary<string, long> Spiele() =>
        new[] { "A", "B", "C", "D" }.Select((n, i) => (n, Db.GetOrCreateGame($"steam:{i + 1}", n, "steam", $"{i + 1}").Id))
            .ToDictionary(x => x.n, x => x.Id);

    [Fact]
    public void Wochengrenzen_und_mitternacht()
    {
        var ids = Spiele();
        Db.AddSession(ids["A"], Ts(2026, 11, 22, 22), Ts(2026, 11, 22, 23));   // So davor -> Woche davor
        Db.AddSession(ids["A"], Ts(2026, 11, 23, 0), Ts(2026, 11, 23, 1));     // Mo 00:00 -> gehört dazu
        Db.AddSession(ids["B"], Ts(2026, 11, 29, 23), Ts(2026, 11, 30, 1));    // So 23 Uhr bis Mo 1 Uhr: nur 1 h
        Db.AddSession(ids["C"], Ts(2026, 11, 30, 18), Ts(2026, 11, 30, 22));   // diese Woche -> nicht dabei
        var w = Stats.WeeklyReview(Db, Mittwoch, Berlin);
        Assert.Equal(("2026-11-23", "2026-11-29"), (w["week"]!.GetValue<string>(), w["end"]!.GetValue<string>()));
        Assert.Equal(2 * 3600, N(w["total"]));
        Assert.Equal(3600, N(w["previous"]));
        Assert.Equal([3600L, 0, 0, 0, 0, 0, 3600], Longs(w["days"]));
        Assert.Equal(2, N(w["active_days"]));
        Assert.Equal(["A", "B"], w["top"]!.AsArray().Select(g => g!["name"]!.GetValue<string>()));
    }

    [Fact]
    public void Am_montag_frueh_ist_es_schon_die_neue_woche()
    {
        var ids = Spiele();
        Db.AddSession(ids["A"], Ts(2026, 11, 25, 18), Ts(2026, 11, 25, 20));
        var w = Stats.WeeklyReview(Db, Ts(2026, 11, 30, 0, 5), Berlin);
        Assert.Equal("2026-11-23", w["week"]!.GetValue<string>());
        Assert.Equal(7200, N(w["total"]));
        w = Stats.WeeklyReview(Db, Ts(2026, 11, 29, 23, 55), Berlin);   // Sonntagabend: noch die Woche davor
        Assert.Equal("2026-11-16", w["week"]!.GetValue<string>());
    }

    [Fact]
    public void Top_drei_absteigend()
    {
        var ids = Spiele();
        foreach (var (name, hours) in new[] { ("A", 1.0), ("B", 3.0), ("C", 2.0), ("D", 0.5) })
            Db.AddSession(ids[name], Ts(2026, 11, 24, 10), Ts(2026, 11, 24, 10) + hours * 3600);
        var w = Stats.WeeklyReview(Db, Mittwoch, Berlin);
        Assert.Equal([("B", 10800L), ("C", 7200L), ("A", 3600L)],
                     w["top"]!.AsArray().Select(g => (g!["name"]!.GetValue<string>(), N(g["seconds"]))));
        Assert.Equal(4, N(w["games"]));
    }

    [Fact]
    public void Leere_woche()
    {
        var ids = Spiele();
        Db.AddSession(ids["A"], Ts(2026, 11, 18, 10), Ts(2026, 11, 18, 12));   // nur die Woche davor
        var w = Stats.WeeklyReview(Db, Mittwoch, Berlin);
        Assert.Equal((0L, 0, 0L), (N(w["total"]), w["top"]!.AsArray().Count, N(w["active_days"])));
        Assert.Equal(7200, N(w["previous"]));
        Assert.False(Stats.WeeklyDue(w, null));                              // leere Woche: kein Rückblick
    }

    [Fact]
    public void Schon_gesehen()
    {
        var ids = Spiele();
        Db.AddSession(ids["A"], Ts(2026, 11, 24, 10), Ts(2026, 11, 24, 12));
        var w = Stats.WeeklyReview(Db, Mittwoch, Berlin);
        Assert.True(Stats.WeeklyDue(w, null));
        Assert.True(Stats.WeeklyDue(w, 5));                                  // kein Text: wie nie gesehen
        Assert.True(Stats.WeeklyDue(w, "2026-11-16"));                       // letzte Woche gesehen
        Assert.False(Stats.WeeklyDue(w, "2026-11-23"));                      // diese gesehen
        Assert.False(Stats.WeeklyDue(w, "2026-11-23", enabled: false) || Stats.WeeklyDue(w, null, false));
    }

    // ------------------------------------------------------------ Demo-Daten
    [Fact]
    public void Bereiche()
    {
        double now = Ts(2026, 3, 12, 22);
        Assert.True(Demo.Fill(Db, now, tz: Berlin));
        foreach (var (rng, n) in new[] { ("7", 7), ("30", 30), ("90", 90), ("365", 53) })
            Assert.Equal(n, Stats.Overview(Db, rng, now, Berlin)["history"]!["buckets"]!.AsArray().Count);
        var o = Stats.Overview(Db, "all", now, Berlin);
        Assert.Equal("month", o["history"]!["unit"]!.GetValue<string>());
        var buckets = o["history"]!["buckets"]!.AsArray();
        Assert.True(buckets.Count >= 14);
        long total = buckets.Sum(b => Longs(b!["values"]).Sum());
        Assert.InRange(total, N(o["kpis"]!["total"]) - buckets.Count * 20, N(o["kpis"]!["total"]) + buckets.Count * 20);
        Assert.Equal(Stats.ColorSlots(Db.AllSessions()), Stats.ColorSlotsDb(Db));
    }
}
