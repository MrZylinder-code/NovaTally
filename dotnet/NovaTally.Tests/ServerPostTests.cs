using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Library;

namespace NovaTally.Tests;

/// <summary>Alle POST-Routen (übertragen aus <c>ApiTest</c>, <c>DatenpflegeApiTest</c>, <c>ArtApiTest</c>,
/// <c>KomfortEinstellungenApiTest</c>, <c>WochenrueckblickApiTest</c> und <c>SteamApiTest</c>).</summary>
public sealed class ServerPostTests : IDisposable
{
    private readonly ServerFixture _f = new();

    public void Dispose() => _f.Dispose();

    private static string Err(ServerFixture.Response r) => r.Json!["error"]!.GetValue<string>();

    /// <summary>Wartet, bis <paramref name="done"/> gilt (verzögerte Aktionen des Servers), höchstens 15 s –
    /// feste Wartezeiten reichen auf langsamen CI-Rechnern nicht immer.</summary>
    private static void WaitUntil(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (!done() && DateTime.UtcNow < until)
            Thread.Sleep(20);
    }

    private static int Count<T>(List<T> list)
    {
        lock (list)
            return list.Count;
    }

    [Fact]
    public void Post_aktionen()
    {
        long gid = _f.Db.GameByKey("steam:730")!.Id;
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/{gid}/rename", new { name = "CS2" }).Status);
        Assert.Equal("CS2", _f.Db.Game(gid)!.Name);
        Assert.Equal(HttpStatusCode.BadRequest, _f.Req($"/api/game/{gid}/rename", new { name = "  " }).Status);
        Assert.Equal(HttpStatusCode.BadRequest, _f.Req($"/api/game/{gid}/rename", new { name = new string('x', 201) }).Status);
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/{gid}/ignore", new { ignored = true }).Status);
        Assert.Contains(gid, _f.Req("/api/settings").Json!["ignored"]!.AsArray().Select(g => g!["id"]!.GetValue<long>()));
        Assert.DoesNotContain(gid, _f.Req("/api/games").Json!.AsArray().Select(g => g!["id"]!.GetValue<long>()));
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/{gid}/ignore", new { ignored = false }).Status);
        Assert.Equal(HttpStatusCode.NotFound, _f.Req("/api/game/999999/rename", new { name = "x" }).Status);

        long sid = _f.Db.GameSessions(gid)[^1].Id;
        long before = _f.Db.SessionCount();
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/session/{sid}/delete", new { }).Status);
        Assert.Equal(before - 1, _f.Db.SessionCount());
        var again = _f.Req($"/api/session/{sid}/delete", new { });
        Assert.Equal(HttpStatusCode.NotFound, again.Status);
        Assert.Equal("Sitzung nicht gefunden oder läuft noch", Err(again));

        var add = _f.Req("/api/games/add", new { exe = "/opt/spiel/spiel.exe", name = "Mein Spiel" });
        Assert.Equal(HttpStatusCode.OK, add.Status);
        Assert.Equal("manual", _f.Db.Game(add.Json!["id"]!.GetValue<long>())!.Source);
        Assert.Equal("EXE-Pfad und Name werden benötigt", Err(_f.Req("/api/games/add", new { exe = "x.exe" })));

        var st = _f.Req("/api/settings", new { paused = true, theme = "light", extra_folders = new[] { _f.Temp.Dir } });
        Assert.Equal(HttpStatusCode.OK, st.Status);
        Assert.True(st.Json!["paused"]!.GetValue<bool>());
        Assert.Equal("light", st.Json!["theme"]!.GetValue<string>());
        Assert.Equal(PyOsPath.NormPath(_f.Temp.Dir), st.Json!["extra_folders"]![0]!.GetValue<string>());
        Assert.Equal("Unbekanntes Thema", Err(_f.Req("/api/settings", new { theme = "pink" })));
        Assert.Equal("Ordner nicht gefunden: " + PyOsPath.NormPath("/gibt/es/nicht"),
                     Err(_f.Req("/api/settings", new { extra_folders = new[] { "/gibt/es/nicht" } })));
        Assert.Equal("Liste von Ordnern erwartet", Err(_f.Req("/api/settings", new { extra_folders = "abc" })));
        _f.Req("/api/settings", new { paused = false, theme = "dark", extra_folders = Array.Empty<string>() });
        Assert.Equal("[]", _f.Db.GetSettingJson("extra_folders")!.ToJsonString());
    }

