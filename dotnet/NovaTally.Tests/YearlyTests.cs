using System.Net;
using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Data;
using static NovaTally.Tests.T;

namespace NovaTally.Tests;

/// <summary>Jahresrückblick: Statistik (lokale Zeit, Berlin), „fällig/gesehen“ und API.</summary>
public sealed class YearlyTests : IDisposable
{
    private readonly TempDb _t = new("y.db");
    private Database Db => _t.Db;

    public void Dispose() => _t.Dispose();

    private static long N(JsonNode? n) => long.Parse(n!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

    private long Game(string key, string name = "Spiel") => Db.GetOrCreateGame(key, name, "steam", null).Id;

    private void Add(long gid, double start, double end) => Db.InsertSessions([(gid, L(start), L(end))]);

    private static readonly double Later = Ts(2027, 6, 1, 12);  // „jetzt“ weit nach den Testdaten

    [Fact]
    public void Jahresgrenze_trennt_die_jahre()
    {
        long a = Game("steam:1", "A");
        Add(a, Ts(2025, 12, 31, 20), Ts(2025, 12, 31, 22));  // 2 h im alten Jahr
        Add(a, Ts(2026, 1, 1, 10), Ts(2026, 1, 1, 11));      // 1 h im neuen
        var y25 = Stats.YearlyReview(Db, 2025, Later, Berlin);
        var y26 = Stats.YearlyReview(Db, 2026, Later, Berlin);
        Assert.Equal(7200, N(y25["total"]));
        Assert.Equal(3600, N(y26["total"]));
        Assert.Equal(7200, N(y26["previous"]));
        Assert.Equal(1, N(y25["sessions"]));
        Assert.Equal(1, N(y26["sessions"]));
        Assert.Equal(7200, N(y25["months"]![11]!["seconds"]));
        Assert.Equal(3600, N(y26["months"]![0]!["seconds"]));
        Assert.Equal("2026-01-01", y26["months"]![0]!["start"]!.GetValue<string>());
    }

    [Fact]
    public void Sitzung_ueber_silvester_wird_aufgeteilt()
    {
        long a = Game("steam:1", "A");
        Add(a, Ts(2025, 12, 31, 23), Ts(2026, 1, 1, 2));
        var y25 = Stats.YearlyReview(Db, 2025, Later, Berlin);
        var y26 = Stats.YearlyReview(Db, 2026, Later, Berlin);
        Assert.Equal(3600, N(y25["total"]));
        Assert.Equal(7200, N(y26["total"]));
        // längste Sitzung: zählt ganz zum Jahr, in dem sie begann
        Assert.Equal(3 * 3600, N(y25["longest_session"]!["seconds"]));
        Assert.Null(y26["longest_session"]);
        Assert.Equal(0, N(y26["sessions"]));
        // neu entdeckt im alten Jahr, nicht im neuen
        Assert.Single(y25["discovered"]!.AsArray());
        Assert.Empty(y26["discovered"]!.AsArray());
        Assert.Equal(1, N(y25["active_days"]));
        Assert.Equal(1, N(y26["active_days"]));
    }

    [Fact]
    public void Leeres_jahr()
    {
        long a = Game("steam:1");
        Add(a, Ts(2024, 5, 1, 10), Ts(2024, 5, 1, 11));
        var y = Stats.YearlyReview(Db, 2026, Later, Berlin);
        Assert.Equal(0, N(y["total"]));
        Assert.Null(y["previous"]);
        Assert.Empty(y["top"]!.AsArray());
        Assert.Empty(y["discovered"]!.AsArray());
        Assert.Null(y["longest_session"]);
        Assert.Null(y["best_month"]);
        Assert.Null(y["best_weekday"]);
        Assert.Equal(0, N(y["longest_streak"]));
        Assert.Equal(12, y["months"]!.AsArray().Count);
        Assert.All(y["months"]!.AsArray(), m => Assert.Null(m!["top"]));
        Assert.Equal(365, N(y["days"]));
        Assert.Equal(366, N(Stats.YearlyReview(Db, 2028, Later, Berlin)["days"]));
        // ganz ohne Daten
        using var empty = new TempDb("leer.db");
        Assert.Equal(0, N(Stats.YearlyReview(empty.Db, 2026, Later, Berlin)["total"]));
    }

    [Fact]
    public void Vorjahresvergleich()
    {
        long a = Game("steam:1");
        Add(a, Ts(2025, 3, 1, 10), Ts(2025, 3, 1, 15));  // 5 h
        Add(a, Ts(2026, 3, 1, 10), Ts(2026, 3, 1, 12));  // 2 h
        var y = Stats.YearlyReview(Db, 2026, Later, Berlin);
        Assert.Equal(7200, N(y["total"]));
        Assert.Equal(5 * 3600, N(y["previous"]));
        // das Jahr davor hatte selbst kein Vorjahr
        Assert.Null(Stats.YearlyReview(Db, 2025, Later, Berlin)["previous"]);
    }

    [Fact]
    public void Serie_ueber_monatsgrenze()
    {
        long a = Game("steam:1");
        foreach (var (m, d) in new[] { (1, 30), (1, 31), (2, 1), (2, 2), (2, 4), (2, 5) })
            Add(a, Ts(2026, m, d, 20), Ts(2026, m, d, 21));
        Add(a, Ts(2026, 3, 10, 20), Ts(2026, 3, 10, 20, 0) + 30);  // 30 s: kein Spieltag
        var y = Stats.YearlyReview(Db, 2026, Later, Berlin);
        Assert.Equal(4, N(y["longest_streak"]));
        Assert.Equal(6, N(y["active_days"]));
        Assert.Equal(0, Stats.LongestRun([]));
    }

    [Fact]
    public void Serie_zaehlt_nur_tage_im_jahr()
    {
        long a = Game("steam:1");
        foreach (var d in new[] { 29, 30, 31 })
            Add(a, Ts(2025, 12, d, 20), Ts(2025, 12, d, 21));
        Add(a, Ts(2026, 1, 1, 20), Ts(2026, 1, 1, 21));
        Assert.Equal(1, N(Stats.YearlyReview(Db, 2026, Later, Berlin)["longest_streak"]));
        Assert.Equal(3, N(Stats.YearlyReview(Db, 2025, Later, Berlin)["longest_streak"]));
    }

    /// <summary>Sommerzeitbeginn 29.03.2026 (Tag mit 23 h) und -ende 25.10.2026 (25 h): echte Sekunden zählen.</summary>
    [Fact]
    public void Sommerzeit()
    {
        long a = Game("steam:1");
        Add(a, Ts(2026, 3, 28, 23), Ts(2026, 3, 29, 5));     // 23 bis 5 Uhr: 5 echte Stunden
        Add(a, Ts(2026, 10, 24, 23), Ts(2026, 10, 25, 5));   // 23 bis 5 Uhr: 7 echte Stunden
        var y = Stats.YearlyReview(Db, 2026, Later, Berlin);
        Assert.Equal(12 * 3600, N(y["total"]));
        Assert.Equal(5 * 3600, N(y["months"]![2]!["seconds"]));
        Assert.Equal(7 * 3600, N(y["months"]![9]!["seconds"]));
        Assert.Equal(9, N(y["best_month"]));  // Oktober
        // Wochentage: Sa 28.03. 1 h + Sa 24.10. 1 h; So 29.03. 4 h + So 25.10. 6 h
        var wd = y["weekdays"]!.AsArray().Select(N).ToList();
        Assert.Equal(2 * 3600, wd[5]);
        Assert.Equal(10 * 3600, wd[6]);
        Assert.Equal(6, N(y["best_weekday"]));
        Assert.Equal(7 * 3600, N(y["longest_session"]!["seconds"]));
    }

    [Fact]
    public void Bestenliste_monate_und_neu_entdeckt()
    {
        long a = Game("steam:1", "Alt"), b = Game("steam:2", "Neu"), c = Game("steam:3", "Klein");
        Add(a, Ts(2025, 6, 1, 10), Ts(2025, 6, 1, 11));     // „Alt“ schon im Vorjahr gespielt
        Add(a, Ts(2026, 2, 1, 10), Ts(2026, 2, 1, 14));     // 4 h
        Add(b, Ts(2026, 2, 2, 10), Ts(2026, 2, 2, 11));     // 1 h im Februar
        Add(b, Ts(2026, 7, 1, 10), Ts(2026, 7, 1, 16));     // 6 h im Juli
        Add(c, Ts(2026, 7, 2, 10), Ts(2026, 7, 2, 10, 30));
        var y = Stats.YearlyReview(Db, 2026, Later, Berlin);
        Assert.Equal(["Neu", "Alt", "Klein"], y["top"]!.AsArray().Select(g => g!["name"]!.GetValue<string>()));
        Assert.Equal(7 * 3600, N(y["top"]![0]!["seconds"]));
        Assert.Equal("Alt", y["months"]![1]!["top"]!["name"]!.GetValue<string>());
        Assert.Equal(4 * 3600, N(y["months"]![1]!["top"]!["seconds"]));
        Assert.Equal("Neu", y["months"]![6]!["top"]!["name"]!.GetValue<string>());
        Assert.Null(y["months"]![0]!["top"]);
        Assert.Equal(["Neu", "Klein"], y["discovered"]!.AsArray().Select(g => g!["name"]!.GetValue<string>()));
        Assert.Equal(L(Ts(2026, 2, 2, 10)), N(y["discovered"]![0]!["first"]));
        Assert.Equal(3, N(y["games"]));
        Assert.Equal(4, N(y["sessions"]));
        Assert.Equal(6, N(y["best_month"]));
    }

    [Fact]
    public void Top_hoechstens_fuenf_und_ausgeschlossene_fehlen()
    {
        for (int i = 1; i <= 7; i++)
            Add(Game($"steam:{i}", $"S{i}"), Ts(2026, 4, i, 10), Ts(2026, 4, i, 10) + i * 600);
        Db.SetIgnored(Db.GameByKey("steam:7")!.Id, true);
        var y = Stats.YearlyReview(Db, 2026, Later, Berlin);
        Assert.Equal(["S6", "S5", "S4", "S3", "S2"], y["top"]!.AsArray().Select(g => g!["name"]!.GetValue<string>()));
        Assert.Equal(6, N(y["games"]));
    }

    [Fact]
    public void Laufende_sitzung_zaehlt_bis_jetzt()
    {
        long a = Game("steam:1");
        double now = Ts(2026, 12, 2, 12);
        Db.StartSession(a, now - 1800);
        var y = Stats.YearlyReview(Db, 2026, now, Berlin);
        Assert.Equal(1800, N(y["total"]));
        Assert.Equal(1800, N(y["longest_session"]!["seconds"]));
    }

    [Fact]
    public void Zeitfenster_und_standardjahr()
    {
        Assert.Equal(2026, Stats.YearlyWindow(new DateOnly(2026, 12, 1)));
        Assert.Equal(2026, Stats.YearlyWindow(new DateOnly(2026, 12, 31)));
        Assert.Equal(2026, Stats.YearlyWindow(new DateOnly(2027, 1, 31)));
        Assert.Null(Stats.YearlyWindow(new DateOnly(2027, 2, 1)));
        Assert.Null(Stats.YearlyWindow(new DateOnly(2026, 11, 30)));
        Assert.Equal(2026, Stats.DefaultYear(new DateOnly(2027, 1, 5), []));
        Assert.Equal(2026, Stats.DefaultYear(new DateOnly(2027, 5, 5), [2026, 2027]));
        Assert.Equal(2027, Stats.DefaultYear(new DateOnly(2027, 5, 5), [2027]));
    }

    [Fact]
    public void Faellig_und_gesehen()
    {
        long a = Game("steam:1");
        Add(a, Ts(2026, 3, 1, 10), Ts(2026, 3, 1, 12));
        var y = Stats.YearlyReview(Db, 2026, Later, Berlin);
        var dec = new DateOnly(2026, 12, 1);
        var jan = new DateOnly(2027, 1, 15);
        Assert.True(Stats.YearlyDue(y, null, dec));
        Assert.True(Stats.YearlyDue(y, null, jan));
        Assert.False(Stats.YearlyDue(y, null, new DateOnly(2026, 11, 30)));   // vor dem Fenster
        Assert.False(Stats.YearlyDue(y, null, new DateOnly(2027, 2, 1)));     // danach
        Assert.False(Stats.YearlyDue(y, null, dec, enabled: false));
        Assert.False(Stats.YearlyDue(y, JsonValue.Create(2026), dec));        // schon gesehen
        Assert.True(Stats.YearlyDue(y, JsonValue.Create(2025), dec));         // Vorjahr gesehen
        Assert.True(Stats.YearlyDue(y, JsonValue.Create("2026"), dec));       // kaputter Wert: wie nie gesehen
        Assert.True(Stats.YearlyDue(y, JsonNode.Parse("2026.5"), dec));
        Assert.False(Stats.YearlyDue(y, JsonNode.Parse("2026"), jan));        // aus der Datenbank gelesen
        var empty = Stats.YearlyReview(Db, 2025, Later, Berlin);
        Assert.False(Stats.YearlyDue(empty, null, new DateOnly(2025, 12, 5)));  // ohne Spielzeit nie
    }

    // -------------------------------------------------------------------- API
    [Fact]
    public void Api_jahresrueckblick()
    {
        using var f = new ServerFixture();  // Demo-Daten, „jetzt“ = 02.12.2026
        var y = f.Req("/api/yearly");
        Assert.Equal(HttpStatusCode.OK, y.Status);
        var j = y.Json!;
        Assert.Equal(2026, N(j["year"]));
        Assert.True(N(j["total"]) > 0);
        Assert.True(j["due"]!.GetValue<bool>());
        Assert.True(j["enabled"]!.GetValue<bool>());
        Assert.Equal(2026, N(j["window"]));
        Assert.Equal([2025L, 2026L], j["years"]!.AsArray().Select(N));
        Assert.Equal(5, j["top"]!.AsArray().Count);
        Assert.Equal(12, j["months"]!.AsArray().Count);
        Assert.NotNull(j["previous"]);

        var y25 = f.Req("/api/yearly?year=2025").Json!;
        Assert.Equal(2025, N(y25["year"]));
        Assert.False(y25["due"]!.GetValue<bool>());  // nicht im Zeitfenster
        foreach (var bad in new[] { "quatsch", "1999", "2027", "20266", "+2026", " 2026" })
            Assert.Equal(HttpStatusCode.BadRequest, f.Req("/api/yearly?year=" + Uri.EscapeDataString(bad)).Status);

        // gesehen: nie zurückdrehen, kaputte Werte → 400
        Assert.Equal(HttpStatusCode.BadRequest, f.Req("/api/yearly/seen", new { year = "2026" }).Status);
        Assert.Equal(HttpStatusCode.BadRequest, f.Req("/api/yearly/seen", new { year = 2030 }).Status);
        Assert.Equal(HttpStatusCode.BadRequest, f.Req("/api/yearly/seen", new { year = true }).Status);
        Assert.Equal(HttpStatusCode.OK, f.Req("/api/yearly/seen", new { year = 2026 }).Status);
        Assert.Equal(2026, N(f.Db.GetSettingJson("last_yearly_seen")));
        Assert.False(f.Req("/api/yearly").Json!["due"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.OK, f.Req("/api/yearly/seen", new { year = 2025 }).Status);
        Assert.Equal(2026, N(f.Db.GetSettingJson("last_yearly_seen")));
        f.Db.SetSetting("last_yearly_seen", (JsonNode?)null);
        Assert.Equal(HttpStatusCode.OK, f.Req("/api/yearly/seen", new { }).Status);  // ohne Jahr: das im Zeitfenster
        Assert.Equal(2026, N(f.Db.GetSettingJson("last_yearly_seen")));

        // abschaltbar
        f.Db.SetSetting("last_yearly_seen", (JsonNode?)null);
        Assert.True(f.Req("/api/settings").Json!["yearly_review"]!.GetValue<bool>());
        Assert.False(f.Req("/api/settings", new { yearly_review = false }).Json!["yearly_review"]!.GetValue<bool>());
        var off = f.Req("/api/yearly").Json!;
        Assert.False(off["due"]!.GetValue<bool>());
        Assert.False(off["enabled"]!.GetValue<bool>());
        Assert.True(N(off["total"]) > 0);  // aufrufbar bleibt er
    }
}
