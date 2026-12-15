using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Data;
using NovaTally.Core.Library;
using NovaTally.Server;

namespace NovaTally.Tests;

/// <summary>Ein echter Server auf einem freien Port mit Demo-Daten (feste Uhrzeit, Zeitzone Berlin) – wie
/// <c>ApiTest.setUpClass</c> in den Python-Tests.</summary>
public sealed class ServerFixture : IDisposable
{
    public static readonly double Now = T.Ts(2026, 12, 2, 12, 0);

    public ServerFixture() : this(demo: false)
    {
    }

    public ServerFixture(bool demo, bool fill = true, string? token = null)
    {
        Temp = new TempDb("api.db");
        Db.Clock = () => Now;
        if (fill)
        {
            Demo.Fill(Db, Now, tz: T.Berlin);
            Demo.StartRunning(Db, Now);
        }
        Ctx = new ServerContext(Db, Temp.Dir, demo)
        {
            TrackerNote = "Test",
            Tz = T.Berlin,
            Library = new GameLibrary(false, null, env: _ => null),
            Updates = new FakeUpdates(),
            Token = token,
        };
        Server = NovaTallyServer.Start(Ctx, 0);
        Client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri(Server.Url),
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    public TempDb Temp { get; }
    public Database Db => Temp.Db;
    public ServerContext Ctx { get; }
    public NovaTallyServer Server { get; }
    public HttpClient Client { get; }
    public int Port => Server.Port;

    public sealed record Response(HttpStatusCode Status, byte[] Body, HttpResponseMessage Message)
    {
        public JsonNode? Json => JsonNode.Parse(Body);
        public string Text => Encoding.UTF8.GetString(Body);
        /// <summary>Header so, wie er gesendet wurde (ohne Umformung durch HttpClient).</summary>
        public string? Header(string name) =>
            Message.Headers.NonValidated.TryGetValues(name, out var v) || Message.Content.Headers.NonValidated.TryGetValues(name, out v)
                ? string.Join(",", v) : null;
    }

    /// <summary>Anfrage wie <c>req()</c> in den Python-Tests: mit <c>X-NovaTally: 1</c>, Body als JSON.</summary>
    public Response Req(string path, object? body = null, IDictionary<string, string>? headers = null, bool api = true,
                        string? method = null, byte[]? raw = null)
    {
        var m = new HttpRequestMessage(new HttpMethod(method ?? (body is null && raw is null ? "GET" : "POST")), path);
        if (api)
            m.Headers.TryAddWithoutValidation("X-NovaTally", "1");
        foreach (var (k, v) in headers ?? new Dictionary<string, string>())
        {
            if (k == "Host")
                m.Headers.Host = v;
            else
                m.Headers.TryAddWithoutValidation(k, v);
        }
        if (raw is not null)
            m.Content = new ByteArrayContent(raw);
        else if (body is not null)
            m.Content = new StringContent(body is string s ? s : System.Text.Json.JsonSerializer.Serialize(body), Encoding.UTF8,
                                          "application/json");
        var resp = Client.Send(m);
        var bytes = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        return new Response(resp.StatusCode, bytes, resp);
    }

    public void Dispose()
    {
        Client.Dispose();
        Server.Dispose();
        Temp.Dispose();
    }
}

/// <summary>Update-Prüfung ohne Netz.</summary>
public sealed class FakeUpdates : IUpdateService
{
    public Func<JsonObject> OnCheck { get; set; } = () => throw new UpdateError("kein Netz im Test");
    public Func<JsonObject, IReadOnlyList<string>?> OnInstall { get; set; } = _ => throw new UpdateError("nicht im Test");

    public string Mode() => "manual";

    public JsonObject Check() => OnCheck();

    public IReadOnlyList<string>? Install(JsonObject info) => OnInstall(info);
}
