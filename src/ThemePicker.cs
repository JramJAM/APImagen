using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace APImagen;

internal sealed class ThemePicker : Window
{
    private readonly Appearance appearance;
    private readonly TextBlock heading = new() { FontSize = 23, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock hint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock status = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel body = new() { Spacing = 10 };
    private readonly UniformGrid cards = new() { Columns = 2, ColumnSpacing = 10, RowSpacing = 10 };
    private readonly ScrollViewer viewport = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Button manage = new();
    private readonly Button done = new() { Classes = { "accent" }, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly List<(Button Button, PathIcon Check, Control? Preview)> choices = [];
    private bool managing;

    public ThemePicker(Appearance appearance)
    {
        this.appearance = appearance;
        Title = "Color themes  ·  JAM APImagen";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = 720;
        Height = appearance.Library.Themes.Count == 0 ? 312 : 584;
        MinWidth = 360;
        MinHeight = 290;
        if (Screens.Primary is { } monitor)
            MaxHeight = Math.Max(MinHeight, monitor.WorkingArea.Height / monitor.Scaling - 60);

        var layout = new DockPanel { Margin = new Thickness(22) };
        var header = new StackPanel { Children = { heading, hint }, Spacing = 5, Margin = new Thickness(0, 0, 0, 16) };
        var footer = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        DockPanel.SetDock(done, Dock.Right);
        DockPanel.SetDock(manage, Dock.Right);
        footer.Children.Add(done);
        footer.Children.Add(manage);
        footer.Children.Add(status);
        manage.Margin = new Thickness(8, 0);
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(header);
        layout.Children.Add(footer);
        layout.Children.Add(viewport);
        viewport.Content = body;
        viewport.SizeChanged += (_, e) => cards.Columns = e.NewSize.Width < 570 ? 1 : 2;
        Content = layout;
        manage.Click += async (_, _) =>
        {
            if (managing) await ImportAsync();
            else Populate(true);
        };
        done.Click += (_, _) => Finish();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Finish();
        };
        appearance.Changed += Refresh;
        Closed += (_, _) => appearance.Changed -= Refresh;
        Populate(false);
        Loaded += (_, _) => FocusChoice();
    }

    private void Finish()
    {
        if (!managing) Close();
        else
        {
            Populate(false);
            FocusChoice();
        }
    }

    private void FocusChoice()
    {
        if (choices.Count == 0) return;
        var selected = choices.Find(c => c.Button.Classes.Contains("chosen")).Button ?? choices[0].Button;
        selected.Focus();
        selected.BringIntoView();
    }

    private void Populate(bool manager)
    {
        managing = manager;
        body.Children.Clear();
        cards.Children.Clear();
        choices.Clear();
        heading.Text = manager ? "Add/remove themes" : "Color themes";
        manage.Content = manager ? "Add themes…" : "Add/remove themes";
        done.Content = manager ? "Back" : "Done";
        var themes = appearance.Library.Themes;
        if (manager)
        {
            if (themes.Count == 0) body.Children.Add(new TextBlock { Text = "No custom themes yet." });
            foreach (var theme in themes) body.Children.Add(RemovalRow(theme));
        }
        else
        {
            body.Children.Add(Choice(null));
            foreach (var theme in themes) cards.Children.Add(Choice(theme));
            if (themes.Count > 0) body.Children.Add(cards);
        }
        viewport.Offset = default;
        Refresh();
    }

    private void Refresh()
    {
        var library = appearance.Library;
        string current = library.Current?.Name ?? library.Selected switch
        {
            "dark" => "Dark", "light" => "Light", _ => "System Default"
        };
        status.Text = current + " selected";
        ToolTip.SetTip(status, status.Text);
        hint.Text = appearance.Warning ?? (managing
            ? "Add a JAM version 2 JSON theme or collection. Removing a copy leaves the original file alone."
            : appearance.HighContrast ? "High contrast is active. Your choice will appear when it ends."
            : library.Themes.Count == 0 ? "Use Add/remove themes to import a JAM theme or collection."
            : "Choose a preview to apply and save its colors immediately.");
        foreach (var (button, check, sample) in choices)
        {
            bool selected = Equals(button.Tag, library.Selected);
            check.IsVisible = selected;
            button.Classes.Set("chosen", selected);
            AutomationProperties.SetHelpText(button, selected ? "Selected" : "Apply this theme");
            if (sample != null) sample.IsVisible = !appearance.HighContrast;
        }
    }

    private async Task ImportAsync()
    {
        manage.IsEnabled = false;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Add a JAM theme or collection",
                FileTypeFilter = [new FilePickerFileType("JAM theme JSON") { Patterns = ["*.json"] }]
            });
            if (files.Count == 0 || !IsVisible) return;
            using var file = files[0];
            string message = file.TryGetLocalPath() is string path
                ? appearance.Library.Import(path) : "Choose a local JSON file.";
            if (appearance.Library.Themes.Count > 0 && Height < 500) Height = Math.Min(MaxHeight, 584);
            Populate(true);
            hint.Text = message;
        }
        catch (Exception) { hint.Text = "Could not open the theme file. Choose a readable local JSON file."; }
        finally { manage.IsEnabled = true; }
    }

    private Control RemovalRow(JamTheme theme)
    {
        var row = new DockPanel();
        var remove = new Button { Content = "Remove" };
        var cancel = new Button { Content = "Cancel", IsVisible = false, Margin = new Thickness(6, 0, 0, 0) };
        DockPanel.SetDock(cancel, Dock.Right);
        DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(cancel);
        row.Children.Add(remove);
        row.Children.Add(new TextBlock
        {
            Text = theme.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        });
        AutomationProperties.SetName(remove, "Remove " + theme.Name);
        remove.Click += (_, _) =>
        {
            if (cancel.IsVisible)
            {
                appearance.Remove(theme.Id);
                Populate(true);
                manage.Focus();
                return;
            }
            cancel.IsVisible = true;
            remove.Content = "Confirm remove";
            AutomationProperties.SetName(remove, "Confirm removal of " + theme.Name);
            cancel.Focus();
        };
        cancel.Click += (_, _) =>
        {
            cancel.IsVisible = false;
            remove.Content = "Remove";
            AutomationProperties.SetName(remove, "Remove " + theme.Name);
            remove.Focus();
        };
        return new Border { Classes = { "panel" }, Padding = new Thickness(12, 8), Child = row };
    }

    private Button Choice(JamTheme? theme)
    {
        string id = theme?.Id ?? "system", name = theme?.Name ?? "System Default";
        string mode = theme == null ? "Follow your desktop" : theme.Dark ? "Dark" : "Light";
        var title = new DockPanel();
        var mark = new PathIcon { Data = IconData("CheckIcon"), Margin = new Thickness(8, 0, 0, 0) };
        var label = new TextBlock { Text = mode, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(mark, Dock.Right);
        DockPanel.SetDock(label, Dock.Right);
        title.Children.Add(mark);
        title.Children.Add(label);
        title.Children.Add(new TextBlock
        {
            Text = name, FontSize = 15, FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0)
        });
        var content = new StackPanel { Spacing = 10 };
        Control? preview = theme == null ? null : Preview(theme);
        if (preview != null) content.Children.Add(preview);
        content.Children.Add(title);
        var button = new Button { Classes = { "preview" }, Content = content, Tag = id };
        AutomationProperties.SetName(button, name + ", " + mode);
        ToolTip.SetTip(button, name);
        button.Click += (_, _) => appearance.Select(id);
        choices.Add((button, mark, preview));
        return button;
    }

    private static Geometry IconData(string name) => (Geometry)Application.Current!.Resources[name]!;

    // A miniature workspace built exclusively from shared icons and theme colors.
    private static Control Preview(JamTheme theme)
    {
        var sample = new StackPanel { Spacing = 8 };
        var strip = new UniformGrid { Rows = 1, ColumnSpacing = 4 };
        foreach (var color in theme.Swatches)
            strip.Children.Add(new Border { Background = new SolidColorBrush(color), Height = 13, CornerRadius = new CornerRadius(3) });
        var row = new DockPanel();
        var action = new Border
        {
            Background = new SolidColorBrush(theme["primaryAction"]), CornerRadius = new CornerRadius(5),
            Padding = new Thickness(12, 7),
            Child = new TextBlock
            {
                Text = "Apply prompt", FontWeight = FontWeight.SemiBold, FontSize = 12,
                Foreground = new SolidColorBrush(Appearance.Readable(theme, "onPrimaryAction", theme["primaryAction"]))
            }
        };
        DockPanel.SetDock(action, Dock.Right);
        row.Children.Add(action);
        row.Children.Add(new Border
        {
            Background = new SolidColorBrush(theme["surface"]), CornerRadius = new CornerRadius(5),
            Margin = new Thickness(0, 0, 8, 0),
            Child = new PathIcon
            {
                Data = IconData("ImageIcon"), HorizontalAlignment = HorizontalAlignment.Center, Margin = default,
                Foreground = new SolidColorBrush(Appearance.Readable(theme, "primaryText", theme["surface"]))
            }
        });
        sample.Children.Add(new Border
        {
            Background = new SolidColorBrush(theme["appBackground"]), CornerRadius = new CornerRadius(6),
            Child = row, Padding = new Thickness(10)
        });
        sample.Children.Add(strip);
        return sample;
    }
}
