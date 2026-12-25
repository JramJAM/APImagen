using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace APImagen;

internal enum BatchMode { Single, Combined, Split }

public partial class MainWindow
{
    private sealed class Pick(int index, string path)
    {
        public int Index { get; } = index;
        public string Path { get; } = path;
        public int Order { get; set; }
        public bool Locked { get; set; }
        public bool Carried { get; set; }
        public SourceStamp? Stamp { get; set; }
        public SourceImage? Image { get; set; }
        public string? Problem { get; set; }
    }

    private BatchMode batchMode;
    private readonly List<Pick> picks = [];
    private readonly Dictionary<int, Pick> byIndex = [];
    private CancellationTokenSource? scanning, submitting;
    private bool retainedOnly;
    private Pick? LookupPick(int index) => byIndex.GetValueOrDefault(index);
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
        scanning?.Cancel();
        scanning = null;
        retainedOnly = false;
        foreach (var pick in picks) pick.Image?.Dispose();
        picks.Clear();
        byIndex.Clear();
    }

    private void KeepLocked()
    {
        foreach (var pick in picks.Where(p => !p.Locked))
        {
            byIndex.Remove(pick.Index);
            pick.Image?.Dispose();
        }
        picks.RemoveAll(p => !p.Locked);
        Renumber();
        foreach (var pick in picks) pick.Carried = true;
        retainedOnly = picks.Count > 0;
    }

    private void Renumber()
    {
        for (int i = 0; i < picks.Count; i++) picks[i].Order = i + 1;
    }

    private void ToggleLock(int index)
    {
        if (batchMode != BatchMode.Combined || !CanReplace || LookupPick(index) is not { } pick) return;
        pick.Locked = !pick.Locked;
        retainedOnly = false;
        Warn();
        RefreshBadges();
        UpdateControls();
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
        if (mode == BatchMode.Split)
        {
            retainedOnly = false;
            foreach (var pick in picks) pick.Locked = pick.Carried = false;
        }
        batchMode = mode;
        Warn();
        RefreshBadges();
        UpdateControls();
    }

    private Pick AddPick(int index)
    {
        var pick = new Pick(index, gallery[index]) { Order = picks.Count + 1 };
        picks.Add(pick);
        byIndex.Add(index, pick);
        return pick;
    }

    private async Task TogglePickAsync(int index)
    {
        if (!CanReplace) return;
        Warn();
        retainedOnly = false;
        if (byIndex.Remove(index, out var existing))
        {
            picks.RemoveAt(existing.Order - 1);
            existing.Image?.Dispose();
            Renumber();
            RefreshBadges();
            UpdateControls();
            return;
        }
        var pick = AddPick(index);
        RefreshBadges();
        UpdateControls();
        // Combined mode validates a small selection in full. The queue never retains
        // these prepared bytes. Oversized selections can still switch to Split.
        bool prepare = batchMode == BatchMode.Combined && picks.Count <= ImageClient.MaxImages;
        await preparationSlot.WaitAsync();
        try
        {
            if (LookupPick(index) != pick) return;
            if (prepare)
            {
                var image = await Task.Run(() => ImageFiles.Load(pick.Path, 288));
                if (LookupPick(index) != pick) { image.Dispose(); return; }
                pick.Stamp = image.Stamp;
                pick.Image = image with { Bytes = [] };
                if (tiles.TryGetValue(index, out var tile)) ShowPick(tile, pick);
            }
            else
            {
                pick.Stamp = await Task.Run(() => ImageFiles.Capture(pick.Path));
                if (LookupPick(index) == pick && tiles.TryGetValue(index, out var tile))
                    _ = DecodeTileAsync(tile, pick.Path, tile.Lifetime.Token, pick.Stamp);
            }
        }
        catch (Exception error)
        {
            if (LookupPick(index) != pick) return;
            pick.Problem = error is ImageFileException ? error.Message : "Cannot prepare this image.";
            if (tiles.TryGetValue(index, out var tile)) tile.Show(null, true);
        }
        finally
        {
            preparationSlot.Release();
            if (LookupPick(index) == pick) { RefreshBadges(); UpdateControls(); }
        }
    }

    private async void SelectAllClick(object? sender, RoutedEventArgs e)
    {
        if (!CanReplace || batchMode != BatchMode.Split || scanning != null) return;
        Warn();
        var added = new List<Pick>();
        for (int i = 0; i < gallery.Length; i++)
            if (!byIndex.ContainsKey(i)) added.Add(AddPick(i));
        using var stop = new CancellationTokenSource();
        scanning = stop;
        RefreshBadges();
        UpdateControls();
        try
        {
            // Bounded reads, no pixel buffers or per-file tasks for a large folder.
            foreach (var chunk in added.Chunk(32))
            {
                var checks = await Task.Run(() =>
                {
                    var stamps = new SourceStamp?[chunk.Length];
                    for (int i = 0; i < chunk.Length && !stop.IsCancellationRequested; i++)
                    {
                        try { stamps[i] = ImageFiles.Capture(chunk[i].Path); }
                        catch (ImageFileException) { }
                    }
                    return stamps;
                });
                if (stop.IsCancellationRequested) return;
                for (int i = 0; i < chunk.Length; i++)
                {
                    var pick = chunk[i];
                    if (LookupPick(pick.Index) != pick) continue;
                    pick.Stamp = checks[i];
                    if (pick.Stamp == null) pick.Problem = "This image is unavailable.";
                    else if (tiles.TryGetValue(pick.Index, out var tile))
                        _ = DecodeTileAsync(tile, pick.Path, tile.Lifetime.Token, pick.Stamp);
                }
                UpdateControls();
            }
        }
        finally
        {
            if (scanning == stop) { scanning = null; UpdateControls(); }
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
        var pick = LookupPick(index);
        int order = pick?.Order ?? 0;
        bool marked = pick != null;
        tile.Button.Classes.Set("selected", marked || selected == index);
        tile.Order.IsVisible = marked;
        tile.Number.Text = marked ? order.ToString() : "";
        string name = Path.GetFileName(gallery[index]);
        tile.UpdateLock(marked && batchMode == BatchMode.Combined, pick?.Locked == true, name);
        tile.LockButton.IsEnabled = CanReplace;
        AutomationProperties.SetName(tile.Button, marked ? $"Selected {order} of {picks.Count}, {name}" : name);
    }

    private string? BatchBlocker()
    {
        if (picks.Count == 0) return null;
        if (batchMode == BatchMode.Combined && picks.Count > ImageClient.MaxImages)
            return $"Combined Batch accepts up to {ImageClient.MaxImages} images. Deselect {picks.Count - ImageClient.MaxImages} to continue.";
        int broken = picks.FindIndex(p => p.Problem != null);
        if (broken >= 0) return $"Selection {broken + 1} could not be prepared. {picks[broken].Problem} Deselect it to continue.";
        int blocked = picks.FindIndex(p => !p.Locked && !p.Carried && queue.Pending(p.Path) != null);
        if (blocked >= 0) return batchMode == BatchMode.Combined
            ? $"Selection {blocked + 1} is busy. Lock it to reuse it, wait or deselect it."
            : $"Selection {blocked + 1} has an unfinished edit. Wait, retry its save, or deselect it.";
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
        SelectAllButton.IsVisible = batchMode == BatchMode.Split;
        SelectAllButton.IsEnabled = picks.Count < gallery.Length && scanning == null;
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
        int remaining = picks.Count(p => p.Stamp == null && p.Problem == null);
        bool preparing = remaining > 0 || scanning != null;
        int locked = picks.Count(p => p.Locked);
        SelectionInfo.Text = preparing ? $"Checking {picks.Count - remaining:N0} of {picks.Count:N0}…"
            : locked > 0 ? $"{picks.Count} selected  ·  {locked} locked"
            : $"{picks.Count:N0} of {gallery.Length:N0} selected";
        PromptHint.Text = picks.Count == 0
            ? combined ? "Combined Batch  ·  Select images in order for one result" : "Split Batch  ·  One request per selected image"
            : $"{picks.Count} selected   →   {requests} paid {unit}   ·   {requests} {(requests == 1 ? "result" : "results")}";
        if (retainedOnly) PromptHint.Text = $"{locked} locked  ·  Add an image or change the prompt or settings to edit again";
        ApplyLabel.Text = loading ? "Checking…" : "Apply prompt";
        ToolTip.SetTip(ApplyButton, blocked ?? $"Send {requests} paid {unit} with the current prompt and settings");
        ApplyButton.IsEnabled = CanReplace && picks.Count > 0 && !retainedOnly && !preparing && blocked == null &&
            !string.IsNullOrWhiteSpace(Prompt.Text) && promptLength <= 32000;
    }

    private async Task ApplyBatchAsync()
    {
        if (!CanReplace || !ApplyButton.IsEnabled || picks.Count == 0 || BatchBlocker() != null ||
            picks.Any(p => p.Stamp == null)) return;
        if (profile.Key is not string key)
        {
            await ManageKeyAsync();
            return;
        }
        var settings = CurrentPreferences();
        if (string.IsNullOrWhiteSpace(settings.Prompt) || settings.Prompt.EnumerateRunes().Count() > 32000) return;
        bool combined = batchMode == BatchMode.Combined;
        var inputs = picks.Select(p => (Source: p.Stamp!, Reusable: combined && (p.Locked || p.Carried))).ToArray();
        Task done;
        int first;
        using var stop = new CancellationTokenSource();
        submitting = stop;
        var needsCheck = combined ? picks.Where(p => p.Image == null).Select(p => p.Stamp!).ToHashSet() : null;
        loading = true;
        Warn();
        RefreshBadges();
        UpdateControls();
        try
        {
            await Task.Run(() =>
            {
                ImageFiles.CheckDirectory(settings.Folder);
                if (!combined) return;
                foreach (var item in inputs)
                {
                    if (stop.IsCancellationRequested) return;
                    if (needsCheck!.Contains(item.Source))
                    {
                        using var check = ImageFiles.Load(item.Source, 32);
                    }
                    else ImageFiles.Verify(item.Source);
                }
            });
            if (stop.IsCancellationRequested) return;
            first = queue.Jobs.Count;
            done = queue.SubmitBatch(inputs, combined, settings, key);
            if (combined) KeepLocked();
            else ClearPicks();
        }
        catch (Exception error)
        {
            Warn(error is EditException or ImageFileException ? error.Message :
                "No edits sent. Check the selection and try again.");
            return;
        }
        finally { submitting = null; loading = false; RefreshBadges(); UpdateControls(); }

        ScrollToJob(first);
        await done;
    }
}
