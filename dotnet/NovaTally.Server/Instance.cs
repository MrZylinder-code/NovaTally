using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Data;
using NovaTally.Core.Library;

namespace NovaTally.Server;

/// <summary>Port und Zugriffsschlüssel der laufenden Instanz. Steht als <see cref="Instance.InfoFile"/> im
/// Datenordner – den liest nur der eigene Windows-Benutzer.</summary>
public sealed record InstanceInfo(int Port, string Token);

/// <summary>Was auf einem Port antwortet: NovaTally? Und eine Version, die ihre API schützt (ab 2.3.2)?</summary>
public readonly record struct PortProbe(bool NovaTally, bool Auth);

/// <summary>Einzelinstanz und Start wie in <c>novatally/app.py</c>: Fenster der laufenden Instanz zeigen, sie beenden,
/// Datenbank beim Start vorbereiten.
///
/// Ab 2.3.2 gehört eine Instanz zu einem Datenordner, also zu einem Windows-Benutzer: Die Sperrdatei dort verhindert
/// den zweiten Start, der Port ist nur noch die Adresse. Loopback teilen sich alle angemeldeten Benutzer – deshalb
/// weicht eine zweite Person auf den nächsten Port aus, und die API verlangt den Schlüssel aus dem Datenordner.</summary>
public static class Instance
{
    public const string InfoFile = "instance.json";
    public const string TokenFile = "access.key";
    public const string LockFile = "novatally.lock";
    public const string TokenHeader = "X-NovaTally-Token";

    public static string UrlFor(int port) => $"http://127.0.0.1:{port}/";

    /// <summary>Adresse zum Öffnen der Oberfläche: Der Server tauscht den Schlüssel gegen ein Cookie und leitet auf
    /// die Seite ohne Schlüssel weiter.</summary>
    public static string EntryUrl(int port, string? token) => token is null ? UrlFor(port) : UrlFor(port) + "?t=" + token;

    public static string CookieName(int port) => "nt" + port;

