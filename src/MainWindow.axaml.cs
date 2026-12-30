using System.Runtime.InteropServices;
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
using Avalonia.VisualTree;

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
    private bool resetAppearance;
    private IPointer? licensePointer;
    private Point licenseStart;

    public MainWindow() : this(LocalProfile.Current(), new ImageClient(), loopbackOnly: false) { }

    internal MainWindow(LocalProfile profile, ImageClient client, bool loopbackOnly = true, string? defaultPath = null)
    {
        browserLoopbackOnly = loopbackOnly;
        this.profile = profile;
        this.client = client;
        queue = new EditQueue(client);
        InitializeComponent();
        // Use the native caption controls and drag region when the platform extends the client area.
        ExtendClientAreaToDecorationsHint = OperatingSystem.IsWindows();
        SizeChanged += (_, _) => FitWorkspace();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsExtendedIntoWindowDecorationsProperty || e.Property == WindowDecorationsProperty)
                FitWorkspace();
        };
        appearance = new Appearance(profile.ProfileDirectory, defaultPath);
        appearance.Changed += RefreshAppearance;
        // Click has no modifiers. Read them from the input that activates the button.
        AppearanceButton.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(AppearanceButton).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonPressed)
                return;
            e.Handled = true;
            appearance.Toggle(reset: true);
        }, RoutingStrategies.Tunnel);
        AppearanceButton.AddHandler(PointerReleasedEvent, (_, e) =>
            resetAppearance = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
        AppearanceButton.AddHandler(KeyDownEvent, (_, e) =>
            resetAppearance = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
        AppearanceButton.AddHandler(KeyUpEvent, (_, e) =>
            resetAppearance = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
        AppearanceButton.LostFocus += (_, _) => resetAppearance = false;
        JobList.ItemsSource = queue.Jobs;
        queue.Changed += JobChanged;
        if (OperatingSystem.IsWindows())
        {
            Win32Properties.AddWndProcHookCallback(this, ClientHitTest);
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
        // Keep Avalonia's implicit mouse capture on the actual hit target until mouse-up.
        LicenseTarget.AddHandler(PointerPressedEvent, LicensePressed, RoutingStrategies.Bubble, handledEventsToo: true);
        LicenseTarget.AddHandler(PointerMovedEvent, LicenseMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        LicenseTarget.AddHandler(PointerReleasedEvent, LicenseReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        if (OperatingSystem.IsLinux())
        {
            // Fullscreen decorations are siblings of the editor, so presses on
            // their floating title bar do not pass through the window itself.
            Opened += (_, _) =>
            {
                if (this.GetVisualParent() is not InputElement host) return;
                host.AddHandler(PointerPressedEvent, DecorationPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
                Closed += (_, _) => host.RemoveHandler(PointerPressedEvent, DecorationPressed);
            };
        }
        LicenseTarget.PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer == licensePointer) licensePointer = null;
        };
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) enterDown = false;
            if (e.Key is Key.LeftShift or Key.RightShift) licensePointer = null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) =>
        {
            enterDown = false;
            licensePointer = null;
        };
        if (Screens.Primary is { } screen)
        {
            Width = Math.Min(Width, screen.WorkingArea.Width / screen.Scaling - 20);
            Height = Math.Min(Height, screen.WorkingArea.Height / screen.Scaling - 50);
        }
        timer.Tick += (_, _) =>
        {
            queue.Tick();
            if (current != null) Elapsed.Text = current.Time + " elapsed";
            if (queue.Busy) browser?.Refresh();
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
        GallerySort.SelectionChanged += SortGallery;
        Concurrency.ItemsSource = Enumerable.Range(1, EditQueue.MaxParallelism).ToArray();
        Concurrency.SelectedIndex = queue.Parallelism - 1;
        Concurrency.SelectionChanged += (_, _) =>
        {
            if (Concurrency.SelectedItem is not int limit) return;
            queue.SetParallelism(limit);
            UpdateControls();
        };
        AutoRetryButton.IsCheckedChanged += (_, _) =>
        {
            queue.AutoRetry = AutoRetryButton.IsChecked == true;
            UpdateControls();
        };
        DisableAutoRetry.Click += (_, _) => AutoRetryButton.IsChecked = false;
        foreach (var box in new[] { Model, Quality, Complexity, Moderation })
            box.SelectionChanged += (_, _) => { retainedOnly = false; UpdateControls(); };
        Prompt.Text = settings.Prompt;
        initialized = true;
        UpdateControls();
    }

    private void FitWorkspace()
    {
        bool caption = IsExtendedIntoWindowDecorations && WindowDecorations == WindowDecorations.Full;
        CaptionSpace.Width = caption ? 144 : 0;
        bool compact = Bounds.Width < 1030;
        bool narrow = Bounds.Width < 840;
        bool shortWindow = Bounds.Height < 740;
        Shell.Classes.Set("narrow", narrow);
        Body.ColumnDefinitions[1].MinWidth = narrow ? 282 : 310;
        Body.MinHeight = narrow ? 584 : 490;
        // Keep interactive rows reachable even at the minimum window size.
        static void Wrap(Control control, bool nextRow, int column)
        {
            Grid.SetRow(control, nextRow ? 1 : 0);
            Grid.SetColumn(control, nextRow ? 0 : column);
            Grid.SetColumnSpan(control, nextRow ? column + 1 : 1);
        }
        Wrap(RotationButton, narrow, 1);
        Wrap(GalleryActions, narrow, 2);
        Wrap(ResultActions, narrow, 2);
        Grid.SetColumnSpan(BatchButtons, narrow ? 2 : 1);
        PromptHeading.FontSize = compact ? 24 : 30;
        Properties.ColumnDefinitions[0].MinWidth = compact ? 96 : 117;
        ApplyShortcut.FontSize = narrow ? 13 : compact ? 15 : 17;
        ChargeNotice.FontSize = narrow ? 12 : 14;
        Shell.Classes.Set("compact", compact);
        ImportCaption.IsVisible = KeyLabel.IsVisible = Bounds.Width >= (caption ? 850 : 710);
        ImportIcon.Margin = KeyIconView.Margin = new Thickness(0, 0, ImportCaption.IsVisible ? 8 : 0, 0);
        SaveCaption.IsVisible = OpenCaption.IsVisible = !narrow;
        OpenFolderIcon.Margin = new Thickness(0, 0, narrow ? 0 : 8, 0);
        ToolTip.SetTip(FolderButton, "Open folder");
        SourceHeading.FontSize = narrow ? 21 : compact ? 25 : 34;
        Inspector.Margin = shortWindow || compact ? new Thickness(14, 12) : new Thickness(20, 20, 20, 56);
        Properties.RowSpacing = shortWindow ? 8 : 16;
        Properties.Margin = new Thickness(0, shortWindow ? 12 : 26);
        PlanSummary.Padding = new Thickness(0, shortWindow ? 12 : 24);
        PlanIcon.IsVisible = !compact;
        PromptHint.FontSize = compact ? 20 : 28;
        RequestCount.FontSize = compact ? 15 : 19;
        ApplyButton.MinHeight = shortWindow ? 48 : 68;
        ApplyButton.Padding = compact ? new Thickness(12, 8) : new Thickness(22, 10);
        ApplyLabel.FontSize = compact ? 19 : 23;
        ResultList.Height = Math.Clamp((Bounds.Height - 370) * 0.62, 150, 420);
    }

    private void UpdateBackground()
    {
        if (appearance.UseMica && ActualTransparencyLevel == WindowTransparencyLevel.Mica) Background = Brushes.Transparent;
        else ClearValue(BackgroundProperty);
    }

    private void RefreshAppearance()
    {
        browser?.Refresh();
        // Built-in light and dark change only the Fluent variant. Leave accent resources live.
        Shell.Classes.Set("desktop", appearance.HighContrast || appearance.Library.Current == null);
        AppearanceIcon.Data = (Geometry?)this.FindResource(appearance.IsDark ? "MoonIcon" : "SunIcon");
        AppearanceButton.IsEnabled = !appearance.HighContrast;
        string source = appearance.HighContrast ? "High contrast" : appearance.Library.Current?.Name ??
            (appearance.Library.Selected == "system" ? "System Default" : "Manual");
        string label = $"App appearance: {(appearance.IsDark ? "Dark" : "Light")} ({source})";
        ToolTip.SetTip(AppearanceButton, $"{label}\n{appearance.ToggleHelp}");
        AutomationProperties.SetName(AppearanceButton, label);
        AutomationProperties.SetHelpText(AppearanceButton, appearance.ToggleHelp);
        if (OperatingSystem.IsWindows())
        {
            TransparencyLevelHint = appearance.UseMica
                ? [WindowTransparencyLevel.Mica, WindowTransparencyLevel.None] : [WindowTransparencyLevel.None];
            UpdateBackground();
        }
        if (appearance.Warning is { Length: > 0 } warning) Warn(warning);
    }

    private void AppearanceClick(object? sender, RoutedEventArgs e)
    {
        appearance.Toggle(resetAppearance);
        resetAppearance = false;
    }

    private async void PaletteClick(object? sender, RoutedEventArgs e)
    {
        await ThemePicker.ShowModal<object?>(this, new ThemePicker(appearance), appearance, DialogScrim);
        if (IsVisible) PaletteButton.Focus();
    }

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
        browser?.Refresh();
        SourceCanvas.IsEnabled = BrowseButton.IsEnabled = PasteButton.IsEnabled = ImportButton.IsEnabled = CanReplace;
        ChooseButton.IsEnabled = FolderButton.IsEnabled = KeyButton.IsEnabled = !selecting;
        KeyLabel.Text = profile.Key == null ? "Add API key" : "API key";
        ToolTip.SetTip(KeyButton, profile.Key == null ? "Set up your OpenAI API key" :
            profile.IsSessionKey ? "Using a session key" : profile.HasSavedKey ? "Using a saved key" : "Using OPENAI_API_KEY");

        int count = (Prompt.Text ?? "").EnumerateRunes().Count();
        CharacterCount.Text = $"{count:N0} / 32,000";
        if (count > 32000) CharacterCount.Text = "Shorten the prompt  ·  " + CharacterCount.Text;
        bool retry = current?.NeedsSave == true && !InGallery;
        ApplyLabel.Text = retry ? "Retry save" : current?.IsBusy == true ? current.Status : "Apply prompt";
        ToolTip.SetTip(ApplyButton, retry ? "Save this result locally without another API request" :
            "Send the selected source and prompt to OpenAI for one paid edit");
        ApplyButton.IsEnabled = CanReplace && (retry || (source != null && current?.IsBusy != true &&
            current?.NeedsSave != true && queue.Pending(sourceId) == null && !string.IsNullOrWhiteSpace(Prompt.Text) && count <= 32000));
        EmptySource.IsVisible = source == null;
        bool working = current?.IsBusy == true;
        EmptyResult.IsVisible = !working && ResultPreview.Source == null;
        ResultPreview.IsVisible = !working;
        BusyPanel.IsVisible = Progress.IsIndeterminate = working;
        OpenButton.IsEnabled = ShowButton.IsEnabled = Saved.IsVisible = current?.IsSaved == true;
        int total = queue.Jobs.Count;
        ResultList.IsVisible = showJobs;
        ResultsToggle.IsChecked = showJobs;
        ResultsArrow.Data = (Geometry)this.FindResource(showJobs ? "CollapseIcon" : "ExpandIcon")!;
        DetailButton.IsVisible = showJobs && current != null && !current.IsFailed && !InGallery;
        HistoryButton.IsVisible = !showJobs && !InGallery && total > 1;
        HistoryButton.Content = $"All ({total})";
        EmptyJobs.IsVisible = total == 0;
        ClearButton.IsEnabled = queue.Saved + queue.Failed + queue.Stopped != 0;
        StopButton.IsVisible = StopButton.IsEnabled = queue.Stoppable > 0 || submitting is { IsCancellationRequested: false };
        RetryFailedButton.Content = $"Retry failed ({queue.RetryCount:N0})";
        RetryFailedButton.IsEnabled = queue.RetryCount > 0;
        int issues = queue.Unsaved + queue.RetryCount;
        JobCount.Text = total == 0 ? "" : $"{total:N0}  ·  {queue.Active} active  ·  {queue.Queued:N0} queued";
        Summary.Text = total == 0 ? $"Up to {queue.Parallelism} {(queue.Parallelism == 1 ? "edit" : "edits")} at once" : $"{queue.Saved:N0} saved" +
            (queue.Stopped > 0 ? $"  ·  {queue.Stopped:N0} stopped" : "") +
            (issues == 1 ? "  ·  1 needs attention" : issues > 1 ? $"  ·  {issues:N0} need attention" : "");
        ToolTip.SetTip(Summary, Summary.Text);
        PauseNotice.IsVisible = queue.Queued > 0 && queue.Unsaved >= EditQueue.RecoveryLimit;
        AutoRetryNotice.IsVisible = queue.AutoRetry;
        Activity.IsVisible = total > 0 || StopButton.IsVisible;
        JobCount.Classes.Set("warning", issues > 0);
        Summary.Classes.Set("warning", issues > 0);
        ToolTip.SetTip(JobCount, JobCount.Text);
        DisableAutoRetry.IsVisible = !showJobs;
        UpdateBatchControls(count);
        ToolTip.SetTip(SelectionInfo, SelectionInfo.Text);
    }

    private void PromptChanged(object? sender, TextChangedEventArgs e)
    {
        retainedOnly = false;
        UpdateControls();
    }

    private void ScrollToJob(int index) => Dispatcher.UIThread.Post(() =>
    {
        if (index < JobList.ItemCount) JobList.ScrollIntoView(index);
    }, DispatcherPriority.Loaded);

    private void StopClick(object? sender, RoutedEventArgs e)
    {
        if (submitting != null)
        {
            submitting.Cancel();
            Warn("Batch stopped before submission. Your selection is unchanged.");
        }
        int stopped = queue.StopPending();
        if (current?.State == EditState.Stopped) JobChanged(current);
        if (stopped > 0) Warn($"Stopped {stopped:N0} pending {(stopped == 1 ? "edit" : "edits")}. Already submitted edits will finish.");
        UpdateControls();
    }

    private void Warn(string message = "")
    {
        browser?.Refresh();
        Notice.Text = message;
        Notice.IsVisible = message.Length > 0;
    }

    private void JobChanged(EditJob job)
    {
        RefreshBadges();
        if (queue.Busy) timer.Start();
        else timer.Stop();
        if (job.HasError) showJobs = true;
        if (current == job && !InGallery)
        {
            ResultPreview.Source = job.LargePreview;
            ResultName.Text = job.File != null ? Path.GetFileName(job.File) : job.Status;
            ToolTip.SetTip(ResultName, job.File);
            ProgressText.Text = job.Status + "…";
            Elapsed.Text = job.Time + " elapsed";
            if (job.HasError) Warn(job.Problem);
            if (job.IsFailed) ResultHint.Text = "Edit failed · See Results";
            else if (job.IsSaved && job.LargePreview == null) ResultHint.Text = "Preview unavailable";
        }
        UpdateControls();
    }

    private async void KeyClick(object? sender, RoutedEventArgs e) => await ManageKeyAsync();

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int key);

    private nint ClientHitTest(nint window, uint message, nint wParam, nint lParam, ref bool handled)
    {
        const uint wmNcHitTest = 0x84;
        const int htClient = 1;
        const int shift = 0x10, control = 0x11, alt = 0x12, leftWin = 0x5B, rightWin = 0x5C;
        // The extended Windows frame claims the top resize strip before Avalonia
        // can route pointer events. Keep normal resize and caption handling intact.
        if (message != wmNcHitTest || !IsExtendedIntoWindowDecorations || GetKeyState(shift) >= 0)
            return 0;

        var screen = new PixelPoint((short)lParam, (short)(lParam >> 16));
        var client = this.PointToClient(screen);
        if (!InsideTarget(client) || GetKeyState(control) < 0 || GetKeyState(alt) < 0 ||
            GetKeyState(leftWin) < 0 || GetKeyState(rightWin) < 0) return 0;
        handled = true;
        return htClient;
    }

    private bool InsideTarget(Point point) =>
        point.X >= 0 && point.X < LicenseTarget.Width && point.Y >= 0 && point.Y < LicenseTarget.Height;

    private bool InLicenseArea(PointerPoint point)
    {
        var buttons = point.Properties;
        return !buttons.IsRightButtonPressed && !buttons.IsMiddleButtonPressed &&
            !buttons.IsXButton1Pressed && !buttons.IsXButton2Pressed &&
            InsideTarget(point.Position);
    }

    private bool StillClick(PointerPoint point) =>
        InLicenseArea(point) && ((Vector)(point.Position - licenseStart)).Length < 4;

    private void DecorationPressed(object? sender, PointerPressedEventArgs e)
    {
        if (WindowState != WindowState.FullScreen || e.Source is not Visual source ||
            source == this || this.IsVisualAncestorOf(source)) return;
        LicensePressed(sender, e);
        if (licensePointer == e.Pointer) e.Pointer.Capture(LicenseTarget);
    }

    private void LicensePressed(object? sender, PointerPressedEventArgs e)
    {
        licensePointer = null;
        var point = e.GetCurrentPoint(LicenseTarget);
        if (e.Pointer.Type != PointerType.Mouse || e.KeyModifiers != KeyModifiers.Shift || !InLicenseArea(point) ||
            (!point.Properties.IsLeftButtonPressed &&
             point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)) return;
        licenseStart = point.Position;
        licensePointer = e.Pointer;
        e.Handled = true;
    }

    private void LicenseMoved(object? sender, PointerEventArgs e)
    {
        if (e.Pointer == licensePointer && ((e.KeyModifiers & ~KeyModifiers.Shift) != 0 ||
            !StillClick(e.GetCurrentPoint(LicenseTarget)))) licensePointer = null;
    }

    private void LicenseReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (licensePointer != e.Pointer) return;
        licensePointer = null;
        e.Handled = true;
        var point = e.GetCurrentPoint(LicenseTarget);
        if (e.KeyModifiers != KeyModifiers.Shift || !StillClick(point) ||
            (point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased &&
             e.InitialPressMouseButton != MouseButton.Left)) return;

        // Finish routing mouse-up and releasing implicit capture before changing focus.
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && !OwnedWindows.OfType<LicenseWindow>().Any())
                _ = ThemePicker.ShowModal<object?>(this, new LicenseWindow(), appearance, DialogScrim);
        });
    }

    private async Task ManageKeyAsync()
    {
        if (await ThemePicker.ShowModal<bool>(this, new KeyWindow(profile), appearance, DialogScrim))
        {
            browser?.Invalidate();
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
        var prior = queue.Pending(id);
        if (prior != null)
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
        if (!queue.Busy && !queue.HasUnsaved && queue.RetryCount == 0) showJobs = false;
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
        Task done;
        try
        {
            showJobs = InGallery || queue.Busy || queue.HasUnsaved || queue.RetryCount > 0;
            (current, done) = queue.Submit(source, sourceId, !InGallery, settings, profile.Key);
            if (InGallery && source.Stamp is { } stamp)
                previousSelection = new(BatchMode.Single, false, [new(stamp, false, false)]);
        }
        catch (Exception) { Warn("Could not prepare the edit. Try choosing the image again."); UpdateControls(); return; }
        // A fast preparation failure can notify us before Submit returns the job.
        if (!current.IsBusy) JobChanged(current);
        else UpdateControls();
        ScrollToJob(queue.Jobs.Count - 1);
        await done;
    }

    internal async Task RetrySaveAsync(EditJob job)
    {
        if (!job.NeedsSave) return;
        Warn();
        await queue.RetrySaveAsync(job, folder);
    }

    private async void RetryFailedClick(object? sender, RoutedEventArgs e) => await RetryFailedAsync();

    internal Task RetryFailedAsync() => RetryEditAsync(null);

    internal async Task RetryEditAsync(EditJob? job)
    {
        if (job?.CanRetry == false || queue.RetryCount == 0 || confirming) return;
        if (profile.Key is not string key)
        {
            await ManageKeyAsync();
            return;
        }
        try
        {
            Warn();
            int first = queue.Jobs.Count;
            Task done = queue.RetryEditsAsync(job, key);
            if (queue.Jobs.Count > first)
            {
                showJobs = true;
                ScrollToJob(first);
            }
            UpdateControls();
            await done;
        }
        catch (EditException error) { Warn(error.Message); }
        catch (Exception) { Warn("Could not queue the retry. Check Results and API usage before trying again."); }
    }

    private async void RetryEditClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: EditJob job }) await RetryEditAsync(job);
    }

    private async void RetryClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: EditJob job }) await RetrySaveAsync(job);
    }

    private void ToggleResults(object? sender, RoutedEventArgs e)
    {
        showJobs = !showJobs;
        UpdateControls();
    }

    private void HistoryClick(object? sender, RoutedEventArgs e) { showJobs = true; UpdateControls(); }
    private void DetailClick(object? sender, RoutedEventArgs e) { showJobs = false; UpdateControls(); }
    private void ClearClick(object? sender, RoutedEventArgs e)
    {
        if (current is { IsBusy: false, NeedsSave: false }) ClearDetail();
        queue.ClearFinished();
        if (queue.Jobs.Count == 0) showJobs = false;
        RefreshBadges();
        Warn();
        UpdateControls();
    }

    internal void SetFolder(string path)
    {
        browser?.Invalidate();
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
        if (licensePointer != null && e.Key is not (Key.LeftShift or Key.RightShift) &&
            (e.KeyModifiers != KeyModifiers.Shift || e.Key is Key.LeftCtrl or Key.RightCtrl or
                Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)) licensePointer = null;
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
            Warn("Wait for active edits and file operations to finish. Use Stop pending to cancel edits that have not been sent.");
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
        return ThemePicker.ShowModal<bool>(this, dialog, appearance, DialogScrim);
    }

    private void HandleClosed(object? sender, EventArgs e)
    {
        _ = StopBrowserAsync();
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
