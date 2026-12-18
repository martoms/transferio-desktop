using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Transferio.Pairing.Transfers;

namespace Transferio.Pairing;

public sealed class PairingServer : IAsyncDisposable
{
    public const int Port = 45173;
    private const string CookieName = "__Host-transferio-session";
    private readonly PairingSession session;
    private readonly WebApplication app;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task monitor;
    private int disposed, hostReleased;
    public Uri InviteUri { get; }
    public Uri InvitationAddress { get; }
    public FileTransferStore Transfers { get; }

    private PairingServer(WebApplication app, PairingSession session, Uri address, Func<CancellationToken, Task<bool>> allowed,
        TimeProvider clock, DateTimeOffset certificateExpiresAt, FileTransferStore transfers)
    {
        this.app = app;
        this.session = session;
        Transfers = transfers;
        InvitationAddress = address;
        InviteUri = new UriBuilder(address) { Fragment = "invite=" + session.InviteToken }.Uri;
        monitor = Monitor(allowed, clock, certificateExpiresAt);
    }

    public PairingSnapshot GetSnapshot() => session.DesktopSnapshot();
    public DateTimeOffset? GetInviteExpiresAt() => session.GetInviteExpiresAt();
    public bool ExtendInvite() => session.ExtendInvite();
    public ManualInvitationStatus GetManualInvite() => session.GetManualInvite();
    public ManualInvitationStatus EnableManualInvite() => session.EnableManualInvite();
    public bool DisableManualInvite() => session.DisableManualInvite();
    public bool ConfirmDesktop(string code) => session.ConfirmDesktop(code);
    public bool SendFromDesktop(string text) => session.SendFromDesktop(text);
    public bool AcknowledgeDesktopMessages(IReadOnlyList<Guid> ids) => session.AcknowledgeFromDesktop(ids);

    public static Task<PairingServer> StartAsync(IPAddress bindAddress, X509Certificate2 serverCertificate,
        Func<CancellationToken, Task<bool>> networkAllowed, CancellationToken cancellationToken = default,
        Func<IPAddress, bool>? allowedPeer = null)
    {
        if (!IsPrivate(bindAddress)) throw new ArgumentException("Select a private IPv4 address.", nameof(bindAddress));
        var adapter = SelectSubnet(bindAddress);
        bool IsAllowedPeer(IPAddress peer) => adapter(peer) && (allowedPeer?.Invoke(peer) ?? true);
        return StartCore(bindAddress, Port, serverCertificate, networkAllowed, IsAllowedPeer, TimeProvider.System, cancellationToken);
    }

    internal static Task<PairingServer> StartTestAsync(X509Certificate2 certificate, Func<CancellationToken, Task<bool>> allowed,
        TimeProvider clock, CancellationToken cancellationToken = default) =>
        StartCore(IPAddress.Loopback, 0, certificate, allowed, IPAddress.IsLoopback, clock, cancellationToken);