    public static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>Der Zugriffsschlüssel dieses Datenordners. Er bleibt über Neustarts gleich, damit ein noch offenes
    /// Browserfenster nach einem Update weiter funktioniert; wer den Datenordner lesen kann, hat ohnehin alle Daten.</summary>
    public static string LoadOrCreateToken(string folder)
    {
        var path = Path.Combine(folder, TokenFile);
        try
        {
            var stored = File.ReadAllText(path).Trim();
            if (stored.Length == 64 && stored.All(Uri.IsHexDigit))
                return stored;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        var token = NewToken();
        WritePrivate(path, token);
        return token;
    }

    private static void WritePrivate(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        if (!OperatingSystem.IsWindows())  // unter Windows schützt der Benutzerordner; anderswo die Dateirechte
            File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Sperre für diesen Datenordner. null: Eine andere Instanz hält sie – NovaTally läuft für diesen
    /// Benutzer schon. Die Sperre gilt, bis der Stream geschlossen wird (auch wenn der Prozess abstürzt).</summary>
    public static FileStream? TryLock(string folder)
    {
        try
        {
            return new FileStream(Path.Combine(folder, LockFile), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    public static void WriteInfo(string folder, InstanceInfo info)
    {
        WritePrivate(Path.Combine(folder, InfoFile), new JsonObject { ["port"] = info.Port, ["token"] = info.Token }.ToJsonString());
    }

    /// <summary>Angaben der laufenden Instanz – null, wenn es keine (lesbaren) gibt.</summary>
    public static InstanceInfo? ReadInfo(string folder)
    {
        try
        {
            var data = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, InfoFile)));
            return data?["port"]?.GetValue<int>() is int port && data["token"]?.GetValue<string>() is { Length: > 0 } token
                ? new InstanceInfo(port, token) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static void DeleteInfo(string folder)
    {
        try
        {
            File.Delete(Path.Combine(folder, InfoFile));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static HttpRequestMessage ApiRequest(int port, string path, bool post, string? token = null)
    {
        var req = new HttpRequestMessage(post ? HttpMethod.Post : HttpMethod.Get, UrlFor(port) + path);
        req.Headers.Add("X-NovaTally", "1");
        if (token is not null)
            req.Headers.Add(TokenHeader, token);
        if (post)
            req.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
        return req;
    }

    private static HttpClient Client(double timeout) =>
        new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(timeout) };

    /// <summary>Antwortet auf dem Port eine laufende NovaTally-Instanz?</summary>
    public static bool Ping(int port, double timeout = 2.0) => Probe(port, timeout).NovaTally;

    /// <summary>Wer antwortet auf dem Port? Der Ping braucht keinen Schlüssel.</summary>
    public static PortProbe Probe(int port, double timeout = 2.0)
    {
        try
        {
            using var client = Client(timeout);
            using var resp = client.Send(ApiRequest(port, "api/ping", false));
            var data = JsonNode.Parse(resp.Content.ReadAsStream());
            return data?["app"]?.GetValue<string>() == Config.AppName
                ? new PortProbe(true, data["auth"] is JsonValue v && v.TryGetValue<bool>(out var auth) && auth)
                : default;
        }
        catch (Exception)
        {
            return default;
        }
    }

    public static bool PortInUse(int port)
    {
        try
        {
            using var s = new TcpClient();
            return s.ConnectAsync("127.0.0.1", port).Wait(500) && s.Connected;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Bittet eine laufende Instanz, ihr Fenster zu zeigen. True bei Erfolg.</summary>
    public static bool RequestShow(int port, string? token = null, double timeout = 3.0)
    {
        try
        {
            using var client = Client(timeout);
            using var resp = client.Send(ApiRequest(port, "api/window/show", true, token));
            return (int)resp.StatusCode == 200;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Bittet eine laufende Instanz, sich sauber zu beenden, und wartet, bis der Port frei ist.</summary>
    public static bool RequestQuitRunning(int port, string? token = null, double wait = 20.0)
    {
        try
        {
            using var client = Client(3);
            using var resp = client.Send(ApiRequest(port, "api/quit", true, token));
            if ((int)resp.StatusCode == 403)
                return false;  // dort läuft die Instanz eines anderen Benutzers – auf deren Ende ist nicht zu warten
        }
        catch (Exception)
        {
            return false;  // läuft nicht (oder antwortet nicht)
        }
        var deadline = DateTime.UtcNow.AddSeconds(wait);
        while (DateTime.UtcNow < deadline)
        {
            if (!PortInUse(port))
                return true;
            Thread.Sleep(300);
        }
        return false;
    }

    /// <summary>Datenbank beim Start vorbereiten wie <c>app.main</c>: Demo-Daten bzw. Nicht-Spiele ausschließen,
    /// Programm-Vorgaben anwenden, offene Sitzungen vom letzten Lauf schließen. Gibt Meldungen fürs Protokoll zurück.</summary>
    public static List<string> PrepareDatabase(Database db, bool demo, double? now = null)
    {
        var log = new List<string>();
        if (demo)
        {
            Demo.Fill(db, now);
            Demo.StartRunning(db, now);
        }
        else
        {
            var excluded = db.AutoExclude(GameLibrary.SteamExcludedAppids.Select(a => "steam:" + a));
            if (excluded.Count > 0)
                log.Add("Keine Spiele, automatisch ausgeschlossen: " + string.Join(", ", excluded));
            foreach (var name in db.ApplyOnlyExeDefaults())
                log.Add($"{name}: zählt ab jetzt nur das eigentliche Spiel (Vorgabe)");
            int closed = db.CloseStaleSessions();
            if (closed > 0)
                log.Add($"{closed} offene Sitzung(en) vom letzten Lauf beim letzten Heartbeat beendet");
        }
        return log;
    }
}
