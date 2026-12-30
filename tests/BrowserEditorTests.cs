using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

namespace APImagen;

internal static partial class Program
{
    private static async Task TestBrowserEditor(string root)
    {
        const string credential = "offline-browser";
        var mock = new MockEdit(SampleArt.Landscape(true));
        var profile = new LocalProfile(Path.Combine(root, "profile"), null, Path.Combine(root, ParentMarker, LeafMarker));
        var defaults = Path.Combine(Directory.CreateDirectory(root).FullName, "JAM Themes.json");
        File.Copy(ThemeLibrary.DefaultPath, defaults);
        var editor = new MainWindow(profile, new ImageClient(mock), defaultPath: defaults) { ShowActivated = false, ShowInTaskbar = false };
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
                    !body.Contains("pairedThemeId") && !body.Contains("browser-theme.json") &&
                    !body.Contains("private-export"), "Only safe browser fields");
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
        foreach (var card in cards.EnumerateArray())
        foreach (string variant in new[] { "first", "second" })
        {
            var sampleColors = card.GetProperty(variant);
            var theme = editor.Appearance.Library.Themes[sampleColors.GetProperty("index").GetInt32() - 3];
            var colors = sampleColors.GetProperty("colors");
            foreach (var role in new[] { "appBackground", "surface", "primaryText", "primaryAction", "onPrimaryAction" })
            {
                var color = role switch
                {
                    "primaryText" => Appearance.Readable(theme, role, theme["surface"]),
                    "onPrimaryAction" => Appearance.Readable(theme, role, theme["primaryAction"]),
                    _ => theme[role]
                };
                Check(colors.GetProperty(role).GetString() == $"#{color.R:X2}{color.G:X2}{color.B:X2}",
                    "Browser prompt preview uses the candidate's colors");
            }
        }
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
        // A paired client can request a native prompt, never choose a local
        // file or confirm the operation. Supply synthetic picker results only
        // after the correct native button appears and is activated locally.
        static Button LocalButton(ThemeManager window, string caption) => window.GetVisualDescendants()
            .OfType<Button>().Single(b => Equals(b.Content, caption) && b.IsEffectivelyEnabled && b.IsVisible);
        static void ClickLocal(ThemeManager window, string caption) =>
            LocalButton(window, caption).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task<ThemeManager> Request(object request)
        {
            var response = await Send("manageTheme", request);
            var manager = editor.OwnedWindows.OfType<ThemeManager>().Single();
            await Until(() => manager.IsLoaded);
            Check(response.GetProperty("themeManagerOpen").GetBoolean() && manager.IsVisible &&
                LocalButton(manager, "Cancel").Bounds.Width > 0, "Handoff waits for a local decision");
            return manager;
        }
        async Task Finish(ThemeManager manager, string caption = "Close")
        {
            ClickLocal(manager, caption);
            await Until(() => !manager.IsVisible);
            Check(!(await Send("state")).GetProperty("themeManagerOpen").GetBoolean(), "Browser sees manager close");
        }

