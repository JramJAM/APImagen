using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace APImagen;

internal enum BatchMode { Single, Combined, Split }

public partial class MainWindow
{
    private sealed class Pick(int index, string path)
    {
        public int Index { get; } = index;
        public string Path { get; } = path;
        public bool Started { get; set; }
        public SourceImage? Image { get; set; }
        public string? Problem { get; set; }
    }

    private BatchMode batchMode;
    private readonly List<Pick> picks = [];
    internal BatchMode Mode => batchMode;
    internal int PickCount => picks.Count;
    private int RequestCount => batchMode == BatchMode.Combined && picks.Count > 0 ? 1 : picks.Count;

    private void HeaderResized(object? sender, SizeChangedEventArgs e) => FitHeader();

    private void FitHeader()
    {
        if (FileActions == null) return;
        double width = SourceHeader.Bounds.Width;
        double modes = Math.Max(326, ModeRow.Bounds.Width);
        bool wrap = InGallery && width < modes + 106;
        bool compact = InGallery && !wrap && width < modes + 214;
        Grid.SetRow(FileActions, wrap ? 1 : 0);
        FileActions.Margin = wrap ? new Thickness(0, 6, 0, 0) : default;
        PasteCaption.IsVisible = BrowseCaption.IsVisible = !compact;
        BrowseIconView.Margin = PasteIconView.Margin = new Thickness(0, 0, compact ? 0 : 8, 0);
    }

    private void CombinedClick(object? sender, RoutedEventArgs e) =>
        SetBatchMode(batchMode == BatchMode.Combined ? BatchMode.Single : BatchMode.Combined);
    private void SplitClick(object? sender, RoutedEventArgs e) =>
        SetBatchMode(batchMode == BatchMode.Split ? BatchMode.Single : BatchMode.Split);
    private void SingleClick(object? sender, RoutedEventArgs e) => SetBatchMode(BatchMode.Single);

    private void ClearSelectionClick(object? sender, RoutedEventArgs e)
    {
        if (!CanReplace) return;
        ClearPicks();
        Warn();
        RefreshBadges();
        UpdateControls();
    }

    private void ClearPicks()
    {
        foreach (var pick in picks) pick.Image?.Dispose();
        picks.Clear();
    }

    internal void SetBatchMode(BatchMode mode)
    {
        if (!InGallery || !CanReplace) return;
        if (mode == BatchMode.Single || batchMode == BatchMode.Single)
        {
            selectionVersion++;
            selected = -1;
            ClearSource();
            ClearPicks();
            SourceName.Text = gallery.Length == 0 ? "No supported images" : "Select an image";
        }
        batchMode = mode;
        Warn();
        RefreshBadges();
        UpdateControls();
    }

    private async Task TogglePickAsync(int index)
    {
        if (!CanReplace) return;
        Warn();
        var existing = picks.Find(p => p.Index == index);
        if (existing != null)
        {
            picks.Remove(existing);
            existing.Image?.Dispose();
        }
        else picks.Add(new Pick(index, gallery[index]));

        RefreshBadges();
        UpdateControls();
        // Keep an over-limit selection visible and blocked. Never silently trim it.
        if (picks.Count > ImageClient.MaxImages) return;
        var waiting = picks.Where(p => !p.Started).ToArray();
        await Task.WhenAll(waiting.Select(PreparePickAsync));
    }

    private async Task PreparePickAsync(Pick pick)
    {
        pick.Started = true;
        await preparationSlot.WaitAsync();
        try
        {
            if (!picks.Contains(pick)) return;
            var prepared = await Task.Run(() => ImageFiles.Load(pick.Path, 288));
            if (!picks.Contains(pick)) { prepared.Dispose(); return; }
            pick.Image = prepared;
            if (tiles.TryGetValue(pick.Index, out var tile)) ShowPick(tile, pick);
        }
        catch (Exception error)
        {
            if (!picks.Contains(pick)) return;
            pick.Problem = error is ImageFileException ? error.Message : "Cannot prepare this image.";
            if (tiles.TryGetValue(pick.Index, out var tile)) tile.Show(null, true);
        }
        finally
        {
            preparationSlot.Release();
            if (picks.Contains(pick)) { RefreshBadges(); UpdateControls(); }
        }
    }

    private static void ShowPick(Tile tile, Pick pick)
    {
        try { tile.Show(ImageFiles.Thumbnail(pick.Image!.Preview, 288), true); }
        catch (ImageFileException)
        {
            pick.Problem = "Could not preview this image. Deselect it and try again.";
            tile.Show(null, true);
        }
    }

    private void ShowSelection(Tile tile, int index)
    {
        int order = picks.FindIndex(p => p.Index == index);
        bool marked = order >= 0;
        tile.Button.Classes.Set("selected", marked || selected == index);
        tile.Order.IsVisible = marked;
        tile.Number.Text = marked ? (order + 1).ToString() : "";
        string name = Path.GetFileName(gallery[index]);
        AutomationProperties.SetName(tile.Button, marked ? $"Selected {order + 1} of {picks.Count}, {name}" : name);
    }

