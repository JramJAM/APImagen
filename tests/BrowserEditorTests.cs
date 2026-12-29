using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace APImagen;

internal static partial class Program
{
    private static async Task TestBrowserEditor(string root)
    {
        const string credential = "offline-browser";
        var mock = new MockEdit(SampleArt.Landscape(true));
        var profile = new LocalProfile(Path.Combine(root, "profile"), null, Path.Combine(root, ParentMarker, LeafMarker));
        var editor = new MainWindow(profile, new ImageClient(mock)) { ShowActivated = false, ShowInTaskbar = false };
        editor.Show();
        var jobs = editor.Queue.Jobs;
        Check(editor.BrowserServer == null && Equals(editor.ServerButton.Content, "Start Server"), "Server off on launch");
        void Toggle() => editor.ServerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Toggle();
        await Until(() => editor.ServerButton.IsEnabled && editor.BrowserServer?.IsRunning == true);
        var server = editor.BrowserServer!;
        Check(!server.IsTailnet && editor.PairingPanel.IsVisible && editor.PairCode.Text == server.PairingCode &&
            editor.BrowserAddress.Text == server.Address && Equals(editor.ServerButton.Content, "Stop Server"), "Local pairing panel");
        foreach (int width in new[] { 680, 850, 1268 })
        {
            editor.Width = width;
            await Settle(editor);
            var button = BoundsInEditor(editor.ServerButton, editor);
            var label = BoundsInEditor(editor.ParallelLabel, editor);
            Check(BoundsInEditor(editor.FolderButton, editor).Right <= BoundsInEditor(editor.PairingButton, editor).Left + 1 &&
                BoundsInEditor(editor.PairingButton, editor).Right <= button.Left + 1 && button.Right <= label.Left &&
                label.Right <= BoundsInEditor(editor.Concurrency, editor).Left &&
                BoundsInEditor(editor.Concurrency, editor).Right <= editor.Bounds.Width + 1, "Server before parallel edits");
        }
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false, UseCookies = false })
            { BaseAddress = new Uri(server.Address) };
        client.DefaultRequestHeaders.Add("Origin", server.Address);
        using var pair = await client.PostAsync("/pair", new StringContent(server.PairingCode));
        string access = JsonSerializer.Deserialize<JsonElement>(await pair.Content.ReadAsByteArrayAsync()).GetProperty("token").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
        string? revision = null;
        async Task<JsonElement> Read(HttpResponseMessage response, int expected)
        {
            using (response)
            {
                string body = await response.Content.ReadAsStringAsync();
                Check((int)response.StatusCode == expected && HasNoDestination(body) &&
                    !body.Contains(credential) && !body.Contains(access) && !body.Contains("folderLabel") &&
                    !body.Contains("sourceId") && !body.Contains("private-theme-marker") &&
                    !body.Contains("pairedThemeId"), "Only safe browser fields");
                var value = JsonSerializer.Deserialize<JsonElement>(body);
                if (value.TryGetProperty("revision", out var rev)) revision = rev.GetString();
                return value;
            }
        }
        async Task<JsonElement> Send(string action, object? value = null, string? id = null,
            string[]? ids = null, bool gallery = false, string? field = null, int? number = null,
            int expected = 200, string? since = null)
        {
            using var body = new StringContent(JsonSerializer.Serialize(new
                { action, revision, value, id, ids, gallery, field, number, since }), Encoding.UTF8, "application/json");
            return await Read(await client.PostAsync("/api", body), expected);
        }
        async Task<string> Upload(string name, int expected = 200)
        {
            byte[] header = JsonSerializer.SerializeToUtf8Bytes(new { name, modified = 1000 });
            byte[] data = [0, 0, 0, 0, .. header, .. SampleArt.Landscape(false)];
            BinaryPrimitives.WriteInt32BigEndian(data, header.Length);
            using var content = new ByteArrayContent(data);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            var response = await Read(await client.PostAsync("/upload", content), expected);
            return expected == 200 ? response.GetProperty("id").GetString()! : "";
        }
        async Task<byte[]> Image(string id, string kind, int expected = 200)
        {
            using var body = new StringContent(JsonSerializer.Serialize(new { action = "image", id, kind }),
                Encoding.UTF8, "application/json");
            using var response = await client.PostAsync("/api", body);
            Check((int)response.StatusCode == expected, "Image availability");
            return await response.Content.ReadAsByteArrayAsync();
        }

        var initial = await Send("state");
        var idle = await Send("state", since: initial.GetProperty("version").GetString());
        Check(idle.GetProperty("unchanged").GetBoolean() && !idle.TryGetProperty("prompt", out _),
            "Idle polls omit private editor content");
        var catalog = await Send("themes");
        var cards = catalog.GetProperty("cards");
        Check(cards.GetArrayLength() == 13 && cards.EnumerateArray().All(card =>
            !card.GetProperty("first").GetProperty("dark").GetBoolean() &&
            card.GetProperty("second").GetProperty("dark").GetBoolean() &&
            card.GetProperty("first").GetProperty("swatches").GetArrayLength() == 5) &&
            cards.EnumerateArray().Any(card => card.GetProperty("first").GetProperty("name").GetString() == "Apple") &&
            initial.GetProperty("catalog").GetString() == catalog.GetProperty("catalog").GetString() &&
            editor.Appearance.Library.Selected == "system", "Read-only browser previews of all bundled pairs");
        int light = cards[0].GetProperty("first").GetProperty("index").GetInt32();
        int dark = cards[0].GetProperty("second").GetProperty("index").GetInt32();
        var chosen = await Send("theme", dark);
        Check(chosen.GetProperty("dark").GetBoolean() && chosen.GetProperty("palette").GetProperty("primary")
            .GetString() != null, "Browser applies the displayed variant");
        Check((await Send("toggleTheme", false)).GetProperty("theme").GetInt32() == light &&
            (await Send("toggleTheme", true)).GetProperty("theme").GetInt32() == 0,
            "Browser toggles the linked partner and restores System Default");
        var addition = ThemeFile.Read(ThemeLibrary.DefaultPath, out _)["themes"]![0]!.AsObject();
        addition.Remove("pairedThemeId");
        addition["id"] = "private-theme-marker-id";
        addition["name"] = "private-theme-marker-name";
        addition["description"] = "private-theme-marker-description";
        string sample = Path.Combine(root, "browser-theme.json");
        File.WriteAllText(sample, addition.ToJsonString());
        await editor.Appearance.ImportAsync(sample);
        await Send("theme", light, expected: 409);
        await Send("state");
        var custom = (await Send("themes")).GetProperty("cards").EnumerateArray()
            .Single(c => c.GetProperty("second").ValueKind == JsonValueKind.Null).GetProperty("first");
        Check(custom.GetProperty("name").GetString()!.StartsWith("Custom theme ", StringComparison.Ordinal) &&
            custom.GetProperty("description").GetString() == "", "Browser hides imported theme metadata");
        await Send("theme", custom.GetProperty("index").GetInt32());
        Check((await Send("toggleTheme", false)).GetProperty("theme").GetInt32() ==
            (custom.GetProperty("dark").GetBoolean() ? 1 : 2), "Unpaired browser theme switches to opposite manual mode");
        await Send("theme", 0);
        Check(jobs.Count == 0 && mock.Calls == 0, "Browser theme operations never submit edits");
        await Send("folder", "forbidden", expected: 409);
        await Send("state");
        await Send("key", "forbidden", expected: 409);
        await Send("state");
        await Image("../unknown", "preview", 409);
        await Upload("../untrusted.png", 422);
        await Send("prompt", "Turn the daytime scene into a sunset.");
        await Send("parallel", 2);
        await Send("option", 0, field: "model");
        var single = await Send("import", ids: [await Upload("scene.png")]);
        var input = single.GetProperty("source").GetProperty("id").GetString()!;
        Check((await Image(input, "preview")).Length > 100 && editor.Queue.Parallelism == 2 &&
            editor.Model.SelectedIndex == 0 && !single.GetProperty("keyReady").GetBoolean(), "Shared input and settings");
        await Image(input, "download", 409);
        await Send("apply", expected: 409);
        Check(!editor.OwnedWindows.Any(), "A browser cannot open the key dialog");
        profile.SetKey(credential, false);
        await Send("state");
        editor.Prompt.Text = "Add pastel clouds.";
        await Send("apply", expected: 409);
        var shared = await Send("state");
        Check(mock.Calls == 0 && shared.GetProperty("prompt").GetString() == editor.Prompt.Text, "Stale paid action blocked");
        string? before = revision;
        await Send("apply");
        revision = before;
        await Send("apply", expected: 409);
        await Until(() => jobs.Count == 1 && jobs[0].IsSaved);
        Check(mock.Calls == 1 && mock.PrivateRequests && mock.Prompt == editor.Prompt.Text &&
            (await Image("job-1", "download")).SequenceEqual(mock.Result), "One edit, verified result");
        await Send("state");
        await Send("clear");
        await Image("job-1", "download", 409);
        var gallery = await Send("import", ids: [await Upload("A.png"), await Upload("B.png")], gallery: true);
        await Send("mode", "Combined");
        string first = gallery.GetProperty("images")[0].GetProperty("id").GetString()!;
        await Send("select", id: first);
        await Send("lock", id: first);
        await Send("rotation", true);
        await Send("selectAll");
        await Send("sort", 1);
        await Send("autoRetry", true);
        await Send("autoRetry", false);
        Check(editor.Queue.Jobs.Count == 0 && mock.Calls == 1 && editor.PickCount == 2 &&
            editor.RotationButton.IsChecked == true, "No side effects from browser selection and settings");
        await Send("apply");
        await Until(() => jobs.Count == 1 && jobs[0].IsSaved);
        await Send("state");
        await Send("reselect");
        Check(mock.Calls == 2 && editor.PickCount == 2 && editor.Queue.Parallelism == 2, "Shared reselect");

        string vanished = Path.Combine(root, ParentMarker, LeafMarker + "-temporary");
        editor.SetFolder(vanished);
        mock.DuringResponse = () => throw new HttpRequestException();
        await Send("state");
        await Send("import", ids: [await Upload("test.png")]);
        await Send("apply");
        await Until(() => jobs.Last().CanRetry);
        int original = jobs.Last().Number;
        await Send("state");
        await Send("retry", number: original);
        await Until(() => jobs.Last().CanRetry);
        Check(mock.Calls == 4 && jobs.Last().RetryOf == original, "Manual retry consumes one failed action");
        mock.DuringResponse = () =>
        {
            Directory.Delete(vanished);
            File.WriteAllText(vanished, "file");
        };
        await Send("state");
        await Send("retryFailed");
        await Until(() => jobs.Last().NeedsSave);
        int unsaved = jobs.Last().Number;
        await Send("state");
        await Send("retry", number: unsaved, expected: 409);
        Check((await Image($"job-{unsaved}", "download")).SequenceEqual(mock.Result), "Download an unsaved result");
        editor.SetFolder(profile.Defaults.Folder);
        await Send("state");
        await Send("save", number: unsaved);
        Check(jobs.Last().IsSaved && mock.Calls == 5, "Browser save recovery never resubmits");
        Toggle();
        await editor.BrowserShutdown;
        Check(editor.BrowserServer == null && !server.IsRunning && !editor.PairingPanel.IsVisible &&
            editor.PairCode.Text == "" && editor.SourceName.Text == "test.png" && jobs.Count == 4, "Stop preserves the desktop");
        await editor.StartBrowserAsync();
        server = editor.BrowserServer!;
        using var reconnect = new HttpClient(new HttpClientHandler { UseProxy = false, UseCookies = false });
        reconnect.DefaultRequestHeaders.Add("Origin", server.Address);
        reconnect.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        using var denied = await reconnect.PostAsync(server.Address + "/api", new StringContent("{}"));
        Check((int)denied.StatusCode == 401, "Old access cannot be reused after a desktop restart");
        editor.Close();
        await editor.BrowserShutdown;
        Check(!server.IsRunning && editor.BrowserServer == null, "Closing the editor revokes browser access");
        Console.WriteLine("Passed browser pairing, lifecycle, shared workspace, paid action and download checks.");
    }
}
