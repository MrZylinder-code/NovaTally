using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Data;

namespace NovaTally.Tests;

/// <summary>2.2: Kaufpreis pro Spiel und Kosten pro Stunde.</summary>
public sealed class PriceTests : IDisposable
{
    private readonly TempDb _t = new();

    public void Dispose() => _t.Dispose();

    private Database Db => _t.Db;

    [Fact]
    public void Setzen_aendern_loeschen()
    {
        var g = Db.GetOrCreateGame("steam:1", "Eins", "steam");
        Assert.Null(Db.GetPrice(g.Id));
        Db.SetPrice(g.Id, 5999, 100);
        Assert.Equal(5999, Db.GetPrice(g.Id));
        Db.SetPrice(g.Id, 0, 200);  // geschenkt
        Assert.Equal(0, Db.GetPrice(g.Id));
        Assert.Equal(new Dictionary<long, long> { [g.Id] = 0 }, Db.AllPrices());
        Db.SetPrice(g.Id, null, 300);
        Assert.Null(Db.GetPrice(g.Id));
        Assert.Throws<ArgumentOutOfRangeException>(() => Db.SetPrice(g.Id, -1, 0));
        Db.SetPrice(g.Id, 100, 0);
        Db.Execute("DELETE FROM games WHERE id=?", g.Id);  // Spiel weg: Preis weg
        Assert.Empty(Db.AllPrices());
    }

    [Theory]
    [InlineData(null, 36000.0, null)]
    [InlineData(0L, 0.0, 0.0)]            // kostenlos: auch ohne Spielzeit 0 €
    [InlineData(5999L, 3599.0, null)]     // unter 1 Stunde: kein Wert
    [InlineData(5999L, 3600.0, 59.99)]
    [InlineData(6000L, 30 * 3600.0, 2.0)]
    [InlineData(1000L, 3 * 3600.0, 3.33)]
    [InlineData(2000L, 3 * 3600.0, 6.67)]
    [InlineData(1L, 100 * 3600.0, 0.0)]   // weniger als ein halber Cent
    public void Rechnung(long? cents, double seconds, double? expected)
    {
        Assert.Equal(expected, Prices.PerHour(cents, seconds));
    }

    [Fact]
    public void Zusammenfuehren_preis_des_ziels_sonst_der_quelle()
    {
        var a = Db.GetOrCreateGame("folder:a", "A", "folder");
        var b = Db.GetOrCreateGame("folder:b", "B", "folder");
        var c = Db.GetOrCreateGame("folder:c", "C", "folder");
        Db.SetPrice(a.Id, 1000, 0);
        Db.SetPrice(b.Id, 2000, 0);
        Db.MergeGames(a.Id, b.Id);  // Ziel hat einen Preis: bleibt
        Assert.Equal((2000L, (long?)null), (Db.GetPrice(b.Id)!.Value, Db.GetPrice(a.Id)));
        Db.MergeGames(b.Id, c.Id);  // Ziel ohne Preis: übernimmt den der Quelle
        Assert.Equal(2000, Db.GetPrice(c.Id));
        Assert.Single(Db.AllPrices());
    }

    [Fact]
    public void Preis_an_einem_von_2_1_zusammengefuehrten_spiel_wandert_beim_oeffnen()
    {
        var a = Db.GetOrCreateGame("folder:a", "A", "folder");
        var b = Db.GetOrCreateGame("folder:b", "B", "folder");
        Db.SetPrice(a.Id, 1500, 0);
        Db.Execute("UPDATE games SET merged_into=? WHERE id=?", b.Id, a.Id);  // so führt 2.1 zusammen
        var path = Db.Path;
        Db.Close();
        using var again = new Database(path);
        Assert.Equal(new Dictionary<long, long> { [b.Id] = 1500 }, again.AllPrices());
    }

    [Fact]
    public void Spieleliste_und_spielseite_rechnen_mit_der_zeit_von_vorher()
    {
        double now = T.Ts(2026, 12, 2, 12);
        var g = Db.GetOrCreateGame("steam:1", "Eins", "steam", "1");
        Db.AddSession(g.Id, now - 7200, now - 3600);  // 1 Stunde in NovaTally
        Db.ImportPriorTimes("steam", new Dictionary<string, long> { ["steam:1"] = 4 * 3600 }, now);  // 3 h vorher
        Db.SetPrice(g.Id, 2000, now);
        var item = Stats.GamesList(Db, now).Single()!;
        Assert.Equal((20L, 5.0, 4 * 3600L), (item["price"]!.GetValue<long>(), T.D(item["price_per_hour"]),
                                             item["price_seconds"]!.GetValue<long>()));
        var detail = Stats.GameDetail(Db, g.Id, now, T.Berlin)!;
        Assert.Equal((5.0, 4 * 3600L), (T.D(detail["price_per_hour"]), detail["price_seconds"]!.GetValue<long>()));
        Db.SetPrice(g.Id, 1999, now);
        Assert.Equal(19.99, T.D(Stats.GameDetail(Db, g.Id, now, T.Berlin)!["price"]));
        var other = Db.GetOrCreateGame("steam:2", "Zwei", "steam", "2");
        var list = Stats.GamesList(Db, now);
        var two = list.Single(x => x!["id"]!.GetValue<long>() == other.Id)!;
        Assert.Null(two["price"]);
        Assert.Null(two["price_per_hour"]);
    }
}

