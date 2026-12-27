using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace APImagen;

internal static class ServerTests
{
    private static void Check(bool success)
    {
        if (!success) throw new InvalidOperationException("Browser server check failed.");
    }

    private static void TestNetwork()
    {
        const string status = """
            { "BackendState":"Running", "TailscaleIPs":["100.64.0.1","::1"],
              "Self":{"ID":"first","TailscaleIPs":["100.64.0.1"]},
              "Peer":{"a":{"ID":"second","TailscaleIPs":["100.64.0.2"],"AllowedIPs":["100.64.0.3"]},
                      "b":{"ID":"third","TailscaleIPs":["192.0.2.7"]}} }
            """;
        var adapter = new Tailnet.Adapter(OperatingSystem.IsWindows() ? "Tailscale" : "tailscale0",
            7, IPAddress.Parse("100.64.0.1"), true);
        static Tailnet? Verify(string json, params Tailnet.Adapter[] adapters)
        {
            using var doc = JsonDocument.Parse(json);
            return Tailnet.Verify(doc.RootElement, adapters);
        }
        var network = Verify(status, adapter);
        Check(network != null && network.Address.Equals(adapter.Address) && network.Index == 7 &&
            network.Peers.Count == 1 && network.Peers[IPAddress.Parse("100.64.0.2")] == "second");
        var otherPeer = Verify(status.Replace("second", "changed"), adapter);
        Check(network!.SameHost(otherPeer));
        Check(network.Identify(IPAddress.Parse("100.64.0.2")) != otherPeer!.Identify(IPAddress.Parse("100.64.0.2")));
        Check(network.Identify(IPAddress.Parse("100.64.0.3")) == null);
        Check(network.Identify(IPAddress.Parse("192.0.2.7")) == null);
        Check(!network.SameHost(null));
        Check(!network.SameHost(Verify(status.Replace("first", "changed"), adapter)));
        Check(!network.SameHost(Verify(status, adapter with { Index = 8 })));
        Check(!network.SameHost(Verify(status.Replace("100.64.0.1", "100.64.0.5"),
            adapter with { Address = IPAddress.Parse("100.64.0.5") })));
        Check(Verify(status) == null);
        Check(Verify(status, adapter with { Name = "Ethernet" }) == null);
        Check(Verify(status, adapter with { Up = false }) == null);
        Check(Verify(status, adapter, adapter with { Name = "Ethernet" }) == null);
        Check(Verify(status, adapter with { Address = IPAddress.Parse("100.64.0.4") }) == null);
        Check(Verify(status.Replace("Running", "Stopped"), adapter) == null);
        Check(Verify(status.Replace("100.64.0.1", "192.0.2.1"),
            adapter with { Address = IPAddress.Parse("192.0.2.1") }) == null);
        Check(Verify(status.Replace("100.64.0.1", "0.0.0.0"), adapter with { Address = IPAddress.Any }) == null);
        Check(Verify(status.Replace("192.0.2.7", "100.64.0.2"), adapter) == null);
    }

