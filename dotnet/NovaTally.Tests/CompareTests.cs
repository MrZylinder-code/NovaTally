using System.Net;
using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Data;

namespace NovaTally.Tests;

/// <summary>2.2: Zwei Zeiträume vergleichen (<see cref="Stats.Compare"/>, <c>/api/compare</c>). Lokale Zeit: Berlin.</summary>
public sealed class CompareTests : IDisposable
{
    private readonly TempDb _t = new();

    public void Dispose() => _t.Dispose();

    private Database Db => _t.Db;

    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    private long Game(string name) => Db.GetOrCreateGame("folder:" + name, name, "folder").Id;

    private void Play(long game, double start, double end) => Db.AddSession(game, start, end);

    private JsonObject Cmp(DateOnly aFrom, DateOnly aTo, DateOnly bFrom, DateOnly bTo, double? now = null) =>
        Stats.Compare(Db, aFrom, aTo, bFrom, bTo, now ?? T.Ts(2026, 12, 31, 12), T.Berlin);

    private static long L(JsonNode? n) => (long)T.D(n);

    [Fact]
    public void Grenzen_sind_lokale_kalendertage_einschliesslich()
    {
        long g = Game("Eins");
        Play(g, T.Ts(2026, 11, 30, 0, 0), T.Ts(2026, 11, 30, 1, 0));    // Mo, erster Tag von A
        Play(g, T.Ts(2026, 12, 6, 22, 0), T.Ts(2026, 12, 6, 23, 59));   // So, letzter Tag von A
        Play(g, T.Ts(2026, 12, 7, 0, 0), T.Ts(2026, 12, 7, 2, 0));      // Mo danach: weder A noch B
        Play(g, T.Ts(2026, 11, 29, 20, 0), T.Ts(2026, 11, 29, 21, 30)); // So davor: letzter Tag von B
        var r = Cmp(D(2026, 11, 30), D(2026, 12, 6), D(2026, 11, 23), D(2026, 11, 29));
        Assert.Equal((3600L + 119 * 60, 2L, 2L, 7L), (L(r["a"]!["total"]), L(r["a"]!["sessions"]), L(r["a"]!["play_days"]), L(r["a"]!["days"])));
        Assert.Equal((90 * 60L, 1L, 1L), (L(r["b"]!["total"]), L(r["b"]!["sessions"]), L(r["b"]!["play_days"])));
        Assert.Equal(("2026-11-30", "2026-12-06"), (r["a"]!["from"]!.GetValue<string>(), r["a"]!["to"]!.GetValue<string>()));
        Assert.Equal(179 * 60 - 90 * 60L, L(r["diff"]!["total"]));
        Assert.Equal(98.9, T.D(r["diff"]!["pct"]));  // 179 statt 90 Minuten
        Assert.Equal(179 * 60L / 2, L(r["a"]!["per_play_day"]));
    }

    [Fact]
    public void Sitzung_ueber_mitternacht_und_zeitraumgrenze_zaehlt_anteilig()
    {
        long g = Game("Nacht");
        Play(g, T.Ts(2026, 11, 29, 23, 0), T.Ts(2026, 11, 30, 1, 30));  // So 23:00 bis Mo 1:30
        var r = Cmp(D(2026, 11, 30), D(2026, 12, 6), D(2026, 11, 23), D(2026, 11, 29));
        Assert.Equal((90 * 60L, 1L, 1L), (L(r["a"]!["total"]), L(r["a"]!["sessions"]), L(r["a"]!["play_days"])));
        Assert.Equal((3600L, 1L, 1L), (L(r["b"]!["total"]), L(r["b"]!["sessions"]), L(r["b"]!["play_days"])));
        var game = r["games"]!.AsArray().Single()!;
        Assert.Equal((90 * 60L, 3600L, 30 * 60L, 50.0), (L(game["a"]), L(game["b"]), L(game["diff"]), T.D(game["pct"])));
        // Ein Zeitraum über beide Tage zählt die ganze Sitzung (einmal)
        var whole = Cmp(D(2026, 11, 29), D(2026, 11, 30), D(2026, 1, 1), D(2026, 1, 1));
        Assert.Equal((150 * 60L, 1L, 2L), (L(whole["a"]!["total"]), L(whole["a"]!["sessions"]), L(whole["a"]!["play_days"])));
    }

