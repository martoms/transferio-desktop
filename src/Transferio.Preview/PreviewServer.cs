using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Transferio.Preview;

/// <summary>A read-only, same-PC preview. This is not the phone pairing transport.</summary>
public sealed class PreviewServer : IAsyncDisposable
{
    private readonly WebApplication app;
    public Uri Address { get; }

    private PreviewServer(WebApplication app, Uri address) => (this.app, Address) = (app, address);

    private static byte[] Asset(string name)
    {
        using var input = typeof(PreviewServer).Assembly.GetManifestResourceStream("Transferio.Preview." + name)
            ?? throw new InvalidOperationException("A bundled preview resource is missing.");
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    public static async Task<PreviewServer> StartAsync(CancellationToken cancellationToken = default)
    {
        var html = Asset("index.html");
        var css = Asset("site.css");
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(), ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = "Production"
        });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            // No machine configuration, suggested URLs or launch settings may add listeners.
            options.Configure(new ConfigurationBuilder().Build());
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 0;
            options.Limits.MaxConcurrentConnections = 16;
            options.Listen(IPAddress.Loopback, 0, listener => listener.Protocols = HttpProtocols.Http1);
        });
        var app = builder.Build();
        app.Run(async context =>
        {
            var request = context.Request;
            var response = context.Response;
            response.Headers["Cache-Control"] = "no-store";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.Headers["Content-Security-Policy"] =
                "default-src 'none'; style-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
            if (context.Connection.RemoteIpAddress is not { } peer || !IPAddress.IsLoopback(peer)
                || request.Host.Host != "127.0.0.1" || request.Host.Port != context.Connection.LocalPort)
            {
                response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
            {
                response.Headers["Allow"] = "GET, HEAD";
                response.StatusCode = StatusCodes.Status405MethodNotAllowed;
                return;
            }
            var resource = request.Path.Value switch
            {
                "/" => (Body: html, Type: "text/html; charset=utf-8"),
                "/site.css" => (Body: css, Type: "text/css; charset=utf-8"),
                _ => (Body: (byte[]?)null, Type: "")
            };
            if (resource.Body is null)
            {
                response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            response.ContentType = resource.Type;
            response.ContentLength = resource.Body.Length;
            if (HttpMethods.IsGet(request.Method))
                await response.Body.WriteAsync(resource.Body, context.RequestAborted);
        });
        try
        {
            await app.StartAsync(cancellationToken);
            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
            var raw = addresses?.Addresses.SingleOrDefault();
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var address) ||
                address.Scheme != "http" || address.Host != "127.0.0.1" || address.Port <= 0)
                throw new InvalidOperationException("The preview did not bind exclusively to loopback.");
            return new PreviewServer(app, address);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await app.StopAsync(deadline.Token); }
        finally { await app.DisposeAsync(); }
    }
}