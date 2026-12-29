using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace APImagen;

internal static partial class Program
{
    private static string? captureFolder;
    private static bool isolatedClipboard;
    private static bool native;
    private const string ParentMarker = "fixture-parent-7c12";
    private const string LeafMarker = "fixture-leaf-5f80";

    [STAThread]
    public static int Main(string[] args)
    {
        AppBuilder builder;
        if (args.Contains("--native-appearance") && OperatingSystem.IsWindows())
        {
            native = true;
            builder = App.DesktopBuilder();
            args = args.Where(arg => arg != "--native-appearance").ToArray();
        }
        else if (args.Contains("--native") && OperatingSystem.IsLinux())
        {
            native = true;
            builder = App.DesktopBuilder();
            isolatedClipboard = args.Contains("--isolated-clipboard");
            if (isolatedClipboard && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
                throw new ArgumentException("Clipboard tests require an isolated X server.");
            args = args.Where(arg => arg is not ("--native" or "--isolated-clipboard")).ToArray();
        }
        else builder = AppBuilder.Configure<App>().UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
        builder.SetupWithoutStarting();
        if (args is ["--capture", var folder])
        {
            if (Directory.Exists(folder) || File.Exists(folder))
                throw new ArgumentException("Choose a new directory for synthetic captures.");
            captureFolder = Directory.CreateDirectory(folder).FullName;
        }
        else if (args.Length != 0) throw new ArgumentException("Use --capture and an output directory or no arguments.");
        int status = 1;
        // Allow a slow software compositor to finish the full suite. Individual
        // operations still have their own short timeouts.
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        Dispatcher.UIThread.Post(async () =>
        {
            try { await RunAsync(); status = 0; }
            catch (Exception failure)
            {
                // Even an unexpected I/O exception can contain a full local path.
                var trace = new System.Diagnostics.StackTrace(failure, true);
                Console.Error.WriteLine($"Offline check failed ({failure.GetType().Name}).");
                foreach (var frame in trace.GetFrames().Take(5))
                    Console.Error.WriteLine($"{frame.GetMethod()?.Name} at line {frame.GetFileLineNumber()}");
            }
            finally { stop.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return status;
    }

    private static async Task RunAsync()
    {
        var sandbox = Directory.CreateTempSubdirectory("APImagen-");
        try
        {
            if (native && OperatingSystem.IsWindows())
            {
                await TestLicense(Path.Combine(sandbox.FullName, "terms"));
                await TestContactSheet(Path.Combine(sandbox.FullName, "sheet"));
                await TestThemes(Path.Combine(sandbox.FullName, "themes"));
                return;
            }
            await ImageClientTests.RunAsync();
            Console.WriteLine("Passed API request, validation and failure tests (72 settings combinations).");
            ImageFilesTests.Run();
            Console.WriteLine("Passed image preparation and local save tests.");
            await ServerTests.RunAsync();
            await TestBrowserImages(Path.Combine(sandbox.FullName, "browser-images"));
            await TestBrowserEditor(Path.Combine(sandbox.FullName, "browser-session"));
            TestProfile(Path.Combine(sandbox.FullName, "profile"));
            Console.WriteLine("Passed local profile and credential tests.");
            await TestLicense(Path.Combine(sandbox.FullName, "terms"));
            await TestEditor(sandbox.FullName);
            Console.WriteLine("Passed offline editor workflow and layout tests.");
            await TestContactSheet(Path.Combine(sandbox.FullName, "sheet"));
            await TestQuickEdit(Path.Combine(sandbox.FullName, "quick"));
            await TestBatches(Path.Combine(sandbox.FullName, "batches"));
            await TestLongQueue(Path.Combine(sandbox.FullName, "queue"));
            await TestThemes(Path.Combine(sandbox.FullName, "themes"));
        }
        finally { sandbox.Delete(recursive: true); }
    }

    private static void Check(bool passed, string test)
    {
        if (!passed) throw new Exception("Check failed: " + test);
    }

    private static bool HasNoDestination(string? text) =>
        text == null || (!text.Contains(ParentMarker, StringComparison.OrdinalIgnoreCase) &&
                         !text.Contains(LeafMarker, StringComparison.OrdinalIgnoreCase));

    private static void TestProfile(string directory)
    {
        var profile = new LocalProfile(directory, "offline-env-value", directory);
        profile.LoadKey();
        Check(profile.Key == "offline-env-value", "Environment fallback");
        profile.SetKey("offline-user-value", true);
        var settings = new Preferences("unique-test-prompt", EditOptions.Default, directory);
        profile.SavePreferences(settings);
        var second = new LocalProfile(directory, null, directory);
        second.LoadKey();
        if (OperatingSystem.IsWindows())
            Check(second.Key == "offline-user-value" && second.ReadPreferences() == settings, "Protected round trip");
        else
        {
            Check(second.Key == null && profile.IsSessionKey && !profile.HasSavedKey, "Session-only key");
            Check(second.ReadPreferences() == settings with { Prompt = "" }, "Do not persist private prompt");
            Check(File.GetUnixFileMode(Directory.GetFiles(directory).Single()) ==
                (UnixFileMode.UserWrite | UnixFileMode.UserRead), "User-only profile permissions");
        }
        foreach (string file in Directory.GetFiles(directory))
        {
            string bytes = Encoding.UTF8.GetString(File.ReadAllBytes(file));
            Check(!bytes.Contains("offline-user-value") && !bytes.Contains(settings.Prompt), "No plaintext secrets");
        }
        profile.SetKey("offline-session-value", false);
        second.LoadKey();
        Check(!profile.HasSavedKey && second.Key == null && profile.IsSessionKey, "Session key is temporary");
        profile.SetKey(null, false);
        Check(profile.Key == "offline-env-value", "Remove override");

        // A saved destination is private even if there is no prompt, image or folder on disk.
        string location = Path.Combine(directory, ParentMarker, LeafMarker + " café");
        var folderOnly = new Preferences("", EditOptions.Default, location);
        profile.SavePreferences(folderOnly);
        Check(!Directory.Exists(location) && second.ReadPreferences() == folderOnly, "Folder-only persistence");
        Check(HasNoDestination(folderOnly.ToString()) && !settings.ToString().Contains(settings.Prompt),
            "Profile diagnostics are private");

        var previous = new EditOptions("gpt-image-2.6-flare", "auto", "medium", "auto");
        foreach (var (partial, expected) in new (EditOptions?, EditOptions)[]
        {
            (null, EditOptions.Default),
            (previous with { Model = null! }, previous with { Model = "gpt-image-2.6-sunburst" }),
            (previous with { Quality = "" }, previous with { Quality = "max" }),
            (previous with { Complexity = "unknown" }, previous with { Complexity = "high" }),
            (previous with { Moderation = null! }, previous with { Moderation = "low" }),
            (previous, previous)
        })
        {
            profile.SavePreferences(settings with { Options = partial! });
            var recovered = second.ReadPreferences();
            Check(recovered.Options == expected && recovered.Folder == directory &&
                recovered.Prompt == (LocalProfile.CanRemember ? settings.Prompt : ""), "Independent setting recovery");
            Check(second.RecoveredSettings == (partial != expected), "Only warn on missing or invalid preferences");
        }
    }

    [DllImport("user32.dll")]
    private static extern bool GetKeyboardState([Out] byte[] state);

    [DllImport("user32.dll")]
    private static extern bool SetKeyboardState(byte[] state);

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);

    private static void CheckWindowsRouting(MainWindow editor)
    {
        // Only change the test thread's key state. Exercise the native frame before
        // sending any client input, without moving the system pointer.
        nint handle = editor.TryGetPlatformHandle()!.Handle;
        var origin = editor.PointToScreen(default);
        int edge = (int)Math.Ceiling(8 * editor.RenderScaling);
        var saved = new byte[256];
        Check(GetKeyboardState(saved), "Read thread input state");
        try
        {
            var keys = new byte[256];
            for (int y = 0; y <= edge; y++)
            for (int x = 0; x <= edge; x++)
            {
                nint point = ((origin.Y + y) << 16) | ((origin.X + x) & 0xffff);
                keys[0x10] = keys[0xa0] = 0;
                Check(SetKeyboardState(keys), "Reset modifiers");
                nint normal = SendMessageW(handle, 0x84, 0, point);
                keys[0x10] = keys[0xa0] = 0x80;
                Check(SetKeyboardState(keys), "Set modifier");
                nint hit = SendMessageW(handle, 0x84, 0, point);
                Check(hit == (x < edge && y < edge ? 1 : normal), "Native client hit testing");
            }
            SendMessageW(handle, 0x200, 4, 0);
            SendMessageW(handle, 0x201, 5, 0);
            SendMessageW(handle, 0x202, 4, 0);
        }
        finally { Check(SetKeyboardState(saved), "Restore thread input state"); }
    }

    private static async Task TestLicense(string root)
    {
        Directory.CreateDirectory(root);
        var local = new LocalProfile(Path.Combine(root, "profile"), null, root);
        var mock = new MockEdit(SampleArt.Landscape(true));
        var editor = new MainWindow(local, new ImageClient(mock)) { ShowActivated = false, ShowInTaskbar = false };
        editor.Show();
        await Settle(editor);
        if (native && OperatingSystem.IsLinux())
        {
            string? backend = editor.PlatformImpl?.GetType().Assembly.GetName().Name;
            Console.WriteLine($"Window backend: {backend}");
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
                Check(backend == "Avalonia.Wayland", "Native Wayland window");
            if (isolatedClipboard) Check(backend == "Avalonia.X11", "Isolated X11 window");
        }
        Check(editor.GetVisualDescendants().OfType<Button>().All(b => !Equals(b.Content, "License")) &&
            BoundsInEditor(editor.FolderButton, editor).Right <= BoundsInEditor(editor.Concurrency, editor).Left + 1,
            "Open folder precedes parallel edits in the footer");
        void Dismiss()
        {
            var terms = editor.OwnedWindows.OfType<LicenseWindow>().Single();
            Check(terms.IsVisible && terms.Terms.IsReadOnly && terms.Terms.Text!.Contains("Copyright 2026 JramJAM") &&
                terms.Terms.Text.Contains("Software: JAM APImagen") && terms.Terms.Text.Contains("Commons Clause"),
                "Original bundled license");
            terms.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Close"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!editor.OwnedWindows.Any(), "Dismiss license");
        }
        editor.Prompt.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.LeftShift,
            KeyModifiers = KeyModifiers.Shift });
        editor.Prompt.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.LeftShift });
        Check(!editor.OwnedWindows.Any(), "Shift alone leaves the editor unchanged");
        if (native && OperatingSystem.IsWindows())
        {
            CheckWindowsRouting(editor);
            await Until(() => editor.OwnedWindows.Any());
            Dismiss();
        }
        else if (native)
        {
            new LicenseWindow().Show(editor);
            Dismiss();
        }
        else
        {
            var sample = Path.Combine(root, "sample.json");
            File.WriteAllText(sample, JsonSerializer.Serialize(
                SampleTheme("harbor", "Harbor", true, "#121E2D", "#1D3045", "#29435A", "#7DD8EA", "#E9F7FB")));
            editor.Appearance.Library.Import(sample);
            const RawInputModifiers shift = RawInputModifiers.Shift;
            void Click(Point where, RawInputModifiers modifiers, MouseButton button = MouseButton.Left)
            {
                editor.MouseMove(where, modifiers);
                editor.MouseDown(where, button, modifiers);
                editor.MouseUp(where, button, modifiers);
            }
            foreach (var (theme, scale, width) in new[] { ("dark", 1.0, 1136), ("light", 1.25, 850), ("harbor", 1.5, 888) })
            {
                editor.Appearance.Select(theme);
                editor.SetRenderScaling(scale);
                editor.Width = width;
                await Settle(editor);
                Check(editor.RenderScaling == scale, "Scaled test window");
                var logo = editor.AppLogo.TranslatePoint(default, editor)!.Value;
                var target = editor.LicenseTarget.TranslatePoint(new Point(4, 4), editor)!.Value;
                Check(target == new Point(4, 4) && editor.LicenseTarget.Bounds.Size == new Size(8, 8),
                    "Target aligned to the client origin");
                for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                    Check(editor.InputHitTest(new Point(x, y)) == editor.LicenseTarget, "Client input coverage");
                var margin = new Point(logo.X / 2, 12);
                byte[] Corner()
                {
                    editor.UpdateLayout();
                    using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(new Size(72, 74), scale),
                        new Vector(96 * scale, 96 * scale));
                    bitmap.Render(editor);
                    using var stream = new MemoryStream();
                    bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                    return stream.ToArray();
                }
                editor.MouseMove(new Point(96, 62), RawInputModifiers.None);
                var rest = Corner();
                editor.MouseMove(target, shift);
                Check(rest.SequenceEqual(Corner()), "Unchanged pixels on hover");
                editor.MouseDown(target, MouseButton.Left, shift);
                Check(rest.SequenceEqual(Corner()) && !editor.OwnedWindows.Any(), "Unchanged pixels on press");
                editor.MouseUp(target, MouseButton.Left, shift);
                await Until(() => editor.OwnedWindows.Any());
                Dismiss();
                Click(target, RawInputModifiers.None);
                Click(target, shift | RawInputModifiers.Control);
                Click(target, shift | RawInputModifiers.Alt);
                Click(target, shift, MouseButton.Right);
                Click(target, shift, MouseButton.Middle);
                Click(margin, shift);
                Click(new Point(8, 4), shift);
                Click(new Point(4, 8), shift);
                Click(logo + new Point(19, 19), shift);
                foreach (var delta in new[] { new Point(5, 0), new Point(-5, 0), new Point(0, 5), new Point(0, -5) })
                    Click(target + delta, shift);
                editor.MouseDown(target, MouseButton.Left, RawInputModifiers.None);
                editor.MouseUp(target, MouseButton.Left, shift);
                editor.MouseDown(target, MouseButton.Left, shift);
                editor.MouseUp(target, MouseButton.Left, RawInputModifiers.None);
                editor.MouseDown(target, MouseButton.Left, shift);
                editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.LeftShift });
                editor.MouseUp(target, MouseButton.Left, shift);
                editor.MouseDown(margin, MouseButton.Left, shift);
                editor.MouseUp(target, MouseButton.Left, shift);
                editor.MouseDown(target, MouseButton.Left, shift);
                editor.MouseUp(margin, MouseButton.Left, shift);
                editor.MouseDown(target, MouseButton.Left, shift);
                editor.MouseMove(margin, shift | RawInputModifiers.LeftMouseButton);
                editor.MouseUp(target, MouseButton.Left, shift);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Check(!editor.OwnedWindows.Any(), "Reject other modifiers, buttons, nearby positions and drags");
                bool dark = editor.Appearance.IsDark;
                Click(editor.AppearanceButton.TranslatePoint(new Point(14, 12), editor)!.Value, RawInputModifiers.None);
                Check(editor.Appearance.IsDark != dark && !editor.OwnedWindows.Any(), "Adjacent appearance control");
            }
            Console.WriteLine("Passed license pointer, hover and press pixel checks at three scales and themes.");
        }
        Check(mock.Calls == 0, "License stays offline");
        editor.Close();
        Console.WriteLine("Passed license terms, dismissal and footer checks.");
    }

    private static async Task TestEditor(string root)
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        string folder = Path.Combine(root, "Pictures", "JAM APImagen");
        var profile = new LocalProfile(Path.Combine(root, "editor"), null, folder);
        // Start with no key or saved settings and never resolve the desktop's Pictures folder.
        var showcase = new EditOptions("gpt-image-2.6-sunburst", "max", "high", "low");
        Check(profile.ReadPreferences().Options == showcase, "Fresh profile defaults");
        var mock = new MockEdit(SampleArt.Landscape(true));
        var editor = new MainWindow(profile, new ImageClient(mock))
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(0, 0),
            Width = 1136, Height = 816
        };
        editor.Show();
        var keys = new KeyWindow(profile);
        keys.Show(editor);
        Check(keys.Remember.IsVisible == OperatingSystem.IsWindows() && keys.Secret.PasswordChar != default
            && string.IsNullOrEmpty(keys.Secret.Text), "Private key entry");
        keys.Close();
        await Settle(editor);
        Check(!editor.ApplyButton.IsEnabled && mock.Calls == 0, "No edit at startup");
        Check(editor.Model.SelectedIndex == 1 && editor.Quality.SelectedIndex == 5 &&
            editor.Complexity.SelectedIndex == 2 && editor.Moderation.SelectedIndex == 1, "Visible first-use defaults");
        Capture(editor, "workspace", folder);
        profile.SetKey("offline-window-test", false);
        var app = (App)Application.Current;
        app.UpdateContrast(new PlatformColorValues { ThemeVariant = PlatformThemeVariant.Dark, ContrastPreference = ColorContrastPreference.High });
        Check(app.Resources["Divider"] == Avalonia.Media.Brushes.White, "High contrast edges");
        app.UpdateContrast(new PlatformColorValues { ThemeVariant = PlatformThemeVariant.Dark });
        const string prompt = "Turn the bright afternoon into a warm lavender sunset. Add a few stars and soft peach reflections on the water. Keep the mountains, pines and sailboat in the same places.";
        editor.Prompt.Text = prompt;
        string path = Path.Combine(root, "Alpine lake.png");
        var day = SampleArt.Landscape(false);
        File.WriteAllBytes(path, day);
        await editor.LoadSourceAsync(() => ImageFiles.Load(path));
        Check(editor.ApplyButton.IsEnabled && mock.Calls == 0, "No automatic submission on load");
        var enter = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.Control };
        editor.Prompt.RaiseEvent(enter);
        Check(enter.Handled && editor.BusyPanel.IsVisible, "Ctrl+Enter starts one edit from the prompt");
        await editor.ApplyAsync();
        editor.Prompt.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Enter });
        for (int wait = 0; editor.BusyPanel.IsVisible && wait < 1000; wait++) await Task.Delay(10);
        Check(mock.Calls == 1 && editor.ShowButton.IsEnabled && editor.ResultPreview.Source != null,
            "One edit per action and successful preview. " + editor.Notice.Text);
        Check(File.ReadAllBytes(path).SequenceEqual(day), "Source is untouched");
        Check(mock.Prompt == prompt && mock.Options == showcase, "Showcase settings sent to mock");
        await Settle(editor);
        Capture(editor, "saved-edit", folder);
        editor.Width = 1268;
        editor.Height = 794;
        editor.Appearance.Select("light");
        await Settle(editor);
        Check(BoundsInEditor(editor.SourcePreview, editor).Right <= BoundsInEditor(editor.ResultPreview, editor).Left + 1 &&
            BoundsInEditor(editor.ResultPreview, editor).Right <= BoundsInEditor(editor.Prompt, editor).Left + 1,
            "Source and edited result sit beside the prompt");
        Capture(editor, "single-light", folder);

        string oldSource = mock.Input;
        using var paste = ImageFiles.PreviewResult(mock.Result);
        if (isolatedClipboard)
        {
            // Only opt in inside a disposable X server, never on a user's desktop.
            await editor.Clipboard!.SetBitmapAsync(paste);
            var pasteKey = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.V,
                KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift };
            editor.Prompt.RaiseEvent(pasteKey);
            for (int wait = 0; !editor.PasteButton.IsEnabled && wait < 1000; wait++) await Task.Delay(10);
            Check(pasteKey.Handled && editor.SourceName.Text == "Clipboard.png" && editor.ApplyButton.IsEnabled,
                "Ctrl+Shift+V replaces from clipboard. " + editor.Notice.Text);
            Console.WriteLine("Passed isolated native clipboard and paste shortcut test.");
        }
        else await editor.LoadSourceAsync(() => ImageFiles.FromClipboard(paste));
        Check(editor.ApplyButton.IsEnabled && editor.ResultPreview.Source == null &&
            editor.Prompt.Text == prompt && editor.Model.SelectedIndex == 1 &&
            editor.Quality.SelectedIndex == 5 && editor.Complexity.SelectedIndex == 2 &&
            editor.Moderation.SelectedIndex == 1, "Replace keeps prompt and settings");
        string parent = Directory.CreateDirectory(Path.Combine(root, ParentMarker)).FullName;
        string blocked = Path.Combine(parent, LeafMarker + "-blocked");
        File.WriteAllText(blocked, "file");
        editor.SetFolder(blocked);
        await editor.ApplyAsync();
        Check(mock.Calls == 1 && editor.Notice.IsVisible && HasNoDestination(editor.Notice.Text),
            "Bad folder blocks request without disclosing its location");
        string vanished = Path.Combine(parent, LeafMarker + "-vanished");
        editor.SetFolder(vanished);
        mock.DuringResponse = () =>
        {
            Directory.Delete(vanished);
            File.WriteAllText(vanished, "file");
        };
        await editor.ApplyAsync();
        Check(mock.Calls == 2 && mock.Input != oldSource && mock.Prompt == prompt, "Second edit independent");
        Check(editor.ApplyLabel.Text == "Retry save" && editor.BrowseButton.IsEnabled &&
            HasNoDestination(editor.Notice.Text) && mock.PrivateRequests, "Private save failure and retry");
        await editor.ApplyAsync();
        Check(mock.Calls == 2 && HasNoDestination(editor.Notice.Text), "Private retry makes no new request");
        // Changing the destination usually takes longer than the double-click guard.
        await Task.Delay(900);
        editor.SetFolder(folder);
        await editor.ApplyAsync();
        await editor.ApplyAsync();
        Check(mock.Calls == 2, "Double click on retry cannot submit a paid edit");
        var outputs = Directory.GetFiles(folder, "*.png");
        Check(outputs.Length == 2 && outputs.All(f => File.ReadAllBytes(f).SequenceEqual(mock.Result))
            && editor.ShowButton.IsEnabled && mock.Calls == 2, "Local recovery without billing again");
        editor.Width = 888;
        editor.Height = 645;
        await Settle(editor);
        Capture(editor, "compact-light", folder);
        Check(editor.ApplyButton.Bounds.Width > 0 && editor.SourceCanvas.Bounds.Height > 120 &&
            editor.Model.Bounds.Width >= 150 && editor.Viewport.Extent.Width <= editor.Viewport.Viewport.Width + 1, "Compact light layout");
        await editor.LoadSourceAsync(() => ImageFiles.Load(Path.Combine(root, "invalid.png")));
        await editor.ApplyAsync();
        Check(editor.SourcePreview.Source == null && !editor.ApplyButton.IsEnabled && mock.Calls == 2, "Failed replacement disarms previous source");
        editor.Close();
        var reopened = profile.ReadPreferences();
        Check(reopened.Prompt == (LocalProfile.CanRemember ? prompt : "") && reopened.Options == showcase && reopened.Folder == folder,
            "Remember settings on normal close");
        var previous = new EditOptions("gpt-image-2.6-flare", "auto", "medium", "auto");
        string custom = Path.Combine(parent, LeafMarker);
        profile.SavePreferences(reopened with { Options = previous, Folder = custom });
        var savedMock = new MockEdit(mock.Result);
        var saved = new MainWindow(profile, new ImageClient(savedMock)) { ShowActivated = false, ShowInTaskbar = false };
        saved.Show();
        Check(saved.FolderLabel.Text == Path.Combine("…", ParentMarker, LeafMarker) &&
            Equals(ToolTip.GetTip(saved.FolderLabel), custom), "Local folder display and tooltip");
        Check(saved.Model.SelectedIndex == 0 && saved.Quality.SelectedIndex == 0 &&
            saved.Complexity.SelectedIndex == 1 && saved.Moderation.SelectedIndex == 0, "Saved settings still selected");
        profile.SetKey("offline-saved-test", false);
        saved.Prompt.Text = prompt;
        await saved.LoadSourceAsync(() => ImageFiles.Load(path));
        await saved.ApplyAsync();
        Check(savedMock.Calls == 1 && savedMock.Options == previous && savedMock.PrivateRequests &&
            HasNoDestination(saved.Notice.Text) && HasNoDestination(saved.ResultName.Text) &&
            Directory.GetFiles(custom, "*.png").Length == 1, "Saved settings sent without folder data");
        saved.Close();
        Check(profile.ReadPreferences().Folder == custom, "Saved destination stays local");
        Console.WriteLine("Passed private destination, request and error checks.");
        Console.WriteLine("Passed fresh, partial and existing settings checks, including mock submissions.");
    }

    private static Rect BoundsInEditor(Control control, MainWindow editor) =>
        new(control.TranslatePoint(default, editor)!.Value, control.Bounds.Size);

    private static async Task TestContactSheet(string root)
    {
        var app = (App)Application.Current!;
        app.RequestedThemeVariant = ThemeVariant.Default;
        string folder = Path.Combine(root, "Pictures", "JAM APImagen");
        string scenes = Directory.CreateDirectory(Path.Combine(root, "scenes")).FullName;
        for (int i = 0; i < SampleArt.SceneNames.Length; i++)
            File.WriteAllBytes(Path.Combine(scenes, SampleArt.SceneNames[i] + ".png"), SampleArt.Series(i, false));
        var profile = new LocalProfile(Path.Combine(root, "profile"), "offline-gallery", folder);
        var mock = new MockEdit(SampleArt.Landscape(true));
        var editor = new MainWindow(profile, new ImageClient(mock))
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(0, 0),
            Width = 1268, Height = 794
        };
        editor.Show();
        const string prompt = "Use the first image as a color reference. Match its cool blues and soft afternoon light while keeping each scene’s original composition.";
        editor.Prompt.Text = prompt;
        await editor.ImportAsync(scenes);
        await Settle(editor);
        await Until(() => editor.ReadyTiles == 6);
        void Click(Control control)
        {
            if (native) control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else
            {
                editor.UpdateLayout();
                var center = BoundsInEditor(control, editor).Center;
                editor.MouseMove(center);
                editor.MouseDown(center, MouseButton.Left);
                editor.MouseUp(center, MouseButton.Left);
                editor.MouseMove(new Point(8, 72));
            }
        }
        Click(editor.CombinedButton);
        await editor.SelectImageAsync(0);
        Click(editor.Tiles.Children.OfType<ToggleButton>().Single(b =>
            AutomationProperties.GetAutomationId(b) == "LockImage0"));
        Click(editor.RotationButton);
        for (int i = 1; i < 6; i++) await editor.SelectImageAsync(i);
        await Settle(editor);

        Rect Area(Control control) => BoundsInEditor(control, editor);
        void CheckSelection()
        {
            Check(editor.PickCount == 6 && editor.RotationButton.IsChecked == true && editor.ApplyButton.IsEnabled &&
                editor.PromptHint.Text == "1 locked + 5 targets" && editor.RequestCount.Text == "5 paid requests · 5 results" &&
                editor.CharacterCount.Text!.Contains(prompt.Length.ToString()) && editor.Queue.Jobs.Count == 0 && mock.Calls == 0,
                "Rotation summary and counter stay accurate without submitting");
            Check(editor.Viewport.Extent.Width <= editor.Viewport.Viewport.Width + 1 &&
                Area(editor.PromptHint).Bottom <= Area(editor.ApplyButton).Top + 1 &&
                Area(editor.RequestCount).Bottom <= Area(editor.ApplyButton).Top + 1,
                "Request summary stays above Apply without horizontal scrolling");
        }
        CheckSelection();
        var platform = app.PlatformSettings!.GetColorValues();
        Check(editor.Appearance.Library.Selected == "system" &&
            editor.Appearance.IsDark == (platform.ThemeVariant == PlatformThemeVariant.Dark), "First frame follows desktop");
        Console.WriteLine($"System Default: {platform.ThemeVariant}, platform {platform.AccentColor1}, " +
            $"selection {((ISolidColorBrush)editor.PlanIcon.Foreground!).Color}, " +
            $"action {((ISolidColorBrush)editor.ApplyButton.Presenter!.Background!).Color}.");
        Capture(editor, "contact-sheet-system", folder);
        await TestEditorAccents(editor, root);
        CheckSelection();
        editor.Appearance.Select("light");
        await Settle(editor);
        var gallery = Area(editor.GalleryScroll);
        var tiles = editor.Tiles.Children.OfType<Button>().Where(b => b is not ToggleButton).Select(Area).ToArray();
        Check(!editor.Appearance.IsDark && gallery.Right <= Area(editor.Prompt).Left + 1 &&
            tiles.Length == 6 && tiles.Select(t => t.Left).Distinct().Count() == 3 &&
            tiles.Select(t => t.Top).Distinct().Count() == 2 &&
            tiles.All(t => t.Top >= gallery.Top - 1 && t.Bottom <= gallery.Bottom + 1),
            "Light contact sheet fits three columns and two full rows beside the inspector");
        Check(Area(editor.RotationThumb).Center.X > Area(editor.RotationButton).Right - 30,
            "Enabled Rotation has its thumb on the right");
        Capture(editor, "contact-sheet-light", folder);
        Click(editor.ResultsToggle);
        await Settle(editor);
        Check(editor.ResultList.IsEffectivelyVisible && editor.EmptyJobs.IsEffectivelyVisible &&
            Area(editor.ResultList).Top >= Area(editor.GalleryScroll).Bottom && editor.AutoRetryButton.IsEffectivelyVisible,
            "Results expand below the gallery");
        Click(editor.ResultsToggle);
        await Settle(editor);
        CheckSelection();
        Check(!editor.ResultList.IsVisible && editor.AutoRetryButton.IsEffectivelyVisible, "Collapsed queue actions");
        Click(editor.RotationButton);
        await Settle(editor);
        Check(Area(editor.RotationThumb).Center.X < Area(editor.RotationButton).Right - 30 &&
            editor.RequestCount.Text == "1 paid request · 1 result", "Disabled Rotation restores a combined edit");
        Click(editor.RotationButton);
        editor.Appearance.Select("dark");
        await Settle(editor);
        CheckSelection();
        Check(editor.Appearance.IsDark, "Dark contact sheet");
        Capture(editor, "contact-sheet-dark", folder);
        editor.Width = 888;
        editor.Height = 645;
        await Settle(editor);
        CheckSelection();
        Capture(editor, "contact-sheet-compact", folder);
        editor.Width = editor.MinWidth;
        editor.Height = editor.MinHeight;
        await Settle(editor);
        CheckSelection();
        Check(Area(editor.RotationButton).Top + 1 >= Area(editor.CombinedButton).Bottom &&
            Area(editor.GalleryActions).Top + 1 >= Area(editor.GallerySort).Bottom &&
            Area(editor.ResultActions).Top + 1 >= Area(editor.ResultsToggle).Bottom,
            "Minimum window stacks tools without overlap");
        Capture(editor, "contact-sheet-minimum", folder);
        if (captureFolder != null)
        {
            editor.Appearance.Select("system");
            editor.Width = 1268;
            editor.Height = 794;
            editor.Prompt.Text = "Turn the afternoon into a lavender sunset. Keep the mountains and sailboat in place.";
            string path = Path.Combine(root, "Alpine lake.png");
            File.WriteAllBytes(path, SampleArt.Landscape(false));
            await editor.LoadSourceAsync(() => ImageFiles.Load(path), path);
            await editor.ApplyAsync();
            await Settle(editor);
            Check(mock.Calls == 1 && editor.Saved.IsVisible, "Single System Default preview");
            Capture(editor, "single-system", folder);
        }
        editor.Close();
    }

    private static async Task Settle(Window editor)
    {
        editor.UpdateLayout();
        await Task.Delay(240);
        editor.UpdateLayout();
    }

    private static void Capture(MainWindow editor, string name, string demoFolder)
    {
        if (captureFolder == null) return;
        Check(editor.FolderLabel.Text == Path.Combine("…", "Pictures", "JAM APImagen") &&
            Equals(ToolTip.GetTip(editor.FolderLabel), demoFolder), "Only capture the synthetic destination");
        Check(editor.Model.SelectedIndex == 1 && editor.Quality.SelectedIndex == 5 &&
            editor.Complexity.SelectedIndex == 2 && editor.Moderation.SelectedIndex == 1,
            "Expected Sunburst 2.6, Max, High and Low before capturing");
        CaptureWindow(editor, name);
    }

    private static void CaptureThemePicker(Window picker) => CaptureWindow(picker, "themes");

    private static void CaptureWindow(Window window, string name)
    {
        if (captureFolder == null) return;
        using var target = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height));
        target.Render(window);
        using var output = new FileStream(Path.Combine(captureFolder, name + ".png"), FileMode.CreateNew);
        target.Save(output, PngBitmapEncoderOptions.Default);
    }

    private sealed class MockEdit(byte[] result) : HttpMessageHandler
    {
        public byte[] Result { get; } = result;
        public int Calls { get; private set; }
        public bool PrivateRequests { get; private set; } = true;
        public string? Prompt { get; private set; }
        public EditOptions? Options { get; private set; }
        public string Input { get; private set; } = "";
        public Action? DuringResponse { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            var body = await request.Content!.ReadAsStringAsync(token);
            PrivateRequests &= HasNoDestination(request.RequestUri?.AbsoluteUri) &&
                HasNoDestination(request.Headers.ToString()) && HasNoDestination(request.Content.Headers.ToString()) &&
                HasNoDestination(body);
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            Input = root.GetProperty("images")[0].GetProperty("image_url").GetString()!;
            Prompt = root.GetProperty("prompt").GetString();
            Options = new(root.GetProperty("model").GetString()!, root.GetProperty("quality").GetString()!,
                root.GetProperty("complexity").GetString()!, root.GetProperty("moderation").GetString()!);
            DuringResponse?.Invoke();
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { data = new[] { new { b64_json = Result } } }))
            };
        }
    }
}
