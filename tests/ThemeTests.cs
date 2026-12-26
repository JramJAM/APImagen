using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace APImagen;

internal static partial class Program
{
    // Synthetic JAM schema 2 exports, independent of the desktop and of any real library.
    private static object SampleTheme(string id, string name, bool dark, params string[] colors)
    {
        var roles = JamTheme.Roles.ToDictionary(r => r, r => r switch
        {
            "appBackground" or "onPrimaryAction" or "onPrimaryHover" or "selectedForeground" => "s1",
            "surface" or "elevatedSurface" or "inputBackground" => "s2",
            "alternateSurface" or "decorativeBorder" or "secondaryAction" => "s3",
            "primaryAction" or "primaryHover" or "selectedBorder" or "selectedBackground" or
                "graphicAccent" or "focusIndicator" or "controlBorder" or "inputBorder" => "s4",
            _ => "s5"
        });
        return new
        {
            schemaVersion = 2, id, name, appearance = dark ? "dark" : "light",
            swatches = Enumerable.Range(1, 5).ToDictionary(i => "s" + i, i => colors[i - 1]),
            roles, description = "unused-description-marker", treatments = new { scrimOpacity = .35 }
        };
    }

    private static async Task TestEditorAccents(MainWindow editor, string root)
    {
        var app = (App)Application.Current!;
        var frame = editor.Tiles.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("frame"));
        var locked = editor.Tiles.Children.OfType<Avalonia.Controls.Primitives.ToggleButton>()
            .Single(b => b.IsChecked == true);
        var track = editor.RotationButton.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("track"));
        static Color Ink(IBrush? brush) => ((ISolidColorBrush)brush!).Color;
        void CheckAccent(Color accent)
        {
            Check(Ink(frame.BorderBrush) == accent && Ink(editor.PlanIcon.Foreground) == accent &&
                Ink(editor.CombinedButton.Presenter!.BorderBrush) == accent, "Selected tile, plan and mode follow accent");
            Check(Ink(locked.Presenter!.Background) == accent && Ink(track.Background) == accent &&
                Ink(editor.ApplyButton.Presenter!.Background) == accent, "Lock, Rotation and Apply follow accent");
        }

        Color initial = Ink(frame.BorderBrush);
        var sample = Path.Combine(root, "palette.json");
        File.WriteAllText(sample, JsonSerializer.Serialize(
            SampleTheme("harbor", "Harbor", true, "#121E2D", "#1D3045", "#29435A", "#7DD8EA", "#E9F7FB")));
        editor.Appearance.Library.Import(sample);
        try
        {
            // Change only the test application's Fluent accent resource. Never alter the desktop.
            foreach (string mode in new[] { "system", "dark", "light" })
            {
                editor.Appearance.Select(mode);
                foreach (Color next in new[] { Colors.DarkOrchid, Colors.Firebrick })
                {
                    app.Resources["SystemAccentColor"] = next;
                    await Settle(editor);
                    CheckAccent(next);
                }
            }
            editor.Appearance.Select("harbor");
            app.Resources["SystemAccentColor"] = Colors.OrangeRed;
            await Settle(editor);
            CheckAccent(Color.Parse("#7DD8EA"));
            app.UpdateContrast(new PlatformColorValues { ThemeVariant = PlatformThemeVariant.Dark,
                ContrastPreference = ColorContrastPreference.High });
            await Settle(editor);
            CheckAccent(Colors.White);
            app.UpdateContrast(new PlatformColorValues { ThemeVariant = PlatformThemeVariant.Light });
            await Settle(editor);
            CheckAccent(Color.Parse("#7DD8EA"));
        }
        finally
        {
            app.Resources.Remove("SystemAccentColor");
            editor.Appearance.Select("system");
        }
        await Settle(editor);
        CheckAccent(initial);
        Console.WriteLine("Passed live Fluent accent, built-in variants, custom palette and contrast checks.");
    }

    private static async Task TestThemes(string root)
    {
        string directory = Path.Combine(root, "isolated");
        string folder = Path.Combine(root, "Pictures", "JAM APImagen");
        string sample = Path.Combine(Directory.CreateDirectory(root).FullName, "fixture-collection.json");
        var profile = new LocalProfile(directory, null, folder);
        var app = (App)Application.Current!;
        app.RequestedThemeVariant = ThemeVariant.Dark;
        var mock = new MockEdit(SampleArt.Landscape(true));
        var editor = new MainWindow(profile, new ImageClient(mock)) { ShowActivated = false, ShowInTaskbar = false };
        editor.Show();
        await Settle(editor);
        var appearance = editor.Appearance;
        var library = appearance.Library;
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(library.Selected == "system" && appearance.IsDark && editor.AppearanceIcon.Data != null &&
            editor.PaletteButton.Bounds.Width > 0, "Appearance and palette controls");
        Check(editor.FolderButton.Foreground is ISolidColorBrush folderInk &&
            editor.ChooseButton.Foreground is ISolidColorBrush changeInk &&
            editor.Foreground is ISolidColorBrush desktopInk && desktopInk.Color == folderInk.Color &&
            desktopInk.Color == changeInk.Color && Appearance.Contrast(folderInk.Color, Colors.Black) >= 4.5,
            "System Default links use the current desktop text color on a dark first frame");
        Click(editor.AppearanceButton);
        Check(!appearance.IsDark && new ThemeLibrary(directory).Selected == "light", "Persist light");
        Click(editor.AppearanceButton);
        Check(appearance.IsDark && new ThemeLibrary(directory).Selected == "dark", "Persist dark");
        var first = SampleTheme("harbor", "Harbor", true, "#121E2D", "#1D3045", "#29435A", "#7DD8EA", "#E9F7FB");
        var second = SampleTheme("orchard", "Orchard", false, "#F9F7EE", "#FFFFFF", "#E2ECDD", "#286747", "#1C3026");
        var third = SampleTheme("iris", "Wild iris", true, "#201A2C", "#30283F", "#413554", "#D8A5FC", "#F5EAFE");
        var fourth = SampleTheme("dune", "Sandstone", false, "#FBF3E9", "#FFFFFF", "#F6E5D7", "#9B3D1F", "#462D20");
        var faint = new JamTheme(JsonSerializer.SerializeToElement(
            SampleTheme("faint", "Faint", true, "#121212", "#151515", "#181818", "#212121", "#282828")));
        Check(Appearance.Contrast(Appearance.Readable(faint, "primaryText", faint["surface"]), faint["surface"]) >= 4.5,
            "Readable fallback for low-contrast colors");
        static string Collection(params object[] themes) =>
            JsonSerializer.Serialize(new { schemaVersion = 2, collectionVersion = "2.0.0", themes });
        File.WriteAllText(sample, JsonSerializer.Serialize(first), Encoding.UTF8);
        library.Import(sample);
        Check(library.Themes.Count == 1 && library.Selected == "dark", "Single theme with UTF-8 BOM");
        string collection = Collection(first, second, third, fourth);
        File.WriteAllText(sample, collection);
        library.Import(sample);
        Check(library.Themes.Count == 4 && File.ReadAllText(sample) == collection, "Collection import skips existing IDs");
        var stale = new ThemeLibrary(directory);
        foreach (var invalid in new[] { "invalid", Collection(first, first), Collection(new { schemaVersion = 1 }),
            Collection(second).Replace("#F9F7EE", "invalid"), Collection(third).Replace("\"s1\"", "\"s9\""),
            "{\"schemaVersion\":2,\"schemaVersion\":2}", new string('x', 2 * 1024 * 1024 + 1) })
        {
            File.WriteAllText(sample, invalid);
            Check(!library.Import(sample).Contains(sample) && library.Themes.Count == 4, "Invalid import stays local");
        }
        File.Delete(sample);
        var picker = new ThemePicker(appearance)
        {
            ShowActivated = false, WindowDecorations = WindowDecorations.None, WindowStartupLocation = WindowStartupLocation.Manual,
            Position = new PixelPoint(0, 0)
        };
        var open = picker.ShowDialog(editor);
        await Settle(picker);
        Button Card(string id) => picker.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, id));
        Click(Card("harbor"));
        await Settle(picker);
        Check(library.Current?.Id == "harbor" && appearance.IsDark && !appearance.UseMica, "Live theme choice");
        Check(Card("harbor").Classes.Contains("chosen") && Card("dune").Bounds.Width > 200, "Card layout");
        Check(editor.Background is ISolidColorBrush bg && bg.Color == Color.Parse("#121E2D"), "Window colors");
        Check(editor.Prompt.Background is ISolidColorBrush input && input.Color == Color.Parse("#1D3045"), "Field colors");
        Check(Equals(ToolTip.GetTip(editor.FolderLabel), folder) &&
            editor.FolderLabel.Text == Path.Combine("…", "Pictures", "JAM APImagen") &&
            library.Themes.Select(t => t.Id).SequenceEqual(["harbor", "orchard", "iris", "dune"]),
            "Synthetic profile and only the four sample themes before capture");
        CaptureThemePicker(picker);
        Check(!stale.Select("light") && new ThemeLibrary(directory).Current?.Id == "harbor", "Protect newer changes");
        string file = Path.Combine(directory, "appearance.dat");
        Check(!LocalProfile.Read<JsonElement>(file).GetRawText().Contains("unused-description-marker"),
            "Private import metadata is discarded");
        if (OperatingSystem.IsWindows())
            Check(!Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains("Harbor"), "Theme protection");
        else Check(File.GetUnixFileMode(file) == (UnixFileMode.UserRead | UnixFileMode.UserWrite),
            "Private theme permissions");
        Click(Card("orchard"));
        Check(!appearance.IsDark && library.Selected == "orchard", "Light custom theme");
        app.UpdateContrast(new PlatformColorValues { ThemeVariant = PlatformThemeVariant.Dark,
            ContrastPreference = ColorContrastPreference.High });
        Check(appearance.HighContrast && !editor.AppearanceButton.IsEnabled &&
            app.Resources["Divider"] == Brushes.White, "High contrast takes priority");
        app.UpdateContrast(new PlatformColorValues { ThemeVariant = PlatformThemeVariant.Light });
        Check(!appearance.HighContrast && !appearance.IsDark && library.Current?.Id == "orchard",
            "Restore saved palette after high contrast");
        app.UpdateContrast(new PlatformColorValues { ThemeVariant = PlatformThemeVariant.Dark,
            ContrastPreference = ColorContrastPreference.High });
        Click(Card("system"));
        app.UpdateContrast(new PlatformColorValues { ThemeVariant = PlatformThemeVariant.Light });
        Check(library.Selected == "system" && appearance.UseMica &&
            (app.RequestedThemeVariant == null || app.RequestedThemeVariant == ThemeVariant.Default), "System default");
        Click(Card("iris"));
        picker.Close();
        await open;
        Click(editor.PaletteButton);
        var manager = editor.OwnedWindows.OfType<ThemePicker>().Single();
        await Settle(manager);
        Button ActionButton(string caption) => manager.GetVisualDescendants().OfType<Button>()
            .First(b => b.IsVisible && Equals(b.Content, caption));
        Click(ActionButton("Add/remove themes"));
        await Settle(manager);
        Click(ActionButton("Remove"));
        Click(ActionButton("Cancel"));
        Check(library.Themes.Count == 4, "Removal can be cancelled");
        Click(ActionButton("Remove"));
        Click(ActionButton("Confirm remove"));
        Check(library.Themes.Count == 3 && library.Current?.Id == "iris", "Keep the active theme");
        Click(ActionButton("Back"));
        Click(ActionButton("Done"));
        editor.Close();
        Check(mock.Calls == 0, "Appearance does not send requests");
        using (var restored = new Appearance(directory))
        {
            Check(restored.IsDark && restored.Library.Current?.Id == "iris", "Local copy survives without original");
            restored.Remove("iris");
            Check(restored.Library.Selected == "system" && new ThemeLibrary(directory).Themes.Count == 2,
                "Removing the current theme restores System Default");
        }
        File.WriteAllText(file, "damaged-test-profile");
        var damaged = new ThemeLibrary(directory);
        Check(damaged.Warning != null && !damaged.Select("dark") &&
            File.ReadAllText(file) == "damaged-test-profile", "Protect unreadable profile");
        Console.WriteLine("Passed theme import, picker, live switching, contrast and persistence tests.");
    }
}
