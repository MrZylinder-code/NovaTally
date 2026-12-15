using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using NovaTally.Core;
using NovaTally.Core.Data;
using NovaTally.Core.Library;

namespace NovaTally.Server;

/// <summary>Fehler mit Statuscode und Text für die Oberfläche (wie <c>server.ApiError</c>).</summary>
public sealed class ApiError(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>Bearbeitet jede Anfrage genau wie <c>server.Handler</c> in NovaTally 1.x: gleiche Schutzprüfungen
/// (Host-Header gegen DNS-Rebinding, Pflicht-Header <c>X-NovaTally: 1</c> für <c>/api/*</c>), gleiche Routen
/// (Python-Regeln: Groß-/Kleinschreibung zählt, kein Schrägstrich am Ende, Pfad nicht dekodiert), gleiche Statuscodes,
/// Header und Texte. Bewusst eine eigene Routentabelle statt <c>MapGet</c>: Das ASP.NET-Routing wäre an diesen
/// Stellen großzügiger als das Original.</summary>
internal sealed partial class Handler(ServerContext ctx, int port)
{
    public const string Csp =
        "default-src 'self'; img-src 'self' data: blob: https://cdn.cloudflare.steamstatic.com; " +
        "style-src 'self' 'unsafe-inline'; script-src 'self'; connect-src 'self'; " +
        "frame-ancestors 'none'; base-uri 'none'; form-action 'none'";

    private static readonly Dictionary<string, (string File, string ContentType)> Static = new(StringComparer.Ordinal)
    {
        ["/"] = ("index.html", "text/html; charset=utf-8"),
        ["/index.html"] = ("index.html", "text/html; charset=utf-8"),
        ["/app.css"] = ("app.css", "text/css; charset=utf-8"),
        ["/app.js"] = ("app.js", "application/javascript; charset=utf-8"),
        ["/icon.ico"] = ("icon.ico", "image/x-icon"),
        ["/favicon.ico"] = ("icon.ico", "image/x-icon"),
        // Schrift der Oberfläche (Saira, SIL OFL 1.1 – Lizenz in web/fonts/OFL.txt)
        ["/fonts/saira-latin.woff2"] = ("fonts/saira-latin.woff2", "font/woff2"),
        ["/fonts/saira-latin-ext.woff2"] = ("fonts/saira-latin-ext.woff2", "font/woff2"),
    };

    private static readonly string[] SystemDirs = ["\\windows\\", "\\program files\\windowsapps\\microsoft.", "\\system32\\"];

    /// <summary>Länger darf eine von Hand eingetragene bzw. bearbeitete Sitzung nicht sein.</summary>
    public const int MaxSessionSeconds = 48 * 3600;

    /// <summary>01.01.2000 – frühere Zeiten sind sicher Tippfehler.</summary>
    public const long Earliest = 946684800;

    private static readonly JsonSerializerOptions JsonOut = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly HashSet<string> _allowedHosts = [$"127.0.0.1:{port}", $"localhost:{port}"];

    private Database Db => ctx.Db;

    // ---------------------------------------------------------------- Antworten
    private sealed record Reply(int Status, byte[] Body, string ContentType, IReadOnlyList<(string, string)>? Extra = null);

    private static Reply Text(int status, string text) => new(status, Encoding.UTF8.GetBytes(text), "text/plain; charset=utf-8");

    private static Reply Json(JsonNode? data, int status = 200) =>
        new(status, Encoding.UTF8.GetBytes(data?.ToJsonString(JsonOut) ?? "null"), "application/json; charset=utf-8");

    private static Reply Error(int status, string message) => Json(new JsonObject { ["error"] = message }, status);

    private static JsonObject Ok(params (string Key, JsonNode? Value)[] more)
    {
        var o = new JsonObject { ["ok"] = true };
        foreach (var (k, v) in more)
            o[k] = v;
        return o;
    }

    private static async Task SendAsync(HttpContext http, Reply r)
    {
        var resp = http.Response;
        resp.StatusCode = r.Status;
        resp.Headers.ContentType = r.ContentType;
        resp.ContentLength = r.Body.Length;
        resp.Headers["X-Content-Type-Options"] = "nosniff";
        resp.Headers["Referrer-Policy"] = "no-referrer";
        resp.Headers["Content-Security-Policy"] = Csp;
        resp.Headers.CacheControl = "no-store";
        resp.Headers["Server"] = Config.AppName;
        foreach (var (k, v) in r.Extra ?? [])
            resp.Headers[k] = v;
        if (!HttpMethods.IsHead(http.Request.Method))
            await resp.Body.WriteAsync(r.Body);
    }

    // ---------------------------------------------------------------- Einstieg
    public async Task HandleAsync(HttpContext http)
    {
        var method = http.Request.Method;
        bool isGet = HttpMethods.IsGet(method) || HttpMethods.IsHead(method);
        if (!isGet && !HttpMethods.IsPost(method))
        {
            // wie BaseHTTPRequestHandler: Methode nicht unterstützt
            await SendAsync(http, new Reply(501, Encoding.UTF8.GetBytes($"Unsupported method ('{method}')"), "text/html;charset=utf-8"));
            return;
        }
        var target = http.Features.Get<IHttpRequestFeature>()?.RawTarget ?? http.Request.Path.Value ?? "/";
        var (path, query) = PyHttp.UrlParse(target);
        var guard = Guard(http, path) ?? (isGet ? Entry(path, query) : null);
        if (guard is not null)
        {
            await SendAsync(http, guard);
            return;
        }
        Reply reply;
        try
        {
            if (isGet)
            {
                if (path.StartsWith("/api/", StringComparison.Ordinal))
                    reply = ApiGet(path, PyHttp.ParseQs(query));
                else if (path.StartsWith("/art/", StringComparison.Ordinal))
                    reply = ArtFile(path);
                else
                    reply = StaticFile(path);
            }
            else
                reply = await PostAsync(http, path);
        }
        catch (ApiError e)
        {
            reply = Error(e.Status, e.Message);
        }
        catch (Exception e)
        {
            ctx.Log($"Fehler bei {method} {target}", e);
            reply = Error(500, "Interner Fehler");
        }
        await SendAsync(http, reply);
    }

    private Reply? Guard(HttpContext http, string path)
    {
        var host = Py.Strip(http.Request.Headers.Host.FirstOrDefault() ?? "").ToLowerInvariant();
        if (!_allowedHosts.Contains(host))
            return Error(403, "Ungültiger Host");
        if (path.StartsWith("/api/", StringComparison.Ordinal) && http.Request.Headers["X-NovaTally"].FirstOrDefault() != "1")
            return Error(403, "Header X-NovaTally fehlt");
        // Loopback erreichen alle Benutzer dieses PCs. Daten und Bilder gibt es deshalb nur mit dem Schlüssel aus dem
        // Datenordner; die Oberfläche selbst (HTML, CSS, Skript) und der Ping verraten nichts und bleiben offen.
        if (ctx.Token is { } token && path != "/api/ping"
            && (path.StartsWith("/api/", StringComparison.Ordinal) || path.StartsWith("/art/", StringComparison.Ordinal))
            && !HasToken(http, token))
        {
            // Im Log festhalten, aber nur die ersten Male: Eine fremde Seite, die offen bleibt, fragt alle paar Sekunden
            if (Interlocked.Increment(ref _denied) <= MaxDeniedLogged)
                ctx.Log(DeniedLog + (path.Length > 80 ? path[..80] : path), null);
            return Json(new JsonObject { ["error"] = NoAccess, ["denied"] = true }, 403);
        }
        return null;
    }

    public const string DeniedLog = "Anfrage ohne gültigen Zugriffsschlüssel abgewiesen: ";
    public const int MaxDeniedLogged = 5;
    private int _denied;

    public const string NoAccess = "Kein Zugriff. Dieses Fenster bitte schließen und NovaTally über das Symbol im Infobereich öffnen.";

    private bool HasToken(HttpContext http, string token)
    {
        if (SameToken(http.Request.Headers[Instance.TokenHeader].FirstOrDefault(), token))
            return true;
        var name = Instance.CookieName(port) + "=";
        foreach (var header in http.Request.Headers.Cookie)
            foreach (var part in (header ?? "").Split(';'))
                if (part.TrimStart().StartsWith(name, StringComparison.Ordinal) && SameToken(part.TrimStart()[name.Length..], token))
                {
                    ctx.MarkPageAuthorized();
                    return true;
                }
        return false;
    }

    private static bool SameToken(string? given, string token) =>
        given is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(token));

    /// <summary>Einstieg <c>/?t=&lt;Schlüssel&gt;</c> (Fenster, Browser): Schlüssel gegen ein Cookie tauschen und auf
    /// die Seite ohne Schlüssel weiterleiten, damit er nicht in Adresszeile und Verlauf stehen bleibt.</summary>
    private Reply? Entry(string path, string query)
    {
        if (ctx.Token is not { } token || path != "/" || !PyHttp.ParseQs(query).TryGetValue("t", out var given))
            return null;
        if (!SameToken(given.FirstOrDefault(), token))
            return new Reply(403, Encoding.UTF8.GetBytes(NoAccess), "text/plain; charset=utf-8");
        return new Reply(302, [], "text/plain; charset=utf-8",
                         [("Location", "/"), ("Set-Cookie", $"{Instance.CookieName(port)}={token}; Path=/; HttpOnly; SameSite=Strict")]);
    }

    private async Task<Reply> PostAsync(HttpContext http, string path)
    {
        long length = http.Request.ContentLength ?? 0;
        var m = CoverRoute().Match(path);
        if (m.Success)
            return await UploadCoverAsync(http, Id(m.Groups[1].Value), length);
        if (length > 65536)
            throw new ApiError(413, "Anfrage zu groß");
        var raw = length > 0 ? await ReadBodyAsync(http, (int)length) : "{}"u8.ToArray();
        object? body;
        try
        {
            var text = new UTF8Encoding(false, true).GetString(raw);
            body = Py.ParseJson(text.Length > 0 ? text : "{}");
        }
        catch (Exception e) when (e is DecoderFallbackException or ArgumentException or PyException)
        {
            throw new ApiError(400, "Ungültiges JSON");
        }
        if (body is not PyDict dict)
            throw new ApiError(400, "JSON-Objekt erwartet");
        return ApiPost(path, dict);
    }

    private static async Task<byte[]> ReadBodyAsync(HttpContext http, int length)
    {
        var buf = new byte[length];
        int n = 0;
        while (n < length)
        {
            int r = await http.Request.Body.ReadAsync(buf.AsMemory(n, length - n));
            if (r == 0)
                break;
            n += r;
        }
        return n == length ? buf : buf[..n];
    }

    /// <summary>ID aus dem Pfad wie <c>int(m.group(1))</c>; zu groß für SQLite → interner Fehler (wie Python).</summary>
    private static long Id(string digits) => Py.ToInt64(BigInteger.Parse(digits, CultureInfo.InvariantCulture));

    // ---------------------------------------------------------------- Dateien
    private static byte[]? WebFile(string name)
    {
        using var s = typeof(Handler).Assembly.GetManifestResourceStream("web/" + name);
        if (s is null)
            return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static Reply StaticFile(string path)
    {
        if (!Static.TryGetValue(path, out var entry))
            return Text(404, "Nicht gefunden");
        var data = WebFile(entry.File);
        return data is null ? Text(404, "Nicht gefunden") : new Reply(200, data, entry.ContentType);
    }

    /// <summary>Spiel-Logos für &lt;img&gt; – ohne Pflicht-Header, aber nur für die eigene Seite (CORP).</summary>
    private Reply ArtFile(string path)
    {
        var m = ArtRoute().Match(path);
        var found = m.Success ? Art.Read(Db, Id(m.Groups[1].Value), m.Groups[2].Value) : null;
        if (found is not { } f)
            return Text(404, "Nicht gefunden");
        // Die URL enthält die Version (?v=…) – der Browser darf das Bild also dauerhaft behalten
        return new Reply(200, f.Data, f.ContentType,
                         [("Cache-Control", "private, max-age=31536000, immutable"), ("Cross-Origin-Resource-Policy", "same-origin")]);
    }

    private async Task<Reply> UploadCoverAsync(HttpContext http, long gid, long length)
    {
        if (Db.Game(gid) is null)
            throw new ApiError(404, "Spiel nicht gefunden");
        if (length <= 0)
            throw new ApiError(400, "Kein Bild übertragen");
        if (length > Art.MaxUpload)
            throw new ApiError(413, "Das Bild ist zu groß (max. 10 MB).");
        var data = await ReadBodyAsync(http, (int)length);
        try
        {
            Art.SaveCover(Db, gid, data);
        }
        catch (ArgumentException e)
        {
            throw new ApiError(400, e.Message);
        }
        return Json(Ok(("cover", Db.Game(gid)!.CoverV)));
    }

    // ---------------------------------------------------------------- Hilfen
    /// <summary><c>bool(db.get_setting(key, default))</c>.</summary>
    private bool SettingTrue(string key, bool fallback) => Py.JsonTruthy(Db.GetSettingJson(key, JsonValue.Create(fallback)));

    private string Fmt(double t, string format) => ctx.Tz.FromUnix(t).ToString(format, CultureInfo.InvariantCulture);

    private static JsonObject PriorJson(PriorInfo p, bool available) =>
        new() { ["count"] = p.Count, ["last"] = p.Last, ["available"] = available };

    // -------------------------------------------------------------------- GET
    private Reply ApiGet(string path, Dictionary<string, List<string>> query)
    {
        double now = ctx.Now();
        if (path == "/api/ping")
            return Json(new JsonObject { ["app"] = Config.AppName, ["version"] = AppInfo.Version, ["auth"] = ctx.Token is not null });
        if (path == "/api/status")
        {
            GameStatuses.ApplyAuto(Db, now);  // Backlog/Pausiert → „Spiele ich gerade“, sobald es läuft (abschaltbar)
            var (running, last) = Stats.StatusRunning(Db, now);
            var info = ctx.UpdateInfo;
            return Json(new JsonObject
            {
                ["app"] = Config.AppName,
                ["version"] = AppInfo.Version,
                ["now"] = now,
                ["paused"] = SettingTrue("paused", false),
                ["tracking"] = ctx.Tracker is not null,
                ["tracker_note"] = ctx.TrackerNote,
                ["demo"] = ctx.Demo,
                ["running"] = running,
                ["last"] = last,
                ["theme"] = Db.GetSettingJson("theme", "dark"),
                ["copy"] = ctx.CopyInfo is { } c ? new JsonObject { ["running"] = c.Running, ["installed"] = c.Installed } : null,
                ["update"] = info is not null && Py.JsonTruthy(info["newer"])
                    ? new JsonObject { ["latest"] = info["latest"]?.DeepClone() } : null,
            });
        }
        if (path == "/api/overview")
            return Json(Stats.Overview(Db, query.GetValueOrDefault("range")?[0] ?? "30", now, ctx.Tz));
        if (path == "/api/games")
            return Json(Stats.GamesList(Db, now));
        if (path == "/api/weekly")
        {
            var review = Stats.WeeklyReview(Db, now, ctx.Tz);
            bool enabled = SettingTrue("weekly_review", true);
            review["enabled"] = enabled;
            review["due"] = Stats.WeeklyDue(review, Db.GetSettingJson("last_weekly_seen"), enabled);
            return Json(review);
        }
        if (path == "/api/goals")
        {
            var goals = Goals.WeeklyGoals(Db, now, ctx.Tz);
            goals["notify"] = SettingTrue(Goals.NotifySetting, false);
            return Json(goals);
        }
        if (path == "/api/yearly")
            return Json(Yearly(query.GetValueOrDefault("year")?[0], now));
        if (path == "/api/compare")
            return Json(CompareRanges(query, now));
        var m = GameRoute().Match(path);
        if (m.Success)
            return Json(Stats.GameDetail(Db, Id(m.Groups[1].Value), now, ctx.Tz) ?? throw new ApiError(404, "Spiel nicht gefunden"));
        if (path == "/api/sessions")
        {
            var raw = query.GetValueOrDefault("limit")?[0] ?? "300";
            int limit = Py.ParseInt(raw) is BigInteger v ? (int)BigInteger.Max(1, BigInteger.Min(5000, v)) : 300;
            return Json(Stats.SessionsList(Db, limit, now));
        }
        if (path == "/api/processes")
            return Json(Processes());
        if (path == "/api/settings")
            return Json(Settings());
        if (path == "/api/export.csv")
            return Export(now);
        if (path == "/api/update/check")
        {
            JsonObject info;
            try
            {
                info = ctx.Updates.Check();
            }
            catch (UpdateError e)
            {
                throw new ApiError(502, e.Message);
            }
            ctx.UpdateInfo = info;
            return Json(PublicUpdate(info));
        }
        throw new ApiError(404, "Unbekannter Endpunkt");
    }

    /// <summary>Jahresrückblick: ohne Jahr das passende (<see cref="Stats.DefaultYear"/>), sonst 2000 bis heute.</summary>
    private JsonObject Yearly(string? raw, double now)
    {
        var today = ctx.Tz.DateOf(now);
        var years = Stats.YearsWithData(Db, now, ctx.Tz);
        int year;
        if (raw is null)
            year = Stats.DefaultYear(today, years);
        else if (!YearPattern().IsMatch(raw) || (year = int.Parse(raw, CultureInfo.InvariantCulture)) < 2000 || year > today.Year)
            throw new ApiError(400, "Jahr (JJJJ) zwischen 2000 und heute erwartet");
        var review = Stats.YearlyReview(Db, year, now, ctx.Tz);
        bool enabled = SettingTrue("yearly_review", true);
        review["enabled"] = enabled;
        review["due"] = Stats.YearlyDue(review, Db.GetSettingJson("last_yearly_seen"), today, enabled);
        review["window"] = Stats.YearlyWindow(today);
        review["years"] = new JsonArray(years.Select(y => (JsonNode?)y).ToArray());
        return review;
    }

    /// <summary>Zwei Zeiträume: <c>?a_from=JJJJ-MM-TT&amp;a_to=…&amp;b_from=…&amp;b_to=…</c> (je einschließlich).</summary>
    private JsonObject CompareRanges(Dictionary<string, List<string>> query, double now)
    {
        DateOnly Day(string key)
        {
            var raw = query.GetValueOrDefault(key);
            if (raw is not [var v] || !DayPattern().IsMatch(v) ||
                !DateOnly.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ||
                d.Year < 2000 || d.Year > 2100)
                throw new ApiError(400, "Zeiträume als Datum (JJJJ-MM-TT) erwartet: a_from, a_to, b_from, b_to");
            return d;
        }
        DateOnly aFrom = Day("a_from"), aTo = Day("a_to"), bFrom = Day("b_from"), bTo = Day("b_to");
        if (aTo < aFrom || bTo < bFrom)
            throw new ApiError(400, "Ein Zeitraum endet vor seinem Beginn");
        return Stats.Compare(Db, aFrom, aTo, bFrom, bTo, now, ctx.Tz);
    }

    private static JsonObject PublicUpdate(JsonObject info)
    {
        var o = new JsonObject();
        foreach (var k in new[] { "mode", "current", "latest", "newer", "notes", "url", "installable" })
            o[k] = info[k]?.DeepClone();
        return o;
    }

    private JsonObject Processes()
    {
        var src = ctx.ProcessSource;
        if (src is null)
            return new JsonObject { ["available"] = false, ["processes"] = new JsonArray() };
        var known = Db.Games(includeIgnored: true).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var tracker = ctx.Tracker;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var output = new List<(bool Tracked, string Name, JsonObject Node)>();
        foreach (var (_, name, exe) in src.Snapshot())
        {
            if (string.IsNullOrEmpty(exe))
                continue;
            var n = PyPath.NormPath(exe);
            var low = n.ToLowerInvariant().Replace('/', '\\');
            if (seen.Contains(n) || SystemDirs.Any(d => low.Contains(d, StringComparison.Ordinal)))
                continue;
            seen.Add(n);
            var match = tracker?.Match(name, exe);
            var display = string.IsNullOrEmpty(name) ? PyOsPath.Basename(exe) : name;
            var baseName = PyOsPath.Basename(exe);
            int dot = baseName.LastIndexOf('.');
            bool tracked = match is not null || known.Contains("exe:" + n);
            output.Add((tracked, display, new JsonObject
            {
                ["name"] = display,
                ["exe"] = exe,
                ["title"] = dot > 0 && baseName[..dot].TrimStart('.').Length > 0 ? baseName[..dot] : baseName,
                ["tracked"] = tracked,
                ["game"] = match?.Name,
            }));
        }
        var sorted = output.OrderBy(p => p.Tracked).ThenBy(p => p.Name.ToLowerInvariant(), PyStringComparer.Instance);
        return new JsonObject { ["available"] = true, ["processes"] = new JsonArray(sorted.Select(p => (JsonNode?)p.Node).ToArray()) };
    }

    private JsonObject BackupInfoJson()
    {
        var items = Backup.ListBackups(Db, ctx.Tz);
        return new JsonObject
        {
            ["dir"] = Backup.BackupDir(Db),
            ["count"] = items.Count,
            ["keep"] = Backup.Keep,
            ["last"] = items.Count > 0 ? items[0].Time : null,
        };
    }

    private JsonObject Settings()
    {
        var entries = ctx.LibraryEntries();
        var extra = Db.GetSettingJson("extra_folders", new JsonArray());
        return new JsonObject
        {
            ["paused"] = SettingTrue("paused", false),
            ["theme"] = Db.GetSettingJson("theme", "dark"),
            ["extra_folders"] = Py.JsonTruthy(extra) ? extra : new JsonArray(),
            ["autostart"] = ctx.Autostart.IsEnabled(),
            ["autostart_supported"] = ctx.Autostart.Supported && !ctx.Demo,
            ["data_dir"] = ctx.DataDir,
            ["db_path"] = Db.Path,
            ["version"] = AppInfo.Version,
            ["demo"] = ctx.Demo,
            ["tracking"] = ctx.Tracker is not null,
            ["tracker_note"] = ctx.TrackerNote,
            ["libraries"] = GameLibrary.Summarize(entries, Db.IgnoredKeys()),
            ["update_auto"] = SettingTrue("update_auto", false),
            ["steam_import"] = PriorJson(Db.PriorInfo("steam"), !ctx.Demo),
            ["tray_show_game"] = SettingTrue("tray_show_game", true),
            ["weekly_review"] = SettingTrue("weekly_review", true),
            ["yearly_review"] = SettingTrue("yearly_review", true),
            ["status_auto"] = SettingTrue(GameStatuses.AutoSetting, true),
            ["weekly_limit_total"] = Goals.Seconds(Db.GetSettingJson(Goals.TotalLimitSetting)),
            ["limit_notify"] = SettingTrue(Goals.NotifySetting, false),
            ["break_reminder_hours"] = Core.Desktop.TrayText.BreakHours(Db.GetSettingJson("break_reminder_hours", 0)),
            ["backup"] = BackupInfoJson(),
            ["update_mode"] = ctx.Updates.Mode(),
            ["releases_url"] = Updater.ReleasesUrl,
            ["library_total"] = entries.Count,
            ["ignored"] = new JsonArray(Db.IgnoredGames().Select(g => (JsonNode?)new JsonObject
            {
                ["id"] = g.Id, ["name"] = g.Name, ["appid"] = g.Appid, ["source"] = g.Source,
                ["icon"] = g.IconV, ["cover"] = g.CoverV,
            }).ToArray()),
        };
    }

    private Reply Export(double now)
    {
        var sb = new StringBuilder();
        void Row(params string[] fields) => sb.Append(string.Join(';', fields.Select(CsvField))).Append("\r\n");
        Row("Spiel", "Quelle", "Start", "Ende", "Dauer (Minuten)", "Ausgeschlossen");
        foreach (var s in Db.AllSessions(includeIgnored: true))
        {
            var minutes = Py.FloatRepr(Py.Round((s.End - s.Start) / 60.0, 1)).Replace('.', ',');
            Row(CsvText(s.Name), CsvText(GameLibrary.SourceLabels.GetValueOrDefault(s.Source, s.Source)), Fmt(s.Start, "yyyy-MM-dd HH:mm:ss"),
                Fmt(s.End, "yyyy-MM-dd HH:mm:ss"), minutes, s.Ignored ? "ja" : "nein");
        }
        var name = $"novatally-{Fmt(now, "yyyy-MM-dd")}.csv";
        return new Reply(200, Encoding.UTF8.GetBytes("﻿" + sb), "text/csv; charset=utf-8",
                         [("Content-Disposition", $"attachment; filename=\"{name}\"")]);
    }

    /// <summary>Freitext für die Tabelle: Excel und LibreOffice rechnen Zellen aus, die mit <c>= + - @</c> beginnen
    /// („-KLAUS-“ wird zu #NAME?, ein Name wie „=HYPERLINK(…)“ zur Formel). Ein Apostroph davor macht daraus Text.</summary>
    private static string CsvText(string f) => f.Length > 0 && f[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + f : f;

    /// <summary>Feld wie <c>csv.writer</c> (QUOTE_MINIMAL, Trenner <c>;</c>).</summary>
    private static string CsvField(string f) =>
        f.IndexOfAny([';', '"', '\r', '\n']) >= 0 ? "\"" + f.Replace("\"", "\"\"") + "\"" : f;

    // ------------------------------------------------------------------- POST
    /// <summary>start/end aus dem Body prüfen → (start, end).</summary>
    private (long Start, long End) SessionTimes(PyDict body)
    {
        BigInteger Num(string k)
        {
            var v = body.Get(k);
            if (v is bool || !Py.IsNumber(v))
                throw new ApiError(400, "Start und Ende werden benötigt");
            return Py.Int(v);
        }
        var start = Num("start");
        var end = Num("end");
        if (start < Earliest)
            throw new ApiError(400, "Bitte ein gültiges Datum angeben");
        if ((double)end > ctx.Now() + 60)
            throw new ApiError(400, "Das Ende liegt in der Zukunft");
        if (end <= start)
            throw new ApiError(400, "Das Ende muss nach dem Start liegen");
        if (end - start < Config.MinSessionSeconds)
            throw new ApiError(400, "Eine Sitzung muss mindestens 1 Minute dauern");
        if (end - start > MaxSessionSeconds)
            throw new ApiError(400, "Eine Sitzung darf höchstens 48 Stunden dauern");
        return ((long)start, (long)end);
    }

    private void CheckOverlap(long gameId, long start, long end, long? excludeId = null)
    {
        var other = Db.OverlappingSession(gameId, start, end, excludeId);
        if (other is not null)
            throw new ApiError(409, "Überschneidet sich mit einer anderen Sitzung dieses Spiels " +
                                    $"({Fmt(other.Start, "dd.MM.yyyy HH:mm")} – {Fmt(other.End, "HH:mm")})");
    }

    /// <summary><c>int(body.get(key))</c> mit <c>except (TypeError, ValueError)</c> → null; OverflowError bleibt.</summary>
    private static long? BodyId(PyDict body, string key)
    {
        BigInteger v;
        try
        {
            v = Py.Int(body.Get(key));
        }
        catch (PyException e) when (e.Kind is PyErrorKind.TypeError or PyErrorKind.ValueError)
        {
            return null;
        }
        return Py.ToInt64(v);
    }

    private static string BodyStr(PyDict body, string key)
    {
        var v = body.Get(key);
        return Py.Truthy(v) ? Py.Str(v) : "";
    }

    private void Later(double seconds, Action action) =>
        _ = Task.Delay(TimeSpan.FromSeconds(seconds)).ContinueWith(_ =>
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                ctx.Log("Verzögerte Aktion fehlgeschlagen", e);
            }
        }, TaskScheduler.Default);

    private Reply ApiPost(string path, PyDict body)
    {
        var m = RenameIgnoreRoute().Match(path);
        if (m.Success)
        {
            // zusammengeführt: Am alten Eintrag bliebe beides ohne Wirkung, gemeint ist das Ziel
            long gid = (Db.Resolve(Id(m.Groups[1].Value)) ?? throw new ApiError(404, "Spiel nicht gefunden")).Id;
            if (m.Groups[2].Value == "rename")
            {
                var name = Py.Strip(BodyStr(body, "name"));
                if (name.Length == 0 || Py.Len(name) > 200)
                    throw new ApiError(400, "Bitte einen Namen (max. 200 Zeichen) angeben");
                Db.RenameGame(gid, name);
            }
            else
            {
                Db.SetIgnored(gid, Py.Truthy(body.Get("ignored", true)));
                ctx.Tracker?.Tick();
            }
            return Json(Ok());
        }
        m = OnlyExeRoute().Match(path);
        if (m.Success)
        {
            long gid = Id(m.Groups[1].Value);
            if (Db.Game(gid) is null)
                throw new ApiError(404, "Spiel nicht gefunden");
            string? exe = null;
            if (body.Get("exe") is { } raw)
            {
                exe = Py.Strip(Py.Strip(Py.Str(raw)), "\"");
                if (exe.Length == 0 || Py.Len(exe) > 260 || exe.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0)
                    throw new ApiError(400, "Bitte nur den Dateinamen angeben, z. B. game.exe");
            }
            Db.SetOnlyExe(gid, exe);
            ctx.Tracker?.Tick();  // sofort anwenden (z. B. laufende Client-Sitzung beenden)
            var lower = (exe ?? "").ToLowerInvariant();
            return Json(Ok(("only_exe", lower.Length > 0 ? lower : null)));
        }
        m = StatusRoute().Match(path);
        if (m.Success)
            return Json(PostStatus(Id(m.Groups[1].Value), body));
        m = GoalsRoute().Match(path);
        if (m.Success)
            return Json(PostGoals(Id(m.Groups[1].Value), body));
        m = PriceRoute().Match(path);
        if (m.Success)
            return Json(PostPrice(Id(m.Groups[1].Value), body));
        m = CoverRemoveRoute().Match(path);
        if (m.Success)
        {
            long gid = Id(m.Groups[1].Value);
            if (Db.Game(gid) is null)
                throw new ApiError(404, "Spiel nicht gefunden");
            Art.RemoveCover(Db, gid);
            return Json(Ok());
        }
        m = MergeRoute().Match(path);
        if (m.Success)
        {
            var src = Db.Game(Id(m.Groups[1].Value));
            var dstId = BodyId(body, "into");
            var dst = dstId is long d ? Db.Game(d) : null;
            if (src is null || dst is null || src.MergedInto is not (null or 0) || dst.MergedInto is not (null or 0))
                throw new ApiError(404, "Spiel nicht gefunden");
            if (src.Id == dst.Id)
                throw new ApiError(400, "Bitte ein anderes Spiel wählen");
            try
            {
                Backup.MakeBackup(Db, "vor-zusammenfuehren", ctx.Now(), tz: ctx.Tz);  // rückgängig machen geht nur über die Sicherung
            }
            catch (Exception e)
            {
                ctx.Log("Sicherung vor dem Zusammenführen fehlgeschlagen", e);
                throw new ApiError(500, "Sicherung fehlgeschlagen – zur Sicherheit wurde nichts zusammengeführt.");
            }
            int moved = Db.MergeGames(src.Id, dst.Id);
            ctx.Tracker?.Rekey(src.Key, dst.Key);
            return Json(Ok(("id", dst.Id), ("moved", moved)));
        }
        m = SessionDeleteRoute().Match(path);
        if (m.Success)
        {
            if (!Db.DeleteSession(Id(m.Groups[1].Value)))
                throw new ApiError(404, "Sitzung nicht gefunden oder läuft noch");
            return Json(Ok());
        }
        m = SessionEditRoute().Match(path);
        if (m.Success)
        {
            var sess = Db.Session(Id(m.Groups[1].Value)) ?? throw new ApiError(404, "Sitzung nicht gefunden");
            if (sess.Open)
                throw new ApiError(409, "Die Sitzung läuft noch");
            var (start, end) = SessionTimes(body);
            CheckOverlap(sess.GameId, start, end, sess.Id);
            Db.UpdateSession(sess.Id, start, end);
            return Json(Ok());
        }
        switch (path)
        {
            case "/api/session/add":
            {
                var id = BodyId(body, "game_id");
                var game = id is long g ? Db.Resolve(g) : null;
                if (game is null)
                    throw new ApiError(404, "Spiel nicht gefunden");
                var (start, end) = SessionTimes(body);
                CheckOverlap(game.Id, start, end);
                long sid = Db.AddSession(game.Id, start, end);
                return Json(Ok(("id", sid)));
            }
            case "/api/steam/import":
            {
                // Nur auf Knopfdruck, nur die lokale Steam-Datei – keine Verbindung nach außen
                if (ctx.Demo)
                    throw new ApiError(400, "Im Demo-Modus wird nichts übernommen.");
                var minutes = ctx.Library.SteamPlaytimes(ctx.SteamPath)
                              ?? throw new ApiError(404, "Keine Steam-Spielzeit gefunden. Ist Steam installiert und warst du dort " +
                                                         "schon einmal angemeldet?");
                var seconds = new OrderedDictionary<string, long>(StringComparer.Ordinal);
                foreach (var (appid, min) in minutes)
                    if (!GameLibrary.SteamExcludedAppids.Contains(appid))
                        seconds["steam:" + appid] = Py.ToInt64(min * 60);
                var result = Db.ImportPriorTimes("steam", seconds);
                // Spiele, die NovaTally noch nicht kennt (z. B. deinstalliert), bekommen einen Eintrag – sonst wäre
                // ihre Zeit nirgends zu sehen
                int added = Db.AddImportedGames("steam", SteamImportGames(Db.ImportCandidates("steam")));
                Db.RemoveUnusedImportedGames("steam");
                return Json(new JsonObject
                {
                    ["apps"] = result.Apps, ["stored"] = result.Stored, ["known"] = result.Known, ["added"] = added, ["ok"] = true,
                    ["steam_import"] = PriorJson(Db.PriorInfo("steam"), true),
                });
            }
            case "/api/steam/import/remove":
            {
                int removed = Db.ClearPriorTimes("steam");
                int games = Db.RemoveUnusedImportedGames("steam");  // nur durch den Import angelegt und sonst leer
                return Json(Ok(("removed", removed), ("games_removed", games),
                               ("steam_import", PriorJson(Db.PriorInfo("steam"), !ctx.Demo))));
            }
            case "/api/weekly/seen":
            {
                var week = body.Get("week") ?? Stats.WeeklyReview(Db, ctx.Now(), ctx.Tz)["week"]!.GetValue<string>();
                if (week is not string w || !WeekPattern().IsMatch(w))
                    throw new ApiError(400, "Woche als Datum (JJJJ-MM-TT) erwartet");
                var last = Db.GetSettingJson("last_weekly_seen");
                bool lastIsStr = last is JsonValue lv && lv.GetValueKind() == JsonValueKind.String;
                if (!lastIsStr || PyStringComparer.Instance.Compare(w, last!.GetValue<string>()) > 0)  // nie zurückdrehen
                    Db.SetSetting("last_weekly_seen", JsonValue.Create(w));
                return Json(Ok());
            }
            case "/api/yearly/seen":
            {
                // ohne Jahr: das Jahr im Zeitfenster (sonst das, das die Ansicht ohne Angabe zeigt)
                var today = ctx.Tz.DateOf(ctx.Now());
                object? raw = body.Get("year");
                int year;
                if (raw is null)
                    year = Stats.YearlyWindow(today) ?? Stats.DefaultYear(today, Stats.YearsWithData(Db, ctx.Now(), ctx.Tz));
                else if (raw is BigInteger b && b >= 2000 && b <= today.Year)
                    year = (int)b;
                else
                    throw new ApiError(400, "Jahr (JJJJ) zwischen 2000 und heute erwartet");
                if (Stats.SeenYear(Db.GetSettingJson("last_yearly_seen")) is not int seen || year > seen)  // nie zurückdrehen
                    Db.SetSetting("last_yearly_seen", JsonValue.Create(year));
                return Json(Ok());
            }
            case "/api/backup":
            {
                string where;
                try
                {
                    where = Backup.MakeBackup(Db, "manuell", ctx.Now(), tz: ctx.Tz);
                }
                catch (Exception e)
                {
                    ctx.Log("Sicherung fehlgeschlagen", e);
                    throw new ApiError(500, "Sicherung fehlgeschlagen – Details im Protokoll (novatally.log).");
                }
                return Json(Ok(("path", where), ("backup", BackupInfoJson())));
            }
            case "/api/copy/switch":
            {
                // Kopie beenden und die installierte Version starten
                var copy = ctx.CopyInfo;
                var restart = ctx.RequestRestart;
                if (copy is null || restart is null)
                    throw new ApiError(409, "Es läuft bereits die installierte Version.");
                Later(0.5, () => restart([copy.Installed]));
                return Json(Ok());
            }
            case "/api/quit":
            {
                var quit = ctx.RequestQuit ?? throw new ApiError(409, "Beenden nicht möglich");
                Later(0.3, quit);
                return Json(Ok());
            }
            case "/api/window/show":
            {
                var show = ctx.ShowWindow ?? throw new ApiError(409, "Kein Fenster verfügbar");
                show();
                return Json(Ok());
            }
            case "/api/update/install":
                return UpdateInstall();
            case "/api/library/ignore":
            {
                // Ein erkanntes Spiel ausschließen – auch wenn es noch nie gespielt wurde
                var key = BodyStr(body, "key");
                bool ignored = Py.Truthy(body.Get("ignored", true));
                var entry = ctx.LibraryEntries().FirstOrDefault(e => e.Key == key);
                var game = Db.GameByKey(key);
                if (game is not null && game.MergedInto is long into and not 0)
                    game = Db.Game(into);  // zusammengeführt: das Ziel ausschließen
                if (game is null && entry is null)
                    throw new ApiError(404, "Spiel nicht gefunden");
                game ??= Db.GetOrCreateGame(entry!.Key, entry.Name, entry.Source, entry.Appid, entry.Folder);
                Db.SetIgnored(game.Id, ignored);
                ctx.Tracker?.Tick();
                return Json(Ok(("id", game.Id)));
            }
            case "/api/games/add":
            {
                var exe = Py.Strip(BodyStr(body, "exe"));
                var name = Py.Strip(BodyStr(body, "name"));
                if (exe.Length == 0 || name.Length == 0 || Py.Len(name) > 200)
                    throw new ApiError(400, "EXE-Pfad und Name werden benötigt");
                if (!exe.ToLowerInvariant().EndsWith(".exe", StringComparison.Ordinal) && Config.IsWindows)
                    throw new ApiError(400, "Bitte eine .exe-Datei angeben");
                var game = Db.AddManualGame(exe, name);
                ctx.LibraryChanged();
                return Json(Ok(("id", game.Id)));
            }
            case "/api/settings":
                return Json(PostSettings(body));
        }
        throw new ApiError(404, "Unbekannter Endpunkt");
    }

    /// <summary>Status setzen: <c>{"status": "finished", "finished": "2026-11-30"}</c>; null/"" löscht ihn.
    /// Ohne Datum gilt „durchgespielt“ ab heute. Zusammengeführte Spiele setzen den Status ihres Ziels.</summary>
    private JsonObject PostStatus(long gid, PyDict body)
    {
        var game = Db.Resolve(gid) ?? throw new ApiError(404, "Spiel nicht gefunden");
        var raw = body.Get("status");
        string? status;
        if (raw is null || raw is "")
            status = null;
        else if (raw is string str && GameStatuses.IsValid(str))
            status = str;
        else
            throw new ApiError(400, "Unbekannter Status");
        var today = ctx.Tz.DateOf(ctx.Now());
        string? finished = null;
        if (status == GameStatuses.Finished)
        {
            var date = body.Get("finished");
            if (date is null || date is "")
                finished = LocalTime.Iso(today);
            else if (date is string ds && GameStatuses.ValidFinishedDate(ds, today))
                finished = ds;
            else
                throw new ApiError(400, "Bitte ein gültiges Datum (nicht in der Zukunft) angeben");
        }
        Db.SetStatus(game.Id, status, finished, ctx.Now());
        return Ok(("id", game.Id), ("status", status), ("finished", finished));
    }

    /// <summary>Wert für ein Limit/Ziel in Sekunden: null oder 0 = aus, sonst 1 Minute bis eine Woche.</summary>
    private static long? GoalSeconds(object? v, string what)
    {
        double? x = v switch
        {
            null => 0,
            bool => null,
            BigInteger b => b >= 0 && b <= Goals.MaxSeconds ? (double)b : null,
            double d when double.IsFinite(d) => d,
            _ => null,
        };
        if (x is not double val || val < 0 || val > Goals.MaxSeconds || (val > 0 && val < 60))
            throw new ApiError(400, $"{what}: aus oder 1 Minute bis 168 Stunden");
        return val == 0 ? null : (long)Math.Round(val);
    }

    /// <summary>Wochenlimit/-ziel eines Spiels: <c>{"weekly_limit": 10800, "weekly_goal": null}</c> – nur die
    /// angegebenen Werte ändern sich. Zusammengeführte Spiele setzen die Werte ihres Ziels.</summary>
    private JsonObject PostGoals(long gid, PyDict body)
    {
        var game = Db.Resolve(gid) ?? throw new ApiError(404, "Spiel nicht gefunden");
        var cur = Db.GetGoals(game.Id);
        long? limit = body.ContainsKey("weekly_limit") ? GoalSeconds(body["weekly_limit"], "Wochenlimit") : cur?.Limit;
        long? goal = body.ContainsKey("weekly_goal") ? GoalSeconds(body["weekly_goal"], "Wochenziel") : cur?.Goal;
        Db.SetGoals(game.Id, limit, goal);
        return Ok(("id", game.Id), ("weekly_limit", limit), ("weekly_goal", goal));
    }

    /// <summary>Steam-Typen, die nie ein Spiel sind (Proton, Laufzeitumgebungen, Werkzeuge, Konfiguration).</summary>
    private static readonly HashSet<string> SteamNonGameTypes = new(StringComparer.OrdinalIgnoreCase) { "tool", "config" };

    /// <summary>Namen für die Schlüssel <c>steam:&lt;appid&gt;</c>: installierte Spiele aus der Bibliothek, sonst der
    /// lokale Steam-Cache, sonst „Steam-Spiel &lt;appid&gt;“. Ausgeschlossene Apps und Nicht-Spiele fallen weg.</summary>
    private List<ImportedGame> SteamImportGames(List<string> keys)
    {
        var appids = keys.Where(k => k.StartsWith("steam:", StringComparison.Ordinal)).Select(k => k[6..])
            .Where(a => a.Length > 0 && !GameLibrary.SteamExcludedAppids.Contains(a)).ToHashSet(StringComparer.Ordinal);
        if (appids.Count == 0)
            return [];
        var library = new Dictionary<string, string>(StringComparer.Ordinal);
        var steamPath = ctx.SteamPath ?? ctx.Library.FindSteamPath();
        IEnumerable<LibraryEntry> entries = ctx.LibraryEntries();
        if (ctx.SteamPath is not null)
            entries = entries.Concat(ctx.Library.SteamGames(ctx.SteamPath));
        foreach (var e in entries)
            if (e.Source == "steam" && e.Appid is { } a && !library.ContainsKey(a) && e.Name.Trim().Length > 0)
                library[a] = e.Name.Trim();
        var missing = appids.Where(a => !library.ContainsKey(a)).ToHashSet(StringComparer.Ordinal);
        var cache = missing.Count > 0 && !string.IsNullOrEmpty(steamPath)
            ? SteamAppInfo.ReadNames(SteamAppInfo.PathIn(steamPath), missing, (m, e) => ctx.Log(m, e))
            : [];
        var output = new List<ImportedGame>();
        foreach (var appid in appids.Order(StringComparer.Ordinal))
        {
            string name;
            if (library.TryGetValue(appid, out var n))
                name = n;
            else if (cache.TryGetValue(appid, out var c))
            {
                if (c.Type is { } type && SteamNonGameTypes.Contains(type))
                    continue;
                name = c.Name;
            }
            else
            {
                output.Add(new ImportedGame("steam:" + appid, Database.FallbackSteamName(appid), appid, false));
                continue;
            }
            if (GameLibrary.SteamExcludedWords.Any(w => name.ToLowerInvariant().Contains(w, StringComparison.Ordinal)))
                continue;
            output.Add(new ImportedGame("steam:" + appid, string.Concat(name.EnumerateRunes().Take(200)), appid, true));
        }
        return output;
    }

    /// <summary>Kaufpreis: <c>{"price": 59.99}</c> in Euro (0 = geschenkt/kostenlos); null oder "" entfernt ihn.
    /// Zusammengeführte Spiele setzen den Preis ihres Ziels.</summary>
    private JsonObject PostPrice(long gid, PyDict body)
    {
        var game = Db.Resolve(gid) ?? throw new ApiError(404, "Spiel nicht gefunden");
        if (!body.ContainsKey("price"))
            throw new ApiError(400, "Preis fehlt");
        var raw = body["price"];
        long? cents = null;
        if (raw is not (null or ""))
        {
            // nur Zahlen (kein Text, kein true/false), auf Cent gerundet
            decimal? euro = raw switch
            {
                BigInteger b when b >= 0 && b <= Prices.MaxCents => (decimal)b,
                double d when double.IsFinite(d) && d >= 0 && d <= Prices.MaxCents => (decimal)d,
                _ => null,
            };
            long c = euro is decimal e ? (long)Math.Round(e * 100, MidpointRounding.AwayFromZero) : -1;
            if (c < 0 || c > Prices.MaxCents)
                throw new ApiError(400, "Preis: eine Zahl von 0 bis 10.000 € (leer = kein Preis)");
            cents = c;
        }
        Db.SetPrice(game.Id, cents, ctx.Now());
        return Ok(("id", game.Id), ("price", Prices.Euro(cents)));
    }

    private Reply UpdateInstall()
    {
        if (ctx.Demo)
            throw new ApiError(400, "Im Demo-Modus wird nicht aktualisiert.");
        var info = ctx.UpdateInfo;
        if (info is null || !Py.JsonTruthy(info["newer"]) || !Py.JsonTruthy(info["installable"]))
            throw new ApiError(400, "Kein installierbares Update gefunden – bitte zuerst nach Updates suchen.");
        IReadOnlyList<string>? cmd;
        try
        {
            cmd = ctx.Updates.Install(info);
        }
        catch (UpdateError e)
        {
            throw new ApiError(500, e.Message);
        }
        if (cmd is null)  // Installer übernimmt: NovaTally beendet sich, der Installer startet es neu
        {
            if (ctx.RequestQuit is { } quit)
                Later(1.5, quit);
            return Json(Ok(("installer", true), ("restarting", false)));
        }
        var restart = ctx.RequestRestart;
        if (restart is not null)
            Later(1.0, () => restart(cmd));
        return Json(Ok(("restarting", restart is not null)));
    }

    private JsonObject PostSettings(PyDict body)
    {
        // Erst alles prüfen, dann speichern: Ein abgelehnter Wert darf nicht die halbe Anfrage hinterlassen.
        string? theme = null;
        if (body.ContainsKey("theme"))
            theme = body["theme"] is "system" or "dark" or "light" ? (string)body["theme"]! : throw new ApiError(400, "Unbekanntes Thema");
        var folders = body.ContainsKey("extra_folders") ? ExtraFolders(body["extra_folders"]) : null;
        long? totalLimit = body.ContainsKey(Goals.TotalLimitSetting) ? GoalSeconds(body[Goals.TotalLimitSetting], "Wochenlimit") ?? 0 : null;
        int? breakHours = null;
        if (body.ContainsKey("break_reminder_hours"))
        {
            // wie `hours in BREAK_CHOICES`: 2 und 2.0 zählen, True nicht
            breakHours = body["break_reminder_hours"] switch
            {
                BigInteger i when i >= 0 && i <= 4 => (int)i,
                double d when d is 0 or 1 or 2 or 3 or 4 => (int)d,
                _ => throw new ApiError(400, "Erinnerung: Aus oder 1 bis 4 Stunden"),
            };
        }
        if (body.ContainsKey("autostart") && (!ctx.Autostart.Supported || ctx.Demo))
            throw new ApiError(400, "Autostart ist nur unter Windows (und nicht im Demo-Modus) möglich");

        if (body.ContainsKey("paused"))
        {
            Db.SetSetting("paused", JsonValue.Create(Py.Truthy(body["paused"])));
            ctx.Tracker?.Tick();
            ctx.Notify();
        }
        if (theme is not null)
            Db.SetSetting("theme", JsonValue.Create(theme));
        if (folders is not null)
        {
            Db.SetSetting("extra_folders", new JsonArray(folders.Select(c => (JsonNode?)c).ToArray()));
            ctx.LibraryChanged();
        }
        if (body.ContainsKey("update_auto"))
            Db.SetSetting("update_auto", JsonValue.Create(Py.Truthy(body["update_auto"])));
        if (body.ContainsKey("weekly_review"))
            Db.SetSetting("weekly_review", JsonValue.Create(Py.Truthy(body["weekly_review"])));
        if (totalLimit is long limit)
            Db.SetSetting(Goals.TotalLimitSetting, JsonValue.Create(limit));
        if (body.ContainsKey(Goals.NotifySetting))
            Db.SetSetting(Goals.NotifySetting, JsonValue.Create(Py.Truthy(body[Goals.NotifySetting])));
        if (body.ContainsKey(GameStatuses.AutoSetting))
            Db.SetSetting(GameStatuses.AutoSetting, JsonValue.Create(Py.Truthy(body[GameStatuses.AutoSetting])));
        if (body.ContainsKey("yearly_review"))
            Db.SetSetting("yearly_review", JsonValue.Create(Py.Truthy(body["yearly_review"])));
        if (body.ContainsKey("tray_show_game"))
        {
            Db.SetSetting("tray_show_game", JsonValue.Create(Py.Truthy(body["tray_show_game"])));
            ctx.Notify();  // Tooltip sofort anpassen
        }
        if (breakHours is int hours)
            Db.SetSetting("break_reminder_hours", JsonValue.Create(hours));
        if (body.ContainsKey("autostart"))
            ctx.Autostart.SetEnabled(Py.Truthy(body["autostart"]));
        return Settings();
    }

    /// <summary>Die neue Liste eigener Spieleordner, bereinigt. Existieren muss nur, was neu dazukommt: Ein schon
    /// gespeicherter Ordner darf gerade fehlen (USB-Platte abgezogen), ohne dass die Liste unveränderbar wird.</summary>
    private List<string> ExtraFolders(object? value)
    {
        if (value is not List<object?> folders || !folders.All(f => f is string))
            throw new ApiError(400, "Liste von Ordnern erwartet");
        var clean = new List<string>();
        foreach (string f in folders.Cast<string>())
        {
            var s = Py.Strip(Py.Strip(f), "\"");
            if (s.Length > 0 && !clean.Contains(PyOsPath.NormPath(s)))
                clean.Add(PyOsPath.NormPath(s));
        }
        var known = Db.GetSettingJson("extra_folders") is JsonArray arr
            ? arr.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToHashSet(StringComparer.Ordinal)
            : [];
        var missing = clean.Where(f => !known.Contains(f) && !PyOsPath.IsDir(f)).ToList();
        if (missing.Count > 0)
            throw new ApiError(400, "Ordner nicht gefunden: " + string.Join(", ", missing));
        return clean;
    }

    // ------------------------------------------------------------------ Routen
    [GeneratedRegex(@"^/api/game/([0-9]+)/cover\z")]
    private static partial Regex CoverRoute();

    [GeneratedRegex(@"^/art/([0-9]+)/(icon|cover)\z")]
    private static partial Regex ArtRoute();

    [GeneratedRegex(@"^/api/game/([0-9]+)\z")]
    private static partial Regex GameRoute();

    [GeneratedRegex(@"^/api/game/([0-9]+)/(rename|ignore)\z")]
    private static partial Regex RenameIgnoreRoute();

    [GeneratedRegex(@"^/api/game/([0-9]+)/only_exe\z")]
    private static partial Regex OnlyExeRoute();

    [GeneratedRegex(@"^/api/game/([0-9]+)/goals\z")]
    private static partial Regex GoalsRoute();

    [GeneratedRegex(@"^/api/game/([0-9]+)/price\z")]
    private static partial Regex PriceRoute();

    [GeneratedRegex(@"^/api/game/([0-9]+)/status\z")]
    private static partial Regex StatusRoute();

    [GeneratedRegex(@"^/api/game/([0-9]+)/cover/remove\z")]
    private static partial Regex CoverRemoveRoute();

    [GeneratedRegex(@"^/api/game/([0-9]+)/merge\z")]
    private static partial Regex MergeRoute();

    [GeneratedRegex(@"^/api/session/([0-9]+)/delete\z")]
    private static partial Regex SessionDeleteRoute();

    [GeneratedRegex(@"^/api/session/([0-9]+)/edit\z")]
    private static partial Regex SessionEditRoute();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}\z")]
    private static partial Regex WeekPattern();

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}\z")]
    private static partial Regex DayPattern();

    [GeneratedRegex(@"^[0-9]{4}\z")]
    private static partial Regex YearPattern();

    internal static string AssemblyName => Assembly.GetExecutingAssembly().GetName().Name ?? "";
}
