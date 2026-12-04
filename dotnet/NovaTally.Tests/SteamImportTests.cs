using System.Net;
using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Data;
using NovaTally.Core.Library;

namespace NovaTally.Tests;

/// <summary>2.2: Der Steam-Import legt Spiele an, die NovaTally noch nicht kennt – sonst wäre ihre Zeit nirgends zu sehen.</summary>
public sealed class SteamImportTests : IDisposable
{
    private readonly ServerFixture _f = new(demo: false, fill: false);
    private readonly string _steam;

    public SteamImportTests()
    {
        _steam = Path.Combine(_f.Temp.Dir, "Steam");
        _f.Ctx.SteamPath = _steam;
    }

    public void Dispose() => _f.Dispose();

    private Database Db => _f.Db;

    /// <summary>localconfig.vdf mit {appid: Minuten}.</summary>
    private void Playtimes(params (string Appid, int Minutes)[] apps)
    {
        var f = Path.Combine(_steam, "userdata", "1", "config", "localconfig.vdf");
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, "\"UserLocalConfigStore\" { \"Software\" { \"Valve\" { \"Steam\" { \"apps\" {\n" +
                             string.Concat(apps.Select(a => $"\"{a.Appid}\" {{ \"Playtime\" \"{a.Minutes}\" }}\n")) + "} } } } }");
    }

    /// <summary>Installiertes Spiel (appmanifest in der Steam-Bibliothek).</summary>
    private void Installed(string appid, string name)
    {
        var dir = Path.Combine(_steam, "steamapps");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"appmanifest_{appid}.acf"),
                          $"\"AppState\" {{ \"appid\" \"{appid}\" \"name\" \"{name}\" \"installdir\" \"{name}\" }}");
    }

    private void Cache(params AppInfoFile.App[] apps)
    {
        var dir = Path.Combine(_steam, "appcache");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "appinfo.vdf"), AppInfoFile.Build(SteamAppInfo.Magic29, apps));
    }

    private JsonNode Import()
    {
        var r = _f.Req("/api/steam/import", new { });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        return r.Json!;
    }

    private JsonObject? Listed(string appid) =>
        _f.Req("/api/games").Json!.AsArray().Select(g => g!.AsObject()).FirstOrDefault(g => g["appid"]?.GetValue<string>() == appid);

    [Fact]
    public void Unbekanntes_spiel_wird_angelegt_und_erscheint_in_der_liste()
    {
        Playtimes(("620", 90), ("400", 30));
        Cache(new AppInfoFile.App(620, "Portal 2"), new AppInfoFile.App(400, "Portal"));
        var r = Import();
        Assert.Equal((2, 2, 0, 2), (r["apps"]!.GetValue<int>(), r["stored"]!.GetValue<int>(), r["known"]!.GetValue<int>(),
                                    r["added"]!.GetValue<int>()));
        var portal = Listed("620")!;
        Assert.Equal(("Portal 2", "steam", 0L, 90 * 60L), (portal["name"]!.GetValue<string>(), portal["source"]!.GetValue<string>(),
                                                           portal["seconds"]!.GetValue<long>(), portal["prior"]!.GetValue<long>()));
        var detail = _f.Req($"/api/game/{portal["id"]}").Json!;
        Assert.Equal(90 * 60L, detail["prior"]!["seconds"]!.GetValue<long>());
        // Statistiken zählen weiter nur NovaTally-Zeit
        var o = _f.Req("/api/overview?range=all").Json!;
        Assert.Equal((0L, 0L), (o["kpis"]!["total"]!.GetValue<long>(), o["games"]!.GetValue<long>()));
    }

    [Fact]
    public void Namensquelle_bibliothek_vor_cache_vor_ausweichname()
    {
        Playtimes(("10", 60), ("20", 60), ("30", 60));
        Installed("10", "Aus der Bibliothek");
        Cache(new AppInfoFile.App(10, "Aus dem Cache"), new AppInfoFile.App(20, "Nur im Cache"));
        Import();
        Assert.Equal("Aus der Bibliothek", Db.GameByKey("steam:10")!.Name);
        Assert.Equal("Nur im Cache", Db.GameByKey("steam:20")!.Name);
        Assert.Equal("Steam-Spiel 30", Db.GameByKey("steam:30")!.Name);
    }

    [Fact]
    public void Kaputter_cache_ergibt_ausweichname_und_wird_spaeter_ersetzt()
    {
        Playtimes(("30", 60));
        Directory.CreateDirectory(Path.Combine(_steam, "appcache"));
        File.WriteAllBytes(Path.Combine(_steam, "appcache", "appinfo.vdf"), [0x29, 0x44, 0x56, 0x07, 1, 0, 0, 0, 0xFF, 0xFF]);
        Import();
        var g = Db.GameByKey("steam:30")!;
        Assert.Equal("Steam-Spiel 30", g.Name);
        // Cache wieder lesbar: der Ausweichname wird ersetzt, dasselbe Spiel bleibt
        Cache(new AppInfoFile.App(30, "Dreißig"));
        Assert.Equal(0, Import()["added"]!.GetValue<int>());
        Assert.Equal((g.Id, "Dreißig"), (Db.GameByKey("steam:30")!.Id, Db.GameByKey("steam:30")!.Name));
        // Cache wieder kaputt: der gute Name bleibt
        File.WriteAllBytes(Path.Combine(_steam, "appcache", "appinfo.vdf"), [1, 2, 3]);
        Import();
        Assert.Equal("Dreißig", Db.GameByKey("steam:30")!.Name);
    }

    [Fact]
    public void Umbenennung_bleibt()
    {
        Playtimes(("30", 60), ("40", 60));
        Import();
        var g = Db.GameByKey("steam:30")!;
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/{g.Id}/rename", new { name = "Mein Name" }).Status);
        var h = Db.GameByKey("steam:40")!;
        _f.Req($"/api/game/{h.Id}/rename", new { name = "Steam-Spiel 30" });  // zufällig wie ein Ausweichname
        Cache(new AppInfoFile.App(30, "Dreißig"), new AppInfoFile.App(40, "Vierzig"));
        Import();
        Assert.Equal("Mein Name", Db.GameByKey("steam:30")!.Name);
        Assert.Equal("Steam-Spiel 30", Db.GameByKey("steam:40")!.Name);
        // Entfernen räumt umbenannte Spiele nicht weg
        _f.Req("/api/steam/import/remove", new { });
        Assert.NotNull(Db.GameByKey("steam:30"));
    }

    [Fact]
    public void Erneuter_import_doppelt_nichts()
    {
        Playtimes(("620", 90));
        Import();
        int games = Db.Games(includeIgnored: true).Count;
        var second = Import();
        Assert.Equal((0, 1, 1), (second["added"]!.GetValue<int>(), second["stored"]!.GetValue<int>(), second["known"]!.GetValue<int>()));
        Assert.Equal(games, Db.Games(includeIgnored: true).Count);
        Assert.Equal(90 * 60L, Db.PriorDetail(Db.GameByKey("steam:620")!.Id)!.Seconds);
    }

    [Fact]
    public void Ausgeschlossene_und_ignorierte_spiele()
    {
        // ignoriert: bleibt ignoriert und taucht nicht in der Liste auf
        var ignored = Db.GetOrCreateGame("steam:50", "Ignoriert", "steam", "50");
        Db.SetIgnored(ignored.Id, true);
        Playtimes(("50", 60), ("431960", 600), ("1493710", 60), ("1000", 60), ("2000", 60));
        Cache(new AppInfoFile.App(1493710, "Proton Experimental", "Tool"), new AppInfoFile.App(1000, "Irgendwas Dedicated Server"), new AppInfoFile.App(2000, "Echtes Spiel"));
        var r = Import();
        Assert.Equal(1, r["added"]!.GetValue<int>());
        Assert.True(Db.GameByKey("steam:50")!.Ignored);
        Assert.Null(Listed("50"));
        Assert.Null(Db.GameByKey("steam:431960"));   // Wallpaper Engine (feste Liste)
        Assert.Null(Db.GameByKey("steam:1493710"));  // Werkzeug laut Cache
        Assert.Null(Db.GameByKey("steam:1000"));     // „dedicated server“
        Assert.Equal("Echtes Spiel", Db.GameByKey("steam:2000")!.Name);
    }

    [Fact]
    public void Entfernen_raeumt_nur_leere_importierte_spiele_auf()
    {
        var played = Db.GetOrCreateGame("steam:1", "Gespielt", "steam", "1");  // vom Tracker, nicht vom Import
        Db.AddSession(played.Id, ServerFixture.Now - 7200, ServerFixture.Now - 3600);
        Playtimes(("1", 600), ("2", 60), ("3", 60), ("4", 60), ("5", 60));
        Import();
        long withStatus = Db.GameByKey("steam:3")!.Id, withSession = Db.GameByKey("steam:4")!.Id, withGoal = Db.GameByKey("steam:5")!.Id;
        _f.Req($"/api/game/{withStatus}/status", new { status = "backlog" });
        _f.Req("/api/session/add", new { game_id = withSession, start = ServerFixture.Now - 7200, end = ServerFixture.Now - 3600 });
        _f.Req($"/api/game/{withGoal}/goals", new { weekly_goal = 3600 });
        var rm = _f.Req("/api/steam/import/remove", new { }).Json!;
        Assert.Equal((5, 1), (rm["removed"]!.GetValue<int>(), rm["games_removed"]!.GetValue<int>()));
        Assert.Null(Db.GameByKey("steam:2"));
        Assert.NotNull(Db.GameByKey("steam:1"));
        Assert.NotNull(Db.Game(withStatus));
        Assert.NotNull(Db.Game(withSession));
        Assert.NotNull(Db.Game(withGoal));
        Assert.Null(Listed("2"));
        // erneut übernehmen: wieder da, nichts doppelt
        Assert.Equal(1, Import()["added"]!.GetValue<int>());
        Assert.Equal(5, Db.Games().Count(g => g.Key.StartsWith("steam:", StringComparison.Ordinal)));
    }

    [Fact]
    public void Entfernen_behaelt_preis_umbenennung_ausschluss_bild_und_zusammenfuehrung()
    {
        Playtimes(("11", 60), ("12", 60), ("13", 60), ("14", 60), ("15", 60), ("16", 60), ("18", 60));
        Import();
        long Id(string appid) => Db.GameByKey("steam:" + appid)!.Id;
        Db.SetPrice(Id("11"), 999, ServerFixture.Now);
        Db.RenameGame(Id("12"), "Mein Name");
        Db.SetIgnored(Id("13"), true);
        Db.SetArtVersion(Id("14"), "cover_v", 1);
        Db.MergeGames(Id("15"), Id("16"));  // 15: Quelle, 16: Ziel
        long empty = Id("18");
        var rm = _f.Req("/api/steam/import/remove", new { }).Json!;
        Assert.Equal(1, rm["games_removed"]!.GetValue<int>());
        Assert.Null(Db.Game(empty));
        foreach (var kept in new[] { "11", "12", "13", "14", "15", "16" })
            Assert.NotNull(Db.GameByKey("steam:" + kept));
        Assert.Equal("Mein Name", Db.GameByKey("steam:12")!.Name);
        Assert.Equal(999, Db.GetPrice(Id("11")));
    }

    [Fact]
    public void Spaeter_installiert_bekommt_ordner_und_bleibt_dasselbe_spiel()
    {
        Playtimes(("620", 90));
        Import();
        var g = Db.GameByKey("steam:620")!;
        Assert.Null(g.Path);
        // der Tracker findet das Spiel später installiert
        var again = Db.GetOrCreateGame("steam:620", "Portal 2", "steam", "620", "/spiele/steamapps/common/Portal 2");
        Assert.Equal((g.Id, "/spiele/steamapps/common/Portal 2"), (again.Id, again.Path));
        Db.AddSession(g.Id, ServerFixture.Now - 7200, ServerFixture.Now - 3600);
        // Steam zählt die Stunde mit – vorher bleibt 90 − 60 Minuten
        Playtimes(("620", 150));
        Import();
        Assert.Equal(90 * 60L, Db.PriorDetail(g.Id)!.Seconds);
    }

    [Fact]
    public void Steam_spiel_aus_der_bibliothek_ausschliessen_trifft_den_importierten_eintrag()
    {
        Playtimes(("620", 90));
        Import();
        var g = Db.GameByKey("steam:620")!;
        _f.Ctx.SetLibraryCache([new LibraryEntry("/spiele/Portal 2", "steam:620", "Portal 2", "steam", "620")]);
        var r = _f.Req("/api/library/ignore", new { key = "steam:620", ignored = true }).Json!;
        Assert.Equal(g.Id, r["id"]!.GetValue<long>());
        Assert.True(Db.Game(g.Id)!.Ignored);
        _f.Req("/api/steam/import/remove", new { });
        Assert.NotNull(Db.Game(g.Id));  // ausgeschlossen ist eine Entscheidung des Nutzers – bleibt
    }
}
