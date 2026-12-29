using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace APImagen;

public partial class MainWindow
{
    // Only the production desktop constructor enables Tailscale discovery.
    private readonly bool browserLoopbackOnly;
    private BrowserSession? browser;
    internal EditorServer? BrowserServer => browser?.Server;
    private Task browserShutdown = Task.CompletedTask;
    internal Task BrowserShutdown => browserShutdown;

    private async void ServerClick(object? sender, RoutedEventArgs e)
    {
        ServerButton.IsEnabled = false;
        try
        {
            if (browser != null) await StopBrowserAsync();
            else await StartBrowserAsync();
        }
        catch (Exception) { Warn("The browser server could not change state. Check Tailscale and try again."); }
        finally { ServerButton.IsEnabled = true; }
    }

    internal async Task StartBrowserAsync()
    {
        if (browser != null || !IsVisible) return;
        var session = new BrowserSession(this);
        browser = session;
        ServerButton.Content = "Starting…";
        try
        {
            await session.Server.StartAsync(session.Lifetime.Token);
            if (browser != session) return;
            ShowServerStatus();
            PairingPanel.IsVisible = session.Server.IsRunning;
        }
        catch (Exception)
        {
            if (browser != session) return;
            await StopBrowserAsync();
            throw;
        }
    }

    internal Task StopBrowserAsync()
    {
        if (browser is not { } session) return browserShutdown;
        browser = null;
        session.Lifetime.Cancel();
        PairingPanel.IsVisible = PairingButton.IsVisible = false;
        PairCode.Text = BrowserAddress.Text = LocalAddress.Text = ServerScope.Text = "";
        ServerButton.Content = "Start Server";
        ToolTip.SetTip(ServerButton, "Share this editor over Tailscale, or on this computer only if Tailscale is unavailable");
        return browserShutdown = session.CloseAsync();
    }

    private void PairingClick(object? sender, RoutedEventArgs e)
    {
        ShowServerStatus();
        PairingPanel.IsVisible = browser != null && !PairingPanel.IsVisible;
    }

    private void HidePairingClick(object? sender, RoutedEventArgs e) => PairingPanel.IsVisible = false;

    private void ShowServerStatus()
    {
        if (BrowserServer is not { } server) return;
        if (!server.IsRunning)
        {
            _ = StopBrowserAsync();
            Warn("The Tailscale connection changed. Browser access has stopped. Start Server to pair again.");
            return;
        }
        ServerButton.Content = "Stop Server";
        ToolTip.SetTip(ServerButton, "Disconnect all browsers. Edits already in the queue will continue.");
        PairingButton.IsVisible = true;
        PairingButton.Content = $"Pair ({server.SessionCount})";
        ServerScope.Text = server.IsTailnet ? "Tailscale · Open on a connected device"
            : "This computer only · Tailscale unavailable. Connect Tailscale and restart the server for remote access.";
        BrowserAddress.Text = server.Address;
        LocalAddress.IsVisible = server.IsTailnet;
        LocalAddress.Text = server.IsTailnet ? "On this computer  " + server.LocalAddress : "";
        UpdatePairCode(server);
    }

    private void UpdatePairCode(EditorServer server)
    {
        int seconds = server.CooldownSeconds;
        PairCode.Text = seconds > 0 ? $"Wait {seconds} s" : server.PairingCode;
    }

    // A server start owns its own opaque image handles, revision and temporary
    // uploads. Accepted inputs and edits, in contrast, belong to the desktop.
    private sealed class BrowserSession
    {
        private readonly MainWindow window;
        public readonly EditorServer Server;
        public readonly CancellationTokenSource Lifetime = new();
        private readonly DispatcherTimer sweep = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly Dictionary<string, (SourceStamp Image, long Created)> pending = [];
        private readonly SemaphoreSlim reads = new(2);
        private readonly ConditionalWeakTable<object, Handle> handles = new();
        private sealed class Handle { public string Id { get; } = Guid.NewGuid().ToString("N"); }
        public string Id(object image) => handles.GetOrCreateValue(image).Id;
        // Preserve a browser's preview when another theme is removed and all
        // indices change. Handles are opaque, session-only and never authorize selection.
        private Dictionary<string, string> themeHandles = [];
        public IReadOnlyDictionary<string, string> ThemeHandles(IReadOnlyList<JamTheme> themes)
        {
            themeHandles = themes.ToDictionary(t => t.Key, t =>
                themeHandles.GetValueOrDefault(t.Key) ?? Guid.NewGuid().ToString("N"));
            return themeHandles;
        }

