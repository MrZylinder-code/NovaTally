using System.Net;
using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Data;
using NovaTally.Core.Desktop;
using static NovaTally.Tests.T;

namespace NovaTally.Tests;

/// <summary>Status pro Spiel: Datenbank, Automatik, Zusammenführen, API.</summary>
public sealed class StatusTests : IDisposable
{
    private readonly TempDb _t = new("st.db");
    private Database Db => _t.Db;

    public void Dispose() => _t.Dispose();

    private long Game(string key, string name = "Spiel") => Db.GetOrCreateGame(key, name, "steam", null).Id;

    private static readonly double Now = Ts(2026, 12, 2, 12);

    [Fact]
    public void Setzen_aendern_loeschen()
    {
        long a = Game("steam:1");
        Assert.Null(Db.GetStatus(a));
        Db.SetStatus(a, GameStatuses.Finished, "2026-11-30", Now);
        Assert.Equal(new GameStatusInfo("finished", "2026-11-30"), Db.GetStatus(a));
        Db.SetStatus(a, GameStatuses.Paused, "2026-11-30", Now);  // Datum gilt nur für „durchgespielt“
        Assert.Equal(new GameStatusInfo("paused", null), Db.GetStatus(a));
        Db.SetStatus(a, null, null, Now);
        Assert.Null(Db.GetStatus(a));
        Assert.Throws<ArgumentException>(() => Db.SetStatus(a, "quatsch", null, Now));
        Assert.Throws<ArgumentException>(() => Db.SetStatus(a, "Playing", null, Now));
        Assert.Empty(Db.AllStatuses());
    }

    [Fact]
    public void Status_in_spieleliste_und_spielseite()
    {
        long a = Game("steam:1", "A"), b = Game("steam:2", "B");
        Db.InsertSessions([(a, L(Now - 7200), L(Now - 3600))]);
        Db.SetStatus(a, GameStatuses.Backlog, null, Now);
        var list = Stats.GamesList(Db, Now).ToDictionary(g => g!["id"]!.GetValue<long>());
        Assert.Equal("backlog", list[a]!["status"]!.GetValue<string>());
        Assert.Null(list[b]!["status"]);
        Db.SetStatus(b, GameStatuses.Finished, "2026-01-05", Now);
        var d = Stats.GameDetail(Db, b, Now, Berlin)!;
        Assert.Equal("finished", d["status"]!.GetValue<string>());
        Assert.Equal("2026-01-05", d["finished"]!.GetValue<string>());
        Assert.Null(Stats.GameDetail(Db, a, Now, Berlin)!["finished"]);
    }

    [Fact]
    public void Datum_pruefen()
    {
        var today = new DateOnly(2026, 12, 2);
        Assert.True(GameStatuses.ValidFinishedDate("2026-12-02", today));
        Assert.True(GameStatuses.ValidFinishedDate("2000-01-01", today));
        Assert.False(GameStatuses.ValidFinishedDate("2026-12-03", today));  // Zukunft
        Assert.False(GameStatuses.ValidFinishedDate("1999-12-31", today));
        Assert.False(GameStatuses.ValidFinishedDate("2026-02-30", today));
        Assert.False(GameStatuses.ValidFinishedDate("2026-2-3", today));
        Assert.False(GameStatuses.ValidFinishedDate("02.12.2026", today));
        Assert.False(GameStatuses.ValidFinishedDate(null, today));
    }

    [Fact]
    public void Automatik_regel()
    {
        Assert.Equal("playing", GameStatuses.AutoStatus("backlog", 100, 200));
        Assert.Equal("playing", GameStatuses.AutoStatus("paused", 100, 200));
        Assert.Null(GameStatuses.AutoStatus("playing", 100, 200));
        Assert.Null(GameStatuses.AutoStatus("finished", 100, 200));
        Assert.Null(GameStatuses.AutoStatus("dropped", 100, 200));
        Assert.Null(GameStatuses.AutoStatus(null, 100, 200));
        // während der Sitzung gesetzt: bleibt bis zum nächsten Start
        Assert.Null(GameStatuses.AutoStatus("paused", 300, 200));
        Assert.Null(GameStatuses.AutoStatus("backlog", 200, 200));
    }