    internal static async Task RunAsync()
    {
        TestNetwork();
        int calls = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<EditorReply> Handle(string path, byte[] bytes, CancellationToken cancel)
        {
            Interlocked.Increment(ref calls);
            if (path == "/upload") return new(bytes, "application/octet-stream");
            if (bytes.AsSpan().SequenceEqual("error"u8)) throw new IOException("fixture-only");
            if (bytes.AsSpan().SequenceEqual("wait"u8))
            {
                started.SetResult();
                try { await Task.Delay(Timeout.Infinite, cancel); }
                finally { cancelled.SetResult(); }
            }
            return new("{}"u8.ToArray());
        }

        await using var server = new EditorServer(Handle, loopbackOnly: true);
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false, UseProxy = false })
            { Timeout = TimeSpan.FromSeconds(10) };
        async Task<byte[]> Post(string path, int status, string body = "{}", string? token = null,
            string? type = null, string? origin = null, string? host = null, string? site = null)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, server.Address + path)
                { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };
            req.Content.Headers.ContentType = new MediaTypeHeaderValue(type ?? (path == "/pair" ? "text/plain" : "application/json"));
            req.Headers.Host = host;
            if (origin != "") req.Headers.Add("Origin", origin ?? server.Address);
            if (site != null) req.Headers.Add("Sec-Fetch-Site", site);
            if (token != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.SendAsync(req);
            Check((int)response.StatusCode == status && response.Headers.CacheControl?.NoStore == true &&
                !response.Headers.Contains("Access-Control-Allow-Origin") && !response.Headers.Contains("Set-Cookie"));
            return await response.Content.ReadAsByteArrayAsync();
        }

        async Task<string> Pair()
        {
            var code = server.PairingCode;
            using var doc = JsonDocument.Parse(await Post("/pair", 200, code, site: "same-origin"));
            var token = doc.RootElement.GetProperty("token").GetString()!;
            Check(token.Length == 64 && server.PairingCode != code);
            await Post("/pair", 401, code);
            return token;
        }

        Check(!server.IsRunning && server.Address == "" && server.PairingCode == "");
        await server.StartAsync();
        Check(server.IsRunning && !server.IsTailnet && server.LocalAddress == server.Address &&
            new Uri(server.Address).Host == IPAddress.Loopback.ToString() && server.PairingCode.Length == 8);
        foreach (string path in new[] { "/", "/editor.js", "/editor.css" })
        {
            using var response = await client.GetAsync(server.Address + path);
            Check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore == true &&
                response.Headers.GetValues("Content-Security-Policy").Single().Contains("frame-ancestors 'none'") &&
                response.Headers.GetValues("X-Content-Type-Options").Single() == "nosniff" &&
                response.Headers.Server.Count == 0 && (await response.Content.ReadAsByteArrayAsync()).Length > 0);
        }
        foreach (string path in new[] { "/api", "/upload", "/pair", "/editor.js?test", "/settings" })
        {
            using var response = await client.GetAsync(server.Address + path);
            Check(response.StatusCode == HttpStatusCode.NotFound);
        }
        await Post("/pair", 403, server.PairingCode, origin: "");
        await Post("/pair", 403, server.PairingCode, origin: "null");
        await Post("/pair", 403, server.PairingCode, host: "example.invalid");
        await Post("/pair", 403, server.PairingCode, site: "cross-site");
        await Post("/pair", 413, new string('0', 33));
        var first = await Pair();
        var second = await Pair();
        Check(first != second && server.SessionCount == 2);
        await Post("/api", 401);
        await Post("/upload", 401, type: "application/octet-stream");
        await Post("/api", 401, token: "invalid");
        await Post("/api?token=invalid", 404);
        await Post("/api", 403, token: first, origin: "https://example.invalid");
        await Post("/api", 403, token: first, site: "same-site");
        await Post("/api", 415, token: first, type: "text/plain");
        await Post("/upload", 415, token: first);
        Check(calls == 0);
        await Post("/api", 200, token: first);
        Check((await Post("/upload", 200, "fixture", first, "application/octet-stream")).AsSpan().SequenceEqual("fixture"u8));
        Check((await Post("/api", 500, "error", first)).Length == 0);
        Check(calls == 3);
        await Post("/disconnect", 200, token: first);
        Check(server.SessionCount == 1);
        await Post("/api", 401, token: first);
        await Post("/api", 200, token: second);
        var old = server.Address;
        var pending = Post("/api", 200, "wait", second);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await server.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try { await pending; throw new InvalidOperationException(); }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) { }
        Check(!server.IsRunning && server.SessionCount == 0 && server.PairingCode == "");
        try { using var unexpected = await client.GetAsync(old); throw new InvalidOperationException(); }
        catch (HttpRequestException) { }
        await server.StartAsync();
        await Post("/api", 401, token: second);
        var previous = server.PairingCode;
        for (int i = 0; i < 4; i++) await Post("/pair", 401, "invalid");
        await Post("/pair", 429, "invalid");
        Check(server.PairingCode != previous && server.CooldownSeconds > 0);
        await Post("/pair", 429, server.PairingCode);
        await server.DisposeAsync();
        Check(!server.IsRunning);
        try { await server.StartAsync(); throw new InvalidOperationException(); }
        catch (ObjectDisposedException) { }
    }
}
