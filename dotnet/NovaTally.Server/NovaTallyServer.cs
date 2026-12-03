using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using NovaTally.Core;

namespace NovaTally.Server;

/// <summary>Der lokale Server: Kestrel nur auf 127.0.0.1, Web-Oberfläche + JSON-API wie <c>novatally/server.py</c>.
/// Ein belegter Port ist zugleich die Einzelinstanz-Sperre (Windows: Kestrel belegt den Port exklusiv).</summary>
public sealed class NovaTallyServer : IAsyncDisposable, IDisposable
{
    private readonly WebApplication _app;

    private NovaTallyServer(WebApplication app, int port)
    {
        _app = app;
        Port = port;
    }

    public int Port { get; }

    public string Url => $"http://127.0.0.1:{Port}/";

    /// <summary>Server starten. Wirft <see cref="IOException"/>, wenn der Port belegt ist. Port 0: ein freier Port
    /// (für Tests); die Host-Prüfung gilt dann für den tatsächlich belegten.</summary>
    public static NovaTallyServer Start(ServerContext ctx, int port)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(NovaTallyServer).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.WebHost.UseKestrelCore();
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.AddServerHeader = false;
            o.Listen(IPAddress.Loopback, port);
            o.Limits.MaxRequestBodySize = Art.MaxUpload + 1024 * 1024;
        });
        var app = builder.Build();
        Handler? handler = port == 0 ? null : new Handler(ctx, port);
        app.Run(http => handler!.HandleAsync(http));
        try
        {
            app.StartAsync().GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is not IOException)
        {
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw new IOException($"Port {port} konnte nicht belegt werden: {e.Message}", e);
        }
        catch (IOException)
        {
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }
        int actual = port;
        if (port == 0)
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            actual = new Uri(address).Port;
            handler = new Handler(ctx, actual);
        }
        return new NovaTallyServer(app, actual);
    }

    /// <summary>Beenden und den Port sofort freigeben (wichtig für den Neustart nach einem Update).</summary>
    public void Stop()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        _app.StopAsync(cts.Token).GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await _app.StopAsync(cts.Token);
        }
        catch (ObjectDisposedException)
        {
        }
        await _app.DisposeAsync();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
