using Avalonia;

namespace APImagen;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var builder = App.DesktopBuilder();
        if (args is not ["--check-install"]) return builder.StartWithClassicDesktopLifetime(args);

        // Exercise the packaged native backend and editor without opening a window,
        // consulting the current user's profile or accepting a credential.
        try
        {
            builder.SetupWithoutStarting();
            var scratch = Directory.CreateTempSubdirectory();
            try
            {
                using var client = new ImageClient();
                var profile = new LocalProfile(scratch.FullName, null, scratch.FullName);
                var editor = new MainWindow(profile, client);
                using var license = typeof(Program).Assembly.GetManifestResourceStream("APImagen.License");
                bool ready = editor.AppearanceIcon.Data != null && editor.PaletteButton.Content != null &&
                    editor.Appearance.Library is { Warning: null, Themes.Count: 26 } library &&
                    library.CreatePreviews(false) is { Count: 13 } cards &&
                    cards.All(card => !card.Current.Dark && card.Alternate?.Dark == true) &&
                    editor.BrowserServer == null && Equals(editor.ServerButton.Content, "Start Server") &&
                    new[] { "index.html", "editor.css", "editor.js" }.All(name =>
                        typeof(Program).Assembly.GetManifestResourceInfo("APImagen." + name) != null) &&
                    editor.CombinedButton.Content != null && editor.SplitButton.Content != null &&
                    editor.Concurrency.ItemCount == 10 && editor.Concurrency.SelectedIndex == 4 &&
                    editor.AutoRetryButton.IsChecked == false && !editor.ReselectButton.IsEnabled &&
                    editor.GallerySort.ItemCount == 4 && editor.GallerySort.SelectedIndex == 0 &&
                    editor.RotationIconView.Data != null && editor.SingleButton.IsChecked == true &&
                    !editor.RotationButton.IsVisible && editor.RotationButton.IsChecked != true &&
                    !editor.ApplyButton.IsEnabled && license is { Length: > 0 };
                editor.Close();
                return ready ? 0 : 1;
            }
            finally { scratch.Delete(recursive: true); }
        }
        catch (Exception) { return 1; }
    }
}