    private static bool IsPrivate(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) || (bytes[0] == 192 && bytes[1] == 168);
    }

    private static Func<IPAddress, bool> SelectSubnet(IPAddress bindAddress)
    {
        var info = NetworkInterface.GetAllNetworkInterfaces().Where(x => x.OperationalStatus == OperationalStatus.Up)
            .SelectMany(x => x.GetIPProperties().UnicastAddresses)
            .SingleOrDefault(x => x.Address.Equals(bindAddress));
        var mask = info?.IPv4Mask?.GetAddressBytes() ?? throw new InvalidOperationException("Selected address is not on an active adapter.");
        var local = bindAddress.GetAddressBytes();
        var network = local.Select((b, i) => (byte)(b & mask[i])).ToArray();
        var broadcast = network.Select((b, i) => (byte)(b | (~mask[i] & 255))).ToArray();
        return peer =>
        {
            if (!IsPrivate(peer) || peer.Equals(bindAddress)) return false;
            var remote = peer.GetAddressBytes();
            return !remote.SequenceEqual(network) && !remote.SequenceEqual(broadcast)
                && remote.Select((b, i) => (b & mask[i]) == network[i]).All(x => x);
        };
    }

    private static async Task<bool> IsAllowed(Func<CancellationToken, Task<bool>> allowed, CancellationToken token, int timeoutSeconds = 1)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            return await allowed(deadline.Token).WaitAsync(deadline.Token);
        }
        catch (Exception) { return false; }
    }

    private static void VerifyCertificate(X509Certificate2 certificate, IPAddress ip, DateTimeOffset now)
    {
        var san = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().SingleOrDefault();
        var eku = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().SingleOrDefault();
        var isCa = certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(x => x.CertificateAuthority);
        if (!certificate.HasPrivateKey || isCa || now < certificate.NotBefore.ToUniversalTime()
            || now >= certificate.NotAfter.ToUniversalTime() || san?.EnumerateIPAddresses().Any(address => ip.Equals(address)) != true
            || eku?.EnhancedKeyUsages.OfType<Oid>().Any(oid => oid.Value == "1.3.6.1.5.5.7.3.1") != true)
            throw new ArgumentException("Select a current TLS server certificate with its private key and an exact IP SAN.", nameof(certificate));
    }

    private static async Task<PairingServer> StartCore(IPAddress ip, int port, X509Certificate2 certificate,
        Func<CancellationToken, Task<bool>> allowed, Func<IPAddress, bool> allowPeer, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        VerifyCertificate(certificate, ip, clock.GetUtcNow());
        if (!await IsAllowed(allowed, cancellationToken, timeoutSeconds: 3))
            throw new InvalidOperationException("The selected private network is unavailable.");
        var certificateExpiresAt = new DateTimeOffset(certificate.NotAfter.ToUniversalTime());
        var session = new PairingSession(clock, certificateExpiresAt);
        var transfers = new FileTransferStore(() => session.DesktopSnapshot().Phase == "Ready");
        var assets = new Dictionary<string, (byte[], string)>(StringComparer.Ordinal)
        {
            ["/"] = (Asset("index.html"), "text/html; charset=utf-8"),
            ["/site.css"] = (Asset("site.css"), "text/css; charset=utf-8"),
            ["/app.js"] = (Asset("app.js"), "text/javascript; charset=utf-8"),
        };
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [], ContentRootPath = AppContext.BaseDirectory, EnvironmentName = "Production"
        });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Configure(new ConfigurationBuilder().Build());
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 2048;
            options.Limits.MaxConcurrentConnections = 24;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
            options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(15);
            options.Listen(ip, port, endpoint =>
            {
                endpoint.Protocols = HttpProtocols.Http1;
                endpoint.UseHttps(https =>
                {
                    https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
                    https.HandshakeTimeout = TimeSpan.FromSeconds(5);
                    https.ServerCertificate = certificate;
                });
            });
        });
        var app = builder.Build();
        app.Lifetime.ApplicationStopping.Register(session.Stop);
        var requests = Limit(75, TimeSpan.FromSeconds(5));
        var claims = Limit(12, TimeSpan.FromMinutes(1));
        app.Lifetime.ApplicationStopped.Register(() => { requests.Dispose(); claims.Dispose(); });
        app.Run(async ctx =>
        {
            var req = ctx.Request;
            var resp = ctx.Response;
            string host = ip + ":" + ctx.Connection.LocalPort;
            var origin = "https://" + host;
            resp.Headers["Cache-Control"] = "no-store";
            resp.Headers["X-Content-Type-Options"] = "nosniff";
            resp.Headers["Referrer-Policy"] = "no-referrer";
            resp.Headers["Content-Security-Policy"] =
                "default-src 'none'; style-src 'self'; script-src 'self'; connect-src 'self'; img-src blob:; media-src blob:; frame-src blob:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
            if (!req.IsHttps || req.Host.Value != host || ctx.Connection.RemoteIpAddress is not { } remote || !allowPeer(remote))
            {
                resp.StatusCode = 403;
                return;
            }
            using var lease = requests.AttemptAcquire();
            if (!lease.IsAcquired) { resp.StatusCode = 429; return; }
            if (clock.GetUtcNow() >= certificateExpiresAt || !await IsAllowed(allowed, app.Lifetime.ApplicationStopping)
                || clock.GetUtcNow() >= certificateExpiresAt)
            {
                session.Stop();
                resp.StatusCode = 503;
                resp.OnCompleted(() => { app.Lifetime.StopApplication(); return Task.CompletedTask; });
                return;
            }

            if (HttpMethods.IsGet(req.Method) && req.Path.Value is { } path && assets.TryGetValue(path, out var asset))
            {
                resp.ContentType = asset.Item2;
                await resp.Body.WriteAsync(asset.Item1, ctx.RequestAborted);
                return;
            }
            var credential = req.Cookies[CookieName];
            if (req.Path.StartsWithSegments("/api/files"))
            {
                await FileTransport.HandleAsync(ctx, origin, transfers, session.PhoneSnapshot(credential)?.Phase == "Ready",
                    () => { session.KeepActive(credential); });
                return;
            }
            if (HttpMethods.IsGet(req.Method) && req.Path == "/api/draft-key")
            {
                var draftHeader = req.Headers["X-Transferio"];
                if (draftHeader.Count != 1 || draftHeader[0] != "1") { resp.StatusCode = 403; return; }
                var key = session.BrowserDraftKey(credential);
                if (key is null) resp.StatusCode = 401;
                else await resp.WriteAsJsonAsync(new { key }, ctx.RequestAborted);
                return;
            }
            if (HttpMethods.IsGet(req.Method) && req.Path == "/api/state")
            {
                var snapshot = session.PhoneSnapshot(credential);
                if (snapshot is null) resp.StatusCode = 401;
                else await resp.WriteAsJsonAsync(snapshot, ctx.RequestAborted);
                return;
            }
            if (!HttpMethods.IsPost(req.Method) ||
                (req.Path != "/api/claim" && req.Path != "/api/confirm" && req.Path != "/api/send"
                && req.Path != "/api/messages/ack" && req.Path != "/api/disconnect" && req.Path != "/api/claim-manual"))
            {
                resp.StatusCode = 404;
                return;
            }
            if (req.Headers.Origin.Count != 1 || req.Headers.Origin[0] != origin ||
                req.Headers["X-Transferio"].ToString() != "1" || !req.HasJsonContentType())
            {
                resp.StatusCode = 403;
                return;
            }
            if (req.Path == "/api/claim" || req.Path == "/api/claim-manual")
            {
                string? cookie;
                if (req.Path == "/api/claim-manual")
                {
                    var input = await Read<ManualClaim>(ctx);
                    cookie = session.ClaimManual(input?.Code);
                }
                else
                {
                    using var attempt = claims.AttemptAcquire();
                    if (!attempt.IsAcquired) { resp.StatusCode = 429; return; }
                    var input = await Read<Claim>(ctx);
                    cookie = session.Claim(input?.Token);
                }
                if (cookie is null) { resp.StatusCode = 403; return; }
                resp.Cookies.Append(CookieName, cookie, new CookieOptions
                {
                    Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/"
                });
                resp.StatusCode = 204;
                return;
            }
            if (session.PhoneSnapshot(credential) is null) { resp.StatusCode = 401; return; }
            bool accepted;
            if (req.Path == "/api/disconnect")
            {
                accepted = session.DisconnectPhone(credential);
                if (accepted) resp.OnCompleted(() => { app.Lifetime.StopApplication(); return Task.CompletedTask; });
            }
            else if (req.Path == "/api/messages/ack")
            {
                if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bounded)
                    bounded.MaxRequestBodySize = 8 * 1024;
                var input = await Read<MessageAck>(ctx);
                accepted = input?.Ids is { Length: > 0 and <= 128 } ids && session.AcknowledgeFromPhone(credential, ids);
            }
            else if (req.Path == "/api/confirm")
            {
                var input = await Read<Confirm>(ctx);
                accepted = session.ConfirmPhone(credential, input?.Code);
            }
            else
            {
                if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bounded)
                    bounded.MaxRequestBodySize = 64 * 1024;
                var input = await Read<Send>(ctx);
                accepted = input is not null && session.SendFromPhone(credential, input.Id, input.Text);
            }
            resp.StatusCode = accepted ? 204 : 409;
        });
        try
        {
            await app.StartAsync(cancellationToken);
            var feature = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
            var address = new Uri(feature?.Addresses.Single() ?? throw new InvalidOperationException("No listener bound."));
            if (address.Scheme != "https" || address.Host != ip.ToString() || address.Port <= 0 ||
                (port != 0 && address.Port != port)) throw new InvalidOperationException("Unexpected listener.");
            return new PairingServer(app, session, address, allowed, clock, certificateExpiresAt, transfers);
        }
        catch
        {
            requests.Dispose();
            claims.Dispose();
            await app.DisposeAsync();
            throw;
        }
    }

    private async Task Monitor(Func<CancellationToken, Task<bool>> allowed, TimeProvider clock,
        DateTimeOffset certificateExpiresAt)
    {
        var interval = TimeSpan.FromSeconds(2);
        var until = lifetime.Token;
        try
        {
            while (!until.IsCancellationRequested)
            {
                var remaining = certificateExpiresAt - clock.GetUtcNow();
                if (remaining <= TimeSpan.Zero || app.Lifetime.ApplicationStopping.IsCancellationRequested ||
                    session.DesktopSnapshot().Phase is "Expired" or "Stopped") return;
                await Task.Delay(remaining < interval ? remaining : interval, until);
                remaining = certificateExpiresAt - clock.GetUtcNow();
                if (remaining <= TimeSpan.Zero || app.Lifetime.ApplicationStopping.IsCancellationRequested) return;
                using var policyDeadline = CancellationTokenSource.CreateLinkedTokenSource(until);
                policyDeadline.CancelAfter(remaining < interval ? remaining : interval);
                if (!await IsAllowed(allowed, policyDeadline.Token)) return;
            }
        }
        catch (OperationCanceledException) when (until.IsCancellationRequested) { }
        finally
        {
            if (!until.IsCancellationRequested)
            {
                session.Stop();
                await ReleaseHostAsync();
            }
        }
    }

    private static FixedWindowRateLimiter Limit(int permits, TimeSpan window) => new(
        new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = window, AutoReplenishment = true, QueueLimit = 0 });

    private static async Task<T?> Read<T>(HttpContext ctx)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try { return await ctx.Request.ReadFromJsonAsync<T>(timeout.Token); }
        catch (JsonException) { return default; }
        catch (OperationCanceledException) { return default; }
    }

    private static byte[] Asset(string name)
    {
        using var stream = typeof(PairingServer).Assembly.GetManifestResourceStream("Transferio.Pairing." + name)
            ?? throw new InvalidOperationException("Missing bundled pairing asset.");
        using var result = new MemoryStream();
        stream.CopyTo(result);
        return result.ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        session.Stop();
        lifetime.Cancel();
        try { await monitor; }
        finally
        {
            try { await ReleaseHostAsync(); }
            finally { lifetime.Dispose(); }
        }
    }

    private async Task ReleaseHostAsync()
    {
        if (Interlocked.Exchange(ref hostReleased, 1) != 0) return;
        try { await Transfers.DisposeAsync(); }
        finally
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await app.StopAsync(deadline.Token); }
            finally { await app.DisposeAsync(); }
        }
    }

    private sealed record Claim(string? Token);
    private sealed record ManualClaim(string? Code);
    private sealed record Confirm(string? Code);
    private sealed record Send(Guid Id, string? Text);
    private sealed record MessageAck(Guid[]? Ids);
}