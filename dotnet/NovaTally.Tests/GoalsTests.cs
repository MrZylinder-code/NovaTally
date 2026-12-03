using System.Net;
using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Data;
using NovaTally.Core.Desktop;
using static NovaTally.Tests.T;

namespace NovaTally.Tests;

/// <summary>Ziele und Limits: Wochenberechnung, Ampel, Tray-Hinweise, Zusammenführen, API.</summary>
public sealed class GoalsTests : IDisposable
{
    private readonly TempDb _t = new("g.db");
    private Database Db => _t.Db;

    public void Dispose() => _t.Dispose();

    private static long N(JsonNode? n) => long.Parse(n!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

    private long Game(string key, string name = "Spiel") => Db.GetOrCreateGame(key, name, "steam", null).Id;

    private void Add(long gid, double start, double end) => Db.InsertSessions([(gid, L(start), L(end))]);

    // Mittwoch, 02.12.2026 12:00 – die Woche beginnt am Montag, 30.11.
    private static readonly double Now = Ts(2026, 12, 2, 12);

    private double Week(long gid) => Goals.WeekSeconds(Db, Now, Berlin).PerGame.GetValueOrDefault(gid);

    [Fact]
    public void Ampel_und_schwellen()
    {
        Assert.Null(Goals.Level(100, null));
        Assert.Equal("ok", Goals.Level(0, 3600));
        Assert.Equal("ok", Goals.Level(2879, 3600));
        Assert.Equal("warn", Goals.Level(2880, 3600));  // 80 %
        Assert.Equal("warn", Goals.Level(3600, 3600));  // genau erreicht: noch nicht überschritten
        Assert.Equal("over", Goals.Level(3601, 3600));
        Assert.Null(Goals.Threshold(2879, 3600));
        Assert.Equal(80, Goals.Threshold(2880, 3600));
        Assert.Equal(100, Goals.Threshold(3601, 3600));
        Assert.Null(Goals.Threshold(9999, 0));
        Assert.Equal(new DateOnly(2026, 11, 30), Goals.WeekStart(new DateOnly(2026, 12, 6)));
        Assert.Equal(new DateOnly(2026, 12, 7), Goals.WeekStart(new DateOnly(2026, 12, 7)));
    }

    [Fact]
    public void Gespeicherte_werte_lesen()
    {
        Assert.Equal(3600, Goals.Seconds(JsonValue.Create(3600)));
        Assert.Equal(3600, Goals.Seconds(JsonNode.Parse("3600")));
        Assert.Null(Goals.Seconds(JsonValue.Create(0)));
        Assert.Null(Goals.Seconds(JsonValue.Create(-5)));
        Assert.Null(Goals.Seconds(JsonValue.Create(Goals.MaxSeconds + 1)));
        Assert.Null(Goals.Seconds(JsonValue.Create("3600")));
        Assert.Null(Goals.Seconds(JsonNode.Parse("36.5")));
        Assert.Null(Goals.Seconds(JsonValue.Create(true)));
        Assert.Null(Goals.Seconds(null));
    }

    [Fact]
    public void Wochengrenze()
    {
        long a = Game("steam:1");
        Add(a, Ts(2026, 11, 29, 20), Ts(2026, 11, 29, 22));   // Sonntag davor: zählt nicht
        Add(a, Ts(2026, 11, 30, 0), Ts(2026, 11, 30, 1));     // Montag 0 Uhr: zählt
        Add(a, Ts(2026, 12, 1, 18), Ts(2026, 12, 1, 19, 30));
        Assert.Equal(3600 + 5400, Week(a));
    }

    [Fact]
    public void Sitzung_von_sonntag_auf_montag()
    {
        long a = Game("steam:1");
        Add(a, Ts(2026, 11, 29, 23), Ts(2026, 11, 30, 1, 30));  // nur ab Mitternacht in dieser Woche
        Assert.Equal(5400, Week(a));
        // eine Woche später gehört derselbe Abend zur Vorwoche: in der neuen Woche nichts davon
        Assert.Equal(0, Goals.WeekSeconds(Db, Ts(2026, 12, 7, 12), Berlin).PerGame.GetValueOrDefault(a));
    }

    [Fact]
    public void Laufende_sitzung_zaehlt_mit()
    {
        long a = Game("steam:1");
        long sid = Db.StartSession(a, Now - 1800);
        Db.TouchSessions([sid], Now - 600);  // letzter Heartbeat vor 10 min – gezählt wird bis jetzt
        Assert.Equal(1800, Week(a));
        Db.StartSession(Game("steam:2"), Ts(2026, 11, 25, 12));  // läuft seit letzter Woche (ohne Heartbeat)
        Assert.Equal(2 * 86400 + 12 * 3600, Week(Db.GameByKey("steam:2")!.Id));
    }

    [Fact]
    public void Sommerzeit_woche()
    {
        long a = Game("steam:1");
        Add(a, Ts(2026, 3, 28, 23), Ts(2026, 3, 29, 5));  // Sa 23 bis So 5 Uhr: 5 echte Stunden
        Assert.Equal(5 * 3600, Goals.WeekSeconds(Db, Ts(2026, 3, 29, 12), Berlin).PerGame[a]);
        Add(a, Ts(2026, 3, 29, 23), Ts(2026, 3, 30, 2));  // So 23 bis Mo 2 Uhr: 2 h in der neuen Woche
        Assert.Equal(2 * 3600, Goals.WeekSeconds(Db, Ts(2026, 3, 30, 12), Berlin).PerGame[a]);
    }

    [Fact]
    public void Wochenstand_mit_limits_und_zielen()
    {
        long a = Game("steam:1", "Alpha"), b = Game("steam:2", "Beta"), c = Game("steam:3", "Gamma"), x = Game("steam:4", "Weg");
        Assert.False(Goals.WeeklyGoals(Db, Now, Berlin)["active"]!.GetValue<bool>());  // ohne Einstellung: nichts
        Add(a, Ts(2026, 11, 30, 18), Ts(2026, 11, 30, 21));  // 3 h
        Add(b, Ts(2026, 12, 1, 18), Ts(2026, 12, 1, 19));     // 1 h
        Add(x, Ts(2026, 12, 1, 10), Ts(2026, 12, 1, 15));     // ausgeschlossen: zählt nirgends
        Db.SetIgnored(x, true);
        Db.SetGoals(x, 3600, null);
        Db.SetSetting(Goals.TotalLimitSetting, 5 * 3600);
        Db.SetGoals(a, 2 * 3600, null);
        Db.SetGoals(b, null, 3600);
        Db.SetGoals(c, 3600, 7200);
        var w = Goals.WeeklyGoals(Db, Now, Berlin);
        Assert.True(w["active"]!.GetValue<bool>());
        Assert.Equal("2026-11-30", w["week"]!.GetValue<string>());
        Assert.Equal("2026-12-06", w["end"]!.GetValue<string>());
        Assert.Equal(4 * 3600, N(w["total"]!["seconds"]));
        Assert.Equal(5 * 3600, N(w["total"]!["limit"]));
        Assert.Equal("warn", w["total"]!["level"]!.GetValue<string>());
        var games = w["games"]!.AsArray().ToDictionary(g => g!["name"]!.GetValue<string>());
        Assert.Equal(["Alpha", "Beta", "Gamma"], w["games"]!.AsArray().Select(g => g!["name"]!.GetValue<string>()));
        Assert.Equal("over", games["Alpha"]!["level"]!.GetValue<string>());
        Assert.Null(games["Alpha"]!["goal_done"]);
        Assert.True(games["Beta"]!["goal_done"]!.GetValue<bool>());
        Assert.Null(games["Beta"]!["level"]);
        Assert.Equal("ok", games["Gamma"]!["level"]!.GetValue<string>());
        Assert.False(games["Gamma"]!["goal_done"]!.GetValue<bool>());
    }

    // ------------------------------------------------------------ Tray-Hinweise
    private static Goals.LimitItem Total(double sec, long limit = 10 * 3600) => new("total", null, sec, limit);

    [Fact]
    public void Hinweis_einmal_pro_woche_und_schwelle()
    {
        var (n, st) = Goals.CheckAlerts([Total(7 * 3600)], "2026-11-30", null);
        Assert.Empty(n);  // unter 80 %
        (n, st) = Goals.CheckAlerts([Total(8 * 3600)], "2026-11-30", st);
        Assert.Equal(["Diese Woche schon 8 h gespielt – das sind 80 % deines Wochenlimits von 10 h."], n);
        for (int tick = 0; tick < 5; tick++)  // nicht nach jedem Tick
        {
            (n, st) = Goals.CheckAlerts([Total(8 * 3600 + tick * 30)], "2026-11-30", st);
            Assert.Empty(n);
        }
        (n, st) = Goals.CheckAlerts([Total(10 * 3600 + 60)], "2026-11-30", st);
        Assert.Equal(["Wochenlimit überschritten: diese Woche 10 h 1 min gespielt (Limit 10 h)."], n);
        (n, st) = Goals.CheckAlerts([Total(12 * 3600)], "2026-11-30", st);
        Assert.Empty(n);
        // neue Woche: alles von vorn
        (n, st) = Goals.CheckAlerts([Total(9 * 3600)], "2026-12-07", st);
        Assert.Single(n);
        Assert.Equal("2026-12-07", st["week"]!.GetValue<string>());
    }

    [Fact]
    public void Schon_ueberschritten_nur_ein_hinweis()
    {
        var (n, st) = Goals.CheckAlerts([Total(11 * 3600)], "2026-11-30", null);
        Assert.Single(n);
        Assert.StartsWith("Wochenlimit überschritten", n[0]);
        Assert.Equal(["total:36000:100", "total:36000:80"], st["done"]!.AsArray().Select(x => x!.GetValue<string>()));
        (n, _) = Goals.CheckAlerts([Total(11 * 3600)], "2026-11-30", st);
        Assert.Empty(n);
    }

    [Fact]
    public void Geaendertes_limit_und_mehrere_limits()
    {
        var game = new Goals.LimitItem("game:7", "Hades II", 2.5 * 3600, 3 * 3600);
        var (n, st) = Goals.CheckAlerts([Total(9 * 3600), game], "2026-11-30", null);
        Assert.Equal(2, n.Count);
        Assert.Equal("„Hades II“: diese Woche schon 2 h 30 min – 80 % des Wochenlimits von 3 h.", n[1]);
        (n, st) = Goals.CheckAlerts([Total(9 * 3600, 8 * 3600), game], "2026-11-30", st);  // Limit gesenkt: neues Limit
        Assert.Equal(["Wochenlimit überschritten: diese Woche 9 h gespielt (Limit 8 h)."], n);
        (n, _) = Goals.CheckAlerts([Total(9 * 3600, 8 * 3600), game with { Seconds = 4 * 3600 }], "2026-11-30", st);
        Assert.Equal(["„Hades II“: Wochenlimit von 3 h überschritten (4 h diese Woche)."], n);
    }

    [Fact]
    public void Kaputter_stand_gilt_als_leer()
    {
        foreach (var bad in new[] { "[]", "\"x\"", "{\"week\": 5}", "{\"week\": \"2026-11-30\", \"done\": \"x\"}",
                                    "{\"week\": \"2026-11-30\", \"done\": [1, 2]}" })
        {
            var (n, _) = Goals.CheckAlerts([Total(9 * 3600)], "2026-11-30", JsonNode.Parse(bad));
            Assert.Single(n);
        }
    }

    [Fact]
    public void Tray_standard_aus_und_gemerkt_ueber_neustart()
    {
        long a = Game("steam:1", "Alpha");
        Add(a, Ts(2026, 11, 30, 10), Ts(2026, 11, 30, 19));  // 9 h
        Db.SetSetting(Goals.TotalLimitSetting, 10 * 3600);
        Assert.Empty(new TrayModel(Db, () => Now, Berlin).Tick().Notes);  // Hinweise sind aus
        Assert.Null(Db.GetSettingJson(Goals.NotifiedSetting));

        Db.SetSetting(Goals.NotifySetting, true);
        var tray = new TrayModel(Db, () => Now, Berlin);
        Assert.Single(tray.Tick().Notes);
        Assert.Empty(tray.Tick().Notes);
        Assert.Empty(new TrayModel(Db, () => Now, Berlin).Tick().Notes);  // Neustart: schon gemeldet
        long sid = Db.StartSession(a, Now - 3 * 3600);  // läuft seit 3 h: jetzt 12 h
        Assert.Single(tray.Tick(Now).Notes);
        Db.EndSession(sid, Now);
        Assert.Empty(tray.Tick(Now + 30).Notes);
    }

    [Fact]
    public void Zusammenfuehren_uebernimmt_fehlende_werte()
    {
        long src = Game("steam:1"), dst = Game("steam:2");
        Db.SetGoals(src, 3600, 7200);
        Db.SetGoals(dst, null, 1800);
        Db.MergeGames(src, dst);
        Assert.Equal(new GameGoals(3600, 1800), Db.GetGoals(dst));
        Assert.Null(Db.GetGoals(src));
        long src2 = Game("steam:3");
        Db.SetGoals(src2, 600, null);
        Db.MergeGames(src2, dst);
        Assert.Equal(new GameGoals(3600, 1800), Db.GetGoals(dst));
        Db.SetGoals(dst, null, null);
        Assert.Empty(Db.AllGoals());
    }

    // -------------------------------------------------------------------- API
    [Fact]
    public void Api_ziele_und_limits()
    {
        using var f = new ServerFixture(demo: false, fill: false);
        long gid = f.Db.GetOrCreateGame("steam:1", "Alpha", "steam", null).Id;
        f.Db.InsertSessions([(gid, L(Ts(2026, 11, 30, 18)), L(Ts(2026, 11, 30, 20)))]);
        var empty = f.Req("/api/goals").Json!;
        Assert.False(empty["active"]!.GetValue<bool>());
        Assert.False(empty["notify"]!.GetValue<bool>());
        var st = f.Req("/api/settings").Json!;
        Assert.Null(st["weekly_limit_total"]);
        Assert.False(st["limit_notify"]!.GetValue<bool>());

        var r = f.Req($"/api/game/{gid}/goals", new { weekly_limit = 3 * 3600 });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Equal(new GameGoals(3 * 3600, null), f.Db.GetGoals(gid));
        f.Req($"/api/game/{gid}/goals", new { weekly_goal = 1800.0 });  // nur das Ziel ändert sich
        Assert.Equal(new GameGoals(3 * 3600, 1800), f.Db.GetGoals(gid));
        var d = f.Req($"/api/game/{gid}").Json!;
        Assert.Equal(3 * 3600, N(d["weekly_limit"]));
        Assert.Equal(1800, N(d["weekly_goal"]));
        Assert.Equal(2 * 3600, N(d["week_seconds"]));
        var g = f.Req("/api/goals").Json!["games"]![0]!;
        Assert.Equal("ok", g["level"]!.GetValue<string>());  // 2 von 3 h
        Assert.True(g["goal_done"]!.GetValue<bool>());

        foreach (object bad in new object[] { new { weekly_limit = true }, new { weekly_limit = -60 }, new { weekly_limit = 30 },
                     new { weekly_limit = Goals.MaxSeconds + 1 }, new { weekly_limit = "3600" }, new { weekly_goal = new[] { 1 } } })
        {
            var b = f.Req($"/api/game/{gid}/goals", bad);
            Assert.Equal(HttpStatusCode.BadRequest, b.Status);
        }
        Assert.Equal(new GameGoals(3 * 3600, 1800), f.Db.GetGoals(gid));
        f.Req($"/api/game/{gid}/goals", new { weekly_limit = 0, weekly_goal = (int?)null });
        Assert.Null(f.Db.GetGoals(gid));
        Assert.Equal(HttpStatusCode.NotFound, f.Req("/api/game/999999/goals", new { weekly_limit = 3600 }).Status);
        Assert.Equal(HttpStatusCode.Forbidden, f.Req($"/api/game/{gid}/goals", new { weekly_limit = 3600 }, api: false).Status);

        // Gesamtlimit und Tray-Hinweis in den Einstellungen
        st = f.Req("/api/settings", new { weekly_limit_total = 15 * 3600, limit_notify = true }).Json!;
        Assert.Equal(15 * 3600, N(st["weekly_limit_total"]));
        Assert.True(st["limit_notify"]!.GetValue<bool>());
        var w = f.Req("/api/goals").Json!;
        Assert.Equal("ok", w["total"]!["level"]!.GetValue<string>());
        Assert.True(w["notify"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.BadRequest, f.Req("/api/settings", new { weekly_limit_total = 10 }).Status);
        Assert.Equal(15 * 3600, N(f.Req("/api/settings").Json!["weekly_limit_total"]));
        Assert.Null(f.Req("/api/settings", new { weekly_limit_total = 0 }).Json!["weekly_limit_total"]);
        Assert.False(f.Req("/api/goals").Json!["active"]!.GetValue<bool>());
    }
}
