using System.Diagnostics;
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
    private readonly Stopwatch stopwatch = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Preferences? initialPreferences;
    private string folder;
    private SourceImage? source;
    private byte[]? pending;
    private string? savedFile;
    private bool busy;
    private bool initialized;
    private bool selecting;
    private bool confirmedClose;
    private bool confirming;
    private bool enterDown;
    private long allowNextEdit;

    public MainWindow() : this(LocalProfile.Current(), new ImageClient()) { }

    internal MainWindow(LocalProfile profile, ImageClient client)
    {
        this.profile = profile;
        this.client = client;
        InitializeComponent();
        if (OperatingSystem.IsWindows())
        {
            PropertyChanged += (_, args) =>
            {
                if (args.Property != ActualTransparencyLevelProperty) return;
                if (ActualTransparencyLevel == WindowTransparencyLevel.Mica) Background = Brushes.Transparent;
                else ClearValue(BackgroundProperty);
            };
            TransparencyLevelHint = [WindowTransparencyLevel.Mica, WindowTransparencyLevel.None];
        }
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
        timer.Tick += (_, _) => UpdateElapsed();

        try { initialPreferences = profile.ReadPreferences(); }
        catch (Exception) { Warn("Could not read your saved preferences. Check the prompt, settings and save folder."); }
        if (profile.RecoveredSettings) Warn("Some saved choices were missing or unavailable. Check the settings and save folder before editing.");
        try { profile.LoadKey(); }
        catch (Exception) { Warn("Could not read the saved API key. Use Add API key to replace or remove it."); }
        var settings = initialPreferences ?? Preferences.Default;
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
        bool editable = !busy && !selecting && pending == null;
        SourceCanvas.IsEnabled = BrowseButton.IsEnabled = PasteButton.IsEnabled = editable;
        Model.IsEnabled = Quality.IsEnabled = Complexity.IsEnabled = Moderation.IsEnabled = editable;
        Prompt.IsReadOnly = !editable;
        ChooseButton.IsEnabled = FolderButton.IsEnabled = KeyButton.IsEnabled = !busy && !selecting;
        KeyLabel.Text = profile.Key == null ? "Add API key" : "API key";
        ToolTip.SetTip(KeyButton, profile.Key == null ? "Set up your OpenAI API key" :
            profile.IsSessionKey ? "Using a session key" : profile.HasSavedKey ? "Using a saved key" : "Using OPENAI_API_KEY");
        OpenButton.IsEnabled = ShowButton.IsEnabled = savedFile != null && !busy;
        Saved.IsVisible = savedFile != null && !busy;

        int count = (Prompt.Text ?? "").EnumerateRunes().Count();
        CharacterCount.Text = $"{count:N0} / 32,000";
        if (count > 32000) CharacterCount.Text = "Shorten the prompt  ·  " + CharacterCount.Text;
        ApplyLabel.Text = pending != null && !busy ? "Retry save" : "Apply prompt";
        ToolTip.SetTip(ApplyButton, pending != null ? "Save this result locally without another API request" :
            "Send the current source and prompt to OpenAI for one paid edit");
        ApplyButton.IsEnabled = !busy && !selecting && (pending != null ||
            (source != null && !string.IsNullOrWhiteSpace(Prompt.Text) && count <= 32000));
        EmptySource.IsVisible = source == null;
        EmptyResult.IsVisible = !busy && ResultPreview.Source == null;
        ResultPreview.IsVisible = !busy;
        BusyPanel.IsVisible = busy;
        Progress.IsIndeterminate = busy;
    }

    private void PromptChanged(object? sender, TextChangedEventArgs e) => UpdateControls();

    private void Warn(string message = "")
    {
        Notice.Text = message;
        Notice.IsVisible = message.Length > 0;
    }

    private void UpdateElapsed() => Elapsed.Text = $"{(int)stopwatch.Elapsed.TotalSeconds} s elapsed";

    private void StartWork(string label)
    {
        busy = true;
        Warn();
        ProgressText.Text = label;
        stopwatch.Restart();
        UpdateElapsed();
        timer.Start();
        UpdateControls();
    }

    private void FinishWork()
    {
        timer.Stop();
        busy = false;
        UpdateControls();
    }

    private async void KeyClick(object? sender, RoutedEventArgs e) => await ManageKeyAsync();

    private async void LicenseClick(object? sender, RoutedEventArgs e) =>
        await new LicenseWindow().ShowDialog(this);

    private async Task ManageKeyAsync()
    {
        if (await new KeyWindow(profile).ShowDialog<bool>(this))
        {
            if (pending == null) Warn();
            UpdateControls();
        }
    }

    private void SourceReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left) BrowseClick(sender, e);
    }

    private bool CanReplace => !busy && !selecting && pending == null;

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
        if (path != null) return LoadSourceAsync(() => ImageFiles.Load(path));
        RejectSource("Choose just one local image file.");
        return Task.CompletedTask;
    }

    private void RejectSource(string message)
    {
        // Never leave a stale source armed after a replacement fails.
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
        ClearResult();
    }

    internal async Task LoadSourceAsync(Func<SourceImage> load)
    {
        if (busy || pending != null) return;
        StartWork("Preparing source…");
        try
        {
            ClearSource();
            source = await Task.Run(load);
            SourcePreview.Source = source.Preview;
            SourceName.Text = source.Name;
            ToolTip.SetTip(SourceName, source.Name);
            Dimensions.Text = $"{source.Width} × {source.Height}";
            allowNextEdit = 0;
        }
        catch (ImageFileException ex) { Warn(ex.Message); }
        catch (Exception) { Warn("Could not load that image. Try a different file."); }
        finally { FinishWork(); }
    }

    private void ClearResult()
    {
        savedFile = null;
        var previous = ResultPreview.Source as Bitmap;
        ResultPreview.Source = null;
        previous?.Dispose();
        ResultHint.Text = "Your edit will appear here";
        ResultName.Text = "Saves a new PNG for each edit";
        ToolTip.SetTip(ResultName, null);
    }

    private async void ApplyClick(object? sender, RoutedEventArgs e) => await ApplyAsync();

    internal async Task ApplyAsync()
    {
        if (busy || selecting || source == null || Environment.TickCount64 < allowNextEdit) return;
        if (pending == null && profile.Key == null)
        {
            await ManageKeyAsync();
            // Confirming the key dialog alone must never start a paid request.
            if (profile.Key != null) ApplyButton.Focus();
            return;
        }
        var settings = CurrentPreferences();
        StartWork(pending == null ? "Checking save folder…" : "Saving result…");
        try
        {
            if (pending == null)
            {
                await Task.Run(() => ImageFiles.CheckDirectory(settings.Folder));
                ClearResult();
                ProgressText.Text = "Editing with OpenAI…";
                pending = await client.EditAsync(profile.Key!, settings.Prompt, settings.Options,
                    source.Bytes, source.MimeType, CancellationToken.None);
                ProgressText.Text = "Saving result…";
                // A preview failure must never prevent saving the original response.
                try { ResultPreview.Source = await Task.Run(() => ImageFiles.PreviewResult(pending)); }
                catch (ImageFileException) { ResultHint.Text = "Preview unavailable"; }
            }
            savedFile = await Task.Run(() => ImageFiles.Save(settings.Folder, source.Name, pending));
            // Ignore the trailing click of a double-click on Retry save.
            allowNextEdit = Environment.TickCount64 + 800;
            pending = null;
            ResultName.Text = Path.GetFileName(savedFile);
            ToolTip.SetTip(ResultName, savedFile);
            if (ResultPreview.Source == null) Warn("PNG saved. Check the file before making another edit.");
        }
        catch (Exception ex)
        {
            if (pending != null)
            {
                ResultName.Text = "Unsaved result";
                Warn("The edit is ready but could not be saved. Change the folder or check free space, then choose Retry save. No new edit will be sent.");
            }
            else if (ex is EditException or ImageFileException) Warn(ex.Message);
            else Warn("The edit could not finish. Check your API usage before trying again.");
        }
        finally { FinishWork(); }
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
        if (busy || selecting) return;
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
            if (pending == null) Warn();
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

    private async void OpenClick(object? sender, RoutedEventArgs e) => await ShowOutput(false);
    private async void ShowClick(object? sender, RoutedEventArgs e) => await ShowOutput(true);

    private async Task ShowOutput(bool select)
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
        if (busy || selecting || confirming)
        {
            e.Cancel = true;
            Warn("Wait for the current operation to finish before closing.");
            return;
        }
        if (pending != null)
        {
            e.Cancel = true;
            confirming = true;
            bool discard = await ConfirmClose("Your result is only in memory. Stay here to retry saving without paying for another edit.");
            confirming = false;
            if (!discard) return;
        }
        var settings = CurrentPreferences();
        try
        {
            if (settings != (initialPreferences ?? Preferences.Default)) profile.SavePreferences(settings);
        }
        catch (Exception)
        {
            e.Cancel = true;
            confirming = true;
            bool discard = await ConfirmClose("Could not save your settings. Any unsaved changes will be lost.");
            confirming = false;
            if (!discard) return;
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
        ClearSource();
        client.Dispose();
    }
}