    private string? BatchBlocker()
    {
        if (picks.Count == 0) return null;
        if (batchMode == BatchMode.Combined && picks.Count > ImageClient.MaxImages)
            return $"Combined Batch accepts up to {ImageClient.MaxImages} images. Deselect {picks.Count - ImageClient.MaxImages} to continue.";
        if (batchMode == BatchMode.Split && picks.Count > EditQueue.Capacity)
            return $"Split Batch accepts up to {EditQueue.Capacity} images. Deselect {picks.Count - EditQueue.Capacity} to continue.";
        int broken = picks.FindIndex(p => p.Problem != null);
        if (broken >= 0) return $"Selection {broken + 1} could not be prepared. {picks[broken].Problem} Deselect it to continue.";
        int blocked = picks.FindIndex(p => queue.Latest(p.Path) is { IsBusy: true } or { NeedsSave: true });
        if (blocked >= 0) return $"Selection {blocked + 1} has an unfinished edit. Wait, retry its save, or deselect it.";
        if (RequestCount > queue.Available)
            return $"This batch needs {RequestCount} queue slots. {queue.Available} of {EditQueue.Capacity} are free. Wait or select fewer images.";
        if (picks.Sum(p => p.Image?.Bytes.LongLength ?? 0) > queue.AvailableBytes)
            return "The queued images would exceed the 256 MiB input limit. Wait for other edits or select fewer images.";
        return null;
    }

    private void UpdateBatchControls(int promptLength)
    {
        bool batch = batchMode != BatchMode.Single;
        BatchButtons.IsVisible = InGallery;
        BatchButtons.IsEnabled = CanReplace && gallery.Length > 0;
        CombinedButton.IsChecked = batchMode == BatchMode.Combined;
        SplitButton.IsChecked = batchMode == BatchMode.Split;
        SourceFooter.IsVisible = !batch;
        BatchFooter.IsVisible = batch;
        BatchFooter.IsEnabled = CanReplace;
        ClearSelectionButton.IsEnabled = picks.Count > 0;
        BatchProblem.IsVisible = false;
        if (!batch)
        {
            PromptHint.Text = "Kept when you replace the source";
            GalleryHint.Text = "Apply the prompt to one image at a time.";
            return;
        }
        bool combined = batchMode == BatchMode.Combined;
        GalleryHint.Text = combined ? "Combine your selection in one edit." : "Each selected image gets its own edit.";
        int requests = RequestCount;
        string unit = requests == 1 ? "request" : "requests";
        string? blocked = BatchBlocker();
        BatchProblem.Text = blocked;
        BatchProblem.IsVisible = blocked != null;
        bool preparing = picks.Any(p => p.Image == null) && blocked == null;
        SelectionInfo.Text = $"{picks.Count} of {gallery.Length:N0} selected" + (preparing ? "  ·  Preparing…" : "");
        PromptHint.Text = picks.Count == 0
            ? combined ? "Combined Batch  ·  Select images in order for one result" : "Split Batch  ·  One request per selected image"
            : $"{picks.Count} selected   →   {requests} paid {unit}   ·   {requests} {(requests == 1 ? "result" : "results")}";
        ApplyLabel.Text = loading ? "Checking…" : "Apply prompt";
        ToolTip.SetTip(ApplyButton, blocked ?? $"Send {requests} paid {unit} with the current prompt and settings");
        ApplyButton.IsEnabled = CanReplace && picks.Count > 0 && !preparing && blocked == null &&
            !string.IsNullOrWhiteSpace(Prompt.Text) && promptLength <= 32000;
    }

    private async Task ApplyBatchAsync()
    {
        if (!CanReplace || !ApplyButton.IsEnabled || picks.Count == 0 || BatchBlocker() != null ||
            picks.Any(p => p.Image == null)) return;
        if (profile.Key is not string key)
        {
            await ManageKeyAsync();
            return;
        }
        var settings = CurrentPreferences();
        if (string.IsNullOrWhiteSpace(settings.Prompt) || settings.Prompt.EnumerateRunes().Count() > 32000) return;
        bool combined = batchMode == BatchMode.Combined;
        List<(EditJob Job, ImageInput[] Images)> admitted;
        loading = true;
        Warn();
        UpdateControls();
        try
        {
            // Common preflight before any request. Each job also checks its own folder
            // when its slot opens in case access changes while waiting.
            await Task.Run(() => ImageFiles.CheckDirectory(settings.Folder));
            admitted = queue.AdmitBatch(picks.Select(p => (p.Path, p.Image!)).ToArray(), combined);
            ClearPicks();
        }
        catch (Exception error)
        {
            Warn(error is EditException or ImageFileException ? error.Message :
                "No edits sent. Check the selection and available queue space, then try again.");
            return;
        }
        finally { loading = false; RefreshBadges(); UpdateControls(); }

        Dispatcher.UIThread.Post(() => ResultScroll.ScrollToEnd(), DispatcherPriority.Loaded);
        var tasks = admitted.Select(entry => queue.RunAsync(entry.Job, entry.Images, settings, key)).ToArray();
        // A completed split edit can release its inputs while the rest are still in flight.
        admitted.Clear();
        await Task.WhenAll(tasks);
    }
}
