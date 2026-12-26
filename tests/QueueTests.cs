using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;

namespace APImagen;

internal static partial class Program
{
    private const int LongCount = 25, StopCount = 9;
    private const string QueuePrompt = "Make each tile a different shade of blue.";
    private const string NextPrompt = "Use a warm shade of orange.";

    private abstract class TileHandler : HttpMessageHandler
    {
        public readonly Dictionary<string, int> Inputs = [];
        public readonly List<byte[]> Results = [];

        public void WriteTile(string path, int i)
        {
            using var tile = new SKBitmap(16, 8);
            tile.Erase(new SKColor((byte)i, 45, 90));
            using var input = tile.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, input.ToArray());
            using var prepared = ImageFiles.Load(path);
            Inputs.Add(Convert.ToBase64String(prepared.Bytes), i);
            tile.Erase(new SKColor((byte)i, 120, 210));
            using var result = tile.Encode(SKEncodedImageFormat.Png, 100);
            Results.Add(result.ToArray());
        }
    }

    private static async Task TestLongQueue(string root)
    {
        var first = Directory.CreateDirectory(Path.Combine(root, "tiles")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(root, "more")).FullName;
        var destination = Path.Combine(root, ParentMarker, LeafMarker);
        var alternate = Path.Combine(root, "alternate");
        var profile = new LocalProfile(Path.Combine(root, "profile"), "offline-queue", destination);
        var mock = new LongQueueHandler();
        string Source(int i) => Path.Combine(i < LongCount ? first : second, $"tile-{i:00}.png");
        for (int i = 0; i < LongCount + StopCount; i++) mock.WriteTile(Source(i), i);

        var window = new MainWindow(profile, new ImageClient(mock))
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(0, 0),
            Width = 980, Height = 710
        };
        var jobs = window.Queue.Jobs;
        window.Show();
        window.Concurrency.SelectedIndex = 2;
        static void Click(Control button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task SelectAll(string folder, int count)
        {
            int calls = mock.Calls;
            await window.ImportAsync(folder);
            if (window.Mode != BatchMode.Split) Click(window.SplitButton);
            await Until(() => window.SelectAllButton.IsVisible && window.SelectAllButton.IsEnabled);
            Click(window.SelectAllButton);
            await Until(() => window.ApplyButton.IsEnabled && window.PickCount == count);
            Check(window.RequestCount.Text!.Contains($"{count} paid requests") && mock.Calls == calls,
                "Select all shows the complete cost and sends nothing");
        }

        window.Prompt.Text = QueuePrompt;
        await SelectAll(first, LongCount);
        var drain = window.ApplyAsync();
        await Until(() => mock.Active == 3);
        Check(jobs.Count == LongCount && window.Queue.Queued == LongCount - 3 && window.Queue.Active == 3 &&
            jobs.Take(3).All(job => job.State == EditState.Editing) && jobs.Skip(3).All(job =>
                job.State == EditState.Queued && job.Preview != null && job.TemporaryThumbnail == null) &&
            window.PickCount == 0 &&
            window.ImportButton.IsEnabled && window.Quality.IsEnabled && !window.Prompt.IsReadOnly,
            "One large selection accepted with three real requests and an editable workspace");

        await Settle(window);
        int realized = window.JobList.GetVisualDescendants().OfType<JobPreview>().Count();
        Check(realized > 0 && realized < jobs.Count, "Long results list only realizes nearby previews");
        window.JobList.ScrollIntoView(LongCount - 1);
        await Settle(window);
        await Until(() => window.JobList.GetVisualDescendants().OfType<JobPreview>().Any(p =>
            p.DataContext == jobs[^1] && p.Source != null));
        // Replace one queued image with a different valid image and remove another.
        // The other entries must retain the original prompt, key, options and destination.
        File.WriteAllBytes(Source(20), File.ReadAllBytes(Source(19)));
        File.Delete(Source(21));
        window.SetFolder(alternate);
        window.Prompt.Text = NextPrompt;
        window.Model.SelectedIndex = window.Quality.SelectedIndex = window.Moderation.SelectedIndex = 0;
        window.Complexity.SelectedIndex = 1;
        profile.SetKey("offline-next-queue", false);
        mock.Finish(1);
        await Until(() => jobs[1].IsSaved && mock.Requested.ContainsKey(3));
        // Hold two slots so each subsequent entry must begin as soon as one slot frees.
        await Until(() => jobs.Skip(3).All(job => !job.IsBusy));
        Check(jobs[0].IsBusy && jobs[2].IsBusy && jobs[^1].IsSaved && mock.Active == 2 &&
            mock.Peak == 3 && mock.Calls == LongCount - 2 && !mock.Requested.ContainsKey(20) &&
            !mock.Requested.ContainsKey(21), "Changed and missing sources skipped without stalling later jobs");
        mock.Finish(2);
        mock.Finish(0);
        await drain;

        void CheckResult(int i)
        {
            var job = jobs[i];
            Check(job.IsSaved && job.Name == Path.GetFileName(Source(i)) && job.File != null &&
                job.UnsavedPng == null && job.TemporaryThumbnail == null && job.Preview?.Path == job.File &&
                Path.GetDirectoryName(job.File) == (i < LongCount ? destination : alternate) &&
                File.ReadAllBytes(job.File).SequenceEqual(mock.Results[i]),
                "Independent saved output retains its source and destination");
        }
        for (int i = 0; i < LongCount; i++)
        {
            if (i is 6 or 20 or 21)
                Check(jobs[i].State == EditState.Failed && jobs[i].Submitted == (i == 6) &&
                    jobs[i].File == null && HasNoDestination(jobs[i].Problem),
                    "Safe per-job failure without output");
            else CheckResult(i);
        }
        Check(!window.Queue.Busy && !window.Queue.HasUnsaved && mock.Requested.ContainsKey(6) &&
            window.Queue.Saved == LongCount - 3 && window.Queue.Failed == 3 &&
            Directory.GetFiles(destination).Length == LongCount - 3, "Full drain with one rejected request and no retries");

        await SelectAll(second, StopCount);
        var stopped = window.ApplyAsync();
        await Until(() => mock.Active == 3 && window.StopButton.IsEnabled);
        Click(window.StopButton);
        await Until(() => jobs.Count == LongCount + StopCount &&
            jobs.Skip(LongCount + 3).All(job => job.State == EditState.Stopped));
        Check(jobs.Skip(LongCount).Take(3).All(job => job.State == EditState.Editing) &&
            mock.Active == 3 && mock.Calls == LongCount + 1, "Stop leaves all three active requests intact");
        for (int i = 0; i < 3; i++) mock.Finish(LongCount + i);
        await stopped;
        for (int i = 0; i < 3; i++) CheckResult(LongCount + i);
        CheckResult(0);
        Check(!window.Queue.Busy && mock.Peak == 3 && mock.Calls == LongCount + 1 &&
            window.Queue.Stopped == StopCount - 3 && window.Queue.Saved == LongCount && window.Queue.RetryCount == 3 &&
            jobs.Skip(LongCount + 3).All(job => job.State == EditState.Stopped && !job.Submitted && job.File == null) &&
            Directory.GetFiles(alternate).Length == 3 && Directory.GetFiles(destination).Length == LongCount - 3,
            "Stopped entries stay unsubmitted and previously saved files remain untouched");
        window.Close();
        Console.WriteLine("Passed long Split queue, frozen inputs, three-way overlap, full drain and stop-pending checks.");
        await TestQueueRetry(Path.Combine(root, "retry"), first, mock);
        await TestBulkRetry(Path.Combine(root, "retry-all"), first, mock);
        await TestLiveQueue(Path.Combine(root, "live"));
    }

    private static async Task TestLiveQueue(string root)
    {
        var input = Directory.CreateDirectory(Path.Combine(root, "hundred")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(root, "pending")).FullName;
        var destination = Path.Combine(root, ParentMarker, LeafMarker);
        var profile = new LocalProfile(Path.Combine(root, "profile"), "offline-queue", destination);
        var mock = new LiveQueueHandler();
        string Source(int i) => Path.Combine(i < 100 ? input : other, $"tile-{i:000}.png");
        for (int i = 0; i < 106; i++) mock.WriteTile(Source(i), i);
        var window = new MainWindow(profile, new ImageClient(mock))
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(0, 0),
            Width = 980, Height = 710
        };
        var queue = window.Queue;
        var jobs = queue.Jobs;
        var limit = window.Concurrency;
        var auto = window.AutoRetryButton;
        static void Click(Control button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task SelectAll(string folder, int count)
        {
            await window.ImportAsync(folder);
            if (window.Mode != BatchMode.Split) Click(window.SplitButton);
            Click(window.SelectAllButton);
            await Until(() => window.PickCount == count && window.ApplyButton.IsEnabled);
        }

        window.Show();
        window.Prompt.Text = QueuePrompt;
        await SelectAll(input, 100);
        Check(limit.ItemCount == 10 && limit.SelectedIndex == 4 && auto.IsChecked == false && mock.Order.IsEmpty,
            "Concurrency defaults to five and automatic paid retries require opt-in");
        var original = window.ApplyAsync();
        await Until(() => mock.Active == 5);
        await Settle(window);
        double Left(Control control) => control.TranslatePoint(default, window)!.Value.X;
        Check(limit.IsEffectivelyVisible && limit.IsEnabled && limit.Bounds.Width > 0 &&
            Left(window.FolderButton) + window.FolderButton.Bounds.Width <= Left(limit) + 1 &&
            auto.IsEffectivelyVisible && auto.IsEnabled && auto.Bounds.Width > 0 &&
            Left(auto) + auto.Bounds.Width <= Left(window.RetryFailedButton) + 1 &&
            queue.Queued == 95 && mock.Order.Order().SequenceEqual(Enumerable.Range(0, 5)),
            "Live controls fit beside Change and Retry failed while five edits overlap");

        // Lower the limit on the same dispatcher turn, before the extra preparations
        // can send. Those jobs must wait again in their original order.
        limit.SelectedIndex = 9;
        limit.SelectedIndex = 4;
        await Until(() => queue.Active == 5 && queue.Queued == 95);
        Check(mock.Order.Count == 5 && jobs.Skip(5).All(job => job.State == EditState.Queued),
            "Lowering during preparation prevents additional submissions");
        auto.IsChecked = true;
        window.Prompt.Text = NextPrompt;
        window.Quality.SelectedIndex = 0;
        window.SetFolder(Path.Combine(root, "alternate"));
        mock.Finish(0);
        await Until(() => jobs.Count == 101 && mock.Order.Contains(5));
        mock.Finish(5);
        await Until(() => jobs.Count == 102 && mock.Active == 5 && mock.Order.Contains(6));
        Check(mock.Active == 5 && queue.Active == 5 && queue.Queued == 95 && queue.RetryCount == 0 &&
            jobs[100].RetryOf == jobs[0].Number && jobs[101].RetryOf == jobs[5].Number &&
            jobs.Skip(100).All(job => job.State == EditState.Queued) &&
            jobs[0].RetryData == null && jobs[5].RetryData == null,
            "Rejection and missing output append once behind waiting edits without losing a slot");
        await window.RetryFailedAsync();
        await window.RetryEditAsync(jobs[0]);
        limit.SelectedIndex = 9;
        await Until(() => mock.Active == 10);
        Check(queue.Active == 10 && queue.Queued == 90 && jobs.Count == 102 &&
            mock.Order.Order().SequenceEqual(Enumerable.Range(0, 12)),
            "Increasing the live limit fills all ten slots without duplicate manual retries");
        limit.SelectedIndex = 0;
        foreach (int i in Enumerable.Range(1, 10).Where(i => i != 5)) mock.Finish(i);
        await Until(() => queue.Saved == 9);
        Check(mock.Active == 1 && mock.Order.Count == 12 && jobs[11].State == EditState.Editing &&
            queue.Queued == 90 && queue.Stopped == 0, "Lowering the limit waits for active edits without cancellation");
        // While job 11 holds the only slot, take the next input temporarily offline.
        // Hold 13 until the failed preparation has been appended at the very end.
        string moved = Path.Combine(root, "temporarily-unavailable.png");
        File.Move(Source(12), moved);
        mock.Finish(11);
        await Until(() => jobs.Count == 103 && mock.Order.Contains(13));
        Check(jobs[12].IsFailed && !jobs[12].Submitted && !mock.Order.Contains(12) &&
            jobs[102].RetryOf == jobs[12].Number && jobs[102].State == EditState.Queued,
            "A failed preparation gets a single retry at the tail without uploading anything");
        File.Move(moved, Source(12));
        mock.Finish(13);
        await original;
        await Until(() => !queue.Busy && queue.RetryCount == 1);
        // Only the single-slot portion has deterministic transport arrival order.
        Check(mock.Order.Skip(12).SequenceEqual(Enumerable.Range(13, 87).Concat([0, 5, 12])) &&
            jobs.Count == 103 && queue.Failed == 4 && queue.Saved == 99 && jobs[102].IsSaved &&
            File.ReadAllBytes(jobs[102].File!).SequenceEqual(mock.Results[12]) &&
            jobs[100].CanRetry && jobs[101].IsSaved && mock.OriginalSettings &&
            Path.GetDirectoryName(jobs[101].File) == destination &&
            File.ReadAllBytes(jobs[101].File!).SequenceEqual(mock.Results[5]),
            "FIFO retries keep the original inputs, prompt, settings and destination and never retry themselves");
        await window.RetryEditAsync(jobs[100]);
        await Until(() => jobs[103].CanRetry);
        Check(jobs.Count == 104 && jobs[103].RetryOf == jobs[100].Number && mock.Order.Count == 103 && !queue.Busy,
            "A failed manual retry cannot restart the automatic retry cycle");
        await window.RetryEditAsync(jobs[103]);
        Check(jobs.Count == 105 && jobs[104].RetryOf == jobs[103].Number && jobs[104].IsSaved &&
            queue.Saved == 100 && queue.RetryCount == 0 && mock.Order.Count == 104 && mock.Order.Last() == 0 &&
            Directory.GetFiles(destination).Length == 100 && mock.OriginalSettings,
            "Manual retry remains available after the single automatic retry fails");

        Click(window.ClearButton);
        limit.SelectedIndex = 2;
        await SelectAll(other, 6);
        var stopping = window.ApplyAsync();
        await Until(() => mock.Active == 3);
        await Settle(window);
        File.Delete(Source(103));
        mock.Finish(100);
        await Until(() => jobs.Count == 8 && mock.Order.Contains(104));
        Check(jobs[6].RetryOf == jobs[0].Number && jobs[6].State == EditState.Queued &&
            jobs[7].RetryOf == jobs[3].Number && jobs[7].State == EditState.Queued &&
            jobs[3].IsFailed && !jobs[3].Submitted && !mock.Order.Contains(103),
            "Transport error and missing input each append one retry");
        Click(window.StopButton);
        foreach (int i in new[] { 101, 102, 104 }) mock.Finish(i);
        await stopping;
        await Until(() => !queue.Busy);
        Check(jobs.Count == 8 && jobs[1].IsFailed && queue.Saved == 2 && queue.Stopped == 3 &&
            jobs.Skip(5).All(job => !job.Submitted && job.State == EditState.Stopped) && mock.Order.Count == 108,
            "Stop pending cancels waiting retries and suppresses new ones from in-flight failures");

        var blocked = Path.Combine(root, "blocked");
        window.SetFolder(blocked);
        auto.IsChecked = true;
        await window.LoadSourceAsync(() => ImageFiles.Load(Source(105)));
        var save = window.ApplyAsync();
        await Until(() => mock.Order.Contains(105));
        Directory.Delete(blocked);
        File.WriteAllText(blocked, "fixture");
        mock.Finish(105);
        await save;
        var unsaved = jobs[^1];
        Check(jobs.Count == 9 && unsaved.NeedsSave && !unsaved.CanRetry && !queue.Busy,
            "An unsaved image never triggers an automatic generation");
        window.SetFolder(destination);
        await window.RetrySaveAsync(unsaved);
        Check(unsaved.IsSaved && mock.Order.Count == 109 && !queue.HasUnsaved &&
            File.ReadAllBytes(unsaved.File!).SequenceEqual(mock.Results[105]),
            "Retry save uses the returned image without an additional request");
        window.Close();
        Console.WriteLine("Passed live queue limits, 100 edits, FIFO automatic retries, stopping and save recovery.");
    }

    private sealed class LiveQueueHandler : TileHandler
    {
        private readonly TaskCompletionSource[] gates = Enumerable.Range(0, 106)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        private readonly int[] attempts = new int[106];
        private int active, changed;
        public readonly ConcurrentQueue<int> Order = new();
        public int Active => Volatile.Read(ref active);
        public bool OriginalSettings => Volatile.Read(ref changed) == 0;
        public void Finish(int index) => gates[index].SetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var body = json.RootElement;
            string Field(string name) => body.GetProperty(name).GetString()!;
            string url = body.GetProperty("images").EnumerateArray().Single().GetProperty("image_url").GetString()!;
            int index = Inputs[url.Split(',')[1]];
            if (index < 100 && (Field("prompt") != QueuePrompt || !HasNoDestination(body.GetRawText()) ||
                new EditOptions(Field("model"), Field("quality"), Field("complexity"), Field("moderation")) != EditOptions.Default))
                Interlocked.Exchange(ref changed, 1);
            int attempt = Interlocked.Increment(ref attempts[index]);
            Order.Enqueue(index);
            Interlocked.Increment(ref active);
            try
            {
                if (index is < 12 or 13 or >= 100) await gates[index].Task.WaitAsync(token);
                if (index == 0 && attempt <= 3) return new(HttpStatusCode.BadRequest);
                if (index == 5 && attempt == 1) return new(HttpStatusCode.OK) { Content = new StringContent("{}") };
                if (index is 100 or 101 && attempt == 1) throw new HttpRequestException();
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { data = new[] { new { b64_json = Results[index] } } }))
                };
            }
            finally { Interlocked.Decrement(ref active); }
        }
    }

    private static async Task TestQueueRetry(string root, string originalTiles, LongQueueHandler fixtures)
    {
        var input = Directory.CreateDirectory(Path.Combine(root, "tiles")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
        var destination = Path.Combine(root, ParentMarker, LeafMarker);
        var alternate = Path.Combine(root, "alternate");
        string Source(int index) => Path.Combine(input, $"tile-{index:00}.png");
        for (int i = 0; i < 6; i++) File.Copy(Path.Combine(originalTiles, Path.GetFileName(Source(i))), Source(i));
        File.Copy(Source(5), Path.Combine(other, Path.GetFileName(Source(0))));
        var profile = new LocalProfile(Path.Combine(root, "profile"), "offline-before", destination);
        var mock = new QueueRetryHandler(fixtures);
        var window = new MainWindow(profile, new ImageClient(mock))
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(0, 0),
            Width = 1140, Height = 840
        };
        var jobs = window.Queue.Jobs;
        window.Show();
        window.Concurrency.SelectedIndex = 2;
        window.Prompt.Text = QueuePrompt;
        await window.ImportAsync(input);
        window.SplitButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.SelectAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => window.ApplyButton.IsEnabled && window.PickCount == 6);
        var original = window.ApplyAsync();
        await Until(() => mock.Order.Count == 3);
        mock.Finish(0);
        await Until(() => jobs[0].CanRetry && mock.Order.Count == 4);
        var failed = jobs[0];
        Check(failed.State == EditState.Failed && window.Queue.Queued == 2 && window.Queue.Active == 3,
            "Rejected request offers a manual retry while older jobs wait");
        var fields = typeof(FailedRequest).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Check(fields.All(field => field.FieldType == typeof(Preferences) || field.FieldType == typeof(SourceStamp[]) ||
            field.FieldType == typeof(ImageInput)) && failed.RetryData?.Clipboard == null,
            "Failed edit data cannot retain a key or authenticated request group");

        // Even the replacement gallery has the same first filename with different content.
        await window.ImportAsync(other);
        window.Prompt.Text = NextPrompt;
        window.Model.SelectedIndex = window.Quality.SelectedIndex = window.Moderation.SelectedIndex = 0;
        window.Complexity.SelectedIndex = 1;
        window.SetFolder(alternate);
        profile.SetKey("offline-after", false);
        await Settle(window);
        window.JobList.ScrollIntoView(0);
        await Settle(window);
        var retry = window.JobList.GetVisualDescendants().OfType<Button>().Single(button =>
            ReferenceEquals(button.DataContext, failed) && Equals(button.Content, "Retry") && button.IsVisible);
        Check(retry.IsEnabled && retry.Bounds.Width > 0, "Visible Retry action for the failed job");
        retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var duplicate = window.RetryEditAsync(failed);
        await Until(() => jobs.Count >= 7);
        var replacement = jobs[6];
        Check(jobs.Count == 7 && !failed.CanRetry && failed.RetryData == null &&
            failed.State == EditState.Failed && failed.RetriedAs == replacement.Number &&
            replacement.RetryOf == failed.Number && replacement.Name == failed.Name &&
            replacement.Identities.SequenceEqual(new[] { Source(0) }) && window.Queue.Queued == 3 &&
            jobs.Skip(4).All(job => job.State == EditState.Queued) && mock.Order.Count == 4,
            "Retry appends once after all pending entries and keeps the failed history");

        // Leave two jobs active. The last available slot must run the two older
        // requests first, then the retry with its original inputs and the current key.
        mock.Finish(3);
        await Until(() => !replacement.IsBusy);
        Check(mock.Order.Skip(3).SequenceEqual(new[] { 3, 4, 5, 0 }) && jobs[1].IsBusy && jobs[2].IsBusy &&
            replacement.IsSaved && replacement.File != null && Path.GetDirectoryName(replacement.File) == destination &&
            File.ReadAllBytes(replacement.File).SequenceEqual(fixtures.Results[0]) &&
            failed.State == EditState.Failed && !failed.CanRetry && !replacement.CanRetry,
            "Manual retry preserves FIFO, original destination and result association");
        mock.Finish(1);
        mock.Finish(2);
        await Task.WhenAll(original, duplicate);
        await Settle(window);

        Check(jobs[4].CanRetry && jobs[5].CanRetry, "Other failures remain independently retryable");
        File.WriteAllBytes(Source(4), File.ReadAllBytes(Source(3)));
        File.Delete(Source(5));
        foreach (int index in new[] { 4, 5 })
        {
            await window.RetryEditAsync(jobs[index]);
            var refused = jobs[^1];
            Check(refused.RetryOf == jobs[index].Number && refused.State == EditState.Failed &&
                !refused.Submitted && refused.File == null && HasNoDestination(refused.Problem) &&
                mock.Calls == 7, "Changed or missing original blocks an upload on retry");
        }
        Check(!window.Queue.Busy && jobs.Count == 9 && jobs.Count(job => job.IsSaved) == 4 &&
            Directory.GetFiles(destination).Length == 4 && window.Prompt.Text == NextPrompt,
            "Retry does not overwrite the current prompt or duplicate an output");
        window.Close();
        Console.WriteLine("Passed manual Retry, queue order, duplicate suppression, fresh key and changed-file checks.");
    }

    private static async Task TestBulkRetry(string root, string originalTiles, LongQueueHandler fixtures)
    {
        var input = Directory.CreateDirectory(Path.Combine(root, "tiles")).FullName;
        for (int i = 0; i < 8; i++)
        {
            string name = $"tile-{i:00}.png";
            File.Copy(Path.Combine(originalTiles, name), Path.Combine(input, name));
        }
        var destination = Path.Combine(root, ParentMarker, LeafMarker);
        var profile = new LocalProfile(Path.Combine(root, "profile"), "offline-before", destination);
        var mock = new QueueRetryHandler(fixtures, bulk: true);
        var window = new MainWindow(profile, new ImageClient(mock))
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(0, 0),
            Width = 980, Height = 710
        };
        var queue = window.Queue;
        var jobs = queue.Jobs;
        var bulk = window.RetryFailedButton;
        static void Click(Control button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.Show();
        window.Concurrency.SelectedIndex = 2;
        window.Prompt.Text = QueuePrompt;
        await window.ImportAsync(input);
        Click(window.SplitButton);
        Click(window.SelectAllButton);
        await Until(() => window.ApplyButton.IsEnabled && window.PickCount == 8);
        var original = window.ApplyAsync();
        await Until(() => mock.Order.Count == 3);
        // Reject in reverse order with a successful save in between.
        mock.Finish(2);
        await Until(() => jobs[2].CanRetry && mock.Order.Count == 4);
        mock.Finish(1);
        await Until(() => jobs[1].IsSaved && mock.Order.Count == 5);
        mock.Finish(0);
        await Until(() => queue.RetryCount == 2 && mock.Order.Count == 6);
        window.Prompt.Text = NextPrompt;
        window.Quality.SelectedIndex = 0;
        window.SetFolder(Path.Combine(root, "alternate"));
        profile.SetKey("offline-after", false);
        await Settle(window);
        window.JobList.ScrollIntoView(0);
        await Settle(window);
        var single = window.JobList.GetVisualDescendants().OfType<Button>().Single(button =>
            ReferenceEquals(button.DataContext, jobs[0]) && Equals(button.Content, "Retry") && button.IsVisible);
        Check(queue.Active == 3 && queue.Queued == 2 && queue.Saved == 1 && bulk.IsVisible &&
            bulk.IsEnabled && bulk.Bounds.Width > 0 && Equals(bulk.Content, "Retry failed (2)"),
            "Bulk action counts only eligible failures during active work");
        Click(bulk);
        Click(bulk);
        Click(single);
        await Until(() => jobs.Count >= 10);
        Check(jobs.Count == 10 && queue.Queued == 4 && queue.RetryCount == 0 && mock.Calls == 6 &&
            jobs.Skip(6).All(job => job.State == EditState.Queued) && !jobs[0].CanRetry && !jobs[2].CanRetry &&
            jobs[8].RetryOf == jobs[0].Number && jobs[9].RetryOf == jobs[2].Number,
            "Repeated bulk and card clicks consume each failure once in original job order");

        // One open slot exposes the actual request order behind the two pending jobs.
        mock.Finish(5);
        await Until(() => jobs[8].IsSaved && jobs[9].IsFailed);
        Check(mock.Order.Skip(6).SequenceEqual(new[] { 6, 7, 0, 2 }) && jobs[3].IsBusy && jobs[4].IsBusy,
            "Bulk retries append after waiting edits and respect the global concurrency limit");
        mock.Finish(3);
        mock.Finish(4);
        await original;
        await Task.Delay(900);
        await Until(() => queue.RetryCount == 1 && bulk.IsEnabled);
        Check(jobs.Count == 10 && mock.Calls == 10 && jobs.Single(job => job.CanRetry) == jobs[9] &&
            Equals(bulk.Content, "Retry failed (1)"), "Only the latest failed attempt is eligible again");
        Click(bulk);
        await Until(() => jobs.Count == 11 && !queue.Busy);
        Check(mock.Calls == 11 && mock.Order.Last() == 2 && jobs[10].RetryOf == jobs[9].Number &&
            jobs[10].IsSaved && queue.RetryCount == 0 && queue.Saved == 8 && queue.Failed == 3 &&
            Directory.GetFiles(destination).Length == 8 && !jobs.Any(job => job.CanRetry) &&
            File.ReadAllBytes(jobs[8].File!).SequenceEqual(fixtures.Results[0]) &&
            File.ReadAllBytes(jobs[10].File!).SequenceEqual(fixtures.Results[2]),
            "Second manual bulk retry saves only the remaining result without resubmitting successes");
        window.Close();
        Console.WriteLine("Passed bulk Retry failed counts, original order, duplicate suppression and retry of a failed retry.");
    }

    private sealed class QueueRetryHandler(LongQueueHandler fixtures, bool bulk = false) : HttpMessageHandler
    {
        public readonly ConcurrentQueue<int> Order = new();
        private readonly TaskCompletionSource[] gates = Enumerable.Range(0, bulk ? 6 : 4)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        private readonly int[] attempts = new int[8];
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public void Finish(int index) => gates[index].SetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var body = json.RootElement;
            string Field(string name) => body.GetProperty(name).GetString()!;
            string url = body.GetProperty("images").EnumerateArray().Single().GetProperty("image_url").GetString()!;
            int index = fixtures.Inputs[url.Split(',')[1]];
            int attempt = Interlocked.Increment(ref attempts[index]);
            bool retry = attempt > 1;
            Check(request.Headers.Authorization?.Parameter == (retry ? "offline-after" : "offline-before") &&
                Field("prompt") == QueuePrompt && HasNoDestination(body.GetRawText()) &&
                new EditOptions(Field("model"), Field("quality"), Field("complexity"), Field("moderation")) == EditOptions.Default,
                "Retry uses the current key and the original edit settings");
            Order.Enqueue(index);
            if (!retry && index < gates.Length) await gates[index].Task.WaitAsync(token);
            bool reject = (index, attempt) switch
            {
                (0, 1) => true,
                (2, 1 or 2) => bulk,
                (4 or 5, 1) => !bulk,
                _ => false
            };
            if (reject)
                return new(HttpStatusCode.BadRequest) { Content = new StringContent(ParentMarker) };
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { data = new[] { new { b64_json = fixtures.Results[index] } } }))
            };
        }
    }

    private sealed class LongQueueHandler : TileHandler
    {
        public readonly ConcurrentDictionary<int, bool> Requested = new();
        private readonly TaskCompletionSource[] gates = Enumerable.Range(0, LongCount + StopCount)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        private readonly Lock sync = new();
        private int active, calls, peak;
        public int Active { get { lock (sync) return active; } }
        public int Calls { get { lock (sync) return calls; } }
        public int Peak { get { lock (sync) return peak; } }
        public void Finish(int i) => gates[i].SetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            lock (sync) calls++;
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var value = json.RootElement;
            string Field(string name) => value.GetProperty(name).GetString()!;
            string url = value.GetProperty("images").EnumerateArray().Single().GetProperty("image_url").GetString()!;
            int index = Inputs[url.Split(',')[1]];
            bool next = index >= LongCount;
            var options = next ? new EditOptions("gpt-image-2.6-flare", "auto", "medium", "auto") : EditOptions.Default;
            Check(HasNoDestination(value.GetRawText()) && !value.GetRawText().Contains("tile-") &&
                Field("prompt") == (next ? NextPrompt : QueuePrompt) &&
                request.Headers.Authorization?.Parameter == (next ? "offline-next-queue" : "offline-queue") &&
                new EditOptions(Field("model"), Field("quality"), Field("complexity"), Field("moderation")) == options &&
                Requested.TryAdd(index, true), "Frozen request with one unique original and no private filenames or folders");
            lock (sync) peak = Math.Max(peak, ++active);
            try
            {
                if ((next ? index - LongCount : index) < 3) await gates[index].Task.WaitAsync(token);
                if (index == 6)
                    return new(HttpStatusCode.BadRequest) { Content = new StringContent(ParentMarker) };
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { data = new[] { new { b64_json = Results[index] } } }))
                };
            }
            finally { lock (sync) active--; }
        }
    }
}
