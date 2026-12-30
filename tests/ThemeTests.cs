using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Input;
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
        TestPaletteLibrary(Path.Combine(root, "library"));
        string directory = Path.Combine(root, "isolated");
        string folder = Path.Combine(root, "Pictures", "JAM APImagen");
        string sample = Path.Combine(Directory.CreateDirectory(root).FullName, "fixture-collection.json");
        var profile = new LocalProfile(directory, null, folder);
        var app = (App)Application.Current!;
        app.RequestedThemeVariant = ThemeVariant.Dark;
        var mock = new MockEdit(SampleArt.Landscape(true));
        string installed = Path.Combine(root, "JAM Themes.json");
        File.Copy(ThemeLibrary.DefaultPath, installed);
        var editor = new MainWindow(profile, new ImageClient(mock), defaultPath: installed) { ShowActivated = false, ShowInTaskbar = false };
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
        var faint = new JamTheme(JsonSerializer.SerializeToNode(
            SampleTheme("faint", "Faint", true, "#121212", "#151515", "#181818", "#212121", "#282828"))!.AsObject());
        Check(Appearance.Contrast(Appearance.Readable(faint, "primaryText", faint["surface"]), faint["surface"]) >= 4.5,
            "Readable fallback for low-contrast colors");
        static string Collection(params object[] themes) =>
            JsonSerializer.Serialize(new { schemaVersion = 2, collectionVersion = "2.0.0", themes });
        var picker = new ThemePicker(appearance)
        {
            ShowActivated = false, WindowDecorations = WindowDecorations.None, WindowStartupLocation = WindowStartupLocation.Manual,
            Position = new PixelPoint(0, 0)
        };
        var open = picker.ShowDialog(editor);
        await Settle(picker);
        Button Card(string id) => picker.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, id));
        Button Variant() => picker.GetVisualDescendants().OfType<Button>().First(b => b.Tag is PalettePreview);
        var preview = (PalettePreview)Variant().Tag!;
        var light = preview.Alternate!;
        var dark = preview.Current;
        Check(dark.Dark && !light.Dark && library.CreatePreviews(true).Count == 13, "Initial variants");
        var card = Card(dark.Key);
        void CheckPromptSample(JamTheme candidate)
        {
            var label = card.GetVisualParent()!.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Text == "Apply prompt");
            Check(label.Parent is Border { Background: ISolidColorBrush fill } &&
                fill.Color == candidate["primaryAction"] && label.Foreground is ISolidColorBrush ink &&
                ink.Color == Appearance.Readable(candidate, "onPrimaryAction", fill.Color),
                "The passive prompt preview follows the displayed variant");
        }
        CheckPromptSample(dark);
        // The Wayland compositor can present the first layout after the window opens.
        bool SampleIsClickable()
        {
            var center = card.TranslatePoint(new Point(card.Bounds.Width / 2, card.Bounds.Height / 2), picker);
            if (center == null) return false;
            var hit = picker.InputHitTest(center.Value) as Visual;
            return hit == card || hit?.GetVisualAncestors().Contains(card) == true;
        }
        await Until(SampleIsClickable);
        var pickerRoot = (Panel)picker.Content!;
        bool HasFrame() => pickerRoot.Children.OfType<Border>().Any(b => b.Child is Image && !b.IsHitTestVisible);
        Check(Appearance.FadeMilliseconds == 200 && Appearance.FrameOpacity(0) == 1 &&
            Appearance.FrameOpacity(200) == 0 && Math.Abs(Appearance.FrameOpacity(100) -
            (OperatingSystem.IsWindows() ? .25 : .3154)) < .01, "Platform fade timing and curve");
        appearance.BeginFade([picker], false);
        Check(!HasFrame(), "Reduced motion skips the previous frame");
        Click(Variant());
        await Settle(picker);
        CheckPromptSample(light);
        Check(!HasFrame() && preview.Current == light && appearance.IsDark && library.Selected == "dark" &&
            new ThemeLibrary(directory).Selected == "dark", "Preview without applying");
        appearance.BeginFade([picker], true);
        Check(HasFrame() && SampleIsClickable(), "The old frame stays above the live picker without intercepting input");
        Click(Card(light.Key));
        Check(!appearance.IsDark && library.Current == light && Card(light.Key).Classes.Contains("chosen"),
            "Apply displayed variant");
        Click(Variant());
        Check(!Card(dark.Key).Classes.Contains("chosen") && library.Current == light, "Only the exact variant is checked");
        appearance.BeginFade([editor, picker], true);
        Check(pickerRoot.Children.OfType<Border>().Count(b => b.Child is Image) == 1, "Rapid changes replace the old frame");
        Click(editor.AppearanceButton);
        Check(appearance.IsDark && library.Current == dark && new ThemeLibrary(directory).Current?.Id == dark.Id,
            "Switch linked pair");
        await Until(() => !HasFrame());
        await Settle(picker);
        Check(Equals(ToolTip.GetTip(editor.FolderLabel), folder) &&
            editor.FolderLabel.Text == Path.Combine("…", "Pictures", "JAM APImagen") &&
            library.PublicDefaultLabels && library.Themes.Count == 26 && library.Themes.All(t => t.Bundled),
            "Synthetic profile and only bundled themes before capture");
        CaptureThemePicker(picker);
        Console.WriteLine("Passed 200 ms appearance fade, rapid switching and paired prompt previews.");
        File.WriteAllText(sample, JsonSerializer.Serialize(first), Encoding.UTF8);
        await appearance.ImportAsync(sample);
        Check(library.Themes.Count == 27 && library.Current?.Id == dark.Id, "Single theme with UTF-8 BOM");
        string collection = Collection(first, second, third, fourth);
        File.WriteAllText(sample, collection);
        await appearance.ImportAsync(sample);
        Check(library.Themes.Count == 30 && File.ReadAllText(sample) == collection, "Collection import skips existing IDs");
        var stale = new ThemeLibrary(directory);
        foreach (var invalid in new[] { "invalid", Collection(first, first), Collection(new { schemaVersion = 1 }),
            Collection(second).Replace("#F9F7EE", "invalid"), Collection(third).Replace("\"s1\"", "\"s9\""),
            "{\"schemaVersion\":2,\"schemaVersion\":2}", new string('x', ThemeFile.MaxBytes + 1) })
        {
            File.WriteAllText(sample, invalid);
            Check(!library.Import(sample).Contains(sample) && library.Themes.Count == 30, "Invalid import stays local");
        }
        File.Delete(sample);
        await Settle(picker);
        Check(library.CreatePreviews(true).Count == 17, "New unpaired imports alongside the original pairs");
        var home = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Home };
        Card(dark.Key).RaiseEvent(home);
        Check(home.Handled && library.Selected == "system", "Home restores System Default");
        Card("system").RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
        Check(library.Current != null, "Arrow navigation applies a card");
        Click(Card("theme:harbor"));
        await Settle(picker);
        Check(library.Current?.Id == "harbor" && appearance.IsDark && !appearance.UseMica, "Live theme choice");
        Check(Card("theme:harbor").Classes.Contains("chosen") && Card("theme:dune").Bounds.Width > 200, "Card layout");
        Check(editor.Background is ISolidColorBrush bg && bg.Color == Color.Parse("#121E2D"), "Window colors");
        Check(editor.Prompt.Background is ISolidColorBrush input && input.Color == Color.Parse("#1D3045"), "Field colors");
        Check(!stale.Select("light") && new ThemeLibrary(directory).Current?.Id == "harbor", "Protect newer changes");
        string file = Path.Combine(directory, ThemeLibrary.Generation, "appearance.dat");
        Check(!LocalProfile.Read<JsonElement>(file).GetRawText().Contains("unused-description-marker"),
            "Import metadata stays out of preferences");
        if (OperatingSystem.IsWindows())
            Check(!Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains("Harbor"), "Theme protection");
        else Check(File.GetUnixFileMode(file) == (UnixFileMode.UserRead | UnixFileMode.UserWrite),
            "Private theme permissions");
        Click(Card("theme:orchard"));
        Check(!appearance.IsDark && library.Current?.Id == "orchard", "Light custom theme");
        app.UpdateContrast(new PlatformColorValues { ThemeVariant = PlatformThemeVariant.Dark,
            ContrastPreference = ColorContrastPreference.High });
        appearance.BeginFade([picker], true);
        Check(!HasFrame() && appearance.HighContrast && !editor.AppearanceButton.IsEnabled &&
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
        Click(Card("theme:iris"));
        picker.Close();
        await open;
        string personal = Path.Combine(directory, "User Themes.json");
        var updated = ThemeFile.Read(personal, out var original);
        var iris = updated["themes"]!.AsArray().Single(t => t!["id"]!.ToString() == "iris")!;
        iris["name"] = "Recolored";
        iris["swatches"]!["s1"] = "#131A23";
        ThemeFile.Save(personal, updated, original);
        File.WriteAllText(installed, "damaged catalog");
        Click(editor.PaletteButton);
        var personalOnly = editor.OwnedWindows.OfType<ThemePicker>().Single();
        await Settle(personalOnly);
        Check(library.Current is { Id: "iris", Name: "Recolored" } &&
            editor.Background is ISolidColorBrush live && live.Color == Color.Parse("#131A23") &&
            library.Themes.Count == 4 && library.Warning != null &&
            personalOnly.GetVisualDescendants().OfType<Button>().Count(b => b.Classes.Contains("preview")) == 5,
            "Desktop picker reopens on a damaged catalog with independent personal cards");
        personalOnly.Close();
        await Settle(editor);
        File.Copy(ThemeLibrary.DefaultPath, installed, overwrite: true);
        Click(editor.PaletteButton);
        var reopened = editor.OwnedWindows.OfType<ThemePicker>().Single();
        await Settle(reopened);
        Click(reopened.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Add/remove themes")));
        var manager = reopened.OwnedWindows.OfType<ThemeManager>().Single();
        await Settle(manager);
        Button ActionButton(string caption) => manager.GetVisualDescendants().OfType<Button>()
            .First(b => b.IsVisible && Equals(b.Content, caption));
        File.WriteAllText(sample, collection);
        await manager.Import(sample);
        Check(library.Themes.Count == 30, "Manager skips duplicates");
        Button RemoveHarbor() => manager.GetVisualDescendants().OfType<Button>()
            .Single(b => Equals(b.Content, "Remove…") && Equals(b.Tag, "harbor"));
        Click(RemoveHarbor());
        Click(ActionButton("Cancel"));
        Check(library.Themes.Count == 30, "Removal can be cancelled");
        Click(RemoveHarbor());
        Click(ActionButton("Remove"));
        Check(library.Themes.Count == 29 && library.Current?.Id == "iris", "Keep the active theme");
        Click(ActionButton("Close"));
        await Settle(reopened);
        Click(reopened.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Done")));
        await Settle(editor);
        Click(editor.AppearanceButton);
        Check(library.Selected == "light", "Unpaired theme switches to the opposite built-in mode");
        editor.AppearanceButton.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.Shift
        });
        Check(library.Selected == "system", "Shift activation restores System Default");
        appearance.Select("theme:iris");
        editor.Close();
        Check(mock.Calls == 0, "Appearance does not send requests");
        using (var restored = new Appearance(directory))
        {
            Check(restored.IsDark && restored.Library.Current?.Id == "iris", "Local copy survives without original");
            restored.Remove("iris");
            Check(restored.Library.Selected == "system" && new ThemeLibrary(directory).Themes.Count == 28,
                "Removing the current theme restores System Default");
        }
        File.WriteAllText(file, "damaged-test-profile");
        var damaged = new ThemeLibrary(directory);
        Check(damaged.Warning != null && !damaged.Select("dark") &&
            File.ReadAllText(file) == "damaged-test-profile", "Protect unreadable profile");
        Console.WriteLine("Passed theme import, picker, live switching, contrast and persistence tests.");
    }
}
