using NovaTally.Core;
using NovaTally.Core.Data;

namespace NovaTally.Tests;

/// <summary>Datenbanken älterer Versionen (Fixtures/schema-*.db, erzeugt mit make_fixtures.py aus dem db.py der
/// jeweiligen Version) werden beim Öffnen ergänzt – alle Daten bleiben erhalten.</summary>
public sealed class MigrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "novatally-mig-" + Guid.NewGuid().ToString("N"));

    public MigrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private Database Open(string tag)
    {
        var src = Path.Combine(AppContext.BaseDirectory, "Fixtures", $"schema-{tag}.db");
        var dst = Path.Combine(_dir, $"{tag}.db");
        File.Copy(src, dst);
        return new Database(dst);
    }

    public static TheoryData<string> Versions => ["v1.0.0", "v1.4.0", "v1.6.0", "v1.7.0"];

    [Theory]
    [MemberData(nameof(Versions))]
    public void Alte_datenbank_wird_ergaenzt_und_daten_bleiben(string tag)
    {
        using var db = Open(tag);
        var cols = db.All("PRAGMA table_info(games)", r => r.GetString(1));
        Assert.Equal(["id", "key", "name", "source", "appid", "path", "ignored", "created", "only_exe", "icon_v",
                      "cover_v", "merged_into"], cols);
        var tables = db.All("SELECT name FROM sqlite_master WHERE type='table' ORDER BY name", r => r.GetString(0));
        Assert.Equal(["game_exes", "game_goals", "game_status", "games", "prior_time", "sessions", "settings"], tables);
        Assert.Empty(db.AllStatuses());  // ohne Einstellung: wie 2.0.0

        Assert.Equal("light", db.GetSetting("theme", ""));
        var cs = db.GameByKey("steam:730")!;
        Assert.Equal(("Counter-Strike 2", "steam", "730", "/spiele/steamapps/common/cs2", 1_764_000_000L),
                     (cs.Name, cs.Source, cs.Appid, cs.Path, cs.Created));
        Assert.Equal(2 * 3600 + 150 * 60, db.GameSeconds(cs.Id));
        Assert.True(db.GameByKey("steam:431960")!.Ignored);
        Assert.Equal("exe:/spiele/eigene/Spiel.exe", db.ManualGames().Single().Key);

        // Absturz in der alten Version: offene Sitzung wird beim Start geschlossen
        Assert.Single(db.OpenSessions());
        Assert.Equal(1, db.CloseStaleSessions());
        Assert.Empty(db.OpenSessions());

        // Auswertungen laufen auf der ergänzten Datenbank
        double now = T.Ts(2025, 11, 26, 12);
        var o = Stats.Overview(db, "30", now, T.Berlin);
        Assert.True(o["kpis"]!["total"]!.GetValue<long>() > 0);
        Assert.NotEmpty(Stats.GamesList(db, now));
        Assert.NotNull(Stats.GameDetail(db, cs.Id, now, T.Berlin));

        // Neue Funktionen gehen sofort
        var r = db.ImportPriorTimes("steam", new Dictionary<string, long> { ["steam:730"] = 100 * 3600 }, now);
        Assert.Equal(1, r.Known);
        var lol = db.GameByKey("folder:lol")!;
        if (tag == "v1.0.0")
        {
            Assert.Null(lol.OnlyExe);  // Vorgabe gab es noch nicht – greift einmalig beim Start
            Assert.Equal(["League of Legends"], db.ApplyOnlyExeDefaults());
        }
        Assert.Equal("league of legends.exe", db.Game(lol.Id)!.OnlyExe);
        db.SetStatus(cs.Id, GameStatuses.Finished, "2025-11-01", now);
        Assert.Equal("finished", Stats.GameDetail(db, cs.Id, now, T.Berlin)!["status"]!.GetValue<string>());
    }

    [Fact]
    public void Gesehene_programme_ab_1_4()
    {
        using var db = Open("v1.4.0");
        var lol = db.GameByKey("folder:lol")!;
        Assert.Equal(["league of legends.exe", "leagueclient.exe"], db.GameExes(lol.Id).Select(e => e.Exe).Order(StringComparer.Ordinal));
        Assert.Null(db.GameByKey("steam:730")!.IconV);
    }

    [Fact]
    public void Logos_ab_1_6()
    {
        using var db = Open("v1.6.0");
        var cs = db.GameByKey("steam:730")!;
        Assert.Equal((2L, 1L), (cs.IconV, cs.CoverV));
        Assert.Null(cs.MergedInto);
    }

    [Fact]
    public void Zusammengefuehrt_ab_1_7()
    {
        using var db = Open("v1.7.0");
        Assert.Equal(new Dictionary<string, string> { ["folder:poe-launcher"] = "folder:poe" }, db.AliasMap());
        var poe = db.GameByKey("folder:poe")!;
        Assert.Equal(poe.Id, db.Resolve(db.GameByKey("folder:poe-launcher")!.Id)!.Id);
        Assert.Equal(["pathofexile.exe"], db.GameExes(poe.Id).Select(e => e.Exe));
        Assert.DoesNotContain(db.Games(), g => g.Key == "folder:poe-launcher");
    }

    [Fact]
    public void Zweites_oeffnen_aendert_nichts_mehr()
    {
        var db = Open("v1.0.0");
        var path = db.Path;
        db.Close();
        using var again = new Database(path);
        Assert.Equal(12, again.All("PRAGMA table_info(games)", r => r.GetString(1)).Count);
    }
}