    [Fact]
    public void Einstellungen_ganz_oder_gar_nicht()
    {
        // Erst wird alles geprüft: Scheitert theme, ist auch paused nicht gespeichert (1.x übernahm Feld für Feld)
        Assert.Equal(HttpStatusCode.BadRequest, _f.Req("/api/settings", new { paused = true, theme = 5 }).Status);
        Assert.Null(_f.Db.GetSettingJson("paused"));
        Assert.Equal(HttpStatusCode.BadRequest, _f.Req("/api/settings", new { theme = "light", break_reminder_hours = 9 }).Status);
        Assert.Null(_f.Db.GetSettingJson("theme"));
        Assert.Equal("Autostart ist nur unter Windows (und nicht im Demo-Modus) möglich",
                     Err(_f.Req("/api/settings", new { autostart = false })));
        Assert.True(_f.Req("/api/settings", new { update_auto = 1 }).Json!["update_auto"]!.GetValue<bool>());
        Assert.False(_f.Req("/api/settings", new { update_auto = "" }).Json!["update_auto"]!.GetValue<bool>());
        // gespeichert wird JSON-Text wie json.dumps in Python
        _f.Req("/api/settings", new { extra_folders = new[] { _f.Temp.Dir, _f.Temp.Dir + "/" } });
        var stored = _f.Db.One("SELECT value FROM settings WHERE key='extra_folders'", r => r.GetString(0))!;
        Assert.Equal("[" + PyJson.Dumps(JsonValue.Create(PyOsPath.NormPath(_f.Temp.Dir))) + "]", stored);
    }