        string handle = cards[0].GetProperty("second").GetProperty("handle").GetString()!;
        var requestAdd = new { operation = "add" };
        foreach (var invalid in new object[] { new { operation = "add", path = "browser-theme.json" },
            new { operation = "remove", handle, confirm = true }, new { operation = "delete", handle },
            new { operation = "single", handle = "private-theme-marker-id" }, new { operation = "split" } })
        {
            await Send("manageTheme", invalid, expected: 400);
            await Send("state");
        }
        await Send("manageTheme", new { operation = "remove", handle = new string('0', 32) }, expected: 409);
        await Send("state");
        Check(!editor.OwnedWindows.Any(), "No native dialog for invalid or unknown targets");
        var pending = await Request(requestAdd);
        await Send("manageTheme", requestAdd, expected: 409);
        Check(editor.OwnedWindows.Count == 1 && editor.Appearance.Library.Themes.Count == 26, "No stacked requests");
        int opened = 0;
        pending.ChooseLocalPath = options =>
        {
            if (options is FilePickerOpenOptions) opened++;
            return Task.FromResult<string?>(sample);
        };
        ClickLocal(pending, "Add themes…");
        await Until(() => editor.Appearance.Library.Themes.Count == 27);
        Check(opened == 1 && new ThemeLibrary(profile.ProfileDirectory).Themes.Count == 27, "Local import persists");
        await Finish(pending);
        var currentRevision = revision;
        revision = initial.GetProperty("revision").GetString();
        await Send("manageTheme", requestAdd, expected: 409);
        await Send("theme", light, expected: 409);
        revision = currentRevision;
        Check(!editor.OwnedWindows.Any(), "Reject stale management requests");
        // Even a replacement of the installed file can carry private labels.
        // Reopening reads the files independently and invalidates the prior revision.
        File.WriteAllText(defaults, new System.Text.Json.Nodes.JsonObject
        {
            ["themes"] = new System.Text.Json.Nodes.JsonArray(addition.DeepClone())
        }.ToJsonString());
        var changed = await Send("themes");
        Check(changed.GetProperty("cards").GetArrayLength() == 1, "Personal override hides a replaced default");
        await Send("theme", light, expected: 409);
        await Send("state");
        addition["id"] = "private-theme-marker-alternate";
        File.WriteAllText(defaults, new System.Text.Json.Nodes.JsonObject
        {
            ["themes"] = new System.Text.Json.Nodes.JsonArray(addition.DeepClone())
        }.ToJsonString());
        var redacted = (await Send("themes")).GetProperty("cards");
        Check(redacted.GetArrayLength() == 2 && redacted.EnumerateArray().All(c =>
            c.GetProperty("first").GetProperty("name").GetString()!.StartsWith("Custom theme ")),
            "Browser redacts both editable sources");
        File.Delete(defaults);
        Check((await Send("themes")).GetProperty("cards").GetArrayLength() == 1, "Browser with personal themes only");
        File.Copy(ThemeLibrary.DefaultPath, defaults);
        var restoredCards = (await Send("themes")).GetProperty("cards");
        handle = restoredCards.EnumerateArray().Single(c => c.GetProperty("second").ValueKind != JsonValueKind.Null &&
            c.GetProperty("second").GetProperty("name").GetString() == "Apple")
            .GetProperty("second").GetProperty("handle").GetString()!;
        await Send("state");
        var custom = (await Send("themes")).GetProperty("cards").EnumerateArray()
            .Single(c => c.GetProperty("second").ValueKind == JsonValueKind.Null).GetProperty("first");
        Check(custom.GetProperty("name").GetString()!.StartsWith("Custom theme ", StringComparison.Ordinal) &&
            custom.GetProperty("description").GetString() == "", "Browser hides imported theme metadata");
        await Send("theme", custom.GetProperty("index").GetInt32());
        Check((await Send("toggleTheme", false)).GetProperty("theme").GetInt32() ==
            (custom.GetProperty("dark").GetBoolean() ? 1 : 2), "Unpaired browser theme switches to opposite manual mode");
        await Send("theme", 0);
        string customHandle = custom.GetProperty("handle").GetString()!;
        await Send("manageTheme", new { operation = "pair", handle = customHandle }, expected: 409);
        await Send("state");
        var exports = Directory.CreateDirectory(Path.Combine(root, "private-export")).FullName;
        foreach (var (operation, caption, count) in new[]
        {
            ("single", "Export theme…", 1), ("pair", "Export light and dark together…", 2),
            ("split", "Export light and dark separately…", 2), ("collection", "Export collection…", 27)
        })
        {
            var target = operation == "split" ? Directory.CreateDirectory(Path.Combine(exports, operation)).FullName
                : Path.Combine(exports, operation + ".json");
            pending = await Request(operation == "collection" ? new { operation } : new { operation, handle });
            Check(!File.Exists(target) && !Directory.EnumerateFiles(Path.GetDirectoryName(target)!, operation + ".json").Any(),
                "No write before local approval");
            int chosenPath = 0;
            pending.ChooseLocalPath = options =>
            {
                if (operation == "split" ? options is FolderPickerOpenOptions : options is FilePickerSaveOptions) chosenPath++;
                return Task.FromResult<string?>(target);
            };
            ClickLocal(pending, caption);
            await Finish(pending);
            string[] paths = operation == "split" ? Directory.GetFiles(target, "*.json") : [target];
            var records = paths.SelectMany(file => ThemeFile.Read(file, out _)["themes"]!.AsArray()).ToArray();
            Check(chosenPath == 1 && paths.Length == (operation == "split" ? 2 : 1) && records.Length == count &&
                records[0]!["pairedThemeId"] != null && (operation != "single" || records[0]!["appearance"]!.ToString() == "dark") &&
                (operation != "pair" || records[0]!["appearance"]!.ToString() == "light"), "Correct native export");
        }
        var remove = new { operation = "remove", handle = customHandle };
        pending = await Request(remove);
        await Finish(pending, "Cancel");
        Check(new ThemeLibrary(profile.ProfileDirectory).Themes.Count == 27, "Cancel leaves the library unchanged");
        pending = await Request(remove);
        ClickLocal(pending, "Remove");
        await Finish(pending);
        Check(new ThemeLibrary(profile.ProfileDirectory).Themes.Count == 26 &&
            (await Send("themes")).GetProperty("cards").GetArrayLength() == 13 &&
            File.Exists(sample), "Native removal persists, source remains and browser catalog refreshes");
        await Send("manageTheme", remove, expected: 409);
        await Send("state");
        pending = await Request(requestAdd);
        await Finish(pending, "Block theme requests");
        await Send("manageTheme", requestAdd, expected: 409);
        await Send("state");
        Check(!editor.OwnedWindows.Any() && jobs.Count == 0 && mock.Calls == 0,
            "Server-session block and no edit submissions");
        Console.WriteLine("Passed all six paired browser theme handoffs, local decisions, privacy and persistence.");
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