        private ThemeManager? themeManager;
        private bool blockThemeRequests;
        public bool ThemeManagerOpen => themeManager != null;

        // The paired browser can ask to show a local confirmation. It cannot
        // provide a path, a theme record, a file name or a confirmation.
        public void RequestThemeManager(JsonElement value)
        {
            if (blockThemeRequests || ThemeManagerOpen)
                throw new BrowserConflict("Theme requests are unavailable. Check the desktop.");
            if (value.ValueKind != JsonValueKind.Object ||
                !value.TryGetProperty("operation", out var operation) || operation.ValueKind != JsonValueKind.String)
                throw new InvalidDataException();
            var action = operation.GetString() switch
            {
                "add" => ThemeOperation.Add,
                "remove" => ThemeOperation.Remove,
                "single" => ThemeOperation.Single,
                "pair" => ThemeOperation.Pair,
                "split" => ThemeOperation.Split,
                "collection" => ThemeOperation.Collection,
                _ => throw new InvalidDataException()
            };
            bool targeted = action is not (ThemeOperation.Add or ThemeOperation.Collection);
            if (value.EnumerateObject().Count() != (targeted ? 2 : 1)) throw new InvalidDataException();
            JamTheme? target = null;
            if (targeted)
            {
                if (!value.TryGetProperty("handle", out var handle) || handle.ValueKind != JsonValueKind.String ||
                    handle.GetString() is not { Length: 32 } id) throw new InvalidDataException();
                var library = window.appearance.Library;
                target = library.Themes.FirstOrDefault(t => themeHandles.GetValueOrDefault(t.Key) == id);
                if (target == null || (action is ThemeOperation.Pair or ThemeOperation.Split && library.Partner(target) == null))
                    throw new BrowserConflict("Reopen Color themes and choose an available variant.");
            }

            var dialog = new ThemeManager(window.appearance);
            dialog.PrepareRequest(action, target, () => blockThemeRequests = true);
            themeManager = dialog;
            dialog.Closed += (_, _) =>
            {
                themeManager = null;
                Invalidate();
            };
            // Return the editor state immediately. Never wait on a remote
            // connection for the user's decision or return the dialog result.
            _ = ShowThemeManagerAsync(dialog);
        }

        private async Task ShowThemeManagerAsync(ThemeManager dialog)
        {
            try { await ThemePicker.ShowModal<object?>(window, dialog, window.appearance, window.DialogScrim); }
            catch (Exception)
            {
                themeManager = null;
                Invalidate();
                window.Warn("Could not open Add/remove themes. Try again on the desktop.");
            }
        }

        private byte[]? previous;
        private string revision = "";

        internal BrowserSession(MainWindow window)
        {
            this.window = window;
            Server = new EditorServer(HandleAsync, window.browserLoopbackOnly);
            Server.Changed += Changed;
            sweep.Tick += (_, _) =>
            {
                if (Server.IsRunning && window.PairingPanel.IsVisible) window.UpdatePairCode(Server);
                foreach (var id in pending.Where(p => Environment.TickCount64 - p.Value.Created > 600_000)
                    .Select(p => p.Key).ToArray()) pending.Remove(id);
            };
            sweep.Start();
        }

        private void Changed() => Dispatcher.UIThread.Post(() =>
        {
            if (window.browser == this) window.ShowServerStatus();
        });

        public async Task CloseAsync()
        {
            sweep.Stop();
            pending.Clear();
            themeHandles.Clear();
            themeManager?.Close();
            previous = null;
            Server.Changed -= Changed;
            try { await Server.DisposeAsync(); }
            finally { Lifetime.Dispose(); }
        }

        // Idle polling should not retransmit a full gallery and prompt. Keep
        // this display version separate from the revision used to accept edits.
        public string Version { get; private set; } = Guid.NewGuid().ToString("N");
        public void Refresh() => Version = Guid.NewGuid().ToString("N");
        public void Invalidate()
        {
            previous = null;
            Refresh();
        }

        public string Revision(object inputs)
        {
            byte[] current = JsonSerializer.SerializeToUtf8Bytes(inputs);
            if (previous == null || !current.AsSpan().SequenceEqual(previous))
            {
                previous = current;
                revision = Guid.NewGuid().ToString("N");
            }
            return revision;
        }

