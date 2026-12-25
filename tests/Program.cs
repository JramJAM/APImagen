using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;

namespace APImagen;

internal static class Program
{
    private static string? captureFolder;
    private static bool isolatedClipboard;

    [STAThread]
    public static int Main(string[] args)
    {
        var builder = AppBuilder.Configure<App>();
        if (args.Contains("--native") && OperatingSystem.IsLinux())
        {
            builder.UsePlatformDetect();
            isolatedClipboard = args.Contains("--isolated-clipboard");
            args = args.Where(arg => arg is not ("--native" or "--isolated-clipboard")).ToArray();
        }
        else builder.UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
        builder.SetupWithoutStarting();
        if (args is ["--capture", var folder]) captureFolder = Directory.CreateDirectory(folder).FullName;
        else if (args.Length != 0) throw new ArgumentException("Use --capture and an output directory or no arguments.");
        int status = 1;
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        Dispatcher.UIThread.Post(async () =>
        {
            try { await RunAsync(); status = 0; }
            catch (Exception failure) { Console.Error.WriteLine(failure); }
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
            await ImageClientTests.RunAsync();
            Console.WriteLine("Passed API request, validation and failure tests (72 settings combinations).");
            ImageFilesTests.Run();
            Console.WriteLine("Passed image preparation and local save tests.");
            TestProfile(Path.Combine(sandbox.FullName, "profile"));
            Console.WriteLine("Passed local profile and credential tests.");
            await TestEditor(sandbox.FullName);
            Console.WriteLine("Passed offline editor workflow and layout tests.");
        }
        finally { sandbox.Delete(recursive: true); }
    }

    private static void Check(bool passed, string test)
    {
        if (!passed) throw new Exception("Check failed: " + test);
    }

    private static void TestProfile(string directory)
    {
        var profile = new LocalProfile(directory, "offline-env-value");
        profile.LoadKey();
        Check(profile.Key == "offline-env-value", "Environment fallback");
        profile.SetKey("offline-user-value", true);
        var settings = new Preferences("unique-test-prompt", EditOptions.Default, directory);
        profile.SavePreferences(settings);
        var second = new LocalProfile(directory, null);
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
    }

    private static async Task TestEditor(string root)
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        string folder = Path.Combine(root, "Pictures", "JAM APImagen");
        var profile = new LocalProfile(Path.Combine(root, "editor"), null);
        profile.SavePreferences(new("", EditOptions.Default, folder));
        var mock = new MockEdit(SampleArt.Landscape(true));
        var editor = new MainWindow(profile, new ImageClient(mock))
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(0, 0),
            Width = 1136, Height = 816
        };
        editor.Show();
        var terms = new LicenseWindow();
        terms.Show(editor);
        Check(terms.Terms.Text!.Contains("Copyright 2026 JramJAM") &&
            terms.Terms.Text.Contains("Software: JAM APImagen") && terms.Terms.Text.Contains("Commons Clause"), "Bundled license");
        terms.Close();
        var keys = new KeyWindow(profile);
        keys.Show(editor);
        Check(keys.Remember.IsVisible == OperatingSystem.IsWindows() && keys.Secret.PasswordChar != default
            && string.IsNullOrEmpty(keys.Secret.Text), "Private key entry");
        keys.Close();
        await Settle(editor);
        Check(!editor.ApplyButton.IsEnabled && mock.Calls == 0, "No edit at startup");
        Capture(editor, "workspace");
        profile.SetKey("offline-window-test", false);
        var app = (App)Application.Current;
        app.UpdateContrast(new PlatformColorValues { ThemeVariant = PlatformThemeVariant.Dark, ContrastPreference = ColorContrastPreference.High });
        Check(app.Resources["Divider"] == Avalonia.Media.Brushes.White, "High contrast edges");
        app.UpdateContrast(new PlatformColorValues { ThemeVariant = PlatformThemeVariant.Dark });
        const string prompt = "Turn the bright afternoon into a warm lavender sunset. Add a few stars and soft peach reflections on the water. Keep the mountains, pines and sailboat in the same places.";
        editor.Prompt.Text = prompt;
        editor.Model.SelectedIndex = 1;
        editor.Quality.SelectedIndex = 3;
        editor.Complexity.SelectedIndex = 2;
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
        Check(mock.Prompt == prompt && mock.Model == "gpt-image-2.6-sunburst", "Chosen settings sent");
        await Settle(editor);
        Capture(editor, "saved-edit");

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
        Check(editor.ResultPreview.Source == null && editor.Prompt.Text == prompt && editor.Model.SelectedIndex == 1 &&
            editor.Quality.SelectedIndex == 3 && editor.Complexity.SelectedIndex == 2, "Replace keeps prompt and settings");
        string blocked = Path.Combine(root, "blocked");
        File.WriteAllText(blocked, "file");
        editor.SetFolder(blocked);
        await editor.ApplyAsync();
        Check(mock.Calls == 1 && editor.Notice.IsVisible, "Bad folder blocks request");
        string vanished = Path.Combine(root, "vanished");
        editor.SetFolder(vanished);
        mock.DuringResponse = () =>
        {
            Directory.Delete(vanished);
            File.WriteAllText(vanished, "file");
        };
        await editor.ApplyAsync();
        Check(mock.Calls == 2 && mock.Input != oldSource && mock.Prompt == prompt, "Second edit independent");
        Check(editor.ApplyLabel.Text == "Retry save" && !editor.BrowseButton.IsEnabled, "Preserve paid result");
        await editor.LoadSourceAsync(() => throw new Exception("Source replacement during recovery"));
        await editor.ApplyAsync();
        Check(mock.Calls == 2, "Retry while still blocked makes no new request");
        editor.SetFolder(folder);
        await editor.ApplyAsync();
        await editor.ApplyAsync();
        Check(mock.Calls == 2, "Double click on retry cannot submit a paid edit");
        var outputs = Directory.GetFiles(folder, "*.png");
        Check(outputs.Length == 2 && outputs.All(f => File.ReadAllBytes(f).SequenceEqual(mock.Result))
            && editor.ShowButton.IsEnabled && mock.Calls == 2, "Local recovery without billing again");
        editor.Width = 888;
        editor.Height = 645;
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
        await Settle(editor);
        Capture(editor, "compact-light");
        Check(editor.ApplyButton.Bounds.Width > 0 && editor.SourceCanvas.Bounds.Height > 120 &&
            editor.Model.Bounds.Width >= 150 && editor.Viewport.Extent.Width <= editor.Viewport.Viewport.Width + 1, "Compact light layout");
        await editor.LoadSourceAsync(() => ImageFiles.Load(Path.Combine(root, "invalid.png")));
        await editor.ApplyAsync();
        Check(editor.SourcePreview.Source == null && !editor.ApplyButton.IsEnabled && mock.Calls == 2, "Failed replacement disarms previous source");
        editor.Close();
        var reopened = profile.ReadPreferences();
        Check(reopened.Prompt == (LocalProfile.CanRemember ? prompt : "") && reopened.Options.Model == mock.Model && reopened.Folder == folder,
            "Remember settings on normal close");
    }

    private static async Task Settle(Window editor)
    {
        editor.UpdateLayout();
        await Task.Delay(240);
        editor.UpdateLayout();
    }

    private static void Capture(MainWindow editor, string name)
    {
        if (captureFolder == null) return;
        using var target = new RenderTargetBitmap(new PixelSize((int)editor.Bounds.Width, (int)editor.Bounds.Height));
        target.Render(editor);
        target.Save(Path.Combine(captureFolder, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    private sealed class MockEdit(byte[] result) : HttpMessageHandler
    {
        public byte[] Result { get; } = result;
        public int Calls { get; private set; }
        public string? Prompt { get; private set; }
        public string? Model { get; private set; }
        public string Input { get; private set; } = "";
        public Action? DuringResponse { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var root = json.RootElement;
            Input = root.GetProperty("images")[0].GetProperty("image_url").GetString()!;
            Prompt = root.GetProperty("prompt").GetString();
            Model = root.GetProperty("model").GetString();
            DuringResponse?.Invoke();
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { data = new[] { new { b64_json = Result } } }))
            };
        }
    }
}
