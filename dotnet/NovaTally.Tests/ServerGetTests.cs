using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Library;
using NovaTally.Server;

namespace NovaTally.Tests;

/// <summary>Alle GET-Routen (übertragen aus <c>ApiTest</c>, <c>ArtApiTest</c> und <c>WochenrueckblickApiTest</c>).</summary>
public sealed class ServerGetTests : IDisposable
{
    private readonly ServerFixture _f = new();

    public void Dispose() => _f.Dispose();

    [Fact]
    public void Alle_get_endpunkte_liefern_json()
    {
        long gid = _f.Db.Games()[0].Id;
        var paths = new List<string> { "/api/ping", "/api/status", "/api/games", $"/api/game/{gid}", "/api/sessions?limit=50",
                                       "/api/processes", "/api/settings", "/api/weekly" };
        paths.AddRange(new[] { "7", "30", "90", "365", "all", "quatsch" }.Select(r => $"/api/overview?range={r}"));
        foreach (var path in paths)
        {
            var r = _f.Req(path);
            Assert.Equal(HttpStatusCode.OK, r.Status);
            Assert.Contains("application/json", r.Header("Content-Type"));
            Assert.NotNull(r.Json);
            Assert.Null(r.Header("Access-Control-Allow-Origin"));
            Assert.Equal("no-store", r.Header("Cache-Control"));
            Assert.Equal("nosniff", r.Header("X-Content-Type-Options"));
            Assert.Equal("no-referrer", r.Header("Referrer-Policy"));
        }
        var status = _f.Req("/api/status").Json!;
        Assert.Equal("Hades II", status["running"]![0]!["name"]!.GetValue<string>());
        Assert.Equal(ServerFixture.Now, status["now"]!.GetValue<double>());
        Assert.Equal("Test", status["tracker_note"]!.GetValue<string>());
        Assert.False(status["tracking"]!.GetValue<bool>());
        Assert.Null(status["update"]);
        Assert.Equal(50, _f.Req("/api/sessions?limit=50").Json!.AsArray().Count);
    }

    [Fact]
    public void Ping_und_version()
    {
        var r = _f.Req("/api/ping").Json!;
        Assert.Equal("NovaTally", r["app"]!.GetValue<string>());
        Assert.Equal(AppInfo.Version, r["version"]!.GetValue<string>());
        Assert.False(r["auth"]!.GetValue<bool>());  // ohne Schlüssel gestartet (Tests, Entwickler-Server)
    }

