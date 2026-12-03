using NovaTally.Core.Data;

namespace NovaTally.Core;

/// <summary>Realistische Demo-Daten: ≈15 Spiele über 14 Monate (mit Steam-AppIDs für Cover) – wie
/// <c>novatally/demo.py</c>. Der Zufall (System.Random statt Pythons Mersenne Twister) liefert andere Sitzungen;
/// Aufbau, Spiele, Sonderfälle und „vorher gespielt“ sind gleich.</summary>
public static class Demo
{
    /// <summary>(key, name, source, appid, Beginn vor x Tagen, Ende vor x Tagen, Spielwahrscheinlichkeit, Ø Minuten)</summary>
    public static readonly IReadOnlyList<(string Key, string Name, string Source, string? Appid, int Begin, int End, double Prob, double Avg)> Games =
    [
        ("steam:1086940", "Baldur's Gate 3", "steam", "1086940", 420, 250, 0.55, 150),
        ("steam:1245620", "ELDEN RING", "steam", "1245620", 330, 180, 0.45, 120),
        ("steam:730", "Counter-Strike 2", "steam", "730", 425, 0, 0.30, 55),
        ("steam:1145350", "Hades II", "steam", "1145350", 120, 0, 0.40, 50),
        ("steam:1091500", "Cyberpunk 2077", "steam", "1091500", 200, 110, 0.50, 130),
        ("steam:413150", "Stardew Valley", "steam", "413150", 425, 0, 0.10, 70),
        ("steam:427520", "Factorio", "steam", "427520", 95, 20, 0.45, 160),
        ("steam:367520", "Hollow Knight", "steam", "367520", 380, 330, 0.40, 75),
        ("steam:1174180", "Red Dead Redemption 2", "steam", "1174180", 260, 200, 0.35, 110),
        ("steam:548430", "Deep Rock Galactic", "steam", "548430", 425, 0, 0.12, 60),
        ("steam:292030", "The Witcher 3: Wild Hunt", "steam", "292030", 425, 380, 0.40, 100),
        ("steam:526870", "Satisfactory", "steam", "526870", 60, 0, 0.30, 140),
        ("folder:demo-league", "League of Legends", "riot", null, 425, 0, 0.12, 40),
        ("epic:fortnite", "Fortnite", "epic", null, 300, 150, 0.08, 35),
        ("folder:demo-forza", "Forza Horizon 5", "xbox", null, 150, 40, 0.10, 45),
    ];

    /// <summary>Steam-Spielzeit in Minuten (für „vorher gespielt“): mehr, als NovaTally in der Demo gezählt hat.</summary>
    public static readonly IReadOnlyDictionary<string, long> DemoSteamMinutes = new Dictionary<string, long>
    {
        ["730"] = 52_000, ["413150"] = 9_300, ["292030"] = 14_800, ["367520"] = 2_000, ["620"] = 1_450,
    };

    /// <summary>Spiele nur mit Steam-Zeit (vor NovaTally gespielt, heute nicht installiert) – legt der Import an (2.2).</summary>
    public static readonly IReadOnlyList<(string Appid, string Name)> DemoSteamOnly = [("620", "Portal 2")];

    /// <summary>Status pro Spiel in der Demo.</summary>
    public static readonly IReadOnlyList<(string Key, string Status)> DemoStatus =
    [
        ("steam:1086940", GameStatuses.Finished), ("steam:367520", GameStatuses.Finished),
        ("steam:292030", GameStatuses.Finished), ("steam:1091500", GameStatuses.Dropped),
        ("steam:427520", GameStatuses.Paused), ("steam:1145350", GameStatuses.Playing),
        ("steam:526870", GameStatuses.Playing), ("steam:413150", GameStatuses.Backlog),
    ];

    /// <summary>Kaufpreise in Cent (2.2, Kosten pro Stunde) – CS2 kostenlos, nicht jedes Spiel hat einen Preis.</summary>
    public static readonly IReadOnlyList<(string Key, long Cents)> DemoPrices =
    [
        ("steam:1086940", 5999), ("steam:1245620", 5999), ("steam:730", 0), ("steam:1145350", 2999),
        ("steam:427520", 3500), ("steam:413150", 1399), ("steam:367520", 1499), ("steam:620", 999),
    ];

    /// <summary>Läuft in der Demo gerade („Jetzt im Spiel“).</summary>
    public const string RunningGame = "steam:1145350";
    public const int RunningMinutes = 47;

