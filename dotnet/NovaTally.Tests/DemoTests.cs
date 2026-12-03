using NovaTally.Core;
using NovaTally.Core.Data;

namespace NovaTally.Tests;

public sealed class DemoTests : IDisposable
{
    private readonly TempDb _t = new();
    private Database Db => _t.Db;

    public void Dispose() => _t.Dispose();

    [Fact]
    public void Demo_daten_wie_python()
    {
        double now = T.Ts(2026, 3, 12, 22);
        Assert.True(Demo.Fill(Db, now, tz: T.Berlin));
        Assert.False(Demo.Fill(Db, now, tz: T.Berlin));  // nur in eine leere Datenbank
        Assert.Equal(16, Db.Games().Count);  // 15 gespielt + Portal 2 nur mit Steam-Zeit (2.2)
        Assert.True(Db.SessionCount() > 500);
        var lol = Db.GameByKey("folder:demo-league")!;
        Assert.Equal("league of legends.exe", lol.OnlyExe);
        Assert.Equal(["leagueclient.exe", "leagueclientux.exe", "league of legends.exe"],
                     Db.GameExes(lol.Id).Select(e => e.Exe));
        Assert.Equal(5, Db.PriorInfo("steam").Count);
        var portal = Db.GameByKey("steam:620")!;
        Assert.Equal(("Portal 2", "steam", "620", 0L), (portal.Name, portal.Source, portal.Appid, Db.GameSeconds(portal.Id)));
        Assert.Equal(1_450 * 60, Db.PriorDetail(portal.Id)!.Seconds);
        Assert.Equal(8, Db.AllStatuses().Count);
        Assert.Equal(8, Db.AllPrices().Count);
        Assert.Equal(999, Db.GetPrice(portal.Id));
        Assert.Equal(new GameStatusInfo("finished", "2025-07-05"), Db.GetStatus(Db.GameByKey("steam:1086940")!.Id));
        // Die lange Nacht über Mitternacht (Factorio, vor 9 Tagen 22:40 bis 2:45)
        var nacht = T.Ts(2026, 3, 3, 22, 40);
        Assert.Contains(Db.GameSessions(Db.GameByKey("steam:427520")!.Id), s => s.Start == nacht && s.End == nacht + 245 * 60);
        // Alles endet vor der „laufenden“ Sitzung
        Assert.All(Db.AllSessions(), s => Assert.True(s.End <= now - 67 * 60));
        Assert.All(Db.AllSessions(), s => Assert.True(s.End - s.Start >= 5 * 60));
        Assert.Empty(Db.OpenSessions());

        Demo.StartRunning(Db, now);
        var run = Assert.Single(Db.OpenSessions());
        Assert.Equal(("Hades II", (long)now - 47 * 60, (long)now), (run.Name, run.Start, run.End));
        Demo.StartRunning(Db, now + 60);
        Assert.Single(Db.OpenSessions());
    }

    [Fact]
    public void Gleicher_seed_gleiche_daten()
    {
        double now = T.Ts(2026, 3, 12, 22);
        Demo.Fill(Db, now, tz: T.Berlin);
        using var other = new TempDb();
        Demo.Fill(other.Db, now, tz: T.Berlin);
        Assert.Equal(Db.AllSessions().Select(s => (s.GameId, s.Start, s.End)),
                     other.Db.AllSessions().Select(s => (s.GameId, s.Start, s.End)));
    }
}
