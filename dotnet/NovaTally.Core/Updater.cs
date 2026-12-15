using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NovaTally.Core;

/// <summary>Verständliche Fehlermeldung für die Oberfläche (wie <c>updater.UpdateError</c>).</summary>
public sealed class UpdateError(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>HTTP-Fehler mit Statuscode (wie <c>urllib.error.HTTPError</c>) – für injizierte Abrufe in Tests.</summary>
public sealed class HttpStatusError(int code, string url) : Exception($"HTTP {code}: {url}")
{
    public int Code { get; } = code;
}

/// <summary>Updates aus den GitHub-Releases prüfen und laden – wie <c>novatally/updater.py</c> (ohne Git-Modus).
///
/// Nur auf ausdrücklichen Wunsch. Heruntergeladen wird ausschließlich aus den Releases dieses Repos und nur, wenn die
/// SHA-256-Prüfsumme stimmt. Installieren und Neustart folgen mit der Windows-App (Lauf 3).</summary>
public static partial class Updater
{
    public const string Repo = "MrZylinder-code/NovaTally";
    public const string LatestApi = $"https://api.github.com/repos/{Repo}/releases/latest";
    public const string ReleasesUrl = $"https://github.com/{Repo}/releases";
    public const string DownloadPrefix = $"https://github.com/{Repo}/releases/download/";
    public const string ExeName = "NovaTally.exe";
    public const string SetupName = "NovaTally-Setup.exe";
    public const string SetupArgsSilent = "/SILENT /NORESTART /STARTAPP=1";
    public const int MaxDownload = 300 * 1024 * 1024;

    /// <summary>Abruf: Adresse → Inhalt (wirft bei Netz-/HTTP-Fehlern).</summary>
    public delegate byte[] Fetch(string url);

    /// <summary>Weiterleitungen folgen: Adresse → endgültige Adresse.</summary>
    public delegate string? Resolve(string url);

    // --------------------------------------------------------------------- Hilfen
    // \d wie in Python: alle Dezimalziffern (auch z. B. arabisch-indische), \s wie str.isspace (ohne ECMAScript-Modus)
    [GeneratedRegex(@"^\s*v?(\d+(?:\.\d+)*)")]
    private static partial Regex VersionPattern();

    /// <summary><c>v1.2.3</c> → [1, 2, 3]; Unlesbares → [0].</summary>
    public static List<long> ParseVersion(string? text)
    {
        var m = VersionPattern().Match(text ?? "");
        return m.Success
            ? m.Groups[1].Value.Split('.').Select(x => Py.ParseInt(x) is { } v && v <= long.MaxValue ? (long)v : long.MaxValue).ToList()
            : [0];
    }

    public static bool IsNewer(string? latest, string? current)
    {
        var a = ParseVersion(latest);
        var b = ParseVersion(current);
        int n = Math.Max(a.Count, b.Count);
        for (int i = 0; i < n; i++)
        {
            long x = i < a.Count ? a[i] : 0, y = i < b.Count ? b[i] : 0;
            if (x != y)
                return x > y;
        }
        return false;
    }

    /// <summary>Nur den Änderungsteil des Release-Texts (ohne Installationsanleitung und Prüfsumme).</summary>
    public static string ReleaseNotes(string? body)
    {
        var text = (body ?? "").Replace("\r\n", "\n");
        int i = text.IndexOf("\n### Installation", StringComparison.Ordinal);
        return Py.Strip(i >= 0 ? text[..i] : text);
    }

    /// <summary>Aufruf des Installers beim Update: für die installierte Version still und mit dem Autostart, wie er
    /// jetzt in NovaTally eingestellt ist.</summary>
    public static string SetupArgs(bool installed, bool autostartOn) =>
        installed ? $"{SetupArgsSilent} /MERGETASKS=\"{(autostartOn ? "autostart" : "!autostart")}\"" : "";

    /// <summary><c>exe</c>, <c>setup</c>, <c>git</c> oder <c>manual</c> (wie <c>updater.select_mode</c>).</summary>
    public static string SelectMode(bool frozen, bool windows, bool exeDirWritable, bool hasGit, bool onedir = false, bool installed = false)
    {
        if (frozen)
        {
            if (!windows)
                return "manual";
            return onedir || installed || !exeDirWritable ? "setup" : "exe";
        }
        return hasGit ? "git" : "manual";
    }

    /// <summary>Update-Weg dieser Installation. NovaTally 2.0 ist immer ein Programmordner (wie „onedir“):
    /// unter Windows aktualisiert der Installer, anderswo nur von Hand.</summary>
    public static string Mode() => SelectMode(true, OperatingSystem.IsWindows(), true, false, onedir: true);

    /// <summary>Verständlicher Grund für einen Netzwerkfehler.</summary>
    public static string Describe(Exception e)
    {
        if (e is UpdateError)
            return e.Message;
        int? code = e switch
        {
            HttpStatusError h => h.Code,
            HttpRequestException { StatusCode: { } s } => (int)s,
            _ => null,
        };
        if (code is int c)
            return c is 403 or 429
                ? $"GitHub begrenzt gerade die Anfragen (HTTP {c}). Bitte in einer Stunde noch einmal versuchen."
                : $"GitHub antwortet mit einem Fehler (HTTP {c}).";
        var reason = e;
        while (reason.InnerException is not null && reason is HttpRequestException or AggregateException)
            reason = reason.InnerException;
        var text = reason.Message;
        if (reason is AuthenticationException && (text.Contains("certificate", StringComparison.OrdinalIgnoreCase)
                                                  || text.Contains("CERTIFICATE_VERIFY_FAILED", StringComparison.Ordinal)
                                                  || text.Contains("RemoteCertificate", StringComparison.Ordinal)))
            return "Das Sicherheitszertifikat von GitHub konnte nicht geprüft werden (SSL). " +
                   "Ein Virenscanner oder Proxy kann das verursachen.";
        if (reason is AuthenticationException)
            return $"Sichere Verbindung zu GitHub fehlgeschlagen ({text}).";
        if (reason is TimeoutException or TaskCanceledException or OperationCanceledException
            || reason is SocketException { SocketErrorCode: SocketError.TimedOut } || text.Contains("timed out", StringComparison.Ordinal))
            return "Zeitüberschreitung bei der Verbindung zu GitHub.";
        if (reason is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain }
            || e is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError })
            return "github.com wurde nicht gefunden – besteht eine Internetverbindung?";
        if (reason is SocketException { SocketErrorCode: SocketError.ConnectionRefused or SocketError.ConnectionReset })
            return "Die Verbindung zu GitHub wurde abgelehnt (Firewall oder Proxy?).";
        return $"Verbindung zu GitHub fehlgeschlagen ({reason.GetType().Name}: {text}).";
    }

    // ------------------------------------------------------------------ Release
    [GeneratedRegex("/releases/tag/([^/?#]+)$")]
    private static partial Regex TagPattern();

    /// <summary>Ausweichweg ohne GitHub-API: <c>/releases/latest</c> leitet auf <c>/releases/tag/&lt;tag&gt;</c> weiter.</summary>
    private static JsonObject LatestViaReleasePage(string current, Resolve resolve)
    {
        var final = resolve($"{ReleasesUrl}/latest");
        var m = TagPattern().Match(final ?? "");
        if (!m.Success)
            throw new UpdateError("Auf GitHub ist noch kein Release veröffentlicht.");
        var tag = m.Groups[1].Value;
        var b = $"{DownloadPrefix}{tag}/";
        return new JsonObject
        {
            ["mode"] = "exe", ["current"] = current, ["latest"] = tag.TrimStart('v'),
            ["newer"] = IsNewer(tag, current),
            ["notes"] = "Die Änderungen stehen auf der Release-Seite.",
            ["url"] = final, ["exe_url"] = b + ExeName, ["sha_url"] = b + ExeName + ".sha256",
            ["setup_url"] = b + SetupName, ["setup_sha_url"] = b + SetupName + ".sha256",
            ["installable"] = true,
        };
    }

    /// <summary>Neueste Version laut GitHub (API, sonst Release-Seite). Wirft <see cref="UpdateError"/>.</summary>
    public static JsonObject CheckRelease(string current, Fetch? fetch = null, Resolve? resolve = null)
    {
        fetch ??= HttpFetch;
        resolve ??= HttpResolve;
        object? data;
        try
        {
            data = Py.ParseJson(new UTF8Encoding(false, true).GetString(fetch(LatestApi)));
        }
        catch (UpdateError)
        {
            throw;
        }
        catch (Exception apiError)
        {
            try
            {
                return LatestViaReleasePage(current, resolve);
            }
            catch (UpdateError)
            {
                throw;
            }
            catch (Exception)
            {
                throw new UpdateError(Describe(apiError), apiError);
            }
        }
        // Wie Python: eine Antwort, die kein Objekt ist, ist ein interner Fehler (kein UpdateError)
        var obj = data as PyDict ?? throw new InvalidOperationException("Antwort der GitHub-API ist kein Objekt");
        var tagValue = obj.Get("tag_name");
        var tag = Py.Truthy(tagValue) ? tagValue as string ?? throw new InvalidOperationException("tag_name ist kein Text") : "";
        var assets = new Dictionary<string, object?>(StringComparer.Ordinal);
        var assetList = obj.Get("assets", new List<object?>());
        foreach (var a in assetList as List<object?> ?? throw new InvalidOperationException("assets ist keine Liste"))
        {
            var ad = a as PyDict ?? throw new InvalidOperationException("Asset ist kein Objekt");
            if (ad.Get("name") is string name)
                assets[name] = ad.Get("browser_download_url");
        }
        string? Url(string name)
        {
            var v = assets.GetValueOrDefault(name);
            if (!Py.Truthy(v))
                return null;
            return v as string ?? throw new UpdateError("Unerwartete Download-Adresse im Release – abgebrochen.");
        }
        string? exeUrl = Url(ExeName), shaUrl = Url(ExeName + ".sha256");
        string? setupUrl = Url(SetupName), setupShaUrl = Url(SetupName + ".sha256");
        foreach (var url in new[] { exeUrl, shaUrl, setupUrl, setupShaUrl })
            if (url is not null && !url.StartsWith(DownloadPrefix, StringComparison.Ordinal))
                throw new UpdateError("Unerwartete Download-Adresse im Release – abgebrochen.");
        var htmlUrl = obj.Get("html_url");
        var body = obj.Get("body");
        return new JsonObject
        {
            ["mode"] = "exe",
            ["current"] = current,
            ["latest"] = tag.TrimStart('v'),
            ["newer"] = tag.Length > 0 && IsNewer(tag, current),
            ["notes"] = ReleaseNotes(Py.Truthy(body) ? body as string ?? Py.Str(body) : ""),
            ["url"] = Py.Truthy(htmlUrl) ? JsonValue.Create(htmlUrl as string ?? Py.Str(htmlUrl)) : ReleasesUrl,
            ["exe_url"] = exeUrl,
            ["sha_url"] = shaUrl,
            ["setup_url"] = setupUrl,
            ["setup_sha_url"] = setupShaUrl,
            ["installable"] = exeUrl is not null && shaUrl is not null,
        };
    }

    /// <summary>Prüfen für diese Installation (<paramref name="mode"/> wie <see cref="Mode"/>).</summary>
    public static JsonObject Check(string current, string? mode = null, Fetch? fetch = null, Resolve? resolve = null)
    {
        var m = mode ?? Mode();
        var info = CheckRelease(current, fetch, resolve);
        info["mode"] = m;
        if (m == "setup")
            info["installable"] = Str(info, "setup_url") is not null && Str(info, "setup_sha_url") is not null;
        else if (m != "exe")
            info["installable"] = false;
        return info;
    }

    private static string? Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    [GeneratedRegex(@"\b([0-9a-fA-F]{64})\b")]
    private static partial Regex ShaPattern();

    /// <summary>Lädt die EXE bzw. den Installer nach <paramref name="targetDir"/> – nur, wenn die Prüfsumme stimmt.</summary>
    public static string DownloadVerified(JsonObject info, string targetDir, Fetch? fetch = null, string kind = "exe")
    {
        fetch ??= HttpFetch;
        var (url, shaUrl) = kind == "exe" ? (Str(info, "exe_url"), Str(info, "sha_url"))
            : (Str(info, "setup_url"), Str(info, "setup_sha_url"));
        if (url is null || shaUrl is null)
            throw new UpdateError("Im Release fehlt die Datei oder ihre Prüfsumme.");
        string shaText;
        byte[] data;
        try
        {
            shaText = new string(fetch(shaUrl).Select(b => b < 128 ? (char)b : '\uFFFD').ToArray());
            data = fetch(url);
        }
        catch (UpdateError)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new UpdateError("Download fehlgeschlagen: " + Describe(e), e);
        }
        var m = ShaPattern().Match(shaText);
        if (!m.Success)
            throw new UpdateError("Die Prüfsummen-Datei im Release ist unlesbar.");
        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(data)), m.Groups[1].Value.ToLowerInvariant(), StringComparison.Ordinal))
            throw new UpdateError("Die Prüfsumme stimmt nicht – die Datei wurde nicht installiert.");
        var newPath = Path.Combine(targetDir, kind == "exe" ? "NovaTally.new.exe" : SetupName);
        try
        {
            File.WriteAllBytes(newPath, data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UpdateError($"Keine Schreibrechte im Ordner {targetDir}. Lege NovaTally an einen Ort mit " +
                                  "Schreibrechten (z. B. C:\\Tools) oder lade das Update manuell herunter.", e);
        }
        return newPath;
    }

    /// <summary>Heruntergeladene Installer früherer Updates im Temp-Ordner wegräumen (älter als <paramref name="maxAgeHours"/>).</summary>
    public static int CleanupTemp(double maxAgeHours = 24, string? tempDir = null, double? now = null)
    {
        var baseDir = tempDir ?? Path.GetTempPath();
        double t = now ?? Data.Database.SystemClock();
        int removed = 0;
        IEnumerable<string> candidates;
        try
        {
            candidates = Directory.EnumerateDirectories(baseDir, "novatally-update-*").ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
        foreach (var p in candidates)
        {
            try
            {
                var mtime = new DateTimeOffset(Directory.GetLastWriteTimeUtc(p)).ToUnixTimeMilliseconds() / 1000.0;
                if (t - mtime > maxAgeHours * 3600)
                {
                    try
                    {
                        Directory.Delete(p, recursive: true);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                    }
                    removed++;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        return removed;
    }

    // ------------------------------------------------------------------ Netz
    private static readonly Lazy<HttpClient> Client = new(() =>
    {
        var c = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(Config.AppName, AppInfo.Version));  // ohne persönliche Daten
        return c;
    });

    private static HttpRequestMessage Request(string url, HttpMethod method)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Accept.ParseAdd(url.Contains("api.github.com", StringComparison.Ordinal) ? "application/vnd.github+json" : "*/*");
        return req;
    }

    /// <summary>So lange darf ein Download stillstehen. Die Frist des <see cref="HttpClient"/> endet mit den Kopfzeilen;
    /// ohne diese Grenze bliebe ein Download, dessen Verbindung still abreißt, für immer hängen.</summary>
    public static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    /// <summary>HTTP-GET mit Größengrenze (wie <c>updater._fetch</c>).</summary>
    public static byte[] HttpFetch(string url) => HttpFetch(url, StallTimeout);

    /// <summary>Wie <see cref="HttpFetch(string)"/>; kommt <paramref name="stall"/> lang nichts mehr an, bricht der
    /// Abruf mit <see cref="TimeoutException"/> ab. Eine Frist für den ganzen Download gibt es bewusst nicht:
    /// Eine langsame Leitung darf für den Installer lange brauchen, solange sie vorankommt.</summary>
    public static byte[] HttpFetch(string url, TimeSpan stall)
    {
        using var resp = Client.Value.Send(Request(url, HttpMethod.Get), HttpCompletionOption.ResponseHeadersRead);
        if (!resp.IsSuccessStatusCode)
            throw new HttpStatusError((int)resp.StatusCode, url);
        using var s = resp.Content.ReadAsStream();
        using var ms = new MemoryStream();
        using var idle = new CancellationTokenSource();
        var buf = new byte[81920];
        while (true)
        {
            idle.CancelAfter(stall);  // die Frist beginnt mit jedem Block neu
            int n;
            try
            {
                n = s.ReadAsync(buf, idle.Token).AsTask().GetAwaiter().GetResult();
            }
            catch (OperationCanceledException e)
            {
                throw new TimeoutException("Der Download kam nicht mehr voran.", e);
            }
            if (n <= 0)
                break;
            ms.Write(buf, 0, n);
            if (ms.Length > MaxDownload)
                throw new UpdateError("Download ist unerwartet groß – abgebrochen.");
        }
        return ms.ToArray();
    }

    /// <summary>Folgt Weiterleitungen und gibt die endgültige Adresse zurück (wie <c>updater._resolve</c>).</summary>
    public static string? HttpResolve(string url)
    {
        using var resp = Client.Value.Send(Request(url, HttpMethod.Head), HttpCompletionOption.ResponseHeadersRead);
        if (!resp.IsSuccessStatusCode)
            throw new HttpStatusError((int)resp.StatusCode, url);
        return resp.RequestMessage?.RequestUri?.ToString();
    }
}