    [Fact]
    public void Daten_nur_mit_dem_schluessel_der_instanz()
    {
        // Loopback erreichen alle Benutzer des PCs: Daten und Bilder gibt es nur mit dem Schlüssel aus dem Datenordner
        string token = Instance.NewToken();
        using var f = new ServerFixture(demo: false, fill: true, token: token);
        var log = new List<string>();
        f.Ctx.Log = (text, _) => { lock (log) log.Add(text); };
        long gid = f.Db.Games()[0].Id;
        Dictionary<string, string> H(string name, string value) => new() { [name] = value };
        string cookie = Instance.CookieName(f.Port);

        foreach (var path in new[] { "/api/status", "/api/games", "/api/settings", "/api/export.csv", $"/art/{gid}/cover" })
        {
            var denied = f.Req(path);
            Assert.Equal(HttpStatusCode.Forbidden, denied.Status);
            Assert.Equal(Handler.NoAccess, denied.Json!["error"]!.GetValue<string>());
            Assert.True(denied.Json["denied"]!.GetValue<bool>());  // daran erkennt die Seite: dieses Fenster hat keinen Zugriff
        }
        Assert.Equal(HttpStatusCode.Forbidden, f.Req("/api/quit", new { }).Status);
        Assert.Equal(HttpStatusCode.Forbidden, f.Req($"/api/game/{gid}/rename", new { name = "x" }).Status);
        Assert.NotEqual("x", f.Db.Game(gid)!.Name);
        Assert.Equal(HttpStatusCode.Forbidden, f.Req("/api/status", headers: H(Instance.TokenHeader, Instance.NewToken())).Status);
        Assert.Equal(HttpStatusCode.Forbidden, f.Req("/api/status", headers: H("Cookie", $"{cookie}={Instance.NewToken()}")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, f.Req("/api/status", headers: H("Cookie", $"nt1={token}")).Status);  // Cookie eines anderen Ports

        // abgewiesene Anfragen stehen im Log – nur die ersten, damit eine offen gebliebene fremde Seite es nicht füllt
        Assert.Equal(Handler.MaxDeniedLogged, log.Count);
        Assert.Equal(Handler.DeniedLog + "/api/status", log[0]);

        // offen bleibt, was nichts verrät: der Ping (daran erkennt ein zweiter Start, wer den Port hält) und die Oberfläche
        var ping = f.Req("/api/ping");
        Assert.Equal((HttpStatusCode.OK, true), (ping.Status, ping.Json!["auth"]!.GetValue<bool>()));
        foreach (var path in new[] { "/", "/app.js", "/app.css", "/fonts/saira-latin.woff2" })
            Assert.Equal(HttpStatusCode.OK, f.Req(path, api: false).Status);

        // mit Schlüssel: als Kopfzeile (zweiter Start, Skripte) oder als Cookie (Fenster, Browser)
        Assert.Equal(HttpStatusCode.OK, f.Req("/api/status", headers: H(Instance.TokenHeader, token)).Status);
        Assert.False(f.Ctx.PageAuthorized);  // eine Seite hat sich erst mit dem Cookie ausgewiesen
        Assert.Equal(HttpStatusCode.OK, f.Req("/api/status", headers: H("Cookie", $"anderes=1; {cookie}={token}")).Status);
        Assert.True(f.Ctx.PageAuthorized);
        Assert.NotEqual(HttpStatusCode.Forbidden, f.Req($"/art/{gid}/cover", headers: H("Cookie", $"{cookie}={token}"), api: false).Status);
        Assert.Equal(HttpStatusCode.OK, f.Req($"/api/game/{gid}/rename", new { name = "x" }, H(Instance.TokenHeader, token)).Status);
        Assert.Equal(Handler.MaxDeniedLogged, log.Count);  // mit Schlüssel kommt nichts dazu

        // Einstieg: /?t=<Schlüssel> setzt das Cookie und leitet auf die Seite ohne Schlüssel weiter
        var entry = f.Req(Instance.EntryUrl(f.Port, token), api: false);
        Assert.Equal(HttpStatusCode.Found, entry.Status);
        Assert.Equal("/", entry.Header("Location"));
        Assert.Equal($"{cookie}={token}; Path=/; HttpOnly; SameSite=Strict", entry.Header("Set-Cookie"));
        var wrong = f.Req("/?t=" + Instance.NewToken(), api: false);
        Assert.Equal(HttpStatusCode.Forbidden, wrong.Status);
        Assert.Null(wrong.Header("Set-Cookie"));
        Assert.Equal(HttpStatusCode.OK, f.Req("/?x=1", api: false).Status);
        // ohne Schlüssel gestartet, wird ein mitgegebenes t einfach übergangen
        Assert.Equal(HttpStatusCode.OK, _f.Req("/?t=abc", api: false).Status);
    }

    [Fact]
    public void Dateiversion_aus_AppInfo()
    {
        // Directory.Build.props liest AppInfo.Version – daraus Datei- und Produktversion der EXE (Installer, check_build.ps1)
        var asm = typeof(AppInfo).Assembly;
        Assert.Equal(new Version(AppInfo.Version + ".0"), asm.GetName().Version);
        var info = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
        Assert.Equal(AppInfo.Version, info);  // ohne angehängten Git-Stand (+abc123)
    }

    [Fact]
    public void Sicherheit()
    {
        Assert.Equal(HttpStatusCode.Forbidden, _f.Req("/api/ping", api: false).Status);
        Assert.Equal("Header X-NovaTally fehlt", _f.Req("/api/ping", api: false).Json!["error"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Forbidden,
                     _f.Req("/api/ping", headers: new Dictionary<string, string> { ["Host"] = $"boese.example:{_f.Port}" }).Status);
        var page = _f.Req("/", headers: new Dictionary<string, string> { ["Host"] = $"novatally.example:{_f.Port}" }, api: false);
        Assert.Equal(HttpStatusCode.Forbidden, page.Status);  // auch die Oberfläche selbst (DNS-Rebinding)
        Assert.Equal("Ungültiger Host", page.Json!["error"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK,
                     _f.Req("/api/ping", headers: new Dictionary<string, string> { ["Host"] = $"LOCALHOST:{_f.Port}" }).Status);
        Assert.Equal(HttpStatusCode.Forbidden,
                     _f.Req("/api/ping", headers: new Dictionary<string, string> { ["X-NovaTally"] = "2" }, api: false).Status);
        Assert.Equal(HttpStatusCode.NotFound, _f.Req("/api/game/999999").Status);
        Assert.Equal("Spiel nicht gefunden", _f.Req("/api/game/999999").Json!["error"]!.GetValue<string>());
    }

    [Fact]
    public void Statische_dateien()
    {
        foreach (var (path, ctype) in new[] { ("/", "text/html"), ("/index.html", "text/html"), ("/app.js", "javascript"),
                                              ("/app.css", "text/css"), ("/icon.ico", "image/x-icon"), ("/favicon.ico", "image/x-icon"),
                                              ("/fonts/saira-latin.woff2", "font/woff2"), ("/fonts/saira-latin-ext.woff2", "font/woff2") })
        {
            var r = _f.Req(path, api: false);
            Assert.Equal(HttpStatusCode.OK, r.Status);
            Assert.Contains(ctype, r.Header("Content-Type"));
            Assert.Contains("default-src 'self'", r.Header("Content-Security-Policy"));
            Assert.Equal("no-store", r.Header("Cache-Control"));
            Assert.True(r.Body.Length > 0);
        }
        // dieselben Bytes wie im Repo (eingebettet, nicht kopiert)
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "dotnet", "NovaTally.Server", "web")))
            root = root.Parent;
        Assert.NotNull(root);
        Assert.Equal(File.ReadAllBytes(Path.Combine(root!.FullName, "dotnet", "NovaTally.Server", "web", "app.js")), _f.Req("/app.js", api: false).Body);
        foreach (var bad in new[] { "/../novatally/db.py", "/%2e%2e/novatally/db.py", "/APP.JS", "/nicht-da", "/web/app.js" })
        {
            var r = _f.Req(bad, api: false);
            Assert.Equal(HttpStatusCode.NotFound, r.Status);
            Assert.Equal("Nicht gefunden", r.Text);
            Assert.Contains("text/plain", r.Header("Content-Type"));
        }
        Assert.Equal(HttpStatusCode.OK, _f.Req("/app.js?v=3", api: false).Status);
        Assert.Equal(HttpStatusCode.OK, _f.Req("/app.css;x", api: false).Status);  // urlparse trennt ;params ab
    }

