using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;

namespace APImagen;

internal static partial class Program
{
    private static async Task TestBatches(string root)
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        var demo = Path.Combine(root, "Pictures", "JAM APImagen");
        var local = new LocalProfile(Path.Combine(root, "profile"), "offline-batch", demo);
        var files = Directory.CreateDirectory(Path.Combine(root, "scenes")).FullName;
        var originals = SampleArt.SceneNames.Select(name => Path.Combine(files, name + ".png")).ToArray();
        var mock = new BatchHandler();
        for (int i = 0; i < originals.Length; i++)
        {
            File.WriteAllBytes(originals[i], SampleArt.Series(i, false));
            using var sample = ImageFiles.Load(originals[i]);
            mock.Inputs.Add(Convert.ToBase64String(sample.Bytes), i);
        }
        var window = new MainWindow(local, new ImageClient(mock))
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(0, 0),
            Width = 1260, Height = 934
        };
        var jobs = window.Queue.Jobs;
        window.Show();
        await window.ImportAsync(files);
        await Settle(window);
        await Until(() => window.ReadyTiles == 6);
        static void Click(Control button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void CheckFit()
        {
            var actions = window.FileActions;
            Check(Grid.GetRow(actions) == 1 || window.ModeRow.Bounds.Right <= actions.Bounds.Left + 1,
                "Batch buttons cannot overlap paste and browse");
            Check(window.CombinedButton.Bounds.Width > 90 && window.SplitButton.Bounds.Width > 65 &&
                window.PaletteButton.Bounds.Left > window.AppearanceButton.Bounds.Left &&
                window.ImportButton.Bounds.Left > window.PaletteButton.Bounds.Left &&
                window.Viewport.Extent.Width <= window.Viewport.Viewport.Width + 1, "Header layout");
        }
        const string splitPrompt = "Turn the bright afternoon into a lavender sunset. Keep the framing of each scene.";
        const string combinedPrompt = "Use the balloon from image 1 above the dunes in image 2. Add the lighthouse from image 3 on a ridge in the distance. Use warm sunset colors.";
        window.Prompt.Text = splitPrompt;
        Click(window.SplitButton);
        await Task.WhenAll(new[] { 0, 1, 3, 4 }.Select(window.SelectImageAsync));
        await Settle(window);
        CheckFit();
        Check(window.Mode == BatchMode.Split && window.PickCount == 4 && window.PromptHint.Text!.Contains("4 paid requests") &&
            window.ApplyButton.IsEnabled && mock.Calls == 0, "Ready for four independent requests");
        var blocked = Path.Combine(root, LeafMarker);
        File.WriteAllText(blocked, "fixture");
        window.SetFolder(blocked);
        await window.ApplyAsync();
        Check(jobs.Count == 0 && mock.Calls == 0 && window.PickCount == 4 && HasNoDestination(window.Notice.Text),
            "Preflight failure retains selection without sending a partial batch");
        window.SetFolder(demo);
        var split = window.ApplyAsync();
        await window.ApplyAsync();
        await Until(() => mock.Active == 3);
        Check(window.PickCount == 0 && jobs.Count == 4 && jobs[3].State == EditState.Queued &&
            mock.Calls == 3 && mock.Requests.Values.All(v => v.Images.Length == 1 && v.Prompt == splitPrompt),
            "One queued and three overlapping, no duplicate");
        mock.Finish(1);
        await Until(() => jobs[1].IsSaved && mock.Calls == 4);
        Click(window.CombinedButton);
        window.Prompt.Text = combinedPrompt;
        await window.SelectImageAsync(5);
        await window.SelectImageAsync(1);
        await window.SelectImageAsync(2);
        await window.SelectImageAsync(1);
        await window.SelectImageAsync(1);
        Check(window.PickCount == 3 && window.PromptHint.Text!.Contains("1 paid request") &&
            window.ApplyButton.IsEnabled && mock.Calls == 4, "Combined order and cost");
        Click(window.SplitButton);
        Check(window.PickCount == 3 && window.PromptHint.Text!.Contains("3 paid requests"), "Switch keeps selection");
        Click(window.CombinedButton);
        await Settle(window);
        await Task.Delay(1000);
        CheckFit();
        Check(window.Mode == BatchMode.Combined && window.CombinedButton.IsChecked == true &&
            window.SplitButton.IsChecked == false && !window.BatchProblem.IsVisible &&
            window.Prompt.Text == combinedPrompt && window.Queue.Jobs.Count == 4, "Isolated batch capture");
        Capture(window, "quick-edit", demo);

        // Accept via shortcut. The fourth active job cannot run until a slot opens.
        var submit = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.Control };
        window.Prompt.RaiseEvent(submit);
        window.Prompt.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Enter });
        await Until(() => jobs.Count == 5);
        Check(submit.Handled && jobs[4].State == EditState.Queued && mock.Calls == 4 &&
            window.PickCount == 0 && jobs[4].Identities.SequenceEqual(new[] { originals[5], originals[2], originals[1] }),
            "One combined job in visible pick order");
        await window.SelectImageAsync(2);
        Check(!window.ApplyButton.IsEnabled && window.BatchProblem.IsVisible, "Combined sources individually protected");
        Click(window.SingleButton);
        Check(window.Mode == BatchMode.Single && window.PickCount == 0 && !window.ApplyButton.IsEnabled, "Return to single");
        window.Prompt.Text = "Next prompt";
        window.SetFolder(Path.Combine(root, ParentMarker));
        window.Quality.SelectedIndex = 0;
        local.SetKey("offline-next", false);
        File.Delete(originals[5]);
        mock.Finish(3, fail: true);
        await Until(() => mock.Requests.ContainsKey(6));
        var combined = mock.Requests[6];
        Check(combined.Images.SequenceEqual(new[] { 5, 2, 1 }) && combined.Prompt == combinedPrompt &&
            mock.Peak == 3 && mock.Calls == 5, "Exactly one ordered multi-image request after changes");
        mock.Finish(6);
        mock.Finish(4);
        mock.Finish(0);
        await split;
        await Until(() => !window.Queue.Busy);
        Check(jobs[2].State == EditState.Failed && HasNoDestination(jobs[2].Problem) &&
            jobs.Count(j => j.IsSaved) == 4 && mock.Calls == 5, "Independent failure with no fallback");
        foreach (var (job, reference) in new[] { (0, 0), (1, 1), (3, 4), (4, 6) })
        {
            var file = jobs[job].File!;
            Check(Path.GetDirectoryName(file) == demo && File.ReadAllBytes(file).SequenceEqual(mock.Results[reference]),
                "Exact saved output and captured destination");
        }
        Check(Directory.GetFiles(demo, "*.png").Length == 4, "One saved file per successful job");

        var many = Directory.CreateDirectory(Path.Combine(root, "limits")).FullName;
        for (int i = 0; i < 17; i++) File.Copy(originals[2], Path.Combine(many, $"{i:00}.png"));
        File.WriteAllText(Path.Combine(many, "broken.png"), "not an image");
        await window.ImportAsync(many);
        Click(window.CombinedButton);
        await Task.WhenAll(Enumerable.Range(0, 17).Select(window.SelectImageAsync));
        await window.ApplyAsync();
        Check(!window.ApplyButton.IsEnabled && window.BatchProblem.Text!.Contains("16") && window.PickCount == 17,
            "Seventeen sources blocked intact");
        await window.SelectImageAsync(0);
        Check(window.PickCount == 16 && window.ApplyButton.IsEnabled, "Sixteen prepared sources allowed");
        Click(window.SplitButton);
        await window.ApplyAsync();
        Check(!window.ApplyButton.IsEnabled && window.BatchProblem.Text!.Contains("12"), "Split cannot exceed queue");
        Click(window.ClearSelectionButton);
        await window.SelectImageAsync(1);
        await window.SelectImageAsync(17);
        await window.ApplyAsync();
        Check(window.PickCount == 2 && window.BatchProblem.IsVisible && !window.ApplyButton.IsEnabled &&
            jobs.Count == 5 && mock.Calls == 5, "Unreadable file blocks all submissions");
        await window.SelectImageAsync(17);
        window.SetFolder(demo);
        window.Quality.SelectedIndex = 5;
        window.Prompt.Text = splitPrompt;
        window.Width = 888;
        window.Height = 660;
        await Settle(window);
        CheckFit();
        Capture(window, "compact-batch", demo);
        Click(window.SplitButton);
        Check(window.Mode == BatchMode.Single && !window.ApplyButton.IsEnabled, "Active mode toggles off");
        await window.SelectImageAsync(2);
        Check(window.ApplyButton.IsEnabled && mock.Calls == 5, "Single image remains available");
        window.Close();
        Console.WriteLine("Passed ordered Combined Batch, independent Split Batch, preflight, duplicate, capacity and responsive layout checks.");
    }

    private sealed class BatchHandler : HttpMessageHandler
    {
        public readonly Dictionary<string, int> Inputs = [];
        public readonly ConcurrentDictionary<int, (int[] Images, string Prompt)> Requests = new();
        public readonly Dictionary<int, byte[]> Results = [];
        private readonly TaskCompletionSource<HttpResponseMessage>[] gates = Enumerable.Range(0, 7)
            .Select(_ => new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        private readonly Lock sync = new();
        private int active, calls;
        public int Calls { get { lock (sync) return calls; } }
        public int Active { get { lock (sync) return active; } }
        public int Peak { get; private set; }

        public void Finish(int index, bool fail = false)
        {
            if (fail)
            {
                gates[index].SetResult(new(HttpStatusCode.BadRequest) { Content = new StringContent(ParentMarker) });
                return;
            }
            var result = SampleArt.Series(index == 6 ? 5 : index, true);
            Results.Add(index, result);
            gates[index].SetResult(new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { data = new[] { new { b64_json = result } } }))
            });
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var value = json.RootElement;
            string Field(string name) => value.GetProperty(name).GetString()!;
            var inputs = value.GetProperty("images").EnumerateArray().Select(item =>
                Inputs[item.GetProperty("image_url").GetString()!.Split(',')[1]]).ToArray();
            int index = inputs.Length == 1 ? inputs[0] : 6;
            Check(value.EnumerateObject().Count() == 9 && !value.GetProperty("store").GetBoolean() &&
                value.GetProperty("n").GetInt32() == 1 && Field("output_format") == "png" &&
                new EditOptions(Field("model"), Field("quality"), Field("complexity"), Field("moderation")) == EditOptions.Default &&
                request.Headers.Authorization?.Parameter == "offline-batch" && HasNoDestination(value.GetRawText()),
                "Frozen private batch settings and key");
            lock (sync)
            {
                calls++;
                Peak = Math.Max(Peak, ++active);
                Check(Requests.TryAdd(index, (inputs, Field("prompt"))), "Unexpected duplicate edit");
            }
            try { return await gates[index].Task.WaitAsync(token); }
            finally { lock (sync) active--; }
        }
    }
}