/// <summary>Route <c>/api/game/&lt;id&gt;/price</c>.</summary>
public sealed class PriceApiTests : IDisposable
{
    private readonly ServerFixture _f = new();

    public void Dispose() => _f.Dispose();

    private static string Err(ServerFixture.Response r) => r.Json!["error"]!.GetValue<string>();

    private long Game(string key) => _f.Db.GameByKey(key)!.Id;

    [Fact]
    public void Setzen_und_entfernen()
    {
        long id = Game("steam:1245620");  // ELDEN RING, viele Stunden
        var r = _f.Req($"/api/game/{id}/price", new { price = 59.99 });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Equal(59.99, T.D(r.Json!["price"]));
        Assert.Equal(5999, _f.Db.GetPrice(id));
        var g = _f.Req($"/api/game/{id}").Json!;
        Assert.Equal(59.99, T.D(g["price"]));
        Assert.True(T.D(g["price_per_hour"]) > 0);
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/{id}/price", new { price = 70 }).Status);
        Assert.Equal(7000, _f.Db.GetPrice(id));
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/{id}/price", new { price = 0 }).Status);
        Assert.Equal(0, _f.Db.GetPrice(id));
        Assert.Equal(0.0, T.D(_f.Req($"/api/game/{id}").Json!["price_per_hour"]));
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/{id}/price", new { price = "" }).Status);
        Assert.Null(_f.Db.GetPrice(id));
        _f.Req($"/api/game/{id}/price", new { price = 10 });
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/{id}/price", "{\"price\": null}").Status);
        Assert.Null(_f.Db.GetPrice(id));
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/{id}/price", new { price = 10000 }).Status);  // Höchstwert
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/{id}/price", new { price = 12.345 }).Status);
        Assert.Equal(1235, _f.Db.GetPrice(id));  // auf Cent gerundet
        _f.Req($"/api/game/{id}/price", new { price = "" });
    }

    [Theory]
    [InlineData("{\"price\": -1}")]
    [InlineData("{\"price\": -0.01}")]
    [InlineData("{\"price\": \"59,99\"}")]
    [InlineData("{\"price\": \"59.99\"}")]
    [InlineData("{\"price\": \"abc\"}")]
    [InlineData("{\"price\": true}")]
    [InlineData("{\"price\": [5]}")]
    [InlineData("{\"price\": {\"a\": 1}}")]
    [InlineData("{\"price\": 10000.01}")]
    [InlineData("{\"price\": 1e300}")]
    [InlineData("{\"price\": 99999999999999999999999}")]
    [InlineData("{\"price\": NaN}")]
    [InlineData("{\"price\": Infinity}")]
    [InlineData("{}")]
    public void Ungueltige_werte(string body)
    {
        long id = Game("steam:292030");  // Witcher 3: in der Demo ohne Preis
        var r = _f.Req($"/api/game/{id}/price", body);
        Assert.Equal(HttpStatusCode.BadRequest, r.Status);
        Assert.Null(_f.Db.GetPrice(id));
    }

    [Fact]
    public void Pruefungen_wie_die_anderen_routen()
    {
        long id = Game("steam:292030");  // Witcher 3: in der Demo ohne Preis
        Assert.Equal(HttpStatusCode.NotFound, _f.Req("/api/game/999999/price", new { price = 1 }).Status);
        Assert.Equal("Spiel nicht gefunden", Err(_f.Req("/api/game/999999/price", new { price = 1 })));
        // ohne Pflicht-Header, fremder Host, kein JSON-Objekt, kaputtes JSON
        Assert.Equal(HttpStatusCode.Forbidden, _f.Req($"/api/game/{id}/price", new { price = 1 }, api: false).Status);
        Assert.Equal(HttpStatusCode.Forbidden,
                     _f.Req($"/api/game/{id}/price", new { price = 1 }, new Dictionary<string, string> { ["Host"] = "evil.example:80" }).Status);
        Assert.Equal("JSON-Objekt erwartet", Err(_f.Req($"/api/game/{id}/price", "[1]")));
        Assert.Equal("Ungültiges JSON", Err(_f.Req($"/api/game/{id}/price", "{kaputt")));
        Assert.Equal(HttpStatusCode.NotFound, _f.Req($"/api/game/{id}/price/", new { price = 1 }).Status);
        Assert.Null(_f.Db.GetPrice(id));
    }

    [Fact]
    public void Zusammengefuehrtes_spiel_setzt_den_preis_des_ziels()
    {
        var src = _f.Db.GetOrCreateGame("folder:preis-quelle", "Quelle", "folder");
        var dst = _f.Db.GetOrCreateGame("folder:preis-ziel", "Ziel", "folder");
        _f.Db.MergeGames(src.Id, dst.Id);
        Assert.Equal(dst.Id, _f.Req($"/api/game/{src.Id}/price", new { price = 5 }).Json!["id"]!.GetValue<long>());
        Assert.Equal(500, _f.Db.GetPrice(dst.Id));
        Assert.Null(_f.Db.GetPrice(src.Id));
    }
}