    [Fact]
    public void Automatik_nur_fuer_laufende_spiele_und_abschaltbar()
    {
        long a = Game("steam:1", "A"), b = Game("steam:2", "B"), c = Game("steam:3", "C"), d = Game("steam:4", "D");
        Db.SetStatus(a, GameStatuses.Backlog, null, Now - 3600);
        Db.SetStatus(b, GameStatuses.Backlog, null, Now - 3600);     // läuft nicht
        Db.SetStatus(c, GameStatuses.Finished, "2026-01-01", Now - 3600);
        Db.StartSession(a, Now - 300);
        Db.StartSession(c, Now - 300);
        Db.StartSession(d, Now - 300);                        // ohne Status: bleibt ohne

        Db.SetSetting(GameStatuses.AutoSetting, false);
        Assert.Empty(GameStatuses.ApplyAuto(Db, Now));
        Assert.Equal("backlog", Db.GetStatus(a)!.Status);

        Db.SetSetting(GameStatuses.AutoSetting, true);
        Assert.Equal([a], GameStatuses.ApplyAuto(Db, Now));
        Assert.Equal("playing", Db.GetStatus(a)!.Status);
        Assert.Equal("backlog", Db.GetStatus(b)!.Status);
        Assert.Equal(new GameStatusInfo("finished", "2026-01-01"), Db.GetStatus(c));
        Assert.Null(Db.GetStatus(d));
        Assert.Empty(GameStatuses.ApplyAuto(Db, Now));  // zweiter Lauf ändert nichts
    }

    [Fact]
    public void Automatik_laesst_status_aus_der_laufenden_sitzung_stehen()
    {
        long a = Game("steam:1", "A");
        long sid = Db.StartSession(a, Now - 600);
        Db.SetStatus(a, GameStatuses.Paused, null, Now - 60);  // während des Spielens „Pausiert“ gewählt
        Assert.Empty(GameStatuses.ApplyAuto(Db, Now));
        Assert.Equal("paused", Db.GetStatus(a)!.Status);
        Db.EndSession(sid, Now);
        Db.StartSession(a, Now + 3600);                          // nächster Start
        Assert.Equal([a], GameStatuses.ApplyAuto(Db, Now + 3700));
        Assert.Equal("playing", Db.GetStatus(a)!.Status);
    }

    [Fact]
    public void Automatik_im_tray_tick_standard_an()
    {
        long a = Game("steam:1", "A");
        Db.SetStatus(a, GameStatuses.Paused, null, Now - 3600);
        Db.StartSession(a, Now - 120);
        new TrayModel(Db, () => Now).Tick();
        Assert.Equal("playing", Db.GetStatus(a)!.Status);
    }

    [Fact]
    public void Zusammenfuehren_uebernimmt_status_sinnvoll()
    {
        long src = Game("steam:1", "Quelle"), dst = Game("steam:2", "Ziel");
        Db.SetStatus(src, GameStatuses.Finished, "2026-03-01", Now);
        Db.MergeGames(src, dst);  // Ziel ohne Status: übernimmt den der Quelle
        Assert.Equal(new GameStatusInfo("finished", "2026-03-01"), Db.GetStatus(dst));
        Assert.Null(Db.GetStatus(src));

        long src2 = Game("steam:3", "Quelle 2");
        Db.SetStatus(src2, GameStatuses.Backlog, null, Now);
        Db.MergeGames(src2, dst);  // Ziel hat einen Status: der bleibt
        Assert.Equal(new GameStatusInfo("finished", "2026-03-01"), Db.GetStatus(dst));
        Assert.Single(Db.AllStatuses());
    }

