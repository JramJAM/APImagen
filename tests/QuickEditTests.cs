using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;

namespace APImagen;

internal static partial class Program
{
    private static async Task Until(Func<bool> ready)
    {
        for (int i = 0; i < 1500; i++)
        {
            if (ready()) return;
            await Task.Delay(10);
        }
        throw new TimeoutException();
    }

    private static async Task TestQuickEdit(string root)
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        var input = Directory.CreateDirectory(Path.Combine(root, "gallery-samples")).FullName;
        var demo = Path.Combine(root, "Pictures", "JAM APImagen");
        var alternate = Path.Combine(root, ParentMarker, LeafMarker);
        var profile = new LocalProfile(Path.Combine(root, "gallery-profile"), "offline-quick", demo);
        string[] names = SampleArt.SceneNames.Select(s => s + ".png").ToArray();
        var answers = new byte[names.Length][];
        var handler = new ParallelEdits();
        for (int i = 0; i < names.Length; i++)
        {
            string path = Path.Combine(input, names[i]);
            File.WriteAllBytes(path, SampleArt.Series(i, false));
            using var sample = ImageFiles.Load(path);
            handler.Sources.Add(Convert.ToBase64String(sample.Bytes), i);
            answers[i] = SampleArt.Series(i, true);
        }
        var window = new MainWindow(profile, new ImageClient(handler))
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(0, 0),
            Width = 1216, Height = 944
        };
        window.Show();
        const string instruction = "Turn the daylight into a lavender sunset. Add peach highlights and deep violet shadows. Keep the composition and shapes of each scene.";
        window.Prompt.Text = instruction;
        await window.ImportAsync(input);
        await Settle(window);
        await Until(() => window.ReadyTiles == names.Length);
        Check(window.GalleryCount == names.Length && !window.ApplyButton.IsEnabled && handler.Calls == 0, "Local folder import");
        var first = (Button)window.Tiles.Children[0];
        first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => window.ApplyButton.IsEnabled);
        Check(window.SourceName.Text == names[0] && handler.Calls == 0, "Selection never sends an edit");

        var work = new List<Task>();
        var jobs = window.Queue.Jobs;
        for (int i = 0; i < 5; i++)
        {
            if (i > 0) await window.SelectImageAsync(i);
            work.Add(window.ApplyAsync());
            await window.ApplyAsync();
            Check(jobs.Count == i + 1 && window.BrowseButton.IsEnabled && window.ImportButton.IsEnabled &&
                !window.Prompt.IsReadOnly && window.Quality.IsEnabled, "One job per source, UI remains editable");
        }
        await Until(() => handler.Active == 3);
        Check(handler.Calls == 3 && jobs[3].State == EditState.Queued && jobs[4].State == EditState.Queued,
            "Bounded parallel edits");
        window.Close();
        Check(window.IsVisible && window.Notice.IsVisible, "Running and queued jobs prevent closing");
        await window.SelectImageAsync(0);
        await window.ApplyAsync();
        Check(jobs.Count == 5 && handler.Calls == 3, "Reselection cannot duplicate active requests");
        handler.Complete(1, answers[1]);
        await Until(() => jobs[1].IsSaved && handler.Active == 3 && handler.Calls == 4);
        Check(jobs[0].IsBusy && jobs[3].State == EditState.Editing && jobs[4].State == EditState.Queued,
            "Second result finishes first");
        await window.SelectImageAsync(5);
        await Settle(window);
        Check(window.ResultList.IsVisible && window.JobList.ItemCount == 5 && !window.Notice.IsVisible &&
            window.Prompt.Text == instruction && window.SourceName.Text == names[5], "Safe gallery example");
        Capture(window, "quick-single", demo);

        // The fifth job must keep the previous source bytes, prompt, key, settings and folder.
        File.Delete(Path.Combine(input, names[4]));
        window.SetFolder(alternate);
        window.Prompt.Text = "Paint this scene in blue.";
        window.Model.SelectedIndex = window.Quality.SelectedIndex = window.Moderation.SelectedIndex = 0;
        window.Complexity.SelectedIndex = 1;
        profile.SetKey("offline-other", false);
        work.Add(window.ApplyAsync());
        Check(jobs[5].State == EditState.Queued, "Sixth job queued");
        handler.Fail(2);
        await Until(() => jobs[2].State == EditState.Failed && handler.Requests.ContainsKey(4));
        Check(HasNoDestination(jobs[2].Problem) && !jobs[2].Problem.Contains(instruction), "Private failure");
        handler.Complete(3, answers[3]);
        await Until(() => jobs[3].IsSaved && handler.Requests.ContainsKey(5));
        Check(handler.Peak == 3 && handler.Calls == 6, "Three requests genuinely overlapped");
        for (int i = 0; i < 6; i++)
        {
            var request = handler.Requests[i];
            bool changed = i == 5;
            Check(request.Prompt == (changed ? "Paint this scene in blue." : instruction) &&
                request.Key == (changed ? "offline-other" : "offline-quick") &&
                request.Options == (changed ? new EditOptions("gpt-image-2.6-flare", "auto", "medium", "auto") : EditOptions.Default),
                "Per-edit request snapshot");
        }

        // Simulate the destination becoming unwritable after the paid response was requested.
        Directory.Delete(alternate);
        File.WriteAllText(alternate, "fixture");
        handler.Complete(5, answers[5]);
        await Until(() => jobs[5].NeedsSave);
        var empty = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
        await window.ImportAsync(empty);
        Check(window.GalleryCount == 0 && window.Notice.IsVisible && !window.ApplyButton.IsEnabled,
            "Empty folder disarms old selection");
        handler.Complete(0, answers[0]);
        handler.Complete(4, answers[4]);
        await Task.WhenAll(work);
        Check(jobs[5].NeedsSave && window.Queue.HasUnsaved && !window.Queue.Busy &&
            HasNoDestination(jobs[5].Problem) && handler.Calls == 6, "Result preserved after folder replacement");
        window.Close();
        await Until(() => window.OwnedWindows.Count == 1);
        // Force a controls refresh during confirmation, like an asynchronous thumbnail completing.
        window.Prompt.Text += " ";
        await Until(() => !window.ImportButton.IsEnabled);
        window.OwnedWindows.Single().Close();
        await Settle(window);
        Check(window.IsVisible && window.Queue.HasUnsaved && window.ImportButton.IsEnabled &&
            window.BrowseButton.IsEnabled, "Declining close protects unsaved work and restores controls");
        await window.RetrySaveAsync(jobs[5]);
        Check(jobs[5].NeedsSave && handler.Calls == 6, "Retry while blocked never pays twice");
        var recovery = Path.Combine(root, "recovered");
        window.SetFolder(recovery);
        await Task.WhenAll(window.RetrySaveAsync(jobs[5]), window.RetrySaveAsync(jobs[5]));
        Check(handler.Calls == 6 && !window.Queue.HasUnsaved && Directory.GetFiles(recovery).Length == 1,
            "Double retry saves once without a network call");
        foreach (int i in new[] { 0, 1, 3, 4, 5 })
        {
            var result = jobs[i];
            Check(result.IsSaved && result.Name == names[i] && result.File != null &&
                Path.GetDirectoryName(result.File) == (i == 5 ? recovery : demo) &&
                File.ReadAllBytes(result.File).SequenceEqual(answers[i]), "Out-of-order save association");
        }

        // The gallery stays small and scrollable with hundreds of files. Bad thumbnails are isolated.
        var many = Directory.CreateDirectory(Path.Combine(root, "many")).FullName;
        byte[] tiny = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        for (int i = 0; i < 250; i++) File.WriteAllBytes(Path.Combine(many, $"{i:000}.png"), tiny);
        File.WriteAllText(Path.Combine(many, "broken.png"), "invalid");
        await window.ImportAsync(many);
        await Settle(window);
        await Until(() => window.ReadyTiles > 0);
        var replaced = Path.Combine(many, "000.png");
        Bitmap? FirstPreview()
        {
            var button = (Button)window.Tiles.Children[0];
            return ((Image)((Grid)button.Content!).Children[0]).Source as Bitmap;
        }
        await Until(() => FirstPreview()?.PixelSize.Width == 1);
        File.WriteAllBytes(replaced, answers[0]);
        await window.SelectImageAsync(0);
        Check(FirstPreview()?.PixelSize.Width == 288, "Selection displays the prepared pixels after a file change");
        File.WriteAllBytes(replaced, tiny);
        window.GalleryScroll.ScrollToEnd();
        await Settle(window);
        Check(window.GalleryCount == 251 && window.VisibleTiles is > 0 and < 40 &&
            window.GalleryScroll.Offset.Y > 0 && window.ReadyTiles > 0, "Only near-visible rows are decoded");
        window.GalleryScroll.Offset = default;
        await Settle(window);
        Check(FirstPreview()?.PixelSize.Width == 288, "Recycled selected tile still shows the prepared source");
        await window.SelectImageAsync(250);
        Check(!window.ApplyButton.IsEnabled && window.Notice.IsVisible && handler.Calls == 6, "Broken file disarmed");
        await Task.WhenAll(window.SelectImageAsync(1), window.SelectImageAsync(2), window.SelectImageAsync(3));
        Check(window.SourceName.Text == "003.png" && handler.Calls == 6, "Most recent selection wins");
        await window.LoadSourceAsync(() => ImageFiles.Load(Path.Combine(input, names[0])));
        Check(window.GalleryCount == 0 && window.SourceCanvas.IsVisible && jobs.Count == 6, "Single source and session history");
        window.ClearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(jobs.Count == 0 && Directory.GetFiles(recovery).Length == 1, "Clear cards leaves files intact");
        window.Close();
        using var badPreviewClient = new ImageClient(new MockEdit(answers[0][..33]));
        using var testQueue = new EditQueue(badPreviewClient);
        using var sampleImage = ImageFiles.Load(replaced);
        var brokenPreview = testQueue.Add(sampleImage, "preview-check", false);
        await testQueue.RunAsync(brokenPreview, sampleImage.Bytes, sampleImage.MimeType,
            new Preferences(instruction, EditOptions.Default, demo), "offline-test");
        Check(brokenPreview.IsSaved && brokenPreview.PreviewUnavailable && File.Exists(brokenPreview.File),
            "A failed result preview cannot pass the source thumbnail off as the edit");
        for (int i = 0; i < EditQueue.Capacity - 1; i++)
            testQueue.Add(sampleImage, $"capacity-check-{i}", false);
        var pair = new[] { ("left", sampleImage), ("right", sampleImage) };
        bool refused = false;
        try { testQueue.AdmitBatch(pair, false); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused && testQueue.Available == 1, "No partial admission with one free slot");
        testQueue.Jobs[1].InputBytes = EditQueue.InputBudget;
        refused = false;
        try { testQueue.AdmitBatch(pair, true); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused && testQueue.Available == 1, "Prepared bytes limited across the queue");
        testQueue.Jobs[1].InputBytes = sampleImage.Bytes.LongLength;
        var last = testQueue.AdmitBatch(pair, true);
        Check(last.Count == 1 && last[0].Images.Length == 2, "Combined batch fits one free slot");
        testQueue.ClearFinished();
        Check(testQueue.Full && !testQueue.CanSubmit("one-more") && testQueue.Jobs.Count == EditQueue.Capacity &&
            testQueue.Jobs.All(j => j.State == EditState.Queued), "Queue capacity and clear protection");
        Console.WriteLine("Passed Quick Edit gallery, scrolling, three overlapping requests, queue snapshots, independent saves, failures and close protection.");
    }

    private sealed class ParallelEdits : HttpMessageHandler
    {
        public readonly Dictionary<string, int> Sources = new();
        public readonly ConcurrentDictionary<int, (string Prompt, string Key, EditOptions Options)> Requests = new();
        private readonly TaskCompletionSource<HttpResponseMessage>[] responses = Enumerable.Range(0, 6)
            .Select(_ => new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        private readonly Lock gate = new();
        public int Active { get { lock (gate) return active; } }
        private int active;
        public int Peak { get; private set; }
        public int Calls { get; private set; }
        public void Complete(int i, byte[] result) => responses[i].SetResult(new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { data = new[] { new { b64_json = result } } }))
        });
        public void Fail(int i) => responses[i].SetResult(new(HttpStatusCode.TooManyRequests)
        {
            Content = new StringContent(ParentMarker + LeafMarker)
        });

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string body = await request.Content!.ReadAsStringAsync(token);
            Check(HasNoDestination(body) && HasNoDestination(request.Headers.ToString()) &&
                HasNoDestination(request.RequestUri?.AbsoluteUri) && HasNoDestination(request.Content.Headers.ToString()) &&
                !SampleArt.SceneNames.Any(name => body.Contains(name + ".png")), "No private location or name in request");
            using var json = JsonDocument.Parse(body);
            var data = json.RootElement;
            var index = Sources[data.GetProperty("images")[0].GetProperty("image_url").GetString()!.Split(',')[1]];
            Check(!data.GetProperty("store").GetBoolean() && data.EnumerateObject().Count() == 9, "Independent job body");
            string Field(string field) => data.GetProperty(field).GetString()!;
            lock (gate)
            {
                Calls++;
                Peak = Math.Max(Peak, ++active);
                Check(Requests.TryAdd(index, (Field("prompt"), request.Headers.Authorization!.Parameter!,
                    new(Field("model"), Field("quality"), Field("complexity"), Field("moderation")))), "One call per submitted image");
            }
            try { return await responses[index].Task.WaitAsync(token); }
            finally { lock (gate) active--; }
        }
    }
}
