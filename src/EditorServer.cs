using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace APImagen;

internal sealed record EditorReply(byte[] Data, string Type = "application/json", int Status = 200);

internal sealed class EditorServer(Func<string, byte[], CancellationToken, Task<EditorReply>> handler,
    bool loopbackOnly = false) : IAsyncDisposable
{
    private readonly Func<string, byte[], CancellationToken, Task<EditorReply>> handle = handler;
    private readonly SemaphoreSlim transition = new(1, 1);
    private volatile Listener? current;
    private bool disposed;

    internal bool IsRunning => current != null;
    internal bool IsTailnet => current?.Network != null;
    internal string Address => current?.Address ?? "";
    internal string LocalAddress => current?.LocalAddress ?? "";
    internal string PairingCode => current?.Code ?? "";
    internal int SessionCount => current?.SessionCount ?? 0;
    internal int CooldownSeconds => current?.CooldownSeconds ?? 0;
    internal event Action? Changed;

    internal async Task StartAsync(CancellationToken cancellation = default)
    {
        await transition.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (current != null) return;
            var network = loopbackOnly ? null : await Task.Run(() => Tailnet.DetectAsync(cancellation),
                cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            var listener = new Listener(this, network);
            try
            {
                await listener.StartAsync(cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
            }
            catch
            {
                await listener.CloseAsync().ConfigureAwait(false);
                throw;
            }
            current = listener;
            if (network != null) _ = WatchAsync(listener);
        }
        finally { transition.Release(); }
        Changed?.Invoke();
    }

    // Losing the verified identity ends the whole session. Switching networks or
    // going from loopback to remote access always requires a new desktop action.
    private async Task WatchAsync(Listener listener)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), listener.Lifetime).ConfigureAwait(false);
                var next = await Tailnet.DetectAsync(listener.Lifetime).ConfigureAwait(false);
                if (!listener.Refresh(next)) break;
            }
        }
        catch (Exception) when (listener.Lifetime.IsCancellationRequested) { return; }
        catch (Exception) { }
        await CloseAsync(listener, false).ConfigureAwait(false);
    }

    internal Task StopAsync() => CloseAsync(null, false);
    public ValueTask DisposeAsync() => new(CloseAsync(null, true));

    private async Task CloseAsync(Listener? expected, bool dispose)
    {
        await transition.WaitAsync().ConfigureAwait(false);
        try
        {
            disposed |= dispose;
            var old = current;
            if (old == null || (expected != null && old != expected)) return;
            current = null;
            await old.CloseAsync().ConfigureAwait(false);
        }
        finally { transition.Release(); }
        Changed?.Invoke();
    }

    private sealed class Listener : IHttpApplication<DefaultHttpContext>
    {
        private const int UploadLimit = 51 * 1024 * 1024;
        private const int ApiLimit = 512 * 1024;
        private readonly EditorServer owner;
        private readonly KestrelServer server;
        private readonly CancellationTokenSource stop = new();
        private readonly SemaphoreSlim transfers = new(2, 2);
        private readonly SemaphoreSlim replies = new(6, 6);
        private readonly Lock access = new();
        private readonly List<Session> sessions = [];
        private sealed record Session(IPAddress Peer, string Node, byte[] Authorization, CancellationTokenSource Revoke);
        private string code = NewCode();
        private int failures;
        private long retryAt;
        private volatile Tailnet? network;
        internal Tailnet? Network => network;
        internal CancellationToken Lifetime { get; }
        internal string Address { get; private set; } = "";
        internal string LocalAddress { get; private set; } = "";
        internal string Code { get { lock (access) return code; } }
        internal int SessionCount { get { lock (access) return sessions.Count; } }
        internal int CooldownSeconds => (int)Math.Max(0, (Interlocked.Read(ref retryAt) - Environment.TickCount64 + 999) / 1000);

        internal Listener(EditorServer owner, Tailnet? network)
        {
            this.owner = owner;
            this.network = network;
            Lifetime = stop.Token;
            // Use Kestrel directly. No host configuration, startup hooks, files,
            // environment endpoints, request logging or diagnostic middleware.
            var options = new KestrelServerOptions { AddServerHeader = false };
            options.Limits.MaxConcurrentConnections = 48;
            options.Limits.MaxRequestBodySize = UploadLimit;
            options.Limits.MaxRequestHeadersTotalSize = 16384;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(30);
            options.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http1);
            if (network != null) options.Listen(network.Address, 0, listen => listen.Protocols = HttpProtocols.Http1);
            var sockets = new SocketTransportOptions
            {
                CreateBoundListenSocket = ep => Tailnet.Bind(ep,
                    ep is IPEndPoint ip && ip.Address.Equals(IPAddress.Loopback) ? null : network)
            };
            var logs = NullLoggerFactory.Instance;
            server = new KestrelServer(Options.Create(options), new SocketTransportFactory(Options.Create(sockets), logs), logs);
        }

        internal async Task StartAsync(CancellationToken cancellation)
        {
            await server.StartAsync(this, cancellation).ConfigureAwait(false);
            var urls = server.Features.Get<IServerAddressesFeature>()!.Addresses;
            LocalAddress = urls.Single(url => new Uri(url).Host == IPAddress.Loopback.ToString());
            Address = network == null ? LocalAddress : urls.Single(url => new Uri(url).Host == network.Address.ToString());
        }

        internal async Task CloseAsync()
        {
            stop.Cancel();
            lock (access)
            {
                code = "";
                foreach (var session in sessions) session.Revoke.Cancel();
                sessions.Clear();
            }
            // Abort even half-read connections. No browser operation keeps
            // access alive after Stop or delays desktop shutdown indefinitely.
            try { await server.StopAsync(new CancellationToken(true)).ConfigureAwait(false); }
            finally { server.Dispose(); stop.Dispose(); }
        }

        internal bool Refresh(Tailnet? next)
        {
            bool changed = false;
            lock (access)
            {
                if (Lifetime.IsCancellationRequested || network?.SameHost(next) != true)
                    return false;
                network = next;
                foreach (var session in sessions.Where(s => PeerId(s.Peer) != s.Node).ToArray())
                {
                    sessions.Remove(session);
                    session.Revoke.Cancel();
                    changed = true;
                }
            }
            if (changed) owner.Changed?.Invoke();
            return true;
        }

        private string? PeerId(IPAddress peer) => peer.Equals(IPAddress.Loopback) ? "local" : network?.Identify(peer);

        public DefaultHttpContext CreateContext(IFeatureCollection features) => new(features);
        public void DisposeContext(DefaultHttpContext context, Exception? exception) { }

        public async Task ProcessRequestAsync(DefaultHttpContext context)
        {
            var response = context.Response;
            var headers = response.Headers;
            headers.CacheControl = "no-store";
            headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; " +
                "img-src 'self' blob:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            headers["Referrer-Policy"] = "same-origin";
            try
            {
                var req = context.Request;
                var peer = context.Connection.RemoteIpAddress;
                var local = context.Connection.LocalIpAddress;
                string origin = "http://" + req.Host.Value;
                if (owner.current != this || peer == null || PeerId(peer) is not { } node ||
                    (peer.Equals(IPAddress.Loopback)
                        ? origin != LocalAddress || !Equals(local, IPAddress.Loopback)
                        : origin != Address || !Equals(local, network?.Address)))
                {
                    response.StatusCode = 403;
                    return;
                }
                string? path = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
                if (req.Method == "GET" && path is "/" or "/editor.js" or "/editor.css")
                {
                    await StaticAsync(context, path);
                    return;
                }
                if (req.Method != "POST" || path is not ("/api" or "/pair" or "/upload" or "/disconnect"))
                {
                    response.StatusCode = 404;
                    return;
                }
                if (req.Headers.Origin.ToString() != origin ||
                    (req.Headers.TryGetValue("Sec-Fetch-Site", out var site) && site.ToString() != "same-origin"))
                {
                    response.StatusCode = 403;
                    return;
                }
                await PostAsync(context, path, peer, node);
            }
            catch (Exception)
            {
                if (response.HasStarted || Lifetime.IsCancellationRequested) context.Abort();
                else response.StatusCode = 500;
            }
        }

        private static async Task StaticAsync(HttpContext context, string path)
        {
            var (name, type) = path switch
            {
                "/editor.js" => ("editor.js", "text/javascript"),
                "/editor.css" => ("editor.css", "text/css"),
                _ => ("index.html", "text/html")
            };
            using var file = typeof(EditorServer).Assembly.GetManifestResourceStream("APImagen." + name)!;
            context.Response.ContentType = type + "; charset=utf-8";
            context.Response.ContentLength = file.Length;
            await file.CopyToAsync(context.Response.Body, context.RequestAborted);
        }

        private async Task PostAsync(HttpContext context, string path, IPAddress peer, string node)
        {
            var req = context.Request;
            var response = context.Response;
            Session? session = null;
            if (path != "/pair")
            {
                var authorization = Encoding.ASCII.GetBytes(req.Headers.Authorization.ToString());
                lock (access)
                {
                    session = sessions.Find(s => s.Peer.Equals(peer) && s.Node == node &&
                        CryptographicOperations.FixedTimeEquals(s.Authorization, authorization));
                    if (session == null) { response.StatusCode = 401; return; }
                    if (path == "/disconnect")
                    {
                        sessions.Remove(session);
                        session.Revoke.Cancel();
                    }
                }
                if (path == "/disconnect")
                {
                    owner.Changed?.Invoke();
                    response.ContentType = "application/json";
                    await response.WriteAsync("{}", Lifetime);
                    return;
                }
            }
            string contentType = path switch
            {
                "/pair" => "text/plain",
                "/upload" => "application/octet-stream",
                _ => "application/json"
            };
            if (req.Headers.ContainsKey("Content-Encoding") ||
                !string.Equals(req.ContentType?.Split(';')[0].Trim(), contentType, StringComparison.OrdinalIgnoreCase))
            {
                response.StatusCode = 415;
                return;
            }
            int limit = path switch { "/pair" => 32, "/upload" => UploadLimit, _ => ApiLimit };
            if (req.ContentLength is not long length || length > limit)
            {
                response.StatusCode = req.ContentLength == null ? 411 : 413;
                return;
            }
            using var request = CancellationTokenSource.CreateLinkedTokenSource(Lifetime, context.RequestAborted,
                session?.Revoke.Token ?? default);
            var cancel = request.Token;
            // Bound the number of full-sized image buffers held by slow clients,
            // including while writing the response, not just during decoding.
            var slots = path == "/upload" ? transfers : replies;
            await slots.WaitAsync(cancel);
            try
            {
                var body = new byte[length];
                await req.Body.ReadExactlyAsync(body, cancel);
                cancel.ThrowIfCancellationRequested();
                EditorReply reply = path == "/pair" ? Pair(peer, node, body)
                    : await owner.handle(path, body, cancel);
                cancel.ThrowIfCancellationRequested();
                response.StatusCode = reply.Status;
                response.ContentType = reply.Type;
                response.ContentLength = reply.Data.Length;
                await response.Body.WriteAsync(reply.Data, cancel);
            }
            finally { slots.Release(); }
        }

        private static string NewCode() =>
            RandomNumberGenerator.GetInt32(100_000_000).ToString("D8", CultureInfo.InvariantCulture);

        private EditorReply Pair(IPAddress peer, string node, byte[] body)
        {
            string? token = null;
            lock (access)
            {
                if (Lifetime.IsCancellationRequested || PeerId(peer) != node) return new([], Status: 403);
                if (Environment.TickCount64 < retryAt) return new([], Status: 429);
                if (CryptographicOperations.FixedTimeEquals(body, Encoding.ASCII.GetBytes(code)))
                {
                    if (sessions.Count == 32)
                    {
                        sessions[0].Revoke.Cancel();
                        sessions.RemoveAt(0);
                    }
                    token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                    sessions.Add(new(peer, node, Encoding.ASCII.GetBytes("Bearer " + token), new()));
                }
                else
                {
                    if (++failures < 5) return new([], Status: 401);
                    retryAt = Environment.TickCount64 + 30_000;
                }
                failures = 0;
                string previous = code;
                do { code = NewCode(); } while (code == previous);
            }
            owner.Changed?.Invoke();
            return token == null ? new([], Status: 429) : new(JsonSerializer.SerializeToUtf8Bytes(new { token }));
        }
    }
}