    [Fact]
    public void Sommerzeit()
    {
        long g = Game("Sommerzeit");
        // Beginn: In der Nacht auf So, 29.03.2026, fehlt eine Stunde (2:00 → 3:00) – der Tag hat 23 Stunden
        Play(g, T.Ts(2026, 3, 28, 23, 0), T.Ts(2026, 3, 29, 4, 0));  // echt 4 Stunden
        var spring = Cmp(D(2026, 3, 29), D(2026, 3, 29), D(2026, 3, 28), D(2026, 3, 28));
        Assert.Equal((3 * 3600L, 3600L), (L(spring["a"]!["total"]), L(spring["b"]!["total"])));
        // Ende: Die Nacht auf So, 25.10.2026, hat eine Stunde mehr – ein ganzer Tag sind 25 Stunden
        Play(g, T.Ts(2026, 10, 25, 0, 0), T.Ts(2026, 10, 26, 0, 0));
        var fall = Cmp(D(2026, 10, 25), D(2026, 10, 25), D(2026, 10, 24), D(2026, 10, 24));
        Assert.Equal((25 * 3600L, 0L, 1L), (L(fall["a"]!["total"]), L(fall["b"]!["total"]), L(fall["a"]!["play_days"])));
        Assert.Null(fall["diff"]!["pct"]);
    }

    [Fact]
    public void Leere_zeitraeume()
    {
        var r = Cmp(D(2026, 12, 1), D(2026, 12, 31), D(2026, 11, 1), D(2026, 11, 30));
        foreach (var p in new[] { r["a"]!, r["b"]! })
            Assert.Equal((0L, 0L, 0L, 0L, 0L, 0), (L(p["total"]), L(p["sessions"]), L(p["play_days"]), L(p["per_play_day"]),
                                                   L(p["games"]), p["top"]!.AsArray().Count));
        Assert.Equal(0L, L(r["diff"]!["total"]));
        Assert.Null(r["diff"]!["pct"]);
        Assert.Empty(r["games"]!.AsArray());
        Assert.Throws<ArgumentException>(() => Cmp(D(2026, 12, 2), D(2026, 12, 1), D(2026, 11, 1), D(2026, 11, 30)));
    }

    [Fact]
    public void Laufende_sitzung_zaehlt_bis_jetzt()
    {
        long g = Game("Läuft");
        double now = T.Ts(2026, 12, 2, 20, 0);
        long sid = Db.StartSession(g, T.Ts(2026, 12, 2, 19, 0));
        Db.TouchSessions([sid], T.Ts(2026, 12, 2, 19, 50));  // letzter Heartbeat vor 10 Minuten
        var r = Cmp(D(2026, 11, 30), D(2026, 12, 2), D(2026, 11, 23), D(2026, 11, 25), now);
        Assert.Equal((3600L, 1L), (L(r["a"]!["total"]), L(r["a"]!["sessions"])));
        Assert.Equal(3600L, L(r["a"]!["top"]![0]!["seconds"]));
    }

    [Fact]
    public void Top_spiele_beider_zeitraeume_und_ausgeschlossene()
    {
        long a = Game("Alpha"), b = Game("Beta"), c = Game("Gamma"), x = Game("Ausgeschlossen");
        Play(a, T.Ts(2026, 12, 1, 18), T.Ts(2026, 12, 1, 21));   // A: 3 h
        Play(b, T.Ts(2026, 12, 2, 18), T.Ts(2026, 12, 2, 19));   // A: 1 h
        Play(b, T.Ts(2026, 11, 24, 18), T.Ts(2026, 11, 24, 22)); // B: 4 h
        Play(c, T.Ts(2026, 11, 25, 18), T.Ts(2026, 11, 25, 18, 30));  // B: 30 min
        Play(x, T.Ts(2026, 12, 1, 10), T.Ts(2026, 12, 1, 16));
        Db.SetIgnored(x, true);
        var r = Cmp(D(2026, 11, 30), D(2026, 12, 6), D(2026, 11, 23), D(2026, 11, 29));
        Assert.Equal(["Alpha", "Beta"], r["a"]!["top"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()));
        Assert.Equal(["Beta", "Gamma"], r["b"]!["top"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()));
        var games = r["games"]!.AsArray().Select(t => (t!["name"]!.GetValue<string>(), L(t["a"]), L(t["b"]), L(t["diff"]))).ToList();
        Assert.Equal([("Beta", 3600L, 4 * 3600L, -3 * 3600L), ("Alpha", 3 * 3600L, 0L, 3 * 3600L), ("Gamma", 0L, 1800L, -1800L)], games);
        Assert.Null(r["games"]![1]!["pct"]);  // vorher nicht gespielt
        Assert.Equal(-75.0, T.D(r["games"]![0]!["pct"]));
        Assert.Equal((4 * 3600L, 2L, 2L), (L(r["a"]!["total"]), L(r["a"]!["games"]), L(r["a"]!["play_days"])));
        Assert.Equal(-11.1, T.D(r["diff"]!["pct"]));  // 4 statt 4,5 Stunden
    }

    [Fact]
    public void Kurze_tage_zaehlen_nicht_als_spieltag()
    {
        long g = Game("Kurz");
        Play(g, T.Ts(2026, 12, 1, 23, 59) + 30, T.Ts(2026, 12, 2, 1, 0));  // 30 s am 1.12.
        var r = Cmp(D(2026, 12, 1), D(2026, 12, 2), D(2026, 11, 1), D(2026, 11, 1));
        Assert.Equal((1L, 1L), (L(r["a"]!["play_days"]), L(r["a"]!["sessions"])));
    }
}

/// <summary>Route <c>/api/compare</c>.</summary>
public sealed class CompareApiTests : IDisposable
{
    private readonly ServerFixture _f = new();  // Demo-Daten, „jetzt“ = 02.12.2026 12:00

    public void Dispose() => _f.Dispose();

    [Fact]
    public void Vergleich_der_demo_wochen()
    {
        var r = _f.Req("/api/compare?a_from=2026-11-30&a_to=2026-12-02&b_from=2026-11-23&b_to=2026-11-25");
        Assert.Equal(HttpStatusCode.OK, r.Status);
        var j = r.Json!;
        Assert.Equal(3, j["a"]!["days"]!.GetValue<int>());
        Assert.True(j["a"]!["total"]!.GetValue<long>() > 0);  // u. a. die laufende Demo-Sitzung (Hades II, 47 Minuten)
        Assert.Contains(j["a"]!["top"]!.AsArray(), g => g!["name"]!.GetValue<string>() == "Hades II");
        Assert.Equal(j["a"]!["total"]!.GetValue<long>() - j["b"]!["total"]!.GetValue<long>(), j["diff"]!["total"]!.GetValue<long>());
        // dieselben Zahlen wie Stats.Compare direkt
        var direct = Stats.Compare(_f.Db, new(2026, 11, 30), new(2026, 12, 2), new(2026, 11, 23), new(2026, 11, 25), ServerFixture.Now, T.Berlin);
        Assert.Equal(direct.ToJsonString(), j.ToJsonString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("?a_from=2026-11-30&a_to=2026-12-06&b_from=2026-11-23")]
    [InlineData("?a_from=2026-11-30&a_to=2026-12-06&b_from=2026-11-23&b_to=2026-11-3")]
    [InlineData("?a_from=2026-11-30&a_to=2026-12-06&b_from=2026-11-23&b_to=2026-02-30")]
    [InlineData("?a_from=30.11.2026&a_to=2026-12-06&b_from=2026-11-23&b_to=2026-11-29")]
    [InlineData("?a_from=2026-12-07&a_to=2026-12-06&b_from=2026-11-23&b_to=2026-11-29")]
    [InlineData("?a_from=2026-11-30&a_to=2026-12-06&b_from=2026-11-29&b_to=2026-11-23")]
    [InlineData("?a_from=1999-12-31&a_to=2026-12-06&b_from=2026-11-23&b_to=2026-11-29")]
    [InlineData("?a_from=2026-11-30&a_to=2026-12-06&a_to=2026-12-07&b_from=2026-11-23&b_to=2026-11-29")]
    [InlineData("?a_from=%EF%BC%92026-11-30&a_to=2026-12-06&b_from=2026-11-23&b_to=2026-11-29")]
    [InlineData("?a_from=2026-11-30T00:00&a_to=2026-12-06&b_from=2026-11-23&b_to=2026-11-29")]
    public void Ungueltige_parameter(string query)
    {
        var r = _f.Req("/api/compare" + query);
        Assert.Equal(HttpStatusCode.BadRequest, r.Status);
        Assert.False(string.IsNullOrEmpty(r.Json!["error"]!.GetValue<string>()));
    }

    [Fact]
    public void Ohne_pflicht_header_verboten()
    {
        Assert.Equal(HttpStatusCode.Forbidden,
                     _f.Req("/api/compare?a_from=2026-11-30&a_to=2026-12-06&b_from=2026-11-23&b_to=2026-11-29", api: false).Status);
    }
}
