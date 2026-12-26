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
        Check(window.Concurrency.SelectedIndex == 4 && window.Concurrency.ItemCount == 10,
            "Five concurrent edits by default with a choice of one through ten");
        window.Concurrency.SelectedIndex = 2;
        await window.ImportAsync(files);
        await Settle(window);
        await Until(() => window.ReadyTiles == 6);
        static void Click(Control button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void CheckFit()
        {
            var actions = window.FileActions;
            Check(BoundsInEditor(actions, window).Bottom <= BoundsInEditor(window.ModeRow, window).Top + 1,
                "Batch buttons cannot overlap paste and browse");
            Check(window.CombinedButton.Bounds.Width > 90 && window.SplitButton.Bounds.Width > 65 &&
                window.PaletteButton.Bounds.Left > window.AppearanceButton.Bounds.Left &&
                window.ImportButton.Bounds.Right <= window.AppearanceButton.Bounds.Left &&
                window.Viewport.Extent.Width <= window.Viewport.Viewport.Width + 1, "Header layout");
        }
        const string splitPrompt = "Turn the bright afternoon into a lavender sunset. Keep the framing of each scene.";
        const string combinedPrompt = "Use the balloon from image 1 above the dunes in image 2. Add the lighthouse from image 3 on a ridge in the distance. Use warm sunset colors.";
        window.Prompt.Text = splitPrompt;
        Click(window.SplitButton);
        await Task.WhenAll(new[] { 0, 1, 3, 4 }.Select(window.SelectImageAsync));
        await Settle(window);
        CheckFit();
        Check(window.Mode == BatchMode.Split && window.PickCount == 4 && window.RequestCount.Text!.Contains("4 paid requests") &&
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
        Check(window.PickCount == 3 && window.RequestCount.Text!.Contains("1 paid request") &&
            window.ApplyButton.IsEnabled && mock.Calls == 4, "Combined order and cost");
        Click(window.SplitButton);
        Check(window.PickCount == 3 && window.RequestCount.Text!.Contains("3 paid requests"), "Switch keeps selection");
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
        Check(!window.ApplyButton.IsEnabled && window.BatchProblem.IsVisible && window.BatchProblem.Text!.Contains("16") &&
            ToolTip.GetTip(window.CombinedButton) is string tip && tip.Contains("16") &&
            window.PickCount == 17 && jobs.Count == 5 && mock.Calls == 5,
            "Seventeen inputs cannot produce a partial Combined request");
        await window.SelectImageAsync(16);
        Check(window.PickCount == 16 && window.ApplyButton.IsEnabled, "Sixteen prepared sources allowed");
        Click(window.SplitButton);
        await window.SelectImageAsync(16);
        Check(window.ApplyButton.IsEnabled && window.RequestCount.Text!.Contains("17 paid requests") &&
            LockFor(0).IsChecked == false && window.Tiles.Children.OfType<ToggleButton>()
                .Where(b => b.IsVisible).All(b => b.IsChecked == false), "Large Split starts with unlocked picks");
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
        await RotationGallery(Path.Combine(root, "showcase"));
        await TestGallerySelection(Path.Combine(root, "sorting"));
        await TestRotation(Path.Combine(root, "rotation"));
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
        window.Concurrency.SelectedIndex = 2;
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
        Rect BoundsOf(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
        var stop = BoundsOf(window.StopButton);
        var auto = BoundsOf(window.AutoRetryButton);
        var retryFailed = BoundsOf(window.RetryFailedButton);
        var clear = BoundsOf(window.ClearButton);
        Check(action.IsEffectivelyVisible && action.Bounds.Width > 40 &&
            window.AutoRetryButton.IsEffectivelyVisible && auto.Width > 0 &&
            (stop.Right <= auto.Left || stop.Bottom <= auto.Top || auto.Bottom <= stop.Top) &&
            auto.Right <= retryFailed.Left && retryFailed.Right <= clear.Left &&
            clear.Right <= BoundsOf(window.ResultActions).Right + 1 &&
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
        Check(Locks().Count() == 2 && Locks().All(b => b.IsChecked == false) && window.PickCount == 2,
            "Switching to Split retains picks and releases Combined locks");
        window.GallerySort.SelectedIndex = 1;
        await Until(() => window.ReadyTiles == 6 && Label(0) == Path.GetFileName(paths[5]));
        Click(window.ReselectButton);
        await Until(() => window.Mode == BatchMode.Combined && window.PickCount == 3 && window.ApplyButton.IsEnabled);
        Check(LockFor(4).IsChecked == false && LockFor(2).IsChecked == true && LockFor(1).IsChecked == true &&
            Label(4).StartsWith("Selected 1 of 3") && Label(2).StartsWith("Selected 2 of 3") &&
            Label(1).StartsWith("Selected 3 of 3") && mock.Order.Count == 7,
            "Combined reselect restores every image and lock by identity after sorting");
        window.GallerySort.SelectedIndex = 0;
        await Until(() => window.ReadyTiles == 6 && Label(0) == Path.GetFileName(paths[0]));
        Check(LockFor(3).IsChecked == true && LockFor(4).IsChecked == true, "Sorting keeps locks on the same images");
        Click(window.SplitButton);
        Click(window.CombinedButton);
        Check(Locks().All(b => b.IsChecked == false), "Locks reset on mode change");
        Click(LockFor(3));
        await window.ImportAsync(other);
        Check(window.Mode == BatchMode.Single && window.PickCount == 0 && !Locks().Any(), "No lock after folder import");
        window.Close();
        Console.WriteLine("Passed reusable Combined locks, unlock, cancellation, renumbering, independent groups and full combined retry.");
    }

    private static async Task RotationGallery(string root)
    {
        var output = Path.Combine(root, "Pictures", "JAM APImagen");
        var local = new LocalProfile(Path.Combine(root, "profile"), "offline-gallery", output);
        string scenes = Directory.CreateDirectory(Path.Combine(root, "scenes")).FullName;
        foreach (int i in Enumerable.Range(0, 6))
        {
            var name = SampleArt.SceneNames[i];
            File.WriteAllBytes(Path.Combine(scenes, name + ".png"), SampleArt.Series(i, false));
            File.WriteAllBytes(Path.Combine(scenes, "Twilight " + name + ".png"), SampleArt.Series(i, true));
        }
        var mock = new BatchHandler();
        var editor = new MainWindow(local, new ImageClient(mock))
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(0, 0),
            Width = 1420, Height = 986
        };
        editor.Show();
        editor.Prompt.Text = "Use the palette of the first two reference images to repaint the last image. Keep its composition and lighting.";
        await editor.ImportAsync(scenes);
        await Settle(editor);
        await Until(() => editor.ReadyTiles == 12);
        static void Click(Control control) => control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(editor.CombinedButton);
        foreach (int i in new[] { 0, 1 })
        {
            await editor.SelectImageAsync(i);
            Click(editor.Tiles.Children.OfType<ToggleButton>().Single(b =>
                AutomationProperties.GetAutomationId(b) == $"LockImage{i}"));
        }
        Click(editor.RotationButton);
        foreach (int i in Enumerable.Range(2, 8)) await editor.SelectImageAsync(i);
        await Settle(editor);
        Check(editor.Appearance.IsDark && editor.RotationButton.IsChecked == true && editor.ApplyButton.IsEnabled &&
            editor.PickCount == 10 && editor.RequestCount.Text!.Contains("8 paid requests") &&
            editor.Queue.Jobs.Count == 0 && mock.Calls == 0, "Rotation gallery preview");
        Capture(editor, "rotation", output);

        var sample = Path.Combine(root, "sample.json");
        File.WriteAllText(sample, JsonSerializer.Serialize(
            SampleTheme("harbor", "Harbor", true, "#121E2D", "#1D3045", "#29435A", "#7DD8EA", "#E9F7FB")));
        editor.Appearance.Library.Import(sample);
        editor.Appearance.Select("harbor");
        editor.Width = 850;
        editor.Height = 690;
        await Settle(editor);
        Check(editor.Appearance.Library.Current?.Id == "harbor" && editor.RotationButton.IsChecked == true &&
            BoundsInEditor(editor.CombinedButton, editor).Right <= BoundsInEditor(editor.RotationButton, editor).Left + 1 &&
            editor.BatchButtons.Bounds.Right <= editor.ModeRow.Bounds.Width + 1 &&
            BoundsInEditor(editor.FileActions, editor).Bottom <= BoundsInEditor(editor.ModeRow, editor).Top + 1 &&
            editor.Viewport.Extent.Width <= editor.Viewport.Viewport.Width + 1, "Compact themed Rotation controls");
        Capture(editor, "compact-rotation", output);
        editor.Close();
    }

    private static RotationHandler CreateTiles(string input, int count)
    {
        var mock = new RotationHandler();
        using var tile = new SkiaSharp.SKBitmap(16, 8);
        for (int i = 0; i < count; i++)
        {
            var path = Path.Combine(input, $"tile-{i:00}.png");
            tile.Erase(new SkiaSharp.SKColor((byte)i, 45, 90));
            using var png = tile.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, png.ToArray());
            using var prepared = ImageFiles.Load(path);
            mock.Inputs.Add(Convert.ToBase64String(prepared.Bytes), i);
            mock.Results.Add(prepared.Bytes);
        }
        return mock;
    }

    private static async Task TestGallerySelection(string root)
    {
        var input = Directory.CreateDirectory(Path.Combine(root, "tiles")).FullName;
        var local = new LocalProfile(Path.Combine(root, "profile"), "offline-sort", Path.Combine(root, "output"));
        var mock = CreateTiles(input, 6);
        mock.Release.SetResult();
        string Name(int i) => $"tile-{i:00}.png";
        string Source(int i) => Path.Combine(input, Name(i));
        int[] oldest = [2, 4, 0, 5, 1, 3];
        var firstDate = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int day = 0; day < oldest.Length; day++)
            File.SetLastWriteTimeUtc(Source(oldest[day]), firstDate.AddDays(day));
        var window = new MainWindow(local, new ImageClient(mock))
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(0, 0),
            Width = 1260, Height = 986
        };
        var jobs = window.Queue.Jobs;
        static void Click(Control button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Button[] Tiles() => window.Tiles.Children.OfType<Button>().Where(b => b.Classes.Contains("tile"))
            .OrderBy(Canvas.GetTop).ThenBy(Canvas.GetLeft).ToArray();
        async Task Sort(int index, params int[] order)
        {
            window.GallerySort.SelectedIndex = index;
            await Until(() => window.ReadyTiles == 6 &&
                Tiles().Select(b => ToolTip.GetTip(b) as string).SequenceEqual(order.Select(Name)));
        }
        async Task Restore()
        {
            Check(window.ReselectButton.IsEffectivelyVisible && window.ReselectButton.IsEnabled,
                "Reselect available for the previous gallery submission");
            Click(window.ReselectButton);
            await Until(() => window.ReselectButton.IsEnabled);
        }
        window.Show();
        window.Prompt.Text = RotationHandler.Instruction;
        await window.ImportAsync(input);
        await Settle(window);
        Check(window.GallerySort.SelectedIndex == 0 && !window.ReselectButton.IsEnabled &&
            window.AutoRetryButton.IsChecked == false, "Initial gallery state and retry opt-in");
        await Sort(0, 0, 1, 2, 3, 4, 5);
        await window.SelectImageAsync(5);
        await Sort(1, 5, 4, 3, 2, 1, 0);
        Check(Tiles()[0].Classes.Contains("selected") && window.SourceName.Text == Name(5) &&
            mock.Requests.IsEmpty, "Sorting preserves the selected single source without a request");
        await window.ApplyAsync();
        await window.SelectImageAsync(3);
        await Sort(2, oldest);
        await Restore();
        await Until(() => window.ApplyButton.IsEnabled && window.SourceName.Text == Name(5));
        Check(window.Mode == BatchMode.Single && Tiles()[3].Classes.Contains("selected") &&
            mock.Requests.Single() is [5] && jobs.Single().IsSaved, "Single reselect follows identity across sorts");

        Click(window.SplitButton);
        await window.SelectImageAsync(1); // 4
        await window.SelectImageAsync(4); // 1, rejected once by the mock
        await Sort(3, 3, 1, 5, 0, 4, 2);
        await window.SelectImageAsync(3); // 0
        window.UpdateLayout();
        Check(window.ReselectButton.Bounds.Width > 0 && window.SelectAllButton.IsEffectivelyVisible &&
            window.ReselectButton.TranslatePoint(new Point(window.ReselectButton.Bounds.Width, 0),
                window.SelectAllButton)!.Value.X <= 0, "Reselect is left of Select all");
        window.AutoRetryButton.IsChecked = true;
        await window.ApplyAsync();
        await Until(() => !window.Queue.Busy && jobs.Count == 5);
        Check(window.PickCount == 0 && jobs.Skip(1).Select(j => j.Identities.Single())
            .SequenceEqual(new[] { 4, 1, 0, 1 }.Select(Source)) && jobs[4].RetryOf == jobs[2].Number &&
            jobs[4].IsSaved && mock.Requests.Count == 5, "Split order survives sorting and one automatic retry");
        Click(window.CombinedButton);
        await window.SelectImageAsync(0);
        await Sort(1, 5, 4, 3, 2, 1, 0);
        await Restore();
        var tiles = Tiles();
        Check(window.Mode == BatchMode.Split && window.PickCount == 3 &&
            new[] { 1, 4, 5 }.Select((index, i) => AutomationProperties.GetName(tiles[index])!
                .StartsWith($"Selected {i + 1} of 3")).All(marked => marked) &&
            mock.Requests.Count == 5, "Reselect restores every Split pick in click order, not only the retry");

        Click(window.ClearSelectionButton);
        await Settle(window);
        File.Move(Source(0), Path.Combine(root, "removed.png"));
        await Restore();
        Check(window.Notice.IsVisible && !window.ApplyButton.IsEnabled && window.PickCount == 0,
            "A missing file blocks the entire restore");
        File.Copy(Source(3), Source(0));
        await window.SelectImageAsync(0);
        await Restore();
        Check(window.Notice.IsVisible && window.PickCount == 1 && Tiles()[0].Classes.Contains("selected") &&
            jobs.Count == 5 && mock.Requests.Count == 5, "A changed file preserves current picks and sends nothing");
        var other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
        File.Copy(Source(1), Path.Combine(other, Name(1)));
        await window.ImportAsync(other);
        Check(!window.ReselectButton.IsEnabled && window.PickCount == 0 && mock.Requests.Count == 5,
            "An unrelated gallery cannot restore previous files by name");
        window.Close();
        Console.WriteLine("Passed gallery sorting, single and Split reselect, retry isolation and source-change checks.");
    }

    private static async Task TestRotation(string root)
    {
        var input = Directory.CreateDirectory(Path.Combine(root, "tiles")).FullName;
        var output = Path.Combine(root, ParentMarker, LeafMarker);
        var local = new LocalProfile(Path.Combine(root, "profile"), "offline-rotation", output);
        var mock = CreateTiles(input, 19);
        string Source(int i) => Path.Combine(input, $"tile-{i:00}.png");
        var window = new MainWindow(local, new ImageClient(mock))
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(0, 0),
            Width = 1260, Height = 986
        };
        var rotation = window.RotationButton;
        var jobs = window.Queue.Jobs;
        static void Click(Control button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ToggleButton? FindLock(int i) => window.Tiles.Children.OfType<ToggleButton>().SingleOrDefault(b =>
            b.IsVisible && AutomationProperties.GetAutomationId(b) == $"LockImage{i}");
        void Lock(int i) => Click(FindLock(i)!);
        void CheckBadges(bool arrows)
        {
            window.UpdateLayout();
            var badges = window.Tiles.GetVisualDescendants().OfType<Border>()
                .Where(b => b.Classes.Contains("order") && b.IsVisible).ToArray();
            Check(badges.Length == Math.Min(10, window.VisibleTiles) && badges.Length >= 4 &&
                badges.All(b => arrows ? b.Child is PathIcon { Data: not null } :
                b.Child is TextBlock label && int.TryParse(label.Text, out _)), "Badge on every visible pick");
        }
        window.Show();
        window.Concurrency.SelectedIndex = 2;
        window.Prompt.Text = RotationHandler.Instruction;
        await window.ImportAsync(input);
        await Settle(window);
        Click(window.CombinedButton);
        await window.SelectImageAsync(0);
        Check(!rotation.IsVisible, "No Rotation without locks");
        Lock(0);
        Check(rotation.IsVisible && rotation.IsChecked == false && rotation.Focusable &&
            AutomationProperties.GetName(rotation)!.Contains("Rotation") && ToolTip.GetTip(rotation) != null,
            "Rotation starts off with an accessible name and hint");
        Click(rotation);
        Check(!window.ApplyButton.IsEnabled, "References alone cannot submit");
        await window.ApplyAsync();
        Lock(0);
        Check(!rotation.IsVisible && rotation.IsChecked == false, "Unlocking the last reference resets Rotation");
        Lock(0);
        Click(rotation);
        await window.SelectImageAsync(0);
        Check(!rotation.IsVisible && rotation.IsChecked == false, "Deselecting the last reference resets Rotation");
        Click(window.ClearSelectionButton);

        // Pick and lock in different orders. Targets and references each retain their own click order.
        int[] targets = [6, 9, 2, 5, 1, 8, 7, 4];
        foreach (int i in new[] { 6, 3, 9, 2, 0, 5, 1, 8, 7, 4 }) await window.SelectImageAsync(i);
        Lock(0);
        Lock(3);
        Click(rotation);
        CheckBadges(true);
        Click(rotation);
        CheckBadges(false);
        Check(window.RequestCount.Text!.Contains("1 paid request"), "Off restores standard Combined");
        Click(rotation);
        window.Width = 888;
        Click(window.AppearanceButton);
        await Settle(window);
        Check(!window.Appearance.IsDark && rotation.IsChecked == true && rotation.Bounds.Width > 0 &&
            window.SplitButton.Bounds.Right <= window.CombinedButton.Bounds.Left &&
            BoundsInEditor(window.CombinedButton, window).Right <= BoundsInEditor(rotation, window).Left + 1 &&
            window.ModeRow.Bounds.Width <= window.Sheet.Bounds.Width + 1 &&
            window.Viewport.Extent.Width <= window.Viewport.Viewport.Width + 1, "Narrow light header fits in order");
        Click(window.AppearanceButton);
        window.Width = 1260;
        await Settle(window);
        Check(window.RequestCount.Text!.Contains("8 paid requests") && window.RequestCount.Text.Contains("8 results") &&
            window.ApplyButton.IsEnabled && mock.Requests.IsEmpty && jobs.Count == 0, "Eight planned edits, none sent");
        var blocked = Path.Combine(root, "blocked");
        File.WriteAllText(blocked, "fixture");
        window.SetFolder(blocked);
        await window.ApplyAsync();
        Check(window.PickCount == 10 && rotation.IsChecked == true && jobs.Count == 0 && mock.Requests.IsEmpty,
            "Preflight failure keeps the complete Rotation");
        window.SetFolder(output);
        var cancelled = window.ApplyAsync();
        Click(window.StopButton);
        await cancelled;
        Check(window.PickCount == 10 && rotation.IsChecked == true && FindLock(3)?.IsChecked == true &&
            FindLock(0)?.IsChecked == true && jobs.Count == 0 && mock.Requests.IsEmpty,
            "Stop during Rotation checks preserves all targets and locks without sending");
        var submit = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.Control };
        window.Prompt.RaiseEvent(submit);
        window.Prompt.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Enter });
        await Until(() => mock.Requests.Count == 3);
        Check(submit.Handled && jobs.Count == 8 && window.Queue.Queued == 5 && window.PickCount == 2 &&
            FindLock(3)?.IsChecked == true && FindLock(0)?.IsChecked == true && rotation.IsChecked == true &&
            !window.ApplyButton.IsEnabled, "Exactly eight jobs with two retained references");
        await window.ApplyAsync();
        await window.SelectImageAsync(6);
        Check(!window.ApplyButton.IsEnabled && window.BatchProblem.IsVisible, "Pending targets cannot be duplicated");
        await window.SelectImageAsync(6);
        Lock(3);
        await window.ApplyAsync();
        Check(jobs.Count == 8 && !window.ApplyButton.IsEnabled && rotation.IsChecked == true,
            "Unlocking a busy reference cannot slip it through as a new target");
        Lock(3);
        await window.SelectImageAsync(10);
        var more = window.ApplyAsync();
        await Until(() => jobs.Count == 9);
        Check(window.Queue.Active == 3 && window.Queue.Queued == 6 && mock.Requests.Count == 3 &&
            window.PickCount == 2, "New Rotation reuses busy references without duplicate submissions");
        window.Prompt.Text = "Use a warmer palette.";
        window.Quality.SelectedIndex = 0;
        window.SetFolder(Path.Combine(root, "alternate"));
        Check(!window.ApplyButton.IsEnabled, "Changing settings cannot submit the references alone");
        mock.Release.SetResult();
        await more;
        await Until(() => !window.Queue.Busy);
        Check(mock.Requests.Count == 9 && jobs[1].CanRetry && jobs[4].CanRetry && window.Queue.RetryCount == 2,
            "Only the rejected groups are eligible for manual retry");
        await window.RetryEditAsync(jobs[1]);
        await window.RetryFailedAsync();
        int[] expected = [.. targets, 10, 9, 1];
        Check(jobs.Count == expected.Length && jobs[^2].RetryOf == jobs[1].Number && jobs[^1].RetryOf == jobs[4].Number &&
            mock.Requests.All(group => group is [3, 0, _]) &&
            mock.Requests.Select(group => group[^1]).Order().SequenceEqual(expected.Order()),
            "Actual ordered request bodies, one per target including specific retries");
        for (int i = 0; i < expected.Length; i++)
        {
            int target = expected[i];
            Check(jobs[i].Identities.SequenceEqual(new[] { Source(3), Source(0), Source(target) }) &&
                (i is 1 or 4 ? jobs[i].IsFailed : jobs[i].IsSaved && Path.GetDirectoryName(jobs[i].File) == output &&
                    File.ReadAllBytes(jobs[i].File!).SequenceEqual(mock.Results[target])), "Queue and save association");
        }

        Click(window.SplitButton);
        Click(window.ClearSelectionButton);
        Click(window.ReselectButton);
        await Until(() => rotation.IsChecked == true && window.PickCount == 3 && window.ApplyButton.IsEnabled);
        Check(window.Mode == BatchMode.Combined && FindLock(3)?.IsChecked == true && FindLock(0)?.IsChecked == true &&
            window.Prompt.Text == "Use a warmer palette." &&
            window.Quality.SelectedIndex == 0 && mock.Requests.Count == 11,
            "Manual retries leave the last accepted Rotation, its target, locks and current settings intact");
        await window.SelectImageAsync(10);
        Check(window.PickCount == 2 && !window.ApplyButton.IsEnabled, "Reselect restored the original unlocked target");
        Click(window.ClearButton);
        window.Prompt.Text = RotationHandler.Instruction;
        window.Quality.SelectedIndex = 5;
        window.SetFolder(output);
        Click(window.SelectAllButton);
        await Until(() => window.PickCount == 19 && window.ApplyButton.IsEnabled);
        Click(rotation);
        await window.ApplyAsync();
        Check(window.PickCount == 19 && !window.ApplyButton.IsEnabled && jobs.Count == 0, "Off keeps oversized picks intact");
        Click(rotation);
        Check(window.RequestCount.Text!.Contains("17 paid requests"), "Limit applies to each group");
        await window.ApplyAsync();
        Check(jobs.Count == 17 && jobs.All(job => job.IsSaved) && mock.Requests.Count == 28 &&
            mock.Requests.Skip(11).All(group => group is [3, 0, _]) &&
            mock.Requests.Skip(11).Select(group => group[^1]).Order().SequenceEqual(Enumerable.Range(0, 19).Except([3, 0])),
            "All seventeen targets sent");
        Click(window.ClearButton);
        Click(window.SelectAllButton);
        await Until(() => window.PickCount == 19 && window.ApplyButton.IsEnabled);
        Check(mock.Requests.Count == 28, "Select all after acceptance works without changing settings or submitting");
        mock.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopping = window.ApplyAsync();
        await Until(() => mock.Requests.Count == 31);
        Click(window.StopButton);
        Check(window.Queue.Stopped == 14 && window.PickCount == 2 && rotation.IsChecked == true,
            "Stop pending protects active Rotation groups and references");
        mock.Release.SetResult();
        await stopping;
        Check(jobs.Count == 17 && jobs.Count(j => j.IsSaved) == 3 && window.Queue.RetryCount == 0 &&
            mock.Requests.Count == 31, "Stopped targets never sent or retried");
        Click(window.ClearButton);
        Click(window.ClearSelectionButton);
        Check(!rotation.IsVisible && rotation.IsChecked == false, "Clear resets Rotation");
        foreach (bool split in new[] { false, true })
        {
            if (split)
            {
                Click(window.SplitButton);
                Check(!rotation.IsVisible && rotation.IsChecked == false && window.PickCount == 15,
                    "Split clears Rotation");
                Click(window.ClearSelectionButton);
                Click(window.ClearButton);
                window.GalleryScroll.Offset = default;
                await Settle(window);
            }
            int[] references = [3, 0, 2, 1, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14];
            foreach (int i in references.Append(15).Append(16))
            {
                await window.SelectImageAsync(i);
                if (FindLock(i) == null)
                {
                    window.GalleryScroll.Offset += new Vector(0, window.GalleryScroll.Viewport.Height);
                    await Until(() => FindLock(i) != null);
                }
                Lock(i);
                if (!split && i == 3) Click(rotation);
                if (i < 16) Check(FindLock(i)!.IsChecked == true, "Up to 16 locks allowed");
            }
            Check(window.Notice.IsVisible && window.Notice.Text!.Contains("16") && FindLock(16)!.IsChecked == false &&
                rotation.IsVisible == !split, "Seventeenth lock refused visibly without changing modes");
            await window.ApplyAsync();
            Check(window.PickCount == 17 && !window.ApplyButton.IsEnabled && window.BatchProblem.Text!.Contains("15") &&
                jobs.Count == 0, "Sixteen references plus a target blocked intact");
            Lock(15);
            if (!split) await window.SelectImageAsync(16);
            int count = split ? 2 : 1;
            Check(window.ApplyButton.IsEnabled && window.RequestCount.Text!.Contains($"{count} paid request"),
                "One separate request per target with 15 references");
            await window.ApplyAsync();
            Check(jobs.Count == count && jobs.All(j => j.IsSaved) && window.PickCount == 15 &&
                !window.ApplyButton.IsEnabled && mock.Requests.Count == (split ? 34 : 32),
                "Only locked references are retained and cannot submit alone");
            for (int t = 0; t < count; t++)
            {
                var group = references.Append(15 + t).ToArray();
                Check(jobs[t].Identities.SequenceEqual(group.Select(Source)) &&
                    mock.Requests.TakeLast(count).Count(actual => actual.SequenceEqual(group)) == 1,
                    "Fifteen ordered references and one target per request in both modes");
            }
        }
        Click(window.CombinedButton);
        window.GalleryScroll.Offset = default;
        await Until(() => FindLock(0) != null);
        Lock(0);
        Click(rotation);
        await window.ImportAsync(input);
        Check(!rotation.IsVisible && rotation.IsChecked == false && window.Mode == BatchMode.Single &&
            window.PickCount == 0 && mock.Requests.Count == 34, "Folder import resets Rotation without sending");
        Click(window.ClearButton);
        Click(window.CombinedButton);
        await Settle(window);
        for (int i = 0; i <= 16; i++)
        {
            await window.SelectImageAsync(i);
            if (FindLock(i) == null)
            {
                window.GalleryScroll.Offset += new Vector(0, window.GalleryScroll.Viewport.Height);
                await Until(() => FindLock(i) != null);
            }
            Lock(i);
        }
        await window.ApplyAsync();
        Check(FindLock(16)?.IsChecked == false && window.Notice.IsVisible && !window.ApplyButton.IsEnabled &&
            window.PickCount == 17 && jobs.Count == 0, "Combined cannot lock or submit a seventeenth source");
        await window.SelectImageAsync(16);
        await window.ApplyAsync();
        Check(jobs.Count == 1 && jobs[0].IsSaved && window.PickCount == 16 &&
            mock.Requests.Last().SequenceEqual(Enumerable.Range(0, 16)), "Sixteen locks fit one Combined edit");
        await window.SelectImageAsync(17);
        await window.ApplyAsync();
        Check(window.PickCount == 17 && jobs.Count == 1 && !window.ApplyButton.IsEnabled &&
            mock.Requests.Count == 35, "All carried locks count towards the next Combined limit");
        Click(window.ClearSelectionButton);
        Click(window.ReselectButton);
        await Until(() => window.PickCount == 16 && window.ApplyButton.IsEnabled);
        Check(window.SelectionInfo.Text!.Contains("16 locked") && mock.Requests.Count == 35,
            "Reselect restores all 16 locks without sending");
        mock.RejectNext = true;
        await window.ApplyAsync();
        Check(jobs.Count == 2 && jobs[1].CanRetry, "A rejected full-size group remains retryable");
        await window.RetryEditAsync(jobs[1]);
        Check(jobs.Count == 3 && jobs[2].IsSaved && mock.Requests.Count == 37 &&
            mock.Requests.TakeLast(2).All(group => group.SequenceEqual(Enumerable.Range(0, 16))),
            "Full-size retry preserves every input in order");
        window.Close();
        Console.WriteLine("Passed Rotation order, badges, overlap, retries, oversized selections and per-request limits.");
    }

    private sealed class RotationHandler : HttpMessageHandler
    {
        public const string Instruction = "Use the colors of the references in the last image.";
        public readonly Dictionary<string, int> Inputs = [];
        public readonly List<byte[]> Results = [];
        public readonly ConcurrentQueue<int[]> Requests = new();
        public TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentDictionary<int, byte> rejected = new();
        public bool RejectNext { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var body = json.RootElement;
            string Field(string name) => body.GetProperty(name).GetString()!;
            var group = body.GetProperty("images").EnumerateArray().Select(item =>
                Inputs[item.GetProperty("image_url").GetString()!.Split(',')[1]]).ToArray();
            Check(body.EnumerateObject().Count() == 9 && Field("prompt") == Instruction &&
                new EditOptions(Field("model"), Field("quality"), Field("complexity"), Field("moderation")) == EditOptions.Default &&
                !body.GetProperty("store").GetBoolean() && body.GetProperty("n").GetInt32() == 1 &&
                HasNoDestination(body.GetRawText()), "Private frozen Rotation request");
            Requests.Enqueue(group);
            await Release.Task.WaitAsync(token);
            int target = group[^1];
            if (RejectNext) { RejectNext = false; return new(HttpStatusCode.BadRequest); }
            if (target is 9 or 1 && rejected.TryAdd(target, 0)) return new(HttpStatusCode.BadRequest);
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { data = new[] { new { b64_json = Results[target] } } }))
            };
        }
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