    [Fact]
    public void Kaputtes_json()
    {
        Assert.Equal("Ungültiges JSON", Err(_f.Req("/api/settings", "{nope")));
        Assert.Equal("Ungültiges JSON", Err(_f.Req("/api/settings", raw: [0xff, 0xfe])));
        Assert.Equal("JSON-Objekt erwartet", Err(_f.Req("/api/settings", "[1, 2]")));
        Assert.Equal("JSON-Objekt erwartet", Err(_f.Req("/api/settings", "null")));
        Assert.Equal(HttpStatusCode.OK, _f.Req("/api/settings", raw: []).Status);  // leer = {}
        var big = _f.Req("/api/settings", raw: Encoding.UTF8.GetBytes("{\"x\": \"" + new string('a', 70000) + "\"}"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.Status);
        Assert.Equal("Anfrage zu groß", Err(big));
        // doppelte Schlüssel: der letzte gilt (json.loads)
        Assert.Equal("light", _f.Req("/api/settings", "{\"theme\": \"pink\", \"theme\": \"light\"}").Json!["theme"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, _f.Req("/api/gibts-nicht", new { }).Status);
        var root = _f.Req("/", new { }, api: false);  // POST außerhalb von /api/: unbekannter Endpunkt (wie Python)
        Assert.Equal((HttpStatusCode.NotFound, "Unbekannter Endpunkt"), (root.Status, Err(root)));
        Assert.Equal(HttpStatusCode.Forbidden, _f.Req("/api/settings", new { }, api: false).Status);
    }

    [Fact]
    public void Werte_wie_python_umgewandelt()
    {
        long gid = _f.Db.GameByKey("steam:730")!.Id;
        _f.Req($"/api/game/{gid}/rename", new { name = 123 });
        Assert.Equal("123", _f.Db.Game(gid)!.Name);
        _f.Req($"/api/game/{gid}/rename", new { name = 1.5 });
        Assert.Equal("1.5", _f.Db.Game(gid)!.Name);
        _f.Req($"/api/game/{gid}/rename", new { name = true });
        Assert.Equal("True", _f.Db.Game(gid)!.Name);
        _f.Req($"/api/game/{gid}/rename", "{\"name\": [1, \"a\"]}");
        Assert.Equal("[1, 'a']", _f.Db.Game(gid)!.Name);
        _f.Req($"/api/game/{gid}/rename", "{\"name\": {\"a\": null}}");
        Assert.Equal("{'a': None}", _f.Db.Game(gid)!.Name);
        _f.Req($"/api/game/{gid}/rename", "{\"name\": 1e16}");
        Assert.Equal("1e+16", _f.Db.Game(gid)!.Name);
        Assert.Equal(HttpStatusCode.BadRequest, _f.Req($"/api/game/{gid}/rename", new { name = 0 }).Status);  // 0 ist falsch → ""
        // ignored: Wahrheitswert wie bool()
        _f.Req($"/api/game/{gid}/ignore", new { ignored = "nein" });
        Assert.True(_f.Db.Game(gid)!.Ignored);
        _f.Req($"/api/game/{gid}/ignore", new { ignored = Array.Empty<int>() });
        Assert.False(_f.Db.Game(gid)!.Ignored);
        _f.Req($"/api/game/{gid}/ignore", new { });
        Assert.True(_f.Db.Game(gid)!.Ignored);  // Vorgabe True
    }

    [Fact]
    public void Spielprogramm_waehlen()
    {
        long gid = _f.Db.Games()[0].Id;
        _f.Db.RecordExe(_f.Db.Game(gid)!.Key, "game.exe", "Game.exe", 1000);
        var d = _f.Req($"/api/game/{gid}").Json!;
        Assert.Null(d["only_exe"]);
        Assert.Equal("""[{"exe":"game.exe","display":"Game.exe","last_seen":1000}]""", d["exes"]!.ToJsonString());
        var r = _f.Req($"/api/game/{gid}/only_exe", new { exe = "Game.exe" });
        Assert.Equal((HttpStatusCode.OK, "game.exe"), (r.Status, r.Json!["only_exe"]!.GetValue<string>()));
        Assert.Equal("game.exe", _f.Req($"/api/game/{gid}").Json!["only_exe"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.BadRequest, _f.Req($"/api/game/{gid}/only_exe", new { exe = "C:\\x\\game.exe" }).Status);
        Assert.Equal(HttpStatusCode.BadRequest, _f.Req($"/api/game/{gid}/only_exe", new { exe = "  " }).Status);
        Assert.Equal("\"spiel.exe\"", _f.Req($"/api/game/{gid}/only_exe", new { exe = " \"Spiel.EXE\" " }).Json!["only_exe"]!.ToJsonString());
        Assert.Null(_f.Req($"/api/game/{gid}/only_exe", "{\"exe\": null}").Json!["only_exe"]);
        Assert.Null(_f.Db.Game(gid)!.OnlyExe);
        Assert.Equal(HttpStatusCode.NotFound, _f.Req("/api/game/999999/only_exe", new { exe = "x.exe" }).Status);
    }

    [Fact]
    public void Fehlender_gespeicherter_ordner_sperrt_die_liste_nicht()
    {
        string usb = Path.Combine(_f.Temp.Dir, "usb"), neu = Path.Combine(_f.Temp.Dir, "neu");
        Directory.CreateDirectory(usb);
        Directory.CreateDirectory(neu);
        Assert.Equal(HttpStatusCode.OK, _f.Req("/api/settings", new { extra_folders = new[] { usb } }).Status);
        Directory.Delete(usb);  // die Platte ist abgezogen
        var st = _f.Req("/api/settings", new { extra_folders = new[] { usb, neu } });
        Assert.Equal(HttpStatusCode.OK, st.Status);
        Assert.Equal([PyOsPath.NormPath(usb), PyOsPath.NormPath(neu)], st.Json!["extra_folders"]!.AsArray().Select(f => f!.GetValue<string>()));
        // was neu dazukommt, muss es weiterhin geben
        Assert.Equal("Ordner nicht gefunden: " + PyOsPath.NormPath("/gibt/es/nicht"),
                     Err(_f.Req("/api/settings", new { extra_folders = new[] { usb, neu, "/gibt/es/nicht" } })));
        Assert.Equal(HttpStatusCode.OK, _f.Req("/api/settings", new { extra_folders = new[] { usb } }).Status);
        Assert.Equal(HttpStatusCode.OK, _f.Req("/api/settings", new { extra_folders = Array.Empty<string>() }).Status);
        // einmal entfernt, ist der fehlende Ordner wieder ein neuer
        Assert.Equal(HttpStatusCode.BadRequest, _f.Req("/api/settings", new { extra_folders = new[] { usb } }).Status);
    }

    [Fact]
    public void Bibliothek_ausschliessen()
    {
        _f.Ctx.SetLibraryCache([new LibraryEntry("/x/wallpaper_engine", "folder:wallpaper", "Wallpaper App", "custom", null)]);
        var r = _f.Req("/api/library/ignore", new { key = "folder:wallpaper", ignored = true });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        long id = r.Json!["id"]!.GetValue<long>();
        Assert.True(_f.Db.Game(id)!.Ignored);
        Assert.Equal("/x/wallpaper_engine", _f.Db.Game(id)!.Path);
        var st = _f.Req("/api/settings").Json!;
        Assert.True(st["libraries"]![0]!["games"]![0]!["ignored"]!.GetValue<bool>());
        Assert.Contains("Wallpaper App", st["ignored"]!.AsArray().Select(g => g!["name"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.OK, _f.Req("/api/library/ignore", new { key = "folder:wallpaper", ignored = false }).Status);
        Assert.False(_f.Db.Game(id)!.Ignored);
        Assert.Equal(HttpStatusCode.NotFound, _f.Req("/api/library/ignore", new { key = "gibt:esnicht" }).Status);
        // zusammengeführt: das Ziel wird ausgeschlossen
        var a = _f.Db.GameByKey("steam:730")!;
        var b = _f.Db.GameByKey("steam:1086940")!;
        _f.Db.MergeGames(a.Id, b.Id);
        Assert.Equal(b.Id, _f.Req("/api/library/ignore", new { key = "steam:730" }).Json!["id"]!.GetValue<long>());
        Assert.True(_f.Db.Game(b.Id)!.Ignored);
        // ...und die Einstellungen zeigen beide Einträge der Bibliothek als ausgeschlossen
        _f.Ctx.SetLibraryCache([new LibraryEntry("/x/cs2", "steam:730", "Counter-Strike 2", "steam", "730"),
                                new LibraryEntry("/x/bg3", "steam:1086940", "Baldur's Gate 3", "steam", "1086940")]);
        List<bool> Shown() => _f.Req("/api/settings").Json!["libraries"]![0]!["games"]!.AsArray()
            .Select(g => g!["ignored"]!.GetValue<bool>()).ToList();
        Assert.Equal([true, true], Shown());
        // auch über die Nummer des zusammengeführten Eintrags ist das Ziel gemeint
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/{a.Id}/ignore", new { ignored = false }).Status);
        Assert.False(_f.Db.Game(b.Id)!.Ignored);
        Assert.Equal([false, false], Shown());
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/{a.Id}/rename", new { name = "BG3" }).Status);
        Assert.Equal("BG3", _f.Db.Game(b.Id)!.Name);
    }

    [Fact]
    public void Update_pruefen_und_installieren()
    {
        var fake = (FakeUpdates)_f.Ctx.Updates;
        var calls = new List<IReadOnlyList<string>>();
        fake.OnCheck = () => new JsonObject
        {
            ["mode"] = "exe", ["current"] = "1.0.1", ["latest"] = "9.9.9", ["newer"] = true, ["notes"] = "- Neu",
            ["url"] = "https://github.com/x", ["installable"] = true, ["exe_url"] = "geheim-intern",
        };
        fake.OnInstall = _ => ["neue.exe", "--updated"];
        _f.Ctx.RequestRestart = c =>
        {
            lock (calls)
                calls.Add(c);
        };
        Assert.Equal(HttpStatusCode.BadRequest, _f.Req("/api/update/install", new { }).Status);  // erst prüfen
        Assert.Equal(HttpStatusCode.OK, _f.Req("/api/update/check").Status);
        var r = _f.Req("/api/update/install", new { });
        Assert.Equal((HttpStatusCode.OK, true), (r.Status, r.Json!["restarting"]!.GetValue<bool>()));
        WaitUntil(() => Count(calls) > 0);
        lock (calls)
            Assert.Equal(["neue.exe", "--updated"], Assert.Single(calls));
        Assert.True(_f.Req("/api/settings", new { update_auto = true }).Json!["update_auto"]!.GetValue<bool>());
        Assert.False(_f.Req("/api/settings", new { update_auto = false }).Json!["update_auto"]!.GetValue<bool>());
        fake.OnInstall = _ => throw new UpdateError("Die Prüfsumme stimmt nicht");
        var bad = _f.Req("/api/update/install", new { });
        Assert.Equal((HttpStatusCode.InternalServerError, "Die Prüfsumme stimmt nicht"), (bad.Status, Err(bad)));
    }

    [Fact]
    public void Update_per_installer()
    {
        var fake = (FakeUpdates)_f.Ctx.Updates;
        fake.OnInstall = _ => null;  // Installer übernimmt
        _f.Ctx.UpdateInfo = new JsonObject { ["newer"] = true, ["installable"] = true, ["latest"] = "9.9.9" };
        int quit = 0;
        _f.Ctx.RequestQuit = () => Interlocked.Increment(ref quit);
        var r = _f.Req("/api/update/install", new { });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.True(r.Json!["installer"]!.GetValue<bool>());
        Assert.False(r.Json!["restarting"]!.GetValue<bool>());
        WaitUntil(() => Volatile.Read(ref quit) > 0);
        Assert.Equal(1, quit);
    }

    [Fact]
    public void Kein_update_im_demo_modus()
    {
        using var f = new ServerFixture(demo: true);
        Assert.Equal("Im Demo-Modus wird nicht aktualisiert.", Err(f.Req("/api/update/install", new { })));
        Assert.Equal("Im Demo-Modus wird nichts übernommen.", Err(f.Req("/api/steam/import", new { })));
        Assert.False(f.Req("/api/settings").Json!["steam_import"]!["available"]!.GetValue<bool>());
    }

    [Fact]
    public void Kopie_hinweis_und_wechsel()
    {
        var calls = new List<IReadOnlyList<string>>();
        _f.Ctx.RequestRestart = c =>
        {
            lock (calls)
                calls.Add(c);
        };
        Assert.Null(_f.Req("/api/status").Json!["copy"]);
        Assert.Equal(HttpStatusCode.Conflict, _f.Req("/api/copy/switch", new { }).Status);  // läuft schon die installierte
        _f.Ctx.CopyInfo = new Server.CopyInfo("D:\\Downloads\\NovaTally.exe", "C:\\Prog\\NovaTally.exe");
        Assert.Equal("C:\\Prog\\NovaTally.exe", _f.Req("/api/status").Json!["copy"]!["installed"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, _f.Req("/api/copy/switch", new { }).Status);
        WaitUntil(() => Count(calls) > 0);
        lock (calls)
            Assert.Equal(["C:\\Prog\\NovaTally.exe"], Assert.Single(calls));
    }

    [Fact]
    public void Sauber_beenden_und_fenster()
    {
        Assert.Equal((HttpStatusCode.Conflict, "Beenden nicht möglich"), (_f.Req("/api/quit", new { }).Status, Err(_f.Req("/api/quit", new { }))));
        Assert.Equal("Kein Fenster verfügbar", Err(_f.Req("/api/window/show", new { })));
        int quit = 0, shown = 0;
        _f.Ctx.RequestQuit = () => Interlocked.Increment(ref quit);
        _f.Ctx.ShowWindow = () => Interlocked.Increment(ref shown);
        Assert.Equal(HttpStatusCode.OK, _f.Req("/api/quit", new { }).Status);
        Assert.Equal(HttpStatusCode.OK, _f.Req("/api/window/show", new { }).Status);
        Assert.Equal(1, shown);  // sofort
        WaitUntil(() => Volatile.Read(ref quit) > 0);
        Assert.Equal(1, quit);   // verzögert (0,3 s)
    }

    [Fact]
    public void Sitzung_nachtragen_und_bearbeiten()
    {
        long gid = _f.Db.Games()[0].Id;
        long end = (long)ServerFixture.Now - 10 * 86400;
        var r = _f.Req("/api/session/add", new { game_id = gid, start = end - 3600, end });
        if (r.Status == HttpStatusCode.Conflict)  // Demo-Daten haben dort zufällig schon eine Sitzung
        {
            end -= 400 * 86400;
            r = _f.Req("/api/session/add", new { game_id = gid, start = end - 3600, end });
        }
        Assert.Equal(HttpStatusCode.OK, r.Status);
        long sid = r.Json!["id"]!.GetValue<long>();
        Assert.Equal(3600, _f.Db.Session(sid)!.End - _f.Db.Session(sid)!.Start);

        // Überschneidung mit sich selbst ist beim Bearbeiten erlaubt, mit einer anderen nicht
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/session/{sid}/edit", new { start = end - 1800, end }).Status);
        Assert.Equal(end - 1800, _f.Db.Session(sid)!.Start);
        var overlap = _f.Req("/api/session/add", new { game_id = gid, start = end - 600, end = end + 60 });
        Assert.Equal(HttpStatusCode.Conflict, overlap.Status);
        var lt = T.Berlin;
        Assert.Equal($"Überschneidet sich mit einer anderen Sitzung dieses Spiels ({lt.FromUnix(end - 1800):dd.MM.yyyy HH:mm} – {lt.FromUnix(end):HH:mm})",
                     Err(overlap));

        long now = (long)ServerFixture.Now;
        foreach (var (bad, text) in new (object, string)[]
                 {
                     (new { start = end, end = end - 60 }, "Das Ende muss nach dem Start liegen"),
                     (new { start = end - 30, end }, "Eine Sitzung muss mindestens 1 Minute dauern"),
                     (new { start = end - 3 * 86400, end }, "Eine Sitzung darf höchstens 48 Stunden dauern"),
                     (new { start = now, end = now + 7200 }, "Das Ende liegt in der Zukunft"),
                     (new { start = "gestern", end }, "Start und Ende werden benötigt"),
                     (new { start = true, end }, "Start und Ende werden benötigt"),
                     (new { end }, "Start und Ende werden benötigt"),
                     (new { start = 100, end = 200 }, "Bitte ein gültiges Datum angeben"),
                     (new { start = 1e300, end = 1e300 + 100 }, "Das Ende liegt in der Zukunft"),
                 })
        {
            var b = _f.Req($"/api/session/{sid}/edit", bad);
            Assert.Equal(HttpStatusCode.BadRequest, b.Status);
            Assert.Equal(text, Err(b));
        }
        // Gleitkomma wird abgeschnitten wie int()
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/session/{sid}/edit", new { start = end - 1800.9, end = end + 0.9 }).Status);
        Assert.Equal((end - 1801, end), (_f.Db.Session(sid)!.Start, _f.Db.Session(sid)!.End));
        Assert.Equal(HttpStatusCode.NotFound, _f.Req("/api/session/999999/edit", new { start = end - 600, end }).Status);
        Assert.Equal(HttpStatusCode.NotFound, _f.Req("/api/session/add", new { game_id = 999999, start = end - 600, end }).Status);
        Assert.Equal(HttpStatusCode.NotFound, _f.Req("/api/session/add", new { game_id = "x", start = end - 600, end }).Status);
        // game_id als Text geht (int("5")), zusammengeführte Spiele zählen beim Ziel
        var g2 = _f.Db.Games()[1];
        var ok = _f.Req("/api/session/add", new { game_id = $" {g2.Id} ", start = end - 400 * 86400 - 600, end = end - 400 * 86400 });
        Assert.Equal(HttpStatusCode.OK, ok.Status);
        // 1e400 ist in Python unendlich → OverflowError → interner Fehler
        Assert.Equal(HttpStatusCode.InternalServerError, _f.Req("/api/session/add", "{\"game_id\": 1e400}").Status);
    }

    [Fact]
    public void Laufende_sitzung_nicht_bearbeiten()
    {
        long sid = _f.Db.OpenSessions()[0].Id;
        long now = (long)ServerFixture.Now;
        var r = _f.Req($"/api/session/{sid}/edit", new { start = now - 600, end = now });
        Assert.Equal((HttpStatusCode.Conflict, "Die Sitzung läuft noch"), (r.Status, Err(r)));
        Assert.Equal(HttpStatusCode.NotFound, _f.Req($"/api/session/{sid}/delete", new { }).Status);
    }

    [Fact]
    public void Zusammenfuehren_legt_vorher_sicherung_an()
    {
        var games = _f.Db.Games();
        var (a, b) = (games[0], games[1]);
        int nA = _f.Db.GameSessions(a.Id).Count, nB = _f.Db.GameSessions(b.Id).Count;
        var r = _f.Req($"/api/game/{a.Id}/merge", new { into = b.Id });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Equal(b.Id, r.Json!["id"]!.GetValue<long>());
        Assert.True(r.Json!["moved"]!.GetValue<int>() > 0);
        Assert.True(_f.Db.GameSessions(b.Id).Count <= nA + nB);
        Assert.DoesNotContain(a.Id, _f.Req("/api/games").Json!.AsArray().Select(g => g!["id"]!.GetValue<long>()));
        Assert.Contains(Backup.ListBackups(_f.Db, T.Berlin), x => x.Name.Contains("vor-zusammenfuehren"));
        Assert.Equal(HttpStatusCode.NotFound, _f.Req($"/api/game/{a.Id}/merge", new { into = b.Id }).Status);
        Assert.Equal("Bitte ein anderes Spiel wählen", Err(_f.Req($"/api/game/{b.Id}/merge", new { into = b.Id })));
        Assert.Equal(HttpStatusCode.NotFound, _f.Req($"/api/game/{b.Id}/merge", new { into = "x" }).Status);
        Assert.Equal(HttpStatusCode.NotFound, _f.Req($"/api/game/{b.Id}/merge", new { }).Status);
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/{games[2].Id}/merge", new { into = $"{b.Id}" }).Status);  // int("…")
    }

    [Fact]
    public void Sicherung_per_knopf()
    {
        var r = _f.Req("/api/backup", new { });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.True(File.Exists(r.Json!["path"]!.GetValue<string>()));
        Assert.Equal(1, r.Json!["backup"]!["count"]!.GetValue<int>());
        Assert.EndsWith("-manuell.db", r.Json!["path"]!.GetValue<string>());
        var s = _f.Req("/api/settings").Json!["backup"]!;
        Assert.Equal(1, s["count"]!.GetValue<int>());
        Assert.Equal(ServerFixture.Now, s["last"]!.GetValue<double>());
    }

    [Fact]
    public void Eigenes_bild_hochladen_zeigen_entfernen()
    {
        long gid = _f.Db.Games()[0].Id;
        var png = Art.PngEncode(4, 3, Enumerable.Repeat(new byte[] { 200, 40, 30, 255 }, 12).SelectMany(x => x).ToArray());
        Assert.Equal(HttpStatusCode.NotFound, _f.Req($"/art/{gid}/cover", api: false).Status);
        var up = _f.Req($"/api/game/{gid}/cover", raw: png);
        Assert.Equal(HttpStatusCode.OK, up.Status);
        long version = up.Json!["cover"]!.GetValue<long>();
        Assert.Equal((long)(ServerFixture.Now * 1000), version);
        var img = _f.Req($"/art/{gid}/cover?v={version}", api: false);  // <img> schickt keinen X-NovaTally-Header
        Assert.Equal(png, img.Body);
        Assert.Equal("image/png", img.Header("Content-Type"));
        Assert.Contains("blob:", img.Header("Content-Security-Policy"));
        Assert.Equal(version, _f.Req($"/api/game/{gid}").Json!["cover"]!.GetValue<long>());
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/{gid}/cover/remove", new { }).Status);
        Assert.Equal(HttpStatusCode.NotFound, _f.Req($"/art/{gid}/cover", api: false).Status);
        Assert.Null(_f.Req($"/api/game/{gid}").Json!["cover"]);
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/{gid}/cover/remove", new { }).Status);  // zweimal geht
    }

    [Fact]
    public void Upload_wird_geprueft()
    {
        long gid = _f.Db.Games()[0].Id;
        var svg = _f.Req($"/api/game/{gid}/cover", raw: Encoding.UTF8.GetBytes("<svg onload=alert(1)>"));
        Assert.Equal(HttpStatusCode.BadRequest, svg.Status);
        Assert.Contains("PNG", Err(svg));
        Assert.Equal(HttpStatusCode.NotFound, _f.Req("/api/game/9999/cover", raw: [0x89]).Status);
        Assert.Equal(HttpStatusCode.Forbidden,
                     _f.Req($"/api/game/{gid}/cover", raw: [0x89], headers: new Dictionary<string, string> { ["X-NovaTally"] = "0" }, api: false).Status);
        Assert.Equal("Kein Bild übertragen", Err(_f.Req($"/api/game/{gid}/cover", raw: [])));
        var big = _f.Req($"/api/game/{gid}/cover", raw: new byte[Art.MaxUpload + 1]);
        Assert.Equal((HttpStatusCode.RequestEntityTooLarge, "Das Bild ist zu groß (max. 10 MB)."), (big.Status, Err(big)));
    }

    [Fact]
    public void Pausen_erinnerung_speichern_und_lesen()
    {
        Assert.Equal(0, _f.Req("/api/settings").Json!["break_reminder_hours"]!.GetValue<int>());
        var r = _f.Req("/api/settings", new { break_reminder_hours = 2 });
        Assert.Equal((HttpStatusCode.OK, 2), (r.Status, r.Json!["break_reminder_hours"]!.GetValue<int>()));
        Assert.Equal("2", _f.Db.GetSettingJson("break_reminder_hours")!.ToJsonString());
        foreach (var bad in new[] { "5", "-1", "1.5", "\"2\"", "true", "null" })
            Assert.Equal(HttpStatusCode.BadRequest, _f.Req("/api/settings", $"{{\"break_reminder_hours\": {bad}}}").Status);
        Assert.Equal(2, _f.Req("/api/settings").Json!["break_reminder_hours"]!.GetValue<int>());
        Assert.Equal(3, _f.Req("/api/settings", "{\"break_reminder_hours\": 3.0}").Json!["break_reminder_hours"]!.GetValue<int>());
        Assert.Equal("3", _f.Db.GetSettingJson("break_reminder_hours")!.ToJsonString());
        Assert.Equal(0, _f.Req("/api/settings", new { break_reminder_hours = 0 }).Json!["break_reminder_hours"]!.GetValue<int>());
    }

    [Fact]
    public void Tray_spiel_abschalten_meldet_aenderung()
    {
        int calls = 0;
        _f.Ctx.OnChange = () => Interlocked.Increment(ref calls);
        var r = _f.Req("/api/settings", new { tray_show_game = false });
        Assert.Equal((HttpStatusCode.OK, false), (r.Status, r.Json!["tray_show_game"]!.GetValue<bool>()));
        Assert.Equal(1, calls);
        _f.Req("/api/settings", new { paused = true });
        Assert.Equal(2, calls);
        _f.Ctx.OnChange = () => throw new InvalidOperationException("Tray weg");
        Assert.Equal(HttpStatusCode.OK, _f.Req("/api/settings", new { paused = false }).Status);  // Fehler im Tray stört nicht
    }

    [Fact]
    public void Wochenrueckblick_einmal_pro_woche_und_abschaltbar()
    {
        using var f = new ServerFixture(demo: false, fill: false);
        var g = f.Db.GetOrCreateGame("steam:1", "A", "steam", "1");
        var w = f.Req("/api/weekly").Json!;
        Assert.False(w["due"]!.GetValue<bool>());  // noch nichts gespielt
        var monday = DateOnly.ParseExact(w["week"]!.GetValue<string>(), "yyyy-MM-dd");
        double start = T.Berlin.Midnight(monday) + 2 * 86400 + 10 * 3600;
        f.Db.AddSession(g.Id, start, start + 5400);
        w = f.Req("/api/weekly").Json!;
        Assert.True(w["due"]!.GetValue<bool>());
        Assert.Equal((5400, "A"), (w["total"]!.GetValue<int>(), w["top"]![0]!["name"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.BadRequest, f.Req("/api/weekly/seen", new { week = "quatsch" }).Status);
        Assert.Equal(HttpStatusCode.BadRequest, f.Req("/api/weekly/seen", new { week = 20261123 }).Status);
        Assert.Equal(HttpStatusCode.OK, f.Req("/api/weekly/seen", new { week = w["week"]!.GetValue<string>() }).Status);
        Assert.Equal(w["week"]!.GetValue<string>(), f.Db.GetSettingJson("last_weekly_seen")!.GetValue<string>());
        Assert.False(f.Req("/api/weekly").Json!["due"]!.GetValue<bool>());
        f.Req("/api/weekly/seen", new { week = "2000-01-03" });  // nie zurückdrehen
        Assert.Equal(w["week"]!.GetValue<string>(), f.Db.GetSettingJson("last_weekly_seen")!.GetValue<string>());
        f.Db.SetSetting("last_weekly_seen", (JsonNode?)null);
        Assert.Equal(HttpStatusCode.OK, f.Req("/api/weekly/seen", new { }).Status);  // ohne Woche: die aktuelle
        Assert.Equal(w["week"]!.GetValue<string>(), f.Db.GetSettingJson("last_weekly_seen")!.GetValue<string>());
        Assert.False(f.Req("/api/settings", new { weekly_review = false }).Json!["weekly_review"]!.GetValue<bool>());
        w = f.Req("/api/weekly").Json!;
        Assert.Equal((false, false), (w["enabled"]!.GetValue<bool>(), w["due"]!.GetValue<bool>()));
    }

    private const string LocalConfig = """
        "UserLocalConfigStore"
        {
        	"Software" { "Valve" { "Steam" {
        		"apps"
        		{
        			"730" { "LastPlayed" "1700000000" "Playtime" "600" "Playtime2wks" "60" "cloud" { "quota" "1" } }
        			"440" { "playtime" "30" }
        			"228980" { "Playtime" "999" }
        			"20" { "Playtime" "0" }
        		}
        	} } }
        }
        """;

    [Fact]
    public void Steam_import_und_entfernen()
    {
        var steam = Path.Combine(_f.Temp.Dir, "Steam");
        _f.Ctx.SteamPath = steam;
        var none = _f.Req("/api/steam/import", new { });
        Assert.Equal(HttpStatusCode.NotFound, none.Status);  // keine Datei
        Assert.StartsWith("Keine Steam-Spielzeit gefunden.", Err(none));
        var f = Path.Combine(steam, "userdata", "1", "config", "localconfig.vdf");
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, LocalConfig);
        var r = _f.Req("/api/steam/import", new { });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Equal(2, r.Json!["apps"]!.GetValue<int>());  // 228980 (Redistributables) fehlt
        Assert.True(r.Json!["ok"]!.GetValue<bool>());
        Assert.True(r.Json!["steam_import"]!["available"]!.GetValue<bool>());
        Assert.Equal((long)ServerFixture.Now, r.Json!["steam_import"]!["last"]!.GetValue<long>());
        int stored = r.Json!["stored"]!.GetValue<int>();
        Assert.Equal(stored, _f.Req("/api/settings").Json!["steam_import"]!["count"]!.GetValue<int>());
        var rm = _f.Req("/api/steam/import/remove", new { });
        Assert.Equal((HttpStatusCode.OK, stored, 0),
                     (rm.Status, rm.Json!["removed"]!.GetValue<int>(), rm.Json!["steam_import"]!["count"]!.GetValue<int>()));
    }

    [Fact]
    public void Steam_import_ohne_demo_daten()
    {
        using var f = new ServerFixture(demo: false, fill: false);
        var steam = Path.Combine(f.Temp.Dir, "Steam");
        f.Ctx.SteamPath = steam;
        var file = Path.Combine(steam, "userdata", "1", "config", "localconfig.vdf");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, LocalConfig);
        var r = f.Req("/api/steam/import", new { });
        Assert.Equal((2, 2, 0), (r.Json!["apps"]!.GetValue<int>(), r.Json!["stored"]!.GetValue<int>(), r.Json!["known"]!.GetValue<int>()));
    }
}