    /// <summary>NovaTally 2.0 führt zusammen, ohne die neuen Tabellen zu kennen: Status und Ziele bleiben am alten
    /// Eintrag hängen. 2.1 holt sie beim nächsten Öffnen zum Ziel.</summary>
    [Fact]
    public void Nach_zusammenfuehren_in_2_0_wandern_status_und_ziele_zum_ziel()
    {
        long src = Game("steam:1", "Quelle"), dst = Game("steam:2", "Ziel"), other = Game("steam:3", "Andere");
        Db.SetStatus(src, GameStatuses.Paused, null, Now);
        Db.SetGoals(src, 3600, 7200);
        Db.SetGoals(dst, null, 1800);
        Db.SetStatus(other, GameStatuses.Backlog, null, Now);
        Db.Execute("UPDATE games SET merged_into=? WHERE id=?", dst, src);  // so führt 2.0 zusammen
        var db = _t.Reopen();
        Assert.Equal(new GameStatusInfo("paused", null), db.GetStatus(dst));
        Assert.Equal(new GameGoals(3600, 1800), db.GetGoals(dst));
        Assert.Null(db.GetStatus(src));
        Assert.Null(db.GetGoals(src));
        Assert.Equal("backlog", db.GetStatus(other)!.Status);
        _t.Reopen();  // zweites Öffnen ändert nichts
        Assert.Equal(2, _t.Db.AllStatuses().Count);
    }

    [Fact]
    public void Neue_tabelle_aendert_die_alten_nicht()
    {
        // NovaTally 2.0 liest games/sessions mit SELECT * – deren Spalten müssen bleiben, wie sie waren
        Assert.Equal(["id", "key", "name", "source", "appid", "path", "ignored", "created", "only_exe", "icon_v",
                      "cover_v", "merged_into"], Db.All("PRAGMA table_info(games)", r => r.GetString(1)));
        Assert.Equal(["id", "game_id", "start", "end", "open"], Db.All("PRAGMA table_info(sessions)", r => r.GetString(1)));
        Assert.Equal(["game_id", "status", "finished", "changed"], Db.All("PRAGMA table_info(game_status)", r => r.GetString(1)));
    }

