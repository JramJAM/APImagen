using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace APImagen;

public partial class MainWindow : Window
{
    private readonly ImageClient client;
    private readonly LocalProfile profile;
    private readonly Appearance appearance;
    internal Appearance Appearance => appearance;
    private readonly EditQueue queue;
    internal EditQueue Queue => queue;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Preferences? initialPreferences;
    private string folder;
    private SourceImage? source;
    private string sourceId = "";
    private EditJob? current;
    private bool showJobs;
    private bool loading;
    private bool initialized;
    private bool selecting;
    private bool confirmedClose;
    private bool confirming;
    private bool enterDown;

    public MainWindow() : this(LocalProfile.Current(), new ImageClient()) { }

    internal MainWindow(LocalProfile profile, ImageClient client)
    {
        this.profile = profile;
        this.client = client;
        queue = new EditQueue(client);
        InitializeComponent();
        appearance = new Appearance(profile.ProfileDirectory);
        appearance.Changed += RefreshAppearance;
        JobList.ItemsSource = queue.Jobs;
        queue.Changed += JobChanged;
        if (OperatingSystem.IsWindows())
        {
            PropertyChanged += (_, args) =>
            {
                if (args.Property != ActualTransparencyLevelProperty) return;
                UpdateBackground();
            };
        }
        RefreshAppearance();
        DragDrop.AddDragOverHandler(this, DragOverWindow);
        DragDrop.AddDropHandler(this, DropOnWindow);
        AddHandler(KeyDownEvent, Shortcut, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => { if (e.Key == Key.Enter) enterDown = false; }, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => enterDown = false;
        if (Screens.Primary is { } screen)
        {
            Width = Math.Min(Width, screen.WorkingArea.Width / screen.Scaling - 20);
            Height = Math.Min(Height, screen.WorkingArea.Height / screen.Scaling - 50);
        }
        timer.Tick += (_, _) =>
        {
            foreach (var job in queue.Jobs.Where(j => j.IsBusy)) job.Tick();
            if (current != null) Elapsed.Text = current.Time + " elapsed";
        };

        try { initialPreferences = profile.ReadPreferences(); }
        catch (Exception) { Warn("Could not read your saved preferences. Check the prompt, settings and save folder."); }
        if (profile.RecoveredSettings) Warn("Some saved choices were missing or unavailable. Check the settings and save folder before editing.");
        try { profile.LoadKey(); }
        catch (Exception) { Warn("Could not read the saved API key. Use Add API key to replace or remove it."); }
        var settings = initialPreferences ?? profile.Defaults;
        folder = settings.Folder;
        SetFolder(folder);
        Configure(Model, EditOptions.Models, settings.Options.Model);
        Configure(Quality, EditOptions.Qualities, settings.Options.Quality);
        Configure(Complexity, EditOptions.Complexities, settings.Options.Complexity);
        Configure(Moderation, EditOptions.Moderations, settings.Options.Moderation);
        Prompt.Text = settings.Prompt;
        initialized = true;
        UpdateControls();
    }

    private void UpdateBackground()
    {
        if (appearance.UseMica && ActualTransparencyLevel == WindowTransparencyLevel.Mica) Background = Brushes.Transparent;
        else ClearValue(BackgroundProperty);
    }

    private void RefreshAppearance()
    {
        AppearanceIcon.Data = (Geometry?)this.FindResource(appearance.IsDark ? "MoonIcon" : "SunIcon");
        AppearanceButton.IsEnabled = !appearance.HighContrast;
        string label = appearance.HighContrast ? "High contrast is active" :
            appearance.IsDark ? "Dark mode · Switch to light" : "Light mode · Switch to dark";
        ToolTip.SetTip(AppearanceButton, label);
        AutomationProperties.SetName(AppearanceButton, label);
        if (OperatingSystem.IsWindows())
        {
            TransparencyLevelHint = appearance.UseMica
                ? [WindowTransparencyLevel.Mica, WindowTransparencyLevel.None] : [WindowTransparencyLevel.None];
            UpdateBackground();
        }
        if (appearance.Warning is { Length: > 0 } warning) Warn(warning);
    }

    private void AppearanceClick(object? sender, RoutedEventArgs e) => appearance.Toggle();
    private async void PaletteClick(object? sender, RoutedEventArgs e) => await appearance.ShowPickerAsync(this);

    private static void Configure(ComboBox box, string[] values, string selected)
    {
        foreach (var value in values)
        {
            string label = value switch
            {
                "gpt-image-2.6-flare" => "Flare 2.6",
                "gpt-image-2.6-sunburst" => "Sunburst 2.6",
                "xhigh" => "Extra high",
                _ => char.ToUpperInvariant(value[0]) + value[1..]
            };
            var item = new ComboBoxItem { Content = label, Tag = value };
            ToolTip.SetTip(item, value);
            box.Items.Add(item);
        }
        box.SelectedIndex = Array.IndexOf(values, selected);
    }

    private static string ValueOf(ComboBox box) => (string)((ComboBoxItem)box.SelectedItem!).Tag!;

    private Preferences CurrentPreferences() => new(Prompt.Text ?? "",
        new(ValueOf(Model), ValueOf(Quality), ValueOf(Complexity), ValueOf(Moderation)), folder);

    private void UpdateControls()
    {
        if (!initialized) return;
        SourceCanvas.IsEnabled = BrowseButton.IsEnabled = PasteButton.IsEnabled = ImportButton.IsEnabled = CanReplace;
        ChooseButton.IsEnabled = FolderButton.IsEnabled = KeyButton.IsEnabled = !selecting;
        KeyLabel.Text = profile.Key == null ? "Add API key" : "API key";
        ToolTip.SetTip(KeyButton, profile.Key == null ? "Set up your OpenAI API key" :
            profile.IsSessionKey ? "Using a session key" : profile.HasSavedKey ? "Using a saved key" : "Using OPENAI_API_KEY");

        int count = (Prompt.Text ?? "").EnumerateRunes().Count();
        CharacterCount.Text = $"{count:N0} / 32,000";
        if (count > 32000) CharacterCount.Text = "Shorten the prompt  ·  " + CharacterCount.Text;
        bool retry = current?.NeedsSave == true && !InGallery;
        ApplyLabel.Text = retry ? "Retry save" : current?.IsBusy == true ? current.Status :
            queue.Full ? "Queue full" : "Apply prompt";
        ToolTip.SetTip(ApplyButton, retry ? "Save this result locally without another API request" :
            queue.Full ? "Finish or save existing jobs first" : "Send the selected source and prompt to OpenAI for one paid edit");
        ApplyButton.IsEnabled = CanReplace && (retry || (source != null && current?.IsBusy != true &&
            current?.NeedsSave != true && !queue.Full && !string.IsNullOrWhiteSpace(Prompt.Text) && count <= 32000));
        EmptySource.IsVisible = source == null;
        bool working = current?.IsBusy == true;
        EmptyResult.IsVisible = !working && ResultPreview.Source == null;
        ResultPreview.IsVisible = !working;
        BusyPanel.IsVisible = Progress.IsIndeterminate = working;
        OpenButton.IsEnabled = ShowButton.IsEnabled = Saved.IsVisible = current?.IsSaved == true;
        int total = queue.Jobs.Count;
        bool list = InGallery || (total > 0 && (showJobs || current == null));
        ResultDetail.IsVisible = !list;
        ResultList.IsVisible = list;
        DetailButton.IsVisible = current != null && !InGallery;
        HistoryButton.IsVisible = total > 1;
        HistoryButton.Content = $"All ({total})";
        EmptyJobs.IsVisible = total == 0;
        ClearButton.IsEnabled = queue.Jobs.Any(j => j.IsSaved || j.State == EditState.Failed);
        int queued = queue.Jobs.Count(j => j.State == EditState.Queued);
        int active = queue.Jobs.Count(j => j.IsBusy) - queued;
        int saved = queue.Jobs.Count(j => j.IsSaved);
        int issues = total - active - queued - saved;
        JobCount.Text = total == 0 ? "" : $"{total}  ·  {active} active  ·  {queued} queued";
        Summary.Text = total == 0 ? "Up to 3 edits at once" : $"{saved} saved" +
            (issues > 0 ? $"  ·  {issues} need attention" : "") + (queue.Full ? "  ·  Queue full" : "");
        if (source != null && source.Bytes.LongLength > queue.AvailableBytes && !retry)
        {
            ApplyButton.IsEnabled = false;
            ApplyLabel.Text = "Queue full";
        }
        UpdateBatchControls(count);
    }

    private void PromptChanged(object? sender, TextChangedEventArgs e) => UpdateControls();

    private void Warn(string message = "")
    {
        Notice.Text = message;
        Notice.IsVisible = message.Length > 0;
    }

    private void JobChanged(EditJob job)
    {
        RefreshBadges();
        if (queue.Busy) timer.Start();
        else timer.Stop();
        if (current == job && !InGallery)
        {
            ResultPreview.Source = job.LargePreview;
            ResultName.Text = job.File != null ? Path.GetFileName(job.File) : job.Status;
            ToolTip.SetTip(ResultName, job.File);
            ProgressText.Text = job.Status + "…";
            Elapsed.Text = job.Time + " elapsed";
            if (job.HasError) Warn(job.Problem);
            if (job.IsSaved && job.LargePreview == null) ResultHint.Text = "Preview unavailable";
        }
        UpdateControls();
    }

    private async void KeyClick(object? sender, RoutedEventArgs e) => await ManageKeyAsync();

    private async void LicenseClick(object? sender, RoutedEventArgs e) =>
        await new LicenseWindow().ShowDialog(this);

    private async Task ManageKeyAsync()
    {
        if (await new KeyWindow(profile).ShowDialog<bool>(this))
        {
            if (current?.NeedsSave != true) Warn();
            UpdateControls();
        }
    }

    private void SourceReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left) BrowseClick(sender, e);
    }

    private bool CanReplace => !loading && !selecting && !confirming;

    private async void BrowseClick(object? sender, RoutedEventArgs e)
    {
        if (!CanReplace) return;
        selecting = true;
        UpdateControls();
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose a source image",
                FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.PNG", "*.JPG", "*.JPEG", "*.WEBP"] }]
            });
            if (files.Count > 0)
            {
                using var file = files[0];
                await LoadPathAsync(file.TryGetLocalPath());
            }
        }
        catch (Exception) { RejectSource("Could not open the picker. Try dropping a local image here."); }
        finally { selecting = false; UpdateControls(); }
    }

    private async void PasteClick(object? sender, RoutedEventArgs e)
    {
        if (!CanReplace || Clipboard == null) return;
        selecting = true;
        UpdateControls();
        try
        {
            var files = await Clipboard.TryGetFilesAsync();
            if (files is { Length: > 0 })
            {
                try { await LoadPathAsync(files.Length == 1 ? files[0].TryGetLocalPath() : null); }
                finally { foreach (var file in files) file.Dispose(); }
            }
            else if (await Clipboard.TryGetBitmapAsync() is { } bitmap)
            {
                using (bitmap) await LoadSourceAsync(() => ImageFiles.FromClipboard(bitmap));
            }
            else RejectSource("Copy an image or one image file first.");
        }
        catch (Exception) { RejectSource("Could not read the clipboard. Copy the image again or use Browse."); }
        finally { selecting = false; UpdateControls(); }
    }

    private void DragOverWindow(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File)) return;
        e.DragEffects = CanReplace ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void DropOnWindow(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File)) return;
        e.Handled = true;
        if (!CanReplace) return;
        try
        {
            var files = e.DataTransfer.TryGetFiles();
            await LoadPathAsync(files is { Length: 1 } ? files[0].TryGetLocalPath() : null);
        }
        catch (Exception) { RejectSource("Could not load that file. Try Browse."); }
    }

    private Task LoadPathAsync(string? path)
    {
        if (path != null)
        {
            if (Directory.Exists(path)) return ImportAsync(path);
            return LoadSourceAsync(() => ImageFiles.Load(path), Path.GetFullPath(path));
        }
        RejectSource("Choose just one local image file.");
        return Task.CompletedTask;
    }

    private void RejectSource(string message)
    {
        // Never leave a stale source armed after a replacement fails.
        CloseGallery();
        ClearSource();
        Warn(message);
        UpdateControls();
    }

    private void ClearSource()
    {
        SourcePreview.Source = null;
        source?.Dispose();
        source = null;
        SourceName.Text = "PNG, JPEG or WebP";
        ToolTip.SetTip(SourceName, null);
        Dimensions.Text = "";
        sourceId = "";
        ClearDetail();
    }

    private void AcceptSource(SourceImage prepared, string id)
    {
        source = prepared;
        sourceId = id;
        SourcePreview.Source = prepared.Preview;
        SourceName.Text = prepared.Name;
        ToolTip.SetTip(SourceName, prepared.Name);
        Dimensions.Text = $"{prepared.Width} × {prepared.Height}";
        var prior = queue.Latest(id);
        if (prior != null && (prior.IsBusy || prior.NeedsSave))
        {
            current = prior;
            showJobs = true;
        }
    }

    internal async Task LoadSourceAsync(Func<SourceImage> load, string? id = null)
    {
        if (loading) return;
        loading = true;
        CloseGallery();
        ClearSource();
        SourceName.Text = "Preparing image…";
        Warn();
        UpdateControls();
        try { AcceptSource(await Task.Run(load), id ?? Guid.NewGuid().ToString("N")); }
        catch (ImageFileException ex) { RejectSource(ex.Message); }
        catch (Exception) { RejectSource("Could not load that image. Try a different file."); }
        finally { loading = false; UpdateControls(); }
    }

    private void ClearDetail()
    {
        ResultPreview.Source = null;
        current?.ReleaseLarge();
        current = null;
        showJobs = false;
        ResultHint.Text = "Your edit will appear here";
        ResultName.Text = "Saves a new PNG for each edit";
        ToolTip.SetTip(ResultName, null);
    }

    private async void ApplyClick(object? sender, RoutedEventArgs e) => await ApplyAsync();

    internal async Task ApplyAsync()
    {
        if (batchMode != BatchMode.Single)
        {
            await ApplyBatchAsync();
            return;
        }
        if (!CanReplace || source == null) return;
        if (!InGallery && current?.NeedsSave == true)
        {
            await RetrySaveAsync(current);
            return;
        }
        if (!ApplyButton.IsEnabled || !queue.CanSubmit(sourceId)) return;
        if (profile.Key == null)
        {
            await ManageKeyAsync();
            // Confirming the key dialog alone must never start a paid request.
            if (profile.Key != null) ApplyButton.Focus();
            return;
        }
        var settings = CurrentPreferences();
        if (string.IsNullOrWhiteSpace(settings.Prompt) || settings.Prompt.EnumerateRunes().Count() > 32000) return;
        Warn();
        ClearDetail();
        try
        {
            showJobs = queue.Busy || queue.HasUnsaved;
            current = queue.Add(source, sourceId, !InGallery);
        }
        catch (Exception) { Warn("Could not prepare the edit. Try choosing the image again."); UpdateControls(); return; }
        Dispatcher.UIThread.Post(() => ResultScroll.ScrollToEnd(), DispatcherPriority.Loaded);
        await queue.RunAsync(current, source.Bytes, source.MimeType, settings, profile.Key);
    }

    internal async Task RetrySaveAsync(EditJob job)
    {
        if (!job.NeedsSave) return;
        Warn();
        await queue.RetryAsync(job, folder);
    }

    private async void RetryClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: EditJob job }) await RetrySaveAsync(job);
    }

    private void HistoryClick(object? sender, RoutedEventArgs e) { showJobs = true; UpdateControls(); }
    private void DetailClick(object? sender, RoutedEventArgs e) { showJobs = false; UpdateControls(); }
    private void ClearClick(object? sender, RoutedEventArgs e)
    {
        if (current is { IsBusy: false, NeedsSave: false }) ClearDetail();
        queue.ClearFinished();
        RefreshBadges();
        Warn();
        UpdateControls();
    }

    internal void SetFolder(string path)
    {
        folder = path;
        var info = new DirectoryInfo(path);
        FolderLabel.Text = info.Parent?.Parent == null ? path : Path.Combine("…", info.Parent.Name, info.Name);
        ToolTip.SetTip(FolderLabel, path);
        AutomationProperties.SetName(FolderLabel, path);
    }

    private async void ChooseClick(object? sender, RoutedEventArgs e)
    {
        if (selecting) return;
        selecting = true;
        UpdateControls();
        try
        {
            using var start = await StorageProvider.TryGetFolderFromPathAsync(folder);
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Choose where to save edited PNGs", SuggestedStartLocation = start
            });
            if (picked.Count == 0) return;
            using var item = picked[0];
            if (item.TryGetLocalPath() is not string path) { Warn("Select a local folder."); return; }
            SetFolder(path);
            if (current?.NeedsSave != true) Warn();
        }
        catch (Exception) { Warn("Could not select this folder. Try another location."); }
        finally { selecting = false; UpdateControls(); }
    }

    private async void FolderClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var directory = Directory.CreateDirectory(folder);
            if (await Launcher.LaunchDirectoryInfoAsync(directory)) return;
        }
        catch (Exception) { }
        Warn("Could not open this folder. Select Change to choose another one.");
    }

    private async void OpenClick(object? sender, RoutedEventArgs e) => await ShowOutput(current?.File, false);
    private async void ShowClick(object? sender, RoutedEventArgs e) => await ShowOutput(current?.File, true);

    private async void JobOpenClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: EditJob job }) await ShowOutput(job.File, false);
    }

    private async void JobShowClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: EditJob job }) await ShowOutput(job.File, true);
    }

    private async Task ShowOutput(string? savedFile, bool select)
    {
        if (savedFile == null) return;
        try
        {
            if (File.Exists(savedFile) && (select ? await DesktopFiles.Reveal(Launcher, savedFile)
                : await Launcher.LaunchFileInfoAsync(new FileInfo(savedFile)))) return;
        }
        catch (Exception) { }
        Warn("Could not open the saved image. Check whether the file was moved or deleted.");
    }

    private async void Shortcut(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Enter)
        {
            e.Handled = true;
            if (enterDown) return;
            enterDown = true;
            if (ApplyButton.IsEnabled) await ApplyAsync();
        }
        else if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.O)
        {
            e.Handled = true;
            ImportClick(sender, e);
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.O)
        {
            e.Handled = true;
            BrowseClick(sender, e);
        }
        else if (e.Key == Key.V && (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) ||
            e.KeyModifiers == KeyModifiers.Control && !Prompt.IsKeyboardFocusWithin))
        {
            e.Handled = true;
            PasteClick(sender, e);
        }
    }

    private async void HandleClosing(object? sender, WindowClosingEventArgs e)
    {
        if (confirmedClose) return;
        if (queue.Busy || loading || selecting || confirming)
        {
            e.Cancel = true;
            Warn("Wait for queued and running edits or file operations to finish before closing.");
            return;
        }
        if (queue.HasUnsaved)
        {
            e.Cancel = true;
            confirming = true;
            bool discard = await ConfirmClose("Some results are only in memory. Closing discards them. Keep working to retry saving without paying for another edit.");
            confirming = false;
            if (!discard) { UpdateControls(); return; }
        }
        var settings = CurrentPreferences();
        try
        {
            if (settings != (initialPreferences ?? profile.Defaults)) profile.SavePreferences(settings);
        }
        catch (Exception)
        {
            e.Cancel = true;
            confirming = true;
            bool discard = await ConfirmClose("Could not save your settings. Any unsaved changes will be lost.");
            confirming = false;
            if (!discard) { UpdateControls(); return; }
        }
        if (e.Cancel)
        {
            confirmedClose = true;
            Dispatcher.UIThread.Post(Close);
        }
    }

    private Task<bool> ConfirmClose(string message)
    {
        var stay = new Button { Content = "Keep working", IsDefault = true, IsCancel = true };
        var discard = new Button { Content = "Close without saving" };
        var dialog = new Window
        {
            Title = "Close JAM APImagen?", SizeToContent = SizeToContent.Height, Width = 420,
            CanResize = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(24), Spacing = 20,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10, Children = { stay, discard } }
                }
            }
        };
        stay.Click += (_, _) => dialog.Close(false);
        discard.Click += (_, _) => dialog.Close(true);
        return dialog.ShowDialog<bool>(this);
    }

    private void HandleClosed(object? sender, EventArgs e)
    {
        timer.Stop();
        CloseGallery();
        ClearSource();
        JobList.ItemsSource = null;
        queue.Dispose();
        appearance.Changed -= RefreshAppearance;
        appearance.Dispose();
        client.Dispose();
    }
}
