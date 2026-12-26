using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;

namespace APImagen;

public partial class App : Application
{
    internal static AppBuilder DesktopBuilder()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect();
        // Respect X11-only sessions, including isolated X servers on Wayland hosts.
        if (OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            builder.UseWaylandWithFallback();
        return builder;
    }

    private ResourceDictionary? palette;
    private ThemeVariant? previous;
    internal bool HighContrast { get; private set; }
    internal event Action? ContrastChanged;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (PlatformSettings is { } settings)
        {
            UpdateContrast(settings.GetColorValues());
            settings.ColorValuesChanged += (_, colors) => UpdateContrast(colors);
        }
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }

    internal void UpdateContrast(PlatformColorValues colors)
    {
        bool high = colors.ContrastPreference == ColorContrastPreference.High;
        if (!high && !HighContrast) return;
        bool dark = colors.ThemeVariant == PlatformThemeVariant.Dark;
        if (!HighContrast) previous = RequestedThemeVariant;
        HighContrast = high;
        RequestedThemeVariant = high ? dark ? ThemeVariant.Dark : ThemeVariant.Light : previous;
        var paper = dark ? Brushes.Black : Brushes.White;
        var ink = dark ? Brushes.White : Brushes.Black;
        foreach (string name in new[] { "Workspace", "Surface", "CanvasFill", "Warning", "Success", "Divider",
            "SystemControlForegroundBaseHighBrush", "SystemControlHighlightAccentBrush",
            "AccentButtonBackground", "AccentButtonForeground" })
        {
            if (high) Resources[name] = name is "Workspace" or "Surface" or "CanvasFill" or "AccentButtonForeground" ? paper : ink;
            else if (Resources.ContainsKey(name)) Resources.Remove(name);
        }
        ContrastChanged?.Invoke();
    }

    internal void SetPalette(ResourceDictionary? brushes)
    {
        // Swap a complete set at once. Removing the overlay restores Fluent's
        // live platform colors, including any accent change made in the meantime.
        if (palette != null) Resources.MergedDictionaries.Remove(palette);
        palette = brushes;
        if (palette != null) Resources.MergedDictionaries.Add(palette);
    }

    internal void SetAppearance(ThemeVariant choice)
    {
        if (HighContrast) previous = choice;
        else RequestedThemeVariant = choice;
    }
}