        private void CheckActive(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (window.browser != this || !Server.IsRunning || !window.IsVisible || window.confirmedClose)
                throw new OperationCanceledException();
        }

        private async Task<EditorReply> HandleAsync(string path, byte[] body, CancellationToken token)
        {
            try
            {
                if (path == "/upload") return await UploadAsync(body, token);
                using var json = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 5 });
                var command = json.RootElement;
                string? action = command.GetProperty("action").GetString();
                if (action == "image")
                {
                    await reads.WaitAsync(token);
                    try
                    {
                        var load = await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            CheckActive(token);
                            return window.BrowserImage(this, command);
                        });
                        // The delegate may own a snapshot of a live desktop bitmap.
                        // Always run it to dispose that snapshot, even on disconnect.
                        return await Task.Run(load);
                    }
                    finally { reads.Release(); }
                }
                object view = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    CheckActive(token);
                    if (action == "state" && command.TryGetProperty("since", out var since) && since.GetString() == Version)
                        return (object)new { unchanged = true };
                    if (action == "themes") return window.BrowserThemes(this);
                    if (action == "discard")
                    {
                        foreach (var id in UploadIds(command)) pending.Remove(id);
                        return (object)new { };
                    }
                    if (action != "state")
                    {
                        if (command.GetProperty("revision").GetString() != window.BrowserRevision(this))
                            throw new BrowserConflict("The editor changed. Review the latest selection and settings before continuing.");
                        // Consume the revision before any asynchronous preparation.
                        Invalidate();
                        await window.BrowserActionAsync(this, action, command, token);
                        CheckActive(token);
                    }
                    return window.BrowserView(this);
                });
                return Json(view);
            }
            catch (BrowserConflict ex) { return Error(ex.Message, 409); }
            catch (ImageFileException ex) { return Error(ex.Message, 422); }
            catch (OperationCanceledException) { return Error("Session ended.", 401); }
            catch (Exception) { return Error("Unable to complete this action. Check the editor and try again.", 400); }
        }

        private static EditorReply Json(object value) => new(JsonSerializer.SerializeToUtf8Bytes(value));
        private static EditorReply Error(string error, int status) =>
            new(JsonSerializer.SerializeToUtf8Bytes(new { error }), Status: status);

        // Length-prefixed metadata avoids multipart spill files and keeps file
        // names, client paths and session tokens out of URLs and request logs.
        private async Task<EditorReply> UploadAsync(byte[] body, CancellationToken token)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(body);
            if (length is < 1 or > 4096 || body.Length <= length + 4) throw new InvalidDataException();
            using var json = JsonDocument.Parse(body.AsMemory(4, length));
            string name = json.RootElement.GetProperty("name").GetString()!;
            var date = DateTimeOffset.FromUnixTimeMilliseconds(json.RootElement.GetProperty("modified").GetInt64());
            var image = await Task.Run(() => ImageFiles.FromBrowser(name, body.AsSpan(length + 4), date.UtcDateTime), token);
            return await Dispatcher.UIThread.InvokeAsync(() =>
            {
                CheckActive(token);
                if (pending.Count >= 4096 || pending.Values.Sum(p => (long)p.Image.BrowserBytes) + image.BrowserBytes > 384L * 1024 * 1024)
                    return Error("Import fewer images at once. Unfinished transfers expire after 10 minutes.", 413);
                string id = Id(image);
                pending.Add(id, (image, Environment.TickCount64));
                return Json(new { id });
            });
        }

        private static string[] UploadIds(JsonElement command)
        {
            var ids = command.GetProperty("ids");
            if (ids.GetArrayLength() is < 1 or > 4096) throw new InvalidDataException();
            return ids.EnumerateArray().Select(item => item.GetString()!).ToArray();
        }

        public SourceStamp[] TakeUploads(JsonElement command)
        {
            string[] ids = UploadIds(command);
            if (ids.Distinct().Count() != ids.Length || ids.Any(id => !pending.ContainsKey(id)))
                throw new BrowserConflict("This import expired or was already used. Choose the images again.");
            var images = ids.Select(id => pending[id].Image).ToArray();
            foreach (string id in ids) pending.Remove(id);
            return images;
        }
    }

    private sealed class BrowserConflict(string message) : Exception(message);
}