    /// <summary>Demo-Daten einfügen, falls die Datenbank leer ist.</summary>
    public static bool Fill(Database db, double? now = null, int seed = 42, LocalTime? tz = null)
    {
        if (db.SessionCount() > 0)
            return false;
        var lt = tz ?? LocalTime.System;
        double t = now ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        var rng = new Random(seed);
        var ids = new Dictionary<string, long>();
        foreach (var g in Games)
            ids[g.Key] = db.GetOrCreateGame(g.Key, g.Name, g.Source, g.Appid, null).Id;

        var today = lt.FromUnix(t).Date;
        double latestAllowed = t - (RunningMinutes + 20) * 60;  // vor der „laufenden“ Demo-Sitzung enden
        var rows = new List<(long, long, long)>();
        for (int dayOffset = 425; dayOffset >= 0; dayOffset--)
        {
            var day = today.AddDays(-dayOffset);
            bool weekend = LocalTime.Weekday(DateOnly.FromDateTime(day)) >= 4;  // Fr–So
            // Urlaubswochen/Pausen ohne Spielen
            if (rng.NextDouble() < 0.12)
                continue;
            DateTime? busyUntil = null;
            foreach (var (key, _, _, _, begin, end, prob, avg) in Games)
            {
                if (!(end <= dayOffset && dayOffset <= begin))
                    continue;
                double p = prob * (weekend ? 1.35 : 0.85);
                if (rng.NextDouble() > p)
                    continue;
                double minutes = Math.Min(330, Math.Max(5, Gauss(rng, avg * (weekend ? 1.3 : 1.0), avg * 0.45)));
                int hour = weekend && rng.NextDouble() < 0.5
                    ? Choice(rng, [11, 13, 14, 15, 16, 17])
                    : Choice(rng, [16, 17, 18, 18, 19, 19, 19, 20, 20, 21]);
                var start = day.AddHours(hour).AddMinutes(rng.Next(0, 60));
                if (busyUntil is DateTime busy && start < busy)
                {
                    start = busy.AddMinutes(rng.Next(10, 41));
                    if (start >= day.AddHours(23))
                        continue;  // zu spät für ein weiteres Spiel
                }
                var stop = start.AddMinutes(minutes);
                long s = (long)lt.ToUnix(start), e = (long)lt.ToUnix(stop);
                if (e > latestAllowed)
                    continue;
                busyUntil = stop;
                rows.Add((ids[key], s, e));
            }
        }
        // Eine lange Nacht über Mitternacht und eine kurze Sitzung heute früh
        var nacht = today.AddDays(-9).AddHours(22).AddMinutes(40);
        rows.Add((ids["steam:427520"], (long)lt.ToUnix(nacht), (long)lt.ToUnix(nacht.AddHours(4).AddMinutes(5))));
        var frueh = today.AddHours(7).AddMinutes(10);
        if (lt.ToUnix(frueh) + 35 * 60 < latestAllowed)
            rows.Add((ids["steam:730"], (long)lt.ToUnix(frueh), (long)lt.ToUnix(frueh) + 35 * 60));
        db.InsertSessions(rows);
        // Programme, die NovaTally bei League of Legends gesehen hat (für „Was zählt als Spielzeit?“)
        foreach (var (exe, ago) in new[] { ("LeagueClient.exe", 2), ("LeagueClientUx.exe", 2), ("League of Legends.exe", 3) })
            db.RecordExe("folder:demo-league", exe.ToLowerInvariant(), exe, t - ago * 86400);
        // Spielzeit „vorher gespielt“ wie nach „Steam-Spielzeit übernehmen“ (Minuten laut Steam)
        db.ImportPriorTimes("steam", DemoSteamMinutes.ToDictionary(kv => $"steam:{kv.Key}", kv => kv.Value * 60), t);
        db.AddImportedGames("steam", DemoSteamOnly.Select(g => new ImportedGame("steam:" + g.Appid, g.Name, g.Appid, true)));
        // Status pro Spiel (2.1): „durchgespielt“ am letzten Spieltag
        foreach (var (key, status) in DemoStatus)
        {
            var g = Games.First(x => x.Key == key);
            string? finished = status == GameStatuses.Finished ? LocalTime.Iso(DateOnly.FromDateTime(today.AddDays(-g.End))) : null;
            db.SetStatus(ids[key], status, finished, t);
        }
        // Ziele und Limits (2.1): 15 h pro Woche insgesamt, CS2 höchstens 3 h, je 2 h Hades II und Stardew Valley
        db.SetSetting(Goals.TotalLimitSetting, 15 * 3600);
        db.SetGoals(ids["steam:730"], 3 * 3600, null);
        db.SetGoals(ids["steam:1145350"], null, 2 * 3600);
        db.SetGoals(ids["steam:413150"], null, 2 * 3600);
        // Kaufpreise (2.2)
        foreach (var (key, cents) in DemoPrices)
            db.SetPrice(db.GameByKey(key)!.Id, cents, t);
        return true;
    }

    /// <summary>Eine „laufende“ Sitzung für die Ansicht „Jetzt im Spiel“ anlegen.</summary>
    public static void StartRunning(Database db, double? now = null)
    {
        double t = now ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        db.DeleteOpenSessions();
        var game = db.GameByKey(RunningGame);
        if (game is not null)
        {
            long sid = db.StartSession(game.Id, t - RunningMinutes * 60);
            db.TouchSessions([sid], t);
        }
    }

    private static int Choice(Random rng, int[] items) => items[rng.Next(items.Length)];

    /// <summary>Normalverteilt (Box-Muller), wie <c>random.gauss</c>.</summary>
    private static double Gauss(Random rng, double mu, double sigma)
    {
        double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
        return mu + sigma * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}
