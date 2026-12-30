using System.Runtime.InteropServices;
using Avalonia;
using System.Diagnostics;
using Avalonia.Animation.Easings;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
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

    public Appearance(string directory, string? defaultPath = null)
    {
        Library = new ThemeLibrary(directory, defaultPath);
        app.ActualThemeVariantChanged += VariantChanged;
        app.ContrastChanged += ContrastChanged;
        // A new profile already follows the app's desktop preference.
        if (Library.HasSavedSelection) Apply();
    }

    private JamTheme? Partner => Library.Current is { } current ? Library.Partner(current) : null;
    internal string ToggleHelp
    {
        get
        {
            string target = Partner is { } other ? $"{other.Name} ({other.Mode})" : IsDark ? "light mode" : "dark mode";
            return $"Click to switch to {target}. Right-click or Shift-click to restore System Default.";
        }
    }

    public void Toggle(bool reset = false)
    {
        if (!HighContrast) Select(reset ? "system" : Partner?.Key ?? (IsDark ? "light" : "dark"));
    }

    internal void Select(string id)
    {
        string before = Library.Selected;
        if (Library.Select(id) && before != Library.Selected) Apply(animate: true);
        else Changed?.Invoke();
    }

    internal void Reload()
    {
        var before = Library.Current;
        string selected = Library.Selected;
        if (Library.Reload()) RefreshSelection(before, selected);
    }

    private void RefreshSelection(JamTheme? before, string selected)
    {
        if (selected != Library.Selected || !System.Text.Json.Nodes.JsonNode.DeepEquals(before?.Record, Library.Current?.Record))
            Apply(animate: true);
        else Changed?.Invoke();
    }

    internal async Task<string> ImportAsync(string path)
    {
        var before = Library.Current;
        string selected = Library.Selected;
        string result = await Library.ImportAsync(path);
        RefreshSelection(before, selected);
        return result;
    }

    internal string Remove(string id)
    {
        string before = Library.Selected;
        string result = Library.Remove(id);
        if (before != Library.Selected) Apply(animate: true);
        else Changed?.Invoke();
        return result;
    }

    private void VariantChanged(object? sender, EventArgs e) => Changed?.Invoke();

    private void ContrastChanged()
    {
        StopFade();
        if (Library.Selected != "system") Apply();
        else Changed?.Invoke();
    }

    private void Apply(bool animate = false)
    {
        var theme = Library.Current;
        if (animate && app.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            BeginFade(desktop.Windows, !HighContrast && AnimationsEnabled());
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

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool SystemParametersInfo(uint action, uint param, out int result, uint flags);

    private static bool AnimationsEnabled()
    {
        if (OperatingSystem.IsWindows())
            return SystemParametersInfo(0x1042, 0, out int enabled, 0) && enabled != 0;

        // Read the desktop preference where the GNOME schema is available.
        // GSettings requires checking both schema and key before constructing settings.
        const string gio = "libgio-2.0.so.0";
        [DllImport(gio)] static extern IntPtr g_settings_schema_source_get_default();
        [DllImport(gio)] static extern IntPtr g_settings_schema_source_lookup(IntPtr source, string name, int recursive);
        [DllImport(gio)] static extern int g_settings_schema_has_key(IntPtr schema, string key);
        [DllImport(gio)] static extern void g_settings_schema_unref(IntPtr schema);
        [DllImport(gio)] static extern IntPtr g_settings_new_full(IntPtr schema, IntPtr backend, IntPtr path);
        [DllImport(gio)] static extern int g_settings_get_boolean(IntPtr settings, string key);
        [DllImport("libgobject-2.0.so.0")] static extern void g_object_unref(IntPtr obj);
        try
        {
            var source = g_settings_schema_source_get_default();
            if (source == IntPtr.Zero) return false;
            var schema = g_settings_schema_source_lookup(source, "org.gnome.desktop.interface", 1);
            if (schema == IntPtr.Zero) return false;
            try
            {
                const string key = "enable-animations";
                if (g_settings_schema_has_key(schema, key) == 0) return false;
                var settings = g_settings_new_full(schema, IntPtr.Zero, IntPtr.Zero);
                if (settings == IntPtr.Zero) return false;
                try { return g_settings_get_boolean(settings, key) != 0; }
                finally { g_object_unref(settings); }
            }
            finally { g_settings_schema_unref(schema); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    internal const int FadeMilliseconds = 200;
    private static readonly Easing Curve = OperatingSystem.IsWindows()
        ? new QuadraticEaseOut() : new SplineEasing(0, 0, .58, 1);
    internal static double FrameOpacity(double milliseconds) =>
        1 - Curve.Ease(Math.Clamp(milliseconds / FadeMilliseconds, 0, 1));

    private readonly List<(Panel Root, Border Layer, RenderTargetBitmap Frame)> layers = [];
    private readonly Stopwatch elapsed = new();
    private DispatcherTimer? timer;

    // One temporary frame per visible editor or theme dialog. The live controls
    // stay interactive. Never include key dialogs or write a frame to storage.
    internal void BeginFade(IEnumerable<Window> windows, bool motion)
    {
        StopFade();
        if (!motion || HighContrast) return;
        foreach (var window in windows)
        {
            if (window is not (MainWindow or ThemePicker or ThemeManager) ||
                !window.IsVisible || window.WindowState == WindowState.Minimized ||
                window.Content is not Panel root || root.Bounds.Width < 1 || root.Bounds.Height < 1) continue;
            var size = root.Bounds.Size;
            // Bound temporary memory on large or high-DPI displays.
            double scale = Math.Min(window.RenderScaling, Math.Sqrt(2_400_000 / (size.Width * size.Height)));
            RenderTargetBitmap? frame = null;
            try
            {
                frame = new RenderTargetBitmap(PixelSize.FromSize(size, scale), new Vector(96 * scale, 96 * scale));
                frame.Render(root);
                var layer = new Border
                {
                    Background = window.Background, IsHitTestVisible = false, ZIndex = int.MaxValue,
                    Child = new Image { Source = frame, Stretch = Stretch.Fill }
                };
                root.Children.Add(layer);
                layers.Add((root, layer, frame));
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or OutOfMemoryException)
            {
                frame?.Dispose();
            }
        }
        if (layers.Count == 0) return;
        var pending = timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        pending.Tick += Advance;
        Dispatcher.UIThread.Post(() =>
        {
            if (pending != timer) return;
            elapsed.Restart();
            pending.Start();
        }, DispatcherPriority.Loaded);
    }

    private void Advance(object? sender, EventArgs args)
    {
        double ms = elapsed.Elapsed.TotalMilliseconds;
        if (ms >= FadeMilliseconds || HighContrast) { StopFade(); return; }
        double opacity = FrameOpacity(ms);
        foreach (var layer in layers) layer.Layer.Opacity = opacity;
    }

    private void StopFade()
    {
        timer?.Stop();
        timer = null;
        foreach (var (root, layer, frame) in layers)
        {
            root.Children.Remove(layer);
            layer.Child = null;
            frame.Dispose();
        }
        layers.Clear();
    }

    public void Dispose()
    {
        StopFade();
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