    [Fact]
    public void Head_liefert_nur_header()
    {
        var r = _f.Req("/", method: "HEAD", api: false);
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Empty(r.Body);
        Assert.Equal(_f.Req("/", api: false).Body.Length.ToString(), r.Header("Content-Length"));
    }

    [Fact]
    public void Andere_methoden_nicht_unterstuetzt()
    {
        Assert.Equal(HttpStatusCode.NotImplemented, _f.Req("/api/ping", method: "PUT").Status);
    }

    [Fact]
    public void Unbekannte_endpunkte()
    {
        foreach (var p in new[] { "/api/unbekannt", "/api/game/abc", "/api/game/1/", "/api/", "/api/games/" })
        {
            var r = _f.Req(p);
            Assert.Equal(HttpStatusCode.NotFound, r.Status);
            Assert.Equal("Unbekannter Endpunkt", r.Json!["error"]!.GetValue<string>());
        }
        // (Prozent-Kodierung im Pfad – /api/game/%31 – lässt sich hier nicht prüfen: HttpClient würde sie auflösen.)
        // Zahl zu groß für SQLite: wie Python ein interner Fehler
        var big = _f.Req("/api/game/99999999999999999999999");
        Assert.Equal(HttpStatusCode.InternalServerError, big.Status);
        Assert.Equal("Interner Fehler", big.Json!["error"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, _f.Req($"/api/game/00{_f.Db.Games()[0].Id}").Status);
    }

    [Fact]
    public void Uebersicht_bereiche_wie_python()
    {
        Assert.Equal(30, _f.Req("/api/overview").Json!["range"]!.GetValue<int>());
        Assert.Equal(30, _f.Req("/api/overview?range=").Json!["range"]!.GetValue<int>());  // leer fällt weg
        Assert.Equal(7, _f.Req("/api/overview?range=7&range=30").Json!["range"]!.GetValue<int>());
        Assert.Equal(7, _f.Req("/api/overview?range=%207%20").Json!["range"]!.GetValue<int>());
        Assert.Equal("all", _f.Req("/api/overview?range=quatsch").Json!["range"]!.GetValue<string>());
    }

    [Fact]
    public void Sitzungen_limit_wie_python()
    {
        int Count(string q) => _f.Req("/api/sessions" + q).Json!.AsArray().Count;
        Assert.Equal(5, Count("?limit=5"));
        Assert.Equal(1, Count("?limit=0"));
        Assert.Equal(1, Count("?limit=-3"));
        Assert.Equal(10, Count("?limit=1_0"));
        int all = (int)_f.Db.SessionCount();
        Assert.Equal(Math.Min(300, all), Count("?limit=abc"));
        Assert.Equal(Math.Min(300, all), Count(""));
        Assert.Equal(Math.Min(5000, all), Count("?limit=99999999"));
    }

    [Fact]
    public void Spiel_details_und_fehlendes_spiel()
    {
        var g = _f.Db.Games()[0];
        var d = _f.Req($"/api/game/{g.Id}").Json!;
        Assert.Equal(g.Name, d["name"]!.GetValue<string>());
        Assert.Equal(Stats.GameDetail(_f.Db, g.Id, ServerFixture.Now, T.Berlin)!.ToJsonString(), d.ToJsonString());
        Assert.Equal(HttpStatusCode.NotFound, _f.Req("/api/game/0").Status);
    }

    [Fact]
    public void Wochenrueckblick_mit_schalter()
    {
        var w = _f.Req("/api/weekly").Json!;
        Assert.True(w["enabled"]!.GetValue<bool>());
        Assert.True(w["due"]!.GetValue<bool>());
        _f.Db.SetSetting("last_weekly_seen", w["week"]!.GetValue<string>());
        Assert.False(_f.Req("/api/weekly").Json!["due"]!.GetValue<bool>());
        _f.Db.SetSetting("weekly_review", false);
        var off = _f.Req("/api/weekly").Json!;
        Assert.False(off["enabled"]!.GetValue<bool>());
        Assert.False(off["due"]!.GetValue<bool>());
    }

    [Fact]
    public void Prozesse_ohne_quelle()
    {
        var p = _f.Req("/api/processes").Json!;
        Assert.False(p["available"]!.GetValue<bool>());
        Assert.Empty(p["processes"]!.AsArray());
    }

    private sealed class Procs(params (int, string?, string?)[] items) : IProcessSource
    {
        public IEnumerable<(int Pid, string? Name, string? Exe)> Snapshot() => items;
    }

    [Fact]
    public void Prozesse_mit_quelle()
    {
        var manual = _f.Db.AddManualGame("/spiele/eigen/Spiel.exe", "Eigen");
        _f.Ctx.ProcessSource = new Procs(
            (1, "zeta.exe", "/opt/zeta/zeta.exe"), (2, "Alpha.exe", "/opt/alpha/Alpha.exe"), (3, null, null),
            (4, "doppelt", "/opt/zeta/zeta.exe"), (5, "svchost.exe", "C:\\Windows\\System32\\svchost.exe"),
            (6, null, "/spiele/eigen/Spiel.exe"), (7, "x", "/opt/.versteckt"));
        var list = _f.Req("/api/processes").Json!["processes"]!.AsArray();
        Assert.Equal(new[] { "Alpha.exe", "x", "zeta.exe", "Spiel.exe" }, list.Select(p => p!["name"]!.GetValue<string>()));
        Assert.Equal("Alpha", list[0]!["title"]!.GetValue<string>());
        Assert.Equal(".versteckt", list[1]!["title"]!.GetValue<string>());
        Assert.True(list[3]!["tracked"]!.GetValue<bool>());
        Assert.Null(list[0]!["game"]);
        _ = manual;
    }

    [Fact]
    public void Einstellungen_lesen()
    {
        var s = _f.Req("/api/settings").Json!;
        Assert.False(s["paused"]!.GetValue<bool>());
        Assert.Equal("dark", s["theme"]!.GetValue<string>());
        Assert.Empty(s["extra_folders"]!.AsArray());
        Assert.False(s["autostart"]!.GetValue<bool>());
        Assert.False(s["autostart_supported"]!.GetValue<bool>());
        Assert.Equal(_f.Temp.Dir, s["data_dir"]!.GetValue<string>());
        Assert.Equal(_f.Db.Path, s["db_path"]!.GetValue<string>());
        Assert.Equal(0, s["break_reminder_hours"]!.GetValue<int>());
        Assert.True(s["tray_show_game"]!.GetValue<bool>());
        Assert.True(s["weekly_review"]!.GetValue<bool>());
        Assert.Equal("manual", s["update_mode"]!.GetValue<string>());
        Assert.Equal(Updater.ReleasesUrl, s["releases_url"]!.GetValue<string>());
        Assert.Equal(14, s["backup"]!["keep"]!.GetValue<int>());
        Assert.Equal(0, s["backup"]!["count"]!.GetValue<int>());
        Assert.Null(s["backup"]!["last"]);
        Assert.True(s["steam_import"]!["available"]!.GetValue<bool>());
        Assert.Equal(0, s["library_total"]!.GetValue<int>());
        // gespeicherte Sonderwerte wie Python: 2.0 ist keine Ganzzahl → 0, true ist kein int
        _f.Db.SetSetting("break_reminder_hours", JsonNode.Parse("2.0"));
        Assert.Equal(0, _f.Req("/api/settings").Json!["break_reminder_hours"]!.GetValue<int>());
        _f.Db.SetSetting("break_reminder_hours", true);
        Assert.Equal(0, _f.Req("/api/settings").Json!["break_reminder_hours"]!.GetValue<int>());
        _f.Db.SetSetting("break_reminder_hours", 3);
        Assert.Equal(3, _f.Req("/api/settings").Json!["break_reminder_hours"]!.GetValue<int>());
        _f.Db.SetSetting("paused", "ja");
        Assert.True(_f.Req("/api/settings").Json!["paused"]!.GetValue<bool>());
    }

    [Fact]
    public void Bibliothek_in_den_einstellungen()
    {
        _f.Ctx.SetLibraryCache([new LibraryEntry("/x/wallpaper_engine", "folder:wallpaper", "Wallpaper App", "custom", null)]);
        var st = _f.Req("/api/settings").Json!;
        Assert.Equal("""[{"name":"Wallpaper App","key":"folder:wallpaper","ignored":false}]""",
                     st["libraries"]![0]!["games"]!.ToJsonString());
        Assert.Equal("Eigene Ordner", st["libraries"]![0]!["label"]!.GetValue<string>());
        Assert.Equal(1, st["library_total"]!.GetValue<int>());
    }

    [Fact]
    public void Csv_export()
    {
        var r = _f.Req("/api/export.csv");
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Equal("text/csv; charset=utf-8", r.Header("Content-Type"));
        Assert.Equal("attachment; filename=\"novatally-2026-12-02.csv\"", r.Header("Content-Disposition"));
        Assert.Equal([0xEF, 0xBB, 0xBF], r.Body[..3]);
        var lines = r.Text[1..].TrimEnd().Split("\r\n");
        Assert.StartsWith("Spiel;Quelle;Start;Ende", lines[0]);
        Assert.Equal(_f.Db.SessionCount(), lines.Length - 1);
    }

    [Fact]
    public void Csv_namen_die_wie_formeln_aussehen()
    {
        // Excel rechnet Zellen aus, die mit = + - @ beginnen; mit Apostroph davor bleiben sie Text
        using var f = new ServerFixture(demo: false, fill: false);
        string[] names = ["=HYPERLINK(\"http://x\";\"klick\")", "-KLAUS-", "+Bonus", "@home", "Half-Life 2"];
        for (int i = 0; i < names.Length; i++)
            f.Db.AddSession(f.Db.GetOrCreateGame($"folder:{i}", names[i], "folder").Id, T.Ts(2026, 11, 1 + i, 10), T.Ts(2026, 11, 1 + i, 11));
        var lines = f.Req("/api/export.csv").Text[1..].Split("\r\n");
        Assert.StartsWith("\"'=HYPERLINK(\"\"http://x\"\";\"\"klick\"\")\";Spieleordner;", lines[1]);
        Assert.StartsWith("'-KLAUS-;", lines[2]);
        Assert.StartsWith("'+Bonus;", lines[3]);
        Assert.StartsWith("'@home;", lines[4]);
        Assert.StartsWith("Half-Life 2;", lines[5]);
    }

    [Fact]
    public void Csv_dauer_wie_python_round()
    {
        // 3 s = 0,05 min: Python rundet den Binärwert (etwas über 0,05) auf 0,1; 90 s → 1,5; Feld mit ; in Anführungszeichen
        using var f = new ServerFixture(demo: false, fill: false);
        var g = f.Db.GetOrCreateGame("folder:x", "Spiel; mit \"Zeichen\"", "folder");
        f.Db.AddSession(g.Id, T.Ts(2026, 11, 1, 10), T.Ts(2026, 11, 1, 10) + 3);
        f.Db.AddSession(g.Id, T.Ts(2026, 11, 2, 10), T.Ts(2026, 11, 2, 10) + 90);
        f.Db.AddSession(g.Id, T.Ts(2026, 11, 3, 10), T.Ts(2026, 11, 3, 10) + 3600);
        var lines = f.Req("/api/export.csv").Text[1..].Split("\r\n");
        Assert.Equal("\"Spiel; mit \"\"Zeichen\"\"\";Spieleordner;2026-11-01 10:00:00;2026-11-01 10:00:03;0,1;nein", lines[1]);
        Assert.EndsWith(";1,5;nein", lines[2]);
        Assert.EndsWith(";60,0;nein", lines[3]);
    }

    [Fact]
    public void Update_pruefen()
    {
        var fake = (FakeUpdates)_f.Ctx.Updates;
        var bad = _f.Req("/api/update/check");
        Assert.Equal(HttpStatusCode.BadGateway, bad.Status);
        Assert.Equal("kein Netz im Test", bad.Json!["error"]!.GetValue<string>());
        fake.OnCheck = () => new JsonObject
        {
            ["mode"] = "exe", ["current"] = "1.0.1", ["latest"] = "9.9.9", ["newer"] = true, ["notes"] = "- Neu",
            ["url"] = "https://github.com/x", ["installable"] = true, ["exe_url"] = "geheim-intern",
        };
        var r = _f.Req("/api/update/check").Json!;
        Assert.Equal("9.9.9", r["latest"]!.GetValue<string>());
        Assert.Null(r["exe_url"]);  // interne Details bleiben im Server
        Assert.Equal("""{"latest":"9.9.9"}""", _f.Req("/api/status").Json!["update"]!.ToJsonString());
    }

    [Fact]
    public void Bilder_ausliefern()
    {
        long gid = _f.Db.Games()[0].Id;
        Assert.Equal(HttpStatusCode.NotFound, _f.Req($"/art/{gid}/icon", api: false).Status);
        var png = Art.PngEncode(4, 3, Enumerable.Repeat(new byte[] { 200, 40, 30, 255 }, 12).SelectMany(x => x).ToArray());
        Directory.CreateDirectory(Art.ArtDir(_f.Db));
        File.WriteAllBytes(Art.IconPath(_f.Db, gid), png);
        var r = _f.Req($"/art/{gid}/icon?v=1", api: false);  // ohne Pflicht-Header
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Equal("image/png", r.Header("Content-Type"));
        Assert.Equal("private, max-age=31536000, immutable", r.Header("Cache-Control"));
        Assert.Equal("same-origin", r.Header("Cross-Origin-Resource-Policy"));
        Assert.Equal(png, r.Body);
        File.WriteAllText(Art.CoverPath(_f.Db, gid), "kein Bild");
        Assert.Equal(HttpStatusCode.NotFound, _f.Req($"/art/{gid}/cover", api: false).Status);
        foreach (var bad in new[] { "/art/x/icon", $"/art/{gid}/other", "/art/", $"/art/{gid}/icon/" })
        {
            var b = _f.Req(bad, api: false);
            Assert.Equal(HttpStatusCode.NotFound, b.Status);
            Assert.Equal("Nicht gefunden", b.Text);
        }
    }

    [Fact]
    public void Einzelinstanz()
    {
        // Großzügige Wartezeit: Die Tests laufen parallel, unter Last kann die Antwort länger als 2 s dauern.
        Assert.True(Instance.Ping(_f.Port, 10.0));
        Assert.True(Instance.PortInUse(_f.Port));
        Assert.ThrowsAny<IOException>(() => NovaTallyServer.Start(_f.Ctx, _f.Port));
        Assert.True(Instance.Ping(_f.Port, 10.0));  // der erste läuft weiter
    }

    [Fact]
    public void Json_ohne_ascii_escapes()
    {
        var g = _f.Db.GetOrCreateGame("folder:ue", "Übung <&> \"Ä\"", "folder");
        var text = Encoding.UTF8.GetString(_f.Req($"/api/game/{g.Id}").Body);
        Assert.Contains("Übung <&> \\\"Ä\\\"", text);
    }
}