    // -------------------------------------------------------------------- API
    [Fact]
    public void Api_status()
    {
        using var f = new ServerFixture();  // „jetzt“ = 02.12.2026 12:00
        long gid = f.Db.GameByKey("steam:730")!.Id;
        JsonNode Detail() => f.Req($"/api/game/{gid}").Json!;

        foreach (var st in GameStatuses.All.Where(s => s != GameStatuses.Finished))
        {
            var r = f.Req($"/api/game/{gid}/status", new { status = st });
            Assert.Equal(HttpStatusCode.OK, r.Status);
            Assert.Equal(st, Detail()["status"]!.GetValue<string>());
            Assert.Null(Detail()["finished"]);
        }
        // durchgespielt: ohne Datum heute, mit Datum dieses
        var fin = f.Req($"/api/game/{gid}/status", new { status = "finished" }).Json!;
        Assert.Equal("2026-12-02", fin["finished"]!.GetValue<string>());
        Assert.Equal("2026-12-02", Detail()["finished"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, f.Req($"/api/game/{gid}/status", new { status = "finished", finished = "2026-06-15" }).Status);
        Assert.Equal("2026-06-15", Detail()["finished"]!.GetValue<string>());
        Assert.Equal("finished", f.Req("/api/games").Json!.AsArray().Single(g => g!["id"]!.GetValue<long>() == gid)!["status"]!.GetValue<string>());

        // ungültig → 400, Status bleibt
        foreach (object bad in new object[] { new { status = "quatsch" }, new { status = 1 }, new { status = true },
                     new { status = "Finished" }, new { status = new[] { "playing" } },
                     new { status = "finished", finished = "2026-12-03" }, new { status = "finished", finished = "2026-02-30" },
                     new { status = "finished", finished = 20260101 }, new { status = "finished", finished = "1999-12-31" } })
        {
            Assert.Equal(HttpStatusCode.BadRequest, f.Req($"/api/game/{gid}/status", bad).Status);
        }
        Assert.Equal("2026-06-15", Detail()["finished"]!.GetValue<string>());

        // löschen
        Assert.Equal(HttpStatusCode.OK, f.Req($"/api/game/{gid}/status", new { status = (string?)null }).Status);
        Assert.Null(Detail()["status"]);
        f.Req($"/api/game/{gid}/status", new { status = "backlog" });
        Assert.Equal(HttpStatusCode.OK, f.Req($"/api/game/{gid}/status", new { status = "" }).Status);
        Assert.Null(Detail()["status"]);
        Assert.Equal(HttpStatusCode.OK, f.Req($"/api/game/{gid}/status", new { }).Status);  // ohne Angabe: keiner

        // dieselben Prüfungen wie die übrigen POST-Routen
        Assert.Equal(HttpStatusCode.NotFound, f.Req("/api/game/999999/status", new { status = "backlog" }).Status);
        Assert.Equal(HttpStatusCode.Forbidden, f.Req($"/api/game/{gid}/status", new { status = "backlog" }, api: false).Status);
        Assert.Equal(HttpStatusCode.Forbidden,
                     f.Req($"/api/game/{gid}/status", new { status = "backlog" }, new Dictionary<string, string> { ["Host"] = "evil.example:80" }).Status);
        Assert.Equal(HttpStatusCode.BadRequest, f.Req($"/api/game/{gid}/status", "[1]").Status);
        Assert.Equal(HttpStatusCode.BadRequest, f.Req($"/api/game/{gid}/status", "{kaputt").Status);
        Assert.Equal(HttpStatusCode.NotFound, f.Req($"/api/game/{gid}/status/", new { status = "backlog" }).Status);
        Assert.Null(Detail()["status"]);
    }

    [Fact]
    public void Api_automatik_ueber_status_und_einstellung()
    {
        using var f = new ServerFixture();  // Demo: Hades II läuft
        long hades = f.Db.GameByKey(Demo.RunningGame)!.Id;
        f.Db.SetStatus(hades, GameStatuses.Backlog, null, ServerFixture.Now - 3 * 3600);  // vor dem Start gesetzt
        Assert.False(f.Req("/api/settings", new { status_auto = false }).Json!["status_auto"]!.GetValue<bool>());
        f.Req("/api/status");
        Assert.Equal("backlog", f.Db.GetStatus(hades)!.Status);
        Assert.True(f.Req("/api/settings", new { status_auto = true }).Json!["status_auto"]!.GetValue<bool>());
        f.Req("/api/status");
        Assert.Equal("playing", f.Db.GetStatus(hades)!.Status);
    }

    [Fact]
    public void Api_zusammengefuehrtes_spiel_setzt_status_des_ziels()
    {
        using var f = new ServerFixture();
        long src = f.Db.GameByKey("steam:730")!.Id, dst = f.Db.GameByKey("steam:413150")!.Id;
        Assert.Equal(HttpStatusCode.OK, f.Req($"/api/game/{src}/merge", new { into = dst }).Status);
        var r = f.Req($"/api/game/{src}/status", new { status = "paused" }).Json!;
        Assert.Equal(dst, r["id"]!.GetValue<long>());
        Assert.Equal("paused", f.Db.GetStatus(dst)!.Status);
    }

    [Fact]
    public void Csv_export_bleibt_unveraendert()
    {
        using var f = new ServerFixture();
        var before = f.Req("/api/export.csv").Body;
        foreach (var g in f.Db.Games())
            f.Db.SetStatus(g.Id, GameStatuses.Finished, "2026-01-01", ServerFixture.Now);
        Assert.Equal(before, f.Req("/api/export.csv").Body);
        Assert.StartsWith("﻿Spiel;Quelle;Start;Ende;Dauer (Minuten);Ausgeschlossen\r\n", f.Req("/api/export.csv").Text);
    }
}
