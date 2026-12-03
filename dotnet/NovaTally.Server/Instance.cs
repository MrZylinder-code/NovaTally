using System.Net.Sockets;
using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Data;
using NovaTally.Core.Library;

namespace NovaTally.Server;

/// <summary>Einzelinstanz und Start wie in <c>novatally/app.py</c>: läuft schon ein NovaTally auf dem Port?
/// Fenster der laufenden Instanz zeigen, sie beenden, Datenbank beim Start vorbereiten.</summary>
public static class Instance
{
    public static string UrlFor(int port) => $"http://127.0.0.1:{port}/";

    private static HttpRequestMessage ApiRequest(int port, string path, bool post)
    {
        var req = new HttpRequestMessage(post ? HttpMethod.Post : HttpMethod.Get, UrlFor(port) + path);
        req.Headers.Add("X-NovaTally", "1");
        if (post)
            req.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
        return req;
    }

    private static HttpClient Client(double timeout) =>
        new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(timeout) };

    /// <summary>Antwortet auf dem Port eine laufende NovaTally-Instanz?</summary>
    public static bool Ping(int port, double timeout = 2.0)
    {
        try
        {
            using var client = Client(timeout);
            using var resp = client.Send(ApiRequest(port, "api/ping", false));
            var data = JsonNode.Parse(resp.Content.ReadAsStream());
            return data?["app"]?.GetValue<string>() == Config.AppName;
        }
        catch (Exception)
        {
            return false;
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
    public static bool RequestShow(int port, double timeout = 3.0)
    {
        try
        {
            using var client = Client(timeout);
            using var resp = client.Send(ApiRequest(port, "api/window/show", true));
            return (int)resp.StatusCode == 200;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Bittet eine laufende Instanz, sich sauber zu beenden, und wartet, bis der Port frei ist.</summary>
    public static bool RequestQuitRunning(int port, double wait = 20.0)
    {
        try
        {
            using var client = Client(3);
            using var resp = client.Send(ApiRequest(port, "api/quit", true));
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
