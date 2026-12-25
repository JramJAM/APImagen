using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;

namespace APImagen;

public partial class App : Application
{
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
        // The Fluent theme supplies the foreground and accent. Keep the canvas and
        // panel edges distinct when the desktop requests more contrast.
        bool high = colors.ContrastPreference == ColorContrastPreference.High;
        bool dark = colors.ThemeVariant == PlatformThemeVariant.Dark;
        var paper = dark ? Brushes.Black : Brushes.White;
        var ink = dark ? Brushes.White : Brushes.Black;
        foreach (string name in new[] { "Workspace", "Surface", "CanvasFill", "Warning", "Success", "Divider" })
        {
            if (high) Resources[name] = name is "Workspace" or "Surface" or "CanvasFill" ? paper : ink;
            else if (Resources.ContainsKey(name)) Resources.Remove(name);
        }
    }
}
