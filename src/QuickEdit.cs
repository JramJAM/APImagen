using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;

namespace APImagen;

public partial class MainWindow
{
    private sealed class Tile
    {
        public readonly Button Button = new();
        public readonly Image Image = new() { Stretch = Stretch.Uniform };
        public readonly TextBlock Hint = new()
        {
            Text = "Loading…", HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, FontSize = 12
        };
        public readonly CancellationTokenSource Lifetime = new();
        public readonly TextBlock Status = new() { FontSize = 11, FontWeight = FontWeight.SemiBold };
        public readonly TextBlock Number = new()
        {
            FontSize = 13, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        public readonly PathIcon RotationMark = new()
        {
            Data = (Geometry)Application.Current!.Resources["RotationIcon"]!,
            Width = 16, Height = 16, Margin = default, HorizontalAlignment = HorizontalAlignment.Center
        };
        public readonly Border Order = new()
        {
            MinWidth = 32, Height = 32, Padding = new Thickness(4, 0), Margin = new Thickness(10),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        };
        public readonly Border Badge = new()
        {
            Padding = new Thickness(6, 2), Margin = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom
        };
        public readonly ToggleButton LockButton = new()
        {
            Classes = { "photoLock" }, IsVisible = false, Width = 32, Height = 32,
            Padding = default, CornerRadius = new CornerRadius(16),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        private readonly PathIcon lockIcon = new() { Width = 18, Height = 18, Margin = default };
        public bool Prepared { get; private set; }
        public int Generation { get; set; }

        public void UpdateLock(bool visible, bool locked, string name)
        {
            LockButton.IsChecked = visible && locked;
            LockButton.IsVisible = visible;
            if (!visible) return;
            lockIcon.Data = (Geometry)Application.Current!.Resources[locked ? "LockedIcon" : "UnlockedIcon"]!;
            LockButton.Content = lockIcon;
            AutomationProperties.SetName(LockButton, locked ? $"Unlock {name}" : $"Lock {name}");
            ToolTip.SetTip(LockButton, locked
                ? "Unlock to deselect after the next batch"
                : "Keep this image as a reference in each edit");
        }

        public void Show(Bitmap? bitmap, bool prepared)
        {
            if (prepared) Generation++;
            var old = Image.Source as Bitmap;
            Image.Source = bitmap;
            old?.Dispose();
            Hint.IsVisible = bitmap == null;
            if (bitmap == null) Hint.Text = "Unavailable";
            Prepared = prepared;
        }

        public void Remove()
        {
            Lifetime.Cancel();
            Lifetime.Dispose();
            var bitmap = Image.Source as Bitmap;
            Image.Source = null;
            bitmap?.Dispose();
        }
    }

    private string[] gallery = [];
    private Dictionary<string, SourceStamp> browserGallery = [];
    private Dictionary<string, DateTime> modified = [];
    private readonly Dictionary<int, Tile> tiles = [];
    private readonly SemaphoreSlim thumbnailSlots = new(2);
    private readonly SemaphoreSlim preparationSlot = new(1);
    private int selected = -1;
    private int columns;
    private int selectionVersion;
    private double tileHeight;
    internal int GalleryCount => gallery.Length;
    internal int VisibleTiles => tiles.Count;
    internal int ReadyTiles => tiles.Values.Count(t => t.Image.Source != null);
    private bool InGallery => GalleryScroll.IsVisible;

    private async void ImportClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!CanReplace) return;
        selecting = true;
        UpdateControls();
        try
        {
            var picks = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Import images for Quick Edit"
            });
            if (picks.Count == 0) return;
            using var folderItem = picks[0];
            if (folderItem.TryGetLocalPath() is string path) await ImportAsync(path);
            else RejectSource("Choose a local folder.");
        }
        catch (Exception) { RejectSource("Could not open the folder. Try dropping it here."); }
        finally { selecting = false; UpdateControls(); }
    }

    private void BeginGallery()
    {
        ClearSource();
        CloseGallery();
        SourceHeading.Text = "Quick Edit";
        GalleryScroll.IsVisible = true;
        SourceCanvas.IsVisible = false;
        Warn();
    }

    private void ShowGallery()
    {
        OrderGallery();
        SourceName.Text = gallery.Length == 0 ? "No supported images" : "Select an image";
        if (gallery.Length == 0)
            Warn("No PNG, JPEG or WebP files found. Import a folder containing images, or browse for one file.");
        GalleryScroll.Offset = default;
        RenderTiles();
    }

    internal void ImportBrowserGallery(IReadOnlyList<SourceStamp> images)
    {
        if (!CanReplace || images.Count == 0 || images.Any(s => s.BrowserBytes == 0))
            throw new ImageFileException("Cannot replace this gallery right now.");
        var sources = images.ToDictionary(s => s.Path);
        BeginGallery();
        browserGallery = sources;
        gallery = sources.Keys.ToArray();
        modified = images.ToDictionary(s => s.Path, s => s.ModifiedUtc);
        ShowGallery();
        UpdateControls();
    }

    internal async Task ImportAsync(string directory)
    {
        if (loading) return;
        loading = true;
        BeginGallery();
        SourceName.Text = "Reading folder…";
        UpdateControls();
        try
        {
            var dates = new Dictionary<string, DateTime>();
            gallery = await Task.Run(() => ImageFiles.ListImages(directory, dates));
            modified = dates;
            ShowGallery();
        }
        catch (Exception)
        {
            SourceName.Text = "Folder unavailable";
            Warn("Could not read this folder. Check access or import another folder.");
        }
        finally { loading = false; UpdateControls(); }
    }

    private void CloseGallery()
    {
        selectionVersion++;
        ClearPicks();
        previousSelection = null;
        modified.Clear();
        browserGallery.Clear();
        batchMode = BatchMode.Single;
        selected = -1;
        gallery = [];
        GalleryScroll.IsVisible = false;
        SourceCanvas.IsVisible = true;
        SourceHeading.Text = "Single edit";
        RemoveTiles();
        Tiles.Height = 0;
    }

    private void RemoveTiles()
    {
        Tiles.Children.Clear();
        foreach (var tile in tiles.Values) tile.Remove();
        tiles.Clear();
    }

    private void OrderGallery()
    {
        // Snapshot modification dates during import. Changing sort never reopens files.
        IEnumerable<string> entries = browserGallery.Count == 0 ? gallery : browserGallery.Keys;
        var byName = entries.OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => Path.GetFileName(path), StringComparer.Ordinal);
        gallery = GallerySort.SelectedIndex switch
        {
            1 => byName.Reverse().ToArray(),
            2 => byName.OrderBy(path => modified[path]).ToArray(),
            3 => byName.OrderByDescending(path => modified[path]).ToArray(),
            _ => byName.ToArray()
        };
    }

    private void SortGallery(object? sender, SelectionChangedEventArgs args)
    {
        browser?.Refresh();
        if (!InGallery || gallery.Length == 0) return;
        string? single = selected >= 0 ? gallery[selected] : null;
        OrderGallery();
        selected = single == null ? -1 : Array.IndexOf(gallery, single);
        var byPath = picks.ToDictionary(p => p.Path);
        byIndex.Clear();
        for (int i = 0; i < gallery.Length; i++)
            if (byPath.TryGetValue(gallery[i], out var pick))
            {
                pick.Index = i;
                byIndex.Add(i, pick);
            }
        RemoveTiles();
        GalleryScroll.Offset = default;
        RenderTiles();
    }

    private void GalleryScrolled(object? sender, ScrollChangedEventArgs e) => RenderTiles();
    private void GalleryResized(object? sender, SizeChangedEventArgs e) => RenderTiles();

    // Keep the file index in memory but create controls and decode pixels only for
    // visible rows and one buffer row on each side. A stale decode never updates a reused cell.
    private void RenderTiles()
    {
        if (!InGallery || gallery.Length == 0 || GalleryScroll.Bounds.Width <= 0) return;
        double width = Math.Max(1, GalleryScroll.Bounds.Width - 4);
        columns = Math.Max(2, (int)(width / 230));
        double tileWidth = Math.Floor(width / columns);
        // Fit two rows when there is room, without flattening images when Results opens.
        double ideal = Math.Round((tileWidth - 16) * 0.75) + 40;
        tileHeight = Math.Clamp(Math.Floor(GalleryScroll.Bounds.Height / 2), Math.Min(ideal, 168), ideal);
        Tiles.Height = Math.Ceiling((double)gallery.Length / columns) * tileHeight;
        int first = Math.Max(0, (int)(GalleryScroll.Offset.Y / tileHeight) - 1) * columns;
        int last = Math.Min(gallery.Length,
            ((int)Math.Ceiling((GalleryScroll.Offset.Y + GalleryScroll.Bounds.Height) / tileHeight) + 1) * columns);
        foreach (int i in tiles.Keys.Where(i => i < first || i >= last).ToArray())
        {
            var expired = tiles[i];
            tiles.Remove(i);
            Tiles.Children.Remove(expired.Button);
            Tiles.Children.Remove(expired.LockButton);
            expired.Remove();
        }
        for (int i = first; i < last; i++)
        {
            if (!tiles.TryGetValue(i, out var tile))
            {
                tile = CreateTile(i);
                tiles.Add(i, tile);
                Tiles.Children.Add(tile.Button);
                // Sibling controls keep lock clicks and keyboard activation separate from selection.
                Tiles.Children.Add(tile.LockButton);
                if (LookupPick(i) is { Image: not null } pick) ShowPick(tile, pick);
                else if (i == selected && source != null) ShowPreparedTile(tile, source);
                else _ = DecodeTileAsync(tile, gallery[i], tile.Lifetime.Token, LookupPick(i)?.Stamp);
            }
            var button = tile.Button;
            button.Width = tileWidth - 8;
            button.Height = tileHeight - 8;
            double left = i % columns * tileWidth, top = i / columns * tileHeight;
            Canvas.SetLeft(button, left);
            Canvas.SetTop(button, top);
            const double inset = 14;
            Canvas.SetLeft(tile.LockButton, left + tileWidth - inset - tile.LockButton.Width);
            Canvas.SetTop(tile.LockButton, top + inset);
        }
    }

    private Tile CreateTile(int index)
    {
        string name = Path.GetFileName(gallery[index]);
        var tile = new Tile();
        var caption = new TextBlock
        {
            Text = name, FontSize = 15, TextAlignment = TextAlignment.Left,
            Margin = new Thickness(4, 1, 4, 3), TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetRow(caption, 1);
        tile.Image.Margin = new Thickness(4);
        var frame = new Border
        {
            Classes = { "frame" }, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(5)
        };
        tile.Badge.Classes.Add("panel");
        tile.Badge.Child = tile.Status;
        tile.Order.Classes.Add("order");
        tile.Order.Child = tile.Number;
        ShowTileStatus(tile, index);
        tile.Button.Content = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            Children = { tile.Image, frame, tile.Hint, tile.Badge, tile.Order, caption }
        };
        tile.Button.Classes.Add("tile");
        ToolTip.SetTip(tile.Button, name);
        AutomationProperties.SetAutomationId(tile.LockButton, $"LockImage{index}");
        tile.LockButton.Click += (_, e) =>
        {
            e.Handled = true;
            if (!tile.LockButton.IsVisible || !tiles.TryGetValue(index, out var current) || current != tile) return;
            ToggleLock(index);
            // Restore the model value if an in-progress operation prevented the change.
            ShowSelection(tile, index);
        };
        ShowSelection(tile, index);
        tile.Button.Click += async (_, _) =>
        {
            if (tiles.GetValueOrDefault(index) == tile) await SelectImageAsync(index);
        };
        tile.Button.KeyDown += Navigate;
        tile.LockButton.KeyDown += Navigate;
        void Navigate(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            int next = e.Key switch
            {
                Key.Left => index - 1, Key.Right => index + 1,
                Key.Up => index - columns, Key.Down => index + columns,
                Key.Home => 0, Key.End => gallery.Length - 1,
                _ => -1
            };
            if (next < 0 || next >= gallery.Length) return;
            e.Handled = true;
            double top = next / columns * tileHeight;
            if (top < GalleryScroll.Offset.Y || top + tileHeight > GalleryScroll.Offset.Y + GalleryScroll.Bounds.Height)
                GalleryScroll.Offset = new Vector(0, top);
            RenderTiles();
            if (tiles.TryGetValue(next, out var target)) target.Button.Focus();
            if (batchMode == BatchMode.Single) _ = SelectImageAsync(next);
        }
        return tile;
    }

    // Snapshot the identity on the UI thread. The worker must never resolve a
    // browser-supplied filename or look up a reused index after a sort/import.
    internal Func<Bitmap> GalleryThumbnail(int index, int edge)
    {
        string path = gallery[index];
        var stamp = (selected == index ? source?.Stamp : LookupPick(index)?.Stamp)
            ?? browserGallery.GetValueOrDefault(path);
        return () => stamp == null ? ImageFiles.Thumbnail(path, edge) : ImageFiles.Thumbnail(stamp, edge);
    }

    private async Task DecodeTileAsync(Tile tile, string path, CancellationToken token, SourceStamp? stamp = null)
    {
        stamp ??= browserGallery.GetValueOrDefault(path);
        int generation = ++tile.Generation;
        try
        {
            await thumbnailSlots.WaitAsync(token);
            try
            {
                var bitmap = await Task.Run(() => stamp == null ? ImageFiles.Thumbnail(path, 288) : ImageFiles.Thumbnail(stamp, 288), token);
                if (token.IsCancellationRequested || tile.Generation != generation || stamp == null && tile.Prepared) bitmap.Dispose();
                else tile.Show(bitmap, false);
            }
            finally { thumbnailSlots.Release(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!token.IsCancellationRequested && tile.Generation == generation && (stamp != null || !tile.Prepared)) tile.Show(null, false);
        }
    }

    private void ShowTileStatus(Tile tile, int index)
    {
        var job = queue.Latest(gallery[index]);
        tile.Badge.IsVisible = job != null;
        tile.Status.Text = job == null ? "" : $"#{job.Number}  {job.Status}";
        tile.Status.Classes.Set("success", job?.IsSaved == true);
        tile.Status.Classes.Set("warning", job?.HasError == true);
    }

    private void RefreshBadges()
    {
        foreach (var (i, tile) in tiles)
        {
            ShowTileStatus(tile, i);
            ShowSelection(tile, i);
        }
    }

    // A file may change after import. Always show the exact prepared source while
    // it is selected, including when its previous on-screen controls were recycled.
    private void ShowPreparedTile(Tile tile, SourceImage image)
    {
        try { tile.Show(ImageFiles.Thumbnail(image.Preview, 288), true); }
        catch (ImageFileException)
        {
            tile.Show(null, true);
            ClearSource();
            Warn("Could not preview this image. Try selecting it again.");
            UpdateControls();
        }
    }

    internal async Task SelectImageAsync(int index)
    {
        if (!InGallery || loading || index < 0 || index >= gallery.Length) return;
        if (batchMode != BatchMode.Single)
        {
            await TogglePickAsync(index);
            return;
        }
        if (index == selected && source != null) return;
        string path = gallery[index];
        var upload = browserGallery.GetValueOrDefault(path);
        int version = ++selectionVersion;
        selected = index;
        foreach (var (i, tile) in tiles) tile.Button.Classes.Set("selected", i == index);
        ClearSource();
        SourceName.Text = "Preparing image…";
        Warn();
        UpdateControls();
        await preparationSlot.WaitAsync();
        try
        {
            if (version != selectionVersion) return;
            var prepared = await Task.Run(() => upload == null
                ? ImageFiles.Load(path, gallery: true) : ImageFiles.Load(upload, 1600));
            if (version != selectionVersion) { prepared.Dispose(); return; }
            AcceptSource(prepared, path);
            if (tiles.TryGetValue(selected, out var tile)) ShowPreparedTile(tile, prepared);
        }
        catch (Exception ex)
        {
            if (version != selectionVersion) return;
            if (tiles.TryGetValue(selected, out var tile)) tile.Show(null, true);
            SourceName.Text = Path.GetFileName(path);
            Warn(ex is ImageFileException ? ex.Message : "Cannot read this image. Choose another thumbnail.");
        }
        finally
        {
            preparationSlot.Release();
            if (version == selectionVersion) UpdateControls();
        }
    }
}
