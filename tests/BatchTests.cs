using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;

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
        ToggleButton LockFor(int index) => window.Tiles.Children.OfType<ToggleButton>().Single(b =>
            b.IsVisible && AutomationProperties.GetAutomationId(b) == $"LockImage{index}");
        Check(LockFor(5).IsChecked == false && LockFor(1).IsChecked == false, "Combined picks begin unlocked");
        Click(LockFor(5));
        Check(LockFor(5).IsChecked == true && window.PickCount == 3, "Lock is independent of selection");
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
            window.PickCount == 1 && LockFor(5).IsChecked == true && !window.ApplyButton.IsEnabled && jobs[4].Identities.SequenceEqual(new[] { originals[5], originals[2], originals[1] }),
            "One combined job in visible pick order");
        await window.SelectImageAsync(2);
        Check(!window.ApplyButton.IsEnabled && window.BatchProblem.IsVisible, "Combined sources individually protected");
        Click(window.SingleButton);
        Check(window.Mode == BatchMode.Single && window.PickCount == 0 && !window.ApplyButton.IsEnabled, "Return to single");
        window.Prompt.Text = "Next prompt";
        window.SetFolder(Path.Combine(root, ParentMarker));
        window.Quality.SelectedIndex = 0;
        local.SetKey("offline-next", false);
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
        Check(window.ApplyButton.IsEnabled && window.PromptHint.Text!.Contains("16 paid requests") &&
            window.Tiles.Children.OfType<ToggleButton>().All(b => !b.IsVisible), "Large Split is available without locks");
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
        await TestLockedGroups(Path.Combine(root, "reuse"), originals, mock.Inputs);
        Console.WriteLine("Passed ordered Combined Batch, independent Split Batch, preflight, duplicate, capacity and responsive layout checks.");
    }

    private static async Task TestLockedGroups(string root, string[] paths, Dictionary<string, int> inputs)
    {
        var output = Path.Combine(root, "Pictures", "JAM APImagen");
        var other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
        foreach (string source in paths) File.Copy(source, Path.Combine(other, Path.GetFileName(source)));
        var local = new LocalProfile(Path.Combine(root, "profile"), "offline-lock", output);
        var mock = new LockHandler(inputs);
        var window = new MainWindow(local, new ImageClient(mock))
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(0, 0),
            Width = 1260, Height = 986
        };
        var jobs = window.Queue.Jobs;
        static void Click(Control control) => control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        IEnumerable<ToggleButton> Locks() => window.Tiles.Children.OfType<ToggleButton>().Where(b => b.IsVisible);
        ToggleButton LockFor(int i) => Locks().Single(b => AutomationProperties.GetAutomationId(b) == $"LockImage{i}");
        string Label(int i) => AutomationProperties.GetName(window.Tiles.Children.OfType<Button>()
            .Where(b => b.Classes.Contains("tile")).ElementAt(i))!;
        window.Show();
        window.Prompt.Text = LockHandler.Instruction;
        await window.ImportAsync(Path.GetDirectoryName(paths[0])!);
        await Settle(window);
        await Until(() => window.ReadyTiles == 6);
        Click(window.CombinedButton);
        await window.SelectImageAsync(0);
        Click(LockFor(0));
        await window.SelectImageAsync(1);
        Check(window.PickCount == 2 && LockFor(0).IsChecked == true && LockFor(1).IsChecked == false &&
            Locks().Count() == 2 && mock.Order.IsEmpty, "Only selected sources have locks");
        var blocked = Path.Combine(root, "blocked");
        File.WriteAllText(blocked, "fixture");
        window.SetFolder(blocked);
        await window.ApplyAsync();
        Check(window.PickCount == 2 && LockFor(0).IsChecked == true && mock.Order.IsEmpty, "Validation preserves locks");
        window.SetFolder(output);
        var validating = window.ApplyAsync();
        Click(window.StopButton);
        await validating;
        Check(jobs.Count == 0 && window.PickCount == 2 && mock.Order.IsEmpty, "Stop during validation retains picks");

        var work = new List<Task>();
        for (int i = 1; i <= 5; i++)
        {
            if (i != 1) await window.SelectImageAsync(i);
            if (i == 5) Click(LockFor(0));
            Check(window.ApplyButton.IsEnabled && window.PickCount == 2, "Reuse during previous requests");
            work.Add(window.ApplyAsync());
            await Until(() => jobs.Count == i);
            await window.ApplyAsync();
            Check(jobs.Count == i && jobs[i - 1].Identities.SequenceEqual(new[] { paths[0], paths[i] }) &&
                window.PickCount == (i == 5 ? 0 : 1) && !window.ApplyButton.IsEnabled, "No accidental extra locked-only edit");
            if (i < 5) Check(LockFor(0).IsChecked == true && Label(0).StartsWith("Selected 1 of 1"), "Retain base");
        }
        await Until(() => mock.Order.Count == 3);
        Check(window.Queue.Queued == 2 && window.Queue.Active == 3 && !Locks().Any(), "Unlock clears on submission");
        mock.Finish(2);
        await Until(() => jobs[1].CanRetry && mock.Order.Count == 4);
        Click(window.SplitButton);
        window.Prompt.Text = "Turn the afternoon into a lavender sunset. Keep the framing of each scene.";
        window.JobList.ScrollIntoView(0);
        await Settle(window);
        await Until(() => window.JobList.GetVisualDescendants().OfType<JobPreview>().Count(p => p.Source != null) >= 4);
        Check(window.Queue.Queued == 1 && window.Queue.Active == 3 && window.Queue.RetryCount == 1 &&
            !Locks().Any() && window.PickCount == 0 && window.StopButton.IsVisible, "Queue controls before capture");
        Capture(window, "queue", output);
        window.Width = 888;
        window.Height = 780;
        await Settle(window);
        window.JobList.ScrollIntoView(1);
        await Settle(window);
        var action = window.JobList.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext == jobs[1] &&
            Equals(b.Content, "Retry") && b.IsVisible);
        Check(action.IsEffectivelyVisible && action.Bounds.Width > 40 &&
            window.StopButton.Bounds.Right <= window.RetryFailedButton.Bounds.Left &&
            window.RetryFailedButton.Bounds.Right <= window.ClearButton.Bounds.Left &&
            window.ClearButton.Bounds.Right <= window.ResultActions.Bounds.Width + 1 &&
            window.Viewport.Extent.Width <= window.Viewport.Viewport.Width + 1,
            "Retry and result controls fit in the narrow layout");
        Capture(window, "compact-queue", output);
        window.Width = 1260;
        window.Height = 986;
        await window.ImportAsync(other);
        await Settle(window);
        Click(window.CombinedButton);
        await window.SelectImageAsync(1);
        await window.SelectImageAsync(3);
        Click(LockFor(3));
        await window.SelectImageAsync(4);
        Click(LockFor(4));
        Check(window.PickCount == 3 && Locks().Count() == 3, "Independent new lock set");
        window.Prompt.Text = "New directions";
        window.Quality.SelectedIndex = 0;
        window.SetFolder(Path.Combine(root, "alternate"));
        local.SetKey("offline-new-key", false);
        var retry = window.RetryEditAsync(jobs[1]);
        await window.RetryEditAsync(jobs[1]);
        Check(jobs.Count == 6 && jobs[^1].RetryOf == jobs[1].Number && window.Queue.Queued == 2 &&
            jobs[^1].Identities.SequenceEqual(new[] { paths[0], paths[2] }) && window.PickCount == 3 &&
            LockFor(3).IsChecked == true && LockFor(4).IsChecked == true, "Combined retry preserves live picks and appends once");
        mock.Finish(4);
        await Until(() => mock.Order.Count == 5);
        mock.Finish(5);
        await Until(() => mock.Order.Count == 6);
        mock.Finish(1);
        mock.Finish(3);
        await Task.WhenAll(work.Append(retry));
        Check(mock.Order.Skip(3).SequenceEqual(new[] { 4, 5, 2 }) && jobs[1].IsFailed &&
            jobs.Count(j => j.IsSaved) == 5 && jobs[^1].IsSaved &&
            Path.GetDirectoryName(jobs[^1].File) == output && Directory.GetFiles(output).Length == 5,
            "One ordered request per group, FIFO retry with original destination");
        foreach (var job in jobs.Where(j => j.IsSaved))
            Check(File.ReadAllBytes(job.File!).SequenceEqual(mock.Results[Array.IndexOf(paths, job.Identities[1])]),
                "Each combined result is associated with its own pair");

        // Keep the second and third picks after one three-source edit.
        window.SetFolder(output);
        window.Quality.SelectedIndex = 5;
        window.Prompt.Text = LockHandler.Instruction;
        local.SetKey("offline-lock", false);
        var multiple = window.ApplyAsync();
        await Until(() => jobs.Count == 7);
        Check(window.PickCount == 2 && Label(3).StartsWith("Selected 1 of 2") && Label(4).StartsWith("Selected 2 of 2"),
            "Multiple retained locks are renumbered in relative order");
        await multiple;
        Check(jobs[6].IsSaved && mock.Order.Count == 7, "Three originals in one edit");
        Click(window.SplitButton);
        Check(!Locks().Any() && window.PickCount == 2, "Split retains picks without locks");
        Click(window.CombinedButton);
        Check(Locks().All(b => b.IsChecked == false), "Locks reset on mode change");
        Click(LockFor(3));
        await window.ImportAsync(other);
        Check(window.Mode == BatchMode.Single && window.PickCount == 0 && !Locks().Any(), "No lock after folder import");
        window.Close();
        Console.WriteLine("Passed reusable Combined locks, unlock, cancellation, renumbering, independent groups and full combined retry.");
    }

    private sealed class LockHandler(Dictionary<string, int> inputs) : HttpMessageHandler
    {
        public const string Instruction = "Give the second landscape the colors of the first.";
        public readonly ConcurrentQueue<int> Order = new();
        public readonly byte[][] Results = Enumerable.Range(0, 6).Select(i => SampleArt.Series(i, true)).ToArray();
        private readonly TaskCompletionSource[] gates = Enumerable.Range(0, 6)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        private int second;
        public void Finish(int i) => gates[i].SetResult();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var body = json.RootElement;
            int[] images = body.GetProperty("images").EnumerateArray().Select(item =>
                inputs[item.GetProperty("image_url").GetString()!.Split(',')[1]]).ToArray();
            int i = images[1];
            bool retry = i == 2 && Interlocked.Increment(ref second) > 1;
            bool trio = images.SequenceEqual(new[] { 1, 3, 4 });
            Check((trio || images.Length == 2 && images[0] == 0) &&
                body.GetProperty("prompt").GetString() == Instruction && body.GetProperty("quality").GetString() == "max" &&
                request.Headers.Authorization?.Parameter == (retry ? "offline-new-key" : "offline-lock") &&
                !body.GetProperty("store").GetBoolean() && body.GetProperty("n").GetInt32() == 1,
                "One genuine edit of all intended sources");
            Order.Enqueue(i);
            if (!retry) await gates[i].Task.WaitAsync(token);
            if (!retry && i == 2) return new(HttpStatusCode.BadRequest);
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { data = new[] { new { b64_json = Results[i] } } }))
            };
        }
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
