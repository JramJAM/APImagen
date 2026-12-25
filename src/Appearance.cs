using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace APImagen;

internal sealed class Appearance : IDisposable
{
    private readonly App app = (App)Application.Current!;
    internal ThemeLibrary Library { get; }
    public event Action? Changed;
    public bool HighContrast => app.HighContrast;
    public bool IsDark => app.ActualThemeVariant == ThemeVariant.Dark;
    public bool UseMica => !HighContrast && Library.Current == null;
    public string? Warning => Library.Warning;

    public Appearance(string directory)
    {
        Library = new ThemeLibrary(directory);
        app.ActualThemeVariantChanged += VariantChanged;
        app.ContrastChanged += ContrastChanged;
        // A new profile already follows the app's desktop preference.
        if (Library.HasSavedSelection) Apply();
    }

    public void Toggle()
    {
        if (!HighContrast) Select(IsDark ? "light" : "dark");
    }

    public Task ShowPickerAsync(Window owner) => new ThemePicker(this).ShowDialog(owner);

    internal void Select(string id)
    {
        if (Library.Select(id)) Apply();
        else Changed?.Invoke();
    }

    internal void Remove(string id)
    {
        if (Library.Remove(id)) Apply();
        else Changed?.Invoke();
    }

    private void VariantChanged(object? sender, EventArgs e) => Changed?.Invoke();

    private void ContrastChanged()
    {
        if (Library.Selected != "system") Apply();
        else Changed?.Invoke();
    }

    private void Apply()
    {
        var theme = Library.Current;
        app.SetAppearance(Library.Selected switch
        {
            "system" => ThemeVariant.Default,
            "light" => ThemeVariant.Light,
            "dark" => ThemeVariant.Dark,
            _ => theme!.Dark ? ThemeVariant.Dark : ThemeVariant.Light
        });
        app.SetPalette(HighContrast || theme == null ? null : BrushesFor(theme));
        Changed?.Invoke();
    }

    public void Dispose()
    {
        app.ActualThemeVariantChanged -= VariantChanged;
        app.ContrastChanged -= ContrastChanged;
        app.SetPalette(null);
    }

    private static double Luminance(Color color)
    {
        static double Linear(byte value)
        {
            double c = value / 255d;
            return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
        }
        return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
    }

    internal static double Contrast(Color a, Color b)
    {
        double ratio = (Luminance(a) + .05) / (Luminance(b) + .05);
        return Math.Max(ratio, 1 / ratio);
    }

    // A Theme Builder export can assign the same swatch to the label and
    // background. Keep the imported mappings intact and adapt only rendering.
    internal static Color Readable(JamTheme theme, string role, Color fill)
    {
        if (Contrast(theme[role], fill) >= 4.5) return theme[role];
        Color best = theme.Swatches.MaxBy(color => Contrast(color, fill));
        if (Contrast(best, fill) >= 4.5) return best;
        return Contrast(Colors.Black, fill) >= 4.5 ? Colors.Black : Colors.White;
    }

    private static ResourceDictionary BrushesFor(JamTheme t)
    {
        var resources = new ResourceDictionary();
        void Set(Color color, params string[] keys)
        {
            var brush = new SolidColorBrush(color);
            foreach (string key in keys) resources[key] = brush;
        }

        Color surface = t["surface"];
        Color ink = Readable(t, "primaryText", surface);
        Color Paper(string role) => Contrast(t[role], ink) >= 4.5 ? t[role] : surface;
        Color page = Paper("appBackground"), canvas = Paper("alternateSurface");
        Color Detail(string role, double threshold = 4.5) =>
            new[] { surface, canvas, page }.All(c => Contrast(t[role], c) >= threshold) ? t[role] : ink;
        Color focus = Detail("focusIndicator", 3);
        Color accent = Detail("selectedBorder", 3);
        Set(page, "Workspace", "SystemRegionBrush");
        Set(surface, "Surface", "SystemControlBackgroundAltHighBrush");
        Set(canvas, "CanvasFill");
        Set(ink, "SystemControlForegroundBaseHighBrush", "SystemControlPageTextBaseHighBrush");
        Set(Detail("secondaryText"), "SystemControlDescriptionTextForegroundBrush");
        Set(t["decorativeBorder"], "Divider");
        Set(Detail("warningForeground"), "Warning");
        Set(Detail("successForeground"), "Success");
        Set(accent, "SystemControlHighlightAccentBrush", "SystemControlForegroundAccentBrush",
            "SystemControlBackgroundAccentBrush");
        Set(focus, "SystemControlFocusVisualPrimaryBrush", "TextControlBorderBrushFocused");
        Set(surface, "SystemControlFocusVisualSecondaryBrush");

        void Pair(string prefix, string state, string fillRole, string textRole, Color border)
        {
            Color fill = t[fillRole];
            Set(fill, prefix + "Background" + state);
            Set(Readable(t, textRole, fill), prefix + "Foreground" + state);
            Set(border, prefix + "BorderBrush" + state);
        }
        foreach (string control in new[] { "Button", "AccentButton", "ToggleButton" })
        {
            if (control == "AccentButton")
                Pair(control, "", "primaryAction", "onPrimaryAction", t["primaryAction"]);
            else Pair(control, "", "secondaryAction", "onSecondaryAction", t["controlBorder"]);
            Pair(control, "PointerOver", "primaryHover", "onPrimaryHover", focus);
            Pair(control, "Pressed", "primaryPressed", "onPrimaryPressed", focus);
            Pair(control, "Disabled", "surface", "disabledText", t["decorativeBorder"]);
        }
        foreach (string state in new[] { "", "PointerOver", "Pressed" })
        {
            Pair("ToggleButton", "Checked" + state, "selectedBackground", "selectedForeground", accent);
            Pair("ComboBox", state, "inputBackground", "inputText", state == "" ? t["inputBorder"] : focus);
            Pair("ComboBoxItem", "Selected" + state, "selectedBackground", "selectedForeground", accent);
            Pair("ComboBoxItem", state, state == "" ? "elevatedSurface" : "primaryHover",
                state == "" ? "primaryText" : "onPrimaryHover", t["controlBorder"]);
            Set(ink, "CheckBoxForegroundChecked" + state, "CheckBoxForegroundUnchecked" + state);
            Set(t["primaryAction"], "CheckBoxCheckBackgroundFillChecked" + state);
            Set(Readable(t, "onPrimaryAction", t["primaryAction"]), "CheckBoxCheckGlyphForegroundChecked" + state);
        }
        foreach (string state in new[] { "", "PointerOver", "Focused", "Disabled" })
        {
            Pair("TextControl", state, "inputBackground", "inputText", state == "" ? t["inputBorder"] : focus);
            Set(Readable(t, "placeholder", t["inputBackground"]), "TextControlPlaceholderForeground" + state);
        }
        Set(Readable(t, "inputText", t["inputBackground"]), "ComboBoxDropDownGlyphForeground");
        Set(t["elevatedSurface"], "ComboBoxDropDownBackground", "ToolTipBackground", "MenuFlyoutPresenterBackground");
        Set(Readable(t, "primaryText", t["elevatedSurface"]), "ToolTipForeground", "MenuFlyoutItemForeground");
        Set(t["controlBorder"], "ComboBoxDropDownBorderBrush", "ToolTipBorderBrush", "MenuFlyoutPresenterBorderBrush");
        Set(Detail("secondaryText", 3), "ScrollBarForeground", "ScrollBarPanningThumbBackground");
        Set(accent, "ScrollBarThumbFillPointerOver", "ScrollBarThumbFillPressed");
        return resources;
    }
}
