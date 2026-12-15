using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Server;

namespace NovaTally.Tests;

/// <summary>Updates ohne Netz: alle Antworten werden eingespielt (übertragen aus <c>VersionTest</c>, <c>ReleaseTest</c>
/// und <c>ModusTest</c>). EXE-Tausch und Git-Weg gibt es in NovaTally 2.0 nicht – dort aktualisiert immer der Installer.</summary>
public sealed class UpdaterTests : IDisposable
{
    internal static readonly byte[] Exe = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("MZ-neue-version", 100)));
    internal static readonly byte[] Setup = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("Inno-Setup", 100)));
    internal const string Prefix = Updater.DownloadPrefix + "v9.9.9/";

    private readonly string _tmp = Directory.CreateTempSubdirectory("novatally-upd-").FullName;

    public void Dispose() => Directory.Delete(_tmp, true);

    private static string Hex(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>Eingespielte Antworten wie <c>fake_release</c> in den Python-Tests.</summary>
    internal static Updater.Fetch FakeRelease(string tag = "v9.9.9", string exeUrl = Prefix + "NovaTally.exe", string? sha = null,
                                             string? body = null, List<string>? log = null)
    {
        sha ??= Hex(Exe) + "  NovaTally.exe\n";
        var api = new JsonObject
        {
            ["tag_name"] = tag,
            ["html_url"] = "https://github.com/MrZylinder-code/NovaTally/releases/tag/" + tag,
            ["body"] = body ?? "- Neue Funktion\n- Fehler behoben\n\n### Installation\n1. Herunterladen …",
            ["assets"] = new JsonArray(
                new JsonObject { ["name"] = "NovaTally.exe", ["browser_download_url"] = exeUrl },
                new JsonObject { ["name"] = "NovaTally.exe.sha256", ["browser_download_url"] = Prefix + "NovaTally.exe.sha256" },
                new JsonObject { ["name"] = "NovaTally-Setup.exe", ["browser_download_url"] = Prefix + "NovaTally-Setup.exe" },
                new JsonObject { ["name"] = "NovaTally-Setup.exe.sha256", ["browser_download_url"] = Prefix + "NovaTally-Setup.exe.sha256" }),
        };
        var files = new Dictionary<string, byte[]>
        {
            [Updater.LatestApi] = Encoding.UTF8.GetBytes(api.ToJsonString()),
            [exeUrl] = Exe,
            [Prefix + "NovaTally.exe.sha256"] = Encoding.UTF8.GetBytes(sha),
            [Prefix + "NovaTally-Setup.exe"] = Setup,
            [Prefix + "NovaTally-Setup.exe.sha256"] = Encoding.UTF8.GetBytes(Hex(Setup) + "  NovaTally-Setup.exe"),
        };
        return url =>
        {
            log?.Add(url);
            return files.TryGetValue(url, out var data) ? data : throw new IOException("kein Netz: " + url);
        };
    }

    private static Updater.Resolve NoResolve => url => throw new IOException("kein Netz: " + url);

    // ------------------------------------------------------------------ Versionen
    [Fact]
    public void Versionen_vergleichen()
    {
        Assert.Equal([1, 2, 3], Updater.ParseVersion("v1.2.3"));
        Assert.True(Updater.IsNewer("v1.0.10", "1.0.9"));
        Assert.True(Updater.IsNewer("1.1", "1.0.5"));
        Assert.False(Updater.IsNewer("v1.0.1", "1.0.1"));
        Assert.False(Updater.IsNewer("1.0", "1.0.0"));
        Assert.False(Updater.IsNewer("1.0.0", "1.0"));
        Assert.False(Updater.IsNewer("quatsch", "1.0.0"));
        Assert.Equal([0], Updater.ParseVersion(null));
        Assert.Equal([0], Updater.ParseVersion("v"));
        Assert.Equal([1, 2], Updater.ParseVersion(" v1.2x"));
        Assert.Equal([3], Updater.ParseVersion("٣"));  // \d wie Python: auch andere Dezimalziffern
        Assert.True(Updater.IsNewer("99999999999999999999999", "1"));
    }

    [Fact]
    public void Release_text_ohne_installationsteil()
    {
        Assert.Equal("- A\n- B", Updater.ReleaseNotes("- A\r\n- B\r\n\r\n### Installation\r\n1. x"));
        Assert.Equal("", Updater.ReleaseNotes(null));
        Assert.Equal("nur Text", Updater.ReleaseNotes("  nur Text \n"));
    }

    // ------------------------------------------------------------------ Release
    [Fact]
    public void Neue_version_gefunden()
    {
        var info = Updater.CheckRelease("1.0.1", FakeRelease(), NoResolve);
        Assert.True(info["newer"]!.GetValue<bool>());
        Assert.Equal("9.9.9", info["latest"]!.GetValue<string>());
        Assert.Equal("- Neue Funktion\n- Fehler behoben", info["notes"]!.GetValue<string>());
        Assert.True(info["installable"]!.GetValue<bool>());
        Assert.Equal(Prefix + "NovaTally-Setup.exe", info["setup_url"]!.GetValue<string>());
    }

    [Fact]
    public void Keine_neue_version()
    {
        Assert.False(Updater.CheckRelease("9.9.9", FakeRelease(), NoResolve)["newer"]!.GetValue<bool>());
        Assert.False(Updater.CheckRelease("10.0", FakeRelease(), NoResolve)["newer"]!.GetValue<bool>());
    }

    [Fact]
    public void Fremde_download_adresse_wird_abgelehnt()
    {
        var e = Assert.Throws<UpdateError>(() =>
            Updater.CheckRelease("1.0.0", FakeRelease(exeUrl: "https://boese.example/NovaTally.exe"), NoResolve));
        Assert.Contains("Unerwartete Download-Adresse", e.Message);
        // auch ein Präfix ohne Schrägstrich am Ende zählt nicht (…/download/../)
        Assert.Throws<UpdateError>(() => Updater.CheckRelease("1.0.0",
            FakeRelease(exeUrl: "https://github.com/MrZylinder-code/NovaTally-boese/releases/download/v1/NovaTally.exe"), NoResolve));
    }

    [Fact]
    public void Kein_netz()
    {
        Updater.Fetch offline = _ => throw new HttpRequestException(HttpRequestError.NameResolutionError, "Name or service not known",
                                                                     new SocketException((int)SocketError.HostNotFound));
        var e = Assert.Throws<UpdateError>(() => Updater.CheckRelease("1.0.0", offline, url => throw new SocketException((int)SocketError.HostNotFound)));
        Assert.Contains("Internetverbindung", e.Message);
    }

    [Fact]
    public void Api_fehler_ausweichweg_ueber_release_seite()
    {
        var resolved = new List<string>();
        var info = Updater.CheckRelease("1.0.0", _ => throw new HttpStatusError(403, Updater.LatestApi), url =>
        {
            resolved.Add(url);
            return Updater.ReleasesUrl + "/tag/v9.9.9";
        });
        Assert.Equal([Updater.ReleasesUrl + "/latest"], resolved);
        Assert.True(info["newer"]!.GetValue<bool>());
        Assert.Equal("9.9.9", info["latest"]!.GetValue<string>());
        Assert.Equal(Updater.DownloadPrefix + "v9.9.9/NovaTally.exe", info["exe_url"]!.GetValue<string>());
        Assert.Equal(Updater.DownloadPrefix + "v9.9.9/NovaTally-Setup.exe.sha256", info["setup_sha_url"]!.GetValue<string>());
        Assert.Equal("Die Änderungen stehen auf der Release-Seite.", info["notes"]!.GetValue<string>());
        Assert.True(info["installable"]!.GetValue<bool>());
        // auch kaputtes JSON der API führt auf den Ausweichweg
        var viaBroken = Updater.CheckRelease("1.0.0", _ => "<html>"u8.ToArray(), _ => Updater.ReleasesUrl + "/tag/v2.0.0");
        Assert.Equal("2.0.0", viaBroken["latest"]!.GetValue<string>());
    }

    [Fact]
    public void Ausweichweg_ohne_release()
    {
        // Seite ohne Tag in der Adresse: kein Release veröffentlicht
        var e = Assert.Throws<UpdateError>(() =>
            Updater.CheckRelease("1.0.0", _ => throw new HttpStatusError(500, "x"), _ => Updater.ReleasesUrl));
        Assert.Equal("Auf GitHub ist noch kein Release veröffentlicht.", e.Message);
        // Ausweichweg scheitert auch: der Grund des API-Fehlers zählt
        var e2 = Assert.Throws<UpdateError>(() =>
            Updater.CheckRelease("1.0.0", _ => throw new HttpStatusError(500, "x"), _ => throw new IOException("weg")));
        Assert.Equal("GitHub antwortet mit einem Fehler (HTTP 500).", e2.Message);
    }

    [Fact]
    public void Antwort_ohne_objekt_ist_interner_fehler()
    {
        Assert.Throws<InvalidOperationException>(() => Updater.CheckRelease("1.0.0", _ => "[1]"u8.ToArray(), NoResolve));
        var empty = Updater.CheckRelease("1.0.0", _ => "{}"u8.ToArray(), NoResolve);
        Assert.False(empty["newer"]!.GetValue<bool>());
        Assert.False(empty["installable"]!.GetValue<bool>());
        Assert.Equal(Updater.ReleasesUrl, empty["url"]!.GetValue<string>());
    }

    [Fact]
    public void Verstaendliche_fehlergruende()
    {
        Assert.Contains("begrenzt", Updater.Describe(new HttpStatusError(403, "u")));
        Assert.Contains("begrenzt", Updater.Describe(new HttpRequestException("x", null, HttpStatusCode.TooManyRequests)));
        Assert.Contains("HTTP 500", Updater.Describe(new HttpStatusError(500, "u")));
        Assert.Contains("Sicherheitszertifikat", Updater.Describe(new HttpRequestException("SSL",
            new AuthenticationException("The remote certificate is invalid according to the validation procedure"))));
        Assert.Contains("Zeitüberschreitung", Updater.Describe(new TaskCanceledException("timeout")));
        Assert.Contains("Zeitüberschreitung", Updater.Describe(new HttpRequestException("x", new SocketException((int)SocketError.TimedOut))));
        Assert.Contains("nicht gefunden", Updater.Describe(new HttpRequestException("x", new SocketException((int)SocketError.HostNotFound))));
        Assert.Contains("abgelehnt", Updater.Describe(new HttpRequestException("x", new SocketException((int)SocketError.ConnectionRefused))));
        Assert.Equal("eigener Text", Updater.Describe(new UpdateError("eigener Text")));
        Assert.StartsWith("Verbindung zu GitHub fehlgeschlagen (IOException", Updater.Describe(new IOException("x")));
    }

    // ------------------------------------------------------------------ Download
    [Fact]
    public void Download_mit_richtiger_pruefsumme()
    {
        var fetch = FakeRelease();
        var info = Updater.CheckRelease("1.0.0", fetch, NoResolve);
        var path = Updater.DownloadVerified(info, _tmp, fetch);
        Assert.Equal(Exe, File.ReadAllBytes(path));
        Assert.Equal("NovaTally.new.exe", Path.GetFileName(path));
    }

    [Fact]
    public void Falsche_pruefsumme_wird_nicht_installiert()
    {
        var fetch = FakeRelease(sha: new string('0', 64) + "  NovaTally.exe");
        var info = Updater.CheckRelease("1.0.0", fetch, NoResolve);
        var e = Assert.Throws<UpdateError>(() => Updater.DownloadVerified(info, _tmp, fetch));
        Assert.Contains("Prüfsumme", e.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tmp));
    }

    [Fact]
    public void Pruefsumme_gross_geschrieben_zaehlt()
    {
        var fetch = FakeRelease(sha: "SHA256 (NovaTally.exe) = " + Hex(Exe).ToUpperInvariant());
        var info = Updater.CheckRelease("1.0.0", fetch, NoResolve);
        Assert.Equal(Exe, File.ReadAllBytes(Updater.DownloadVerified(info, _tmp, fetch)));
    }

    [Fact]
    public void Unlesbare_oder_fehlende_pruefsumme()
    {
        var fetch = FakeRelease(sha: "kaputt");
        var info = Updater.CheckRelease("1.0.0", fetch, NoResolve);
        Assert.Equal("Die Prüfsummen-Datei im Release ist unlesbar.", Assert.Throws<UpdateError>(() => Updater.DownloadVerified(info, _tmp, fetch)).Message);
        info.Remove("sha_url");
        Assert.Equal("Im Release fehlt die Datei oder ihre Prüfsumme.", Assert.Throws<UpdateError>(() => Updater.DownloadVerified(info, _tmp, fetch)).Message);
        var offline = Updater.CheckRelease("1.0.0", FakeRelease(), NoResolve);
        var e = Assert.Throws<UpdateError>(() => Updater.DownloadVerified(offline, _tmp, _ => throw new HttpStatusError(404, "x")));
        Assert.Equal("Download fehlgeschlagen: GitHub antwortet mit einem Fehler (HTTP 404).", e.Message);
    }

    [Fact]
    public void Installer_herunterladen()
    {
        var log = new List<string>();
        var fetch = FakeRelease(log: log);
        var info = Updater.CheckRelease("1.0.0", fetch, NoResolve);
        var path = Updater.DownloadVerified(info, _tmp, fetch, kind: "setup");
        Assert.Equal("NovaTally-Setup.exe", Path.GetFileName(path));
        Assert.Equal(Setup, File.ReadAllBytes(path));
        Assert.Equal([Updater.LatestApi, Prefix + "NovaTally-Setup.exe.sha256", Prefix + "NovaTally-Setup.exe"], log);  // Prüfsumme zuerst
    }

    // ------------------------------------------------------------------ Modus
    [Fact]
    public void Modus_je_installation()
    {
        Assert.Equal("exe", Updater.SelectMode(true, true, true, false));
        Assert.Equal("setup", Updater.SelectMode(true, true, false, false));
        Assert.Equal("manual", Updater.SelectMode(true, false, true, false));
        Assert.Equal("git", Updater.SelectMode(false, true, true, true));
        Assert.Equal("manual", Updater.SelectMode(false, true, true, false));
        Assert.Equal("setup", Updater.SelectMode(true, true, true, false, onedir: true));
        Assert.Equal("manual", Updater.SelectMode(true, false, true, false, onedir: true));
        Assert.Equal("setup", Updater.SelectMode(true, true, true, false, onedir: false, installed: true));
        Assert.Equal("git", Updater.SelectMode(false, true, true, true, onedir: false, installed: true));
        // NovaTally 2.0 ist immer ein Programmordner
        Assert.Equal(OperatingSystem.IsWindows() ? "setup" : "manual", Updater.Mode());
    }

    [Fact]
    public void Pruefen_je_modus()
    {
        var fetch = FakeRelease();
        Assert.False(Updater.Check("1.0.0", "manual", fetch, NoResolve)["installable"]!.GetValue<bool>());
        var setup = Updater.Check("1.0.0", "setup", fetch, NoResolve);
        Assert.Equal(("setup", true), (setup["mode"]!.GetValue<string>(), setup["installable"]!.GetValue<bool>()));
        Assert.True(Updater.Check("1.0.0", "exe", fetch, NoResolve)["installable"]!.GetValue<bool>());
        // Release ohne Installer: per Installer nicht installierbar
        var noSetup = Updater.Check("1.0.0", "setup", url => url == Updater.LatestApi
            ? """{"tag_name": "v2", "assets": [{"name": "NovaTally.exe", "browser_download_url": "https://github.com/MrZylinder-code/NovaTally/releases/download/v2/NovaTally.exe"}]}"""u8.ToArray()
            : throw new IOException(), NoResolve);
        Assert.False(noSetup["installable"]!.GetValue<bool>());
    }

    [Fact]
    public void Installer_aufruf()
    {
        var args = Updater.SetupArgs(true, true).Split(' ');
        foreach (var flag in new[] { "/SILENT", "/NORESTART", "/STARTAPP=1", "/MERGETASKS=\"autostart\"" })
            Assert.Contains(flag, args);
        Assert.DoesNotContain("/SUPPRESSMSGBOXES", args);  // Fehler beim Update soll der Nutzer sehen
        Assert.DoesNotContain("/VERYSILENT", args);
        Assert.Contains("/MERGETASKS=\"!autostart\"", Updater.SetupArgs(true, false));
        Assert.Equal("", Updater.SetupArgs(false, true));  // nicht installiert: mit Assistent
    }

    [Fact]
    public void Installieren_folgt_mit_der_windows_app()
    {
        var svc = new ReleaseUpdateService(FakeRelease(), NoResolve, "setup");
        var info = svc.Check();
        Assert.Equal(AppInfo.Version, info["current"]!.GetValue<string>());
        Assert.Contains("nicht möglich", Assert.Throws<UpdateError>(() => svc.Install(info)).Message);
    }

    [Fact]
    public void Alte_update_reste_wegraeumen()
    {
        string alt = Path.Combine(_tmp, "novatally-update-alt"), neu = Path.Combine(_tmp, "novatally-update-neu"),
               fremd = Path.Combine(_tmp, "anderes");
        foreach (var d in new[] { alt, neu, fremd })
        {
            Directory.CreateDirectory(d);
            File.WriteAllBytes(Path.Combine(d, "NovaTally-Setup.exe"), [1]);
        }
        File.WriteAllBytes(Path.Combine(_tmp, "novatally-update-datei"), [1]);  // Datei, kein Ordner
        Directory.SetLastWriteTimeUtc(alt, DateTime.UtcNow.AddDays(-3));
        File.SetLastWriteTimeUtc(Path.Combine(_tmp, "novatally-update-datei"), DateTime.UtcNow.AddDays(-3));
        Assert.Equal(1, Updater.CleanupTemp(tempDir: _tmp));
        Assert.False(Directory.Exists(alt));
        Assert.True(Directory.Exists(neu));    // frisch – könnte gerade laufen
        Assert.True(Directory.Exists(fremd));  // nicht von NovaTally
        Assert.True(File.Exists(Path.Combine(_tmp, "novatally-update-datei")));
        Assert.Equal(0, Updater.CleanupTemp(tempDir: Path.Combine(_tmp, "fehlt")));
    }

    // ------------------------------------------------------------------ HTTP (lokal, ohne Internet)
    [Fact]
    public async Task Http_holen_und_weiterleitung_folgen()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serve = Task.Run(() =>
        {
            for (int i = 0; i < 4; i++)  // Weiterleitung (2 Abrufe), Datei, 404
            {
                using var client = listener.AcceptTcpClient();
                using var stream = client.GetStream();
                var reader = new StreamReader(stream, Encoding.ASCII);
                var first = reader.ReadLine() ?? "";
                while (!string.IsNullOrEmpty(reader.ReadLine()))
                {
                }
                var path = first.Split(' ')[1];
                var resp = path switch
                {
                    "/latest" => $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{port}/tag/v9.9.9\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
                    "/tag/v9.9.9" => "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
                    "/datei" => "HTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: close\r\n\r\nhallo",
                    _ => "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
                };
                stream.Write(Encoding.ASCII.GetBytes(resp));
            }
        });
        Assert.Equal($"http://127.0.0.1:{port}/tag/v9.9.9", Updater.HttpResolve($"http://127.0.0.1:{port}/latest"));
        Assert.Equal("hallo"u8.ToArray(), Updater.HttpFetch($"http://127.0.0.1:{port}/datei"));
        Assert.Equal(404, Assert.Throws<HttpStatusError>(() => Updater.HttpFetch($"http://127.0.0.1:{port}/x")).Code);
        await serve.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Haengender_download_bricht_ab()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var release = new ManualResetEventSlim(false);
        var serve = Task.Run(() =>
        {
            using var client = listener.AcceptTcpClient();
            using var stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.ASCII);
            while (!string.IsNullOrEmpty(reader.ReadLine()))
            {
            }
            // Kopfzeilen und ein Stück Inhalt kommen an, dann steht die Verbindung, ohne zu schließen
            stream.Write(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 1000\r\nConnection: close\r\n\r\nabc"));
            stream.Flush();
            release.Wait(TimeSpan.FromSeconds(30));
        });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var e = Assert.Throws<TimeoutException>(() => Updater.HttpFetch($"http://127.0.0.1:{port}/setup", TimeSpan.FromMilliseconds(300)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"Abbruch erst nach {sw.Elapsed}");
        Assert.Equal("Zeitüberschreitung bei der Verbindung zu GitHub.", Updater.Describe(e));
        release.Set();
        await serve.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
