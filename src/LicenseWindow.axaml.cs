using Avalonia.Controls;
using Avalonia.Interactivity;

namespace APImagen;

public partial class LicenseWindow : Window
{
    public LicenseWindow()
    {
        InitializeComponent();
        using var resource = typeof(App).Assembly.GetManifestResourceStream("APImagen.License")!;
        using var reader = new StreamReader(resource);
        Terms.Text = reader.ReadToEnd();
        Terms.CaretIndex = 0;
    }

    private void CloseClick(object? sender, RoutedEventArgs e) => Close();
}
