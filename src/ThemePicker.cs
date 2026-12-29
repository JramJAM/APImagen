using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace APImagen;

internal sealed class ThemePicker : Window
{
    private readonly Appearance appearance;
    private readonly TextBlock hint = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock warning = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
    private readonly TextBlock status = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border scrim = new() { IsHitTestVisible = false };
    private readonly Grid grid = new() { ColumnSpacing = 14, RowSpacing = 14, Margin = new Thickness(3, 3, 15, 3) };
    private readonly List<Card> cards = [];
    private IReadOnlyList<JamTheme>? catalog;
    private bool compact;
    private int columns = 1;

    public ThemePicker(Appearance appearance)
    {
        this.appearance = appearance;
        Title = "Color themes  ·  JAM APImagen";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        MinWidth = 330;
        MinHeight = 310;
        if (Screens.Primary is { } monitor)
        {
            MaxWidth = Math.Max(MinWidth, monitor.WorkingArea.Width / monitor.Scaling - 20);
            MaxHeight = Math.Max(MinHeight, monitor.WorkingArea.Height / monitor.Scaling - 60);
        }
        SetSize(appearance.Library.Themes.Count == 0);
        var heading = new TextBlock
        {
            Text = "Color themes", FontSize = 23, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 0, 16, 0)
        };
        var header = new StackPanel
        {
            Children = { new WrapPanel { Children = { heading, hint } }, warning },
            Margin = new Thickness(0, 0, 0, 12)
        };
        var manage = new Button { Content = "Add/remove themes", TabIndex = int.MaxValue - 1 };
        var done = new Button
        {
            Content = "Done", Classes = { "accent" }, MinWidth = 78,
            HorizontalContentAlignment = HorizontalAlignment.Center, TabIndex = int.MaxValue
        };
        var actions = new WrapPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { manage, done }
        };
        done.Margin = new Thickness(8, 0, 0, 0);
        var footer = new DockPanel { Children = { actions, status }, Margin = new Thickness(0, 10, 0, 0) };
        var viewport = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Content = grid
        };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(warning, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(grid, "Color themes");
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        var layout = new DockPanel { Margin = new Thickness(20, 15), Children = { header, footer, viewport } };
        Content = new Panel { Children = { layout, scrim } };
        viewport.SizeChanged += (_, e) =>
        {
            DockPanel.SetDock(actions, e.NewSize.Width < 470 ? Dock.Bottom : Dock.Right);
            int count = Math.Clamp((int)(e.NewSize.Width / Math.Max(300, 20 * FontSize)), 1, 3);
            if (count == columns) return;
            columns = count;
            ArrangeCards();
        };
        manage.Click += async (_, _) =>
        {
            await ShowModal<object?>(this, new ThemeManager(appearance), appearance, scrim);
            if (IsVisible) manage.Focus();
        };
        done.Click += (_, _) => Close();
        AddHandler(KeyDownEvent, Navigate, RoutingStrategies.Tunnel);
        appearance.Changed += Refresh;
        Closed += (_, _) => appearance.Changed -= Refresh;
        Refresh();
        Loaded += (_, _) => (cards.Find(c => c.Apply.Classes.Contains("chosen")) ?? cards[0]).Focus();
    }

    internal static async Task<T> ShowModal<T>(Window owner, Window dialog, Appearance appearance, Border scrim)
    {
        void Dim()
        {
            var theme = appearance.HighContrast ? null : appearance.Library.Current;
            scrim.Background = theme == null ? null : new SolidColorBrush(theme["modalScrim"], theme.ScrimOpacity);
        }
        Dim();
        appearance.Changed += Dim;
        try { return await dialog.ShowDialog<T>(owner); }
        finally
        {
            appearance.Changed -= Dim;
            scrim.Background = null;
        }
    }

    private void SetSize(bool empty)
    {
        compact = empty;
        Width = Math.Min(MaxWidth, empty ? 640 : 1056);
        Height = Math.Min(MaxHeight, empty ? 310 : 730);
    }

    private void Refresh()
    {
        var library = appearance.Library;
        if (catalog != library.Themes)
        {
            catalog = library.Themes;
            if (compact && catalog.Count > 0) SetSize(false);
            var previews = library.CreatePreviews(appearance.IsDark, cards.Select(c => c.Preview));
            cards.Clear();
            grid.Children.Clear();
            Add(null);
            foreach (var preview in previews) Add(preview);
            ArrangeCards();
        }
        bool renamed = false;
        foreach (var card in cards)
        {
            if (card.Preview?.FollowMode(appearance.IsDark) == true)
            {
                renamed |= card.Preview.ChangesName;
                card.Render();
            }
            card.Mark(appearance);
        }
        if (renamed) Sort();
        status.Text = library.SelectionLabel + " selected.";
        ToolTip.SetTip(status, status.Text);
        warning.Text = appearance.Warning;
        warning.IsVisible = !string.IsNullOrEmpty(warning.Text);
        hint.Text = appearance.HighContrast ? "High contrast is active. Your choice will apply when it ends."
            : catalog.Count == 0 ? "Use Add/remove themes to import a JSON theme or collection."
            : cards.Any(c => c.Variant != null) ? "Use the sun or moon to preview. Select a card to apply it."
            : "Choose a theme to apply it immediately.";
    }

    private void Add(PalettePreview? preview)
    {
        var card = new Card(preview);
        card.Apply.Click += (_, _) => Choose(card);
        if (card.Variant != null) card.Variant.Click += (_, _) =>
        {
            preview!.Toggle();
            card.Render();
            card.Mark(appearance);
            if (preview.ChangesName) Sort();
            card.Root.BringIntoView();
        };
        cards.Add(card);
        grid.Children.Add(card.Root);
    }

    private void Sort()
    {
        cards.Sort((a, b) => PalettePreview.Compare(a.Preview, b.Preview));
        ArrangeCards();
    }

    private void ArrangeCards()
    {
        // Keep the same buttons mounted when a renamed partner changes position.
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (int i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Grid.SetColumnSpan(cards[0].Root, columns);
        for (int i = 1; i < cards.Count; i++)
        {
            var card = cards[i];
            int column = (i - 1) % columns;
            if (column == 0) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetColumn(card.Root, column);
            Grid.SetRow(card.Root, 1 + (i - 1) / columns);
            card.Apply.TabIndex = 2 * i;
            if (card.Variant != null) card.Variant.TabIndex = 2 * i + 1;
        }
        if (cards.Find(c => c.Root.IsKeyboardFocusWithin) is { } focus)
            Dispatcher.UIThread.Post(() =>
            {
                if (focus.Root.IsKeyboardFocusWithin) focus.Root.BringIntoView();
            }, DispatcherPriority.Loaded);
    }

    private void Choose(Card card)
    {
        appearance.Select(card.Preview?.Current.Key ?? "system");
        card.Focus();
    }

    private void Navigate(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); return; }
        int i = cards.FindIndex(c => c.Apply == e.Source);
        if (i < 0) return;
        int last = cards.Count - 1;
        int next = e.Key switch
        {
            Key.Home => 0,
            Key.End => last,
            Key.Left => i - 1,
            Key.Right => i + 1,
            Key.Up => Math.Max(0, i - columns),
            Key.Down when i == 0 => 1,
            Key.Down when (i - 1) / columns < (last - 1) / columns => Math.Min(last, i + columns),
            Key.Down => i,
            Key.Enter => i,
            _ => int.MinValue
        };
        if (next == int.MinValue) return;
        e.Handled = true;
        if (next >= 0 && next <= last) Choose(cards[next]);
    }

    private sealed class Card
    {
        internal readonly Grid Root = new();
        internal readonly Button Apply = new() { Classes = { "preview" } };
        internal readonly PalettePreview? Preview;
        internal readonly Button? Variant;
        private readonly TextBlock name = new()
        {
            FontSize = 15, FontWeight = FontWeight.Bold, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        private readonly TextBlock detail = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly PathIcon check = Icon("CheckIcon");
        private readonly Border mark = new()
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11),
            VerticalAlignment = VerticalAlignment.Center, Classes = { "previewMark" }
        };
        private readonly Border sample = new();
        private readonly TextBlock mode = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        private readonly PathIcon symbol = Icon("SunIcon");
        private static PathIcon Icon(string key) => new()
        {
            Data = (Geometry)Application.Current!.Resources[key]!, Margin = default
        };

        internal Card(PalettePreview? preview)
        {
            Preview = preview;
            // Only the small variant button intercepts clicks on the apply surface.
            Root.Children.Add(Apply);
            var layout = new Grid
            {
                Margin = new Thickness(12), RowDefinitions = new RowDefinitions("Auto,Auto,Auto"),
                ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8
            };
            // A transparent gap between siblings must still hit Apply.
            Root.Children.Add(layout);
            void Place(Control child, int row, int column = 0, int span = 1)
            {
                child.IsHitTestVisible = child == Variant;
                Grid.SetRow(child, row);
                Grid.SetColumn(child, column);
                Grid.SetColumnSpan(child, span);
                layout.Children.Add(child);
            }
            if (preview == null)
            {
                var display = new PathIcon
                {
                    Data = Geometry.Parse("M0,0 H20 V14 H11 V17 H16 V19 H4 V17 H9 V14 H0 Z M2,2 V12 H18 V2 Z"),
                    Width = 19, Height = 19, Margin = new Thickness(4, 0, 12, 0)
                };
                detail.TextWrapping = TextWrapping.Wrap;
                detail.Margin = new Thickness(8, 0, 0, 0);
                detail.VerticalAlignment = VerticalAlignment.Center;
                Place(new WrapPanel { Children = { display, name, detail } }, 1, 0, 2);
            }
            else
            {
                Place(sample, 0, 0, 3);
                Place(name, 1);
                if (preview.Alternate != null)
                {
                    Variant = new Button
                    {
                        Classes = { "variant" }, Tag = preview, Padding = new Thickness(8, 2), MinHeight = 28,
                        Content = new StackPanel
                        {
                            Orientation = Orientation.Horizontal, Spacing = 5, Children = { symbol, mode }
                        }
                    };
                    Place(Variant, 1, 1);
                }
                else Place(new Border { Classes = { "panel" }, Padding = new Thickness(6, 2), Child = mode }, 1, 1);
                detail.Margin = new Thickness(0, 4, 0, 0);
                Place(detail, 2, 0, 3);
            }
            mark.Child = check;
            Place(mark, 1, 2);
            Render();
        }

        internal void Render()
        {
            var theme = Preview?.Current;
            Apply.Tag = theme?.Key ?? "system";
            name.Text = theme?.Name.ReplaceLineEndings(" ") ?? "System Default";
            detail.Text = theme?.Description.ReplaceLineEndings(" ") ?? "Follow desktop colors and appearance.";
            detail.IsVisible = detail.Text.Length != 0;
            string label = theme == null ? name.Text : $"{name.Text}, {theme.Mode}";
            AutomationProperties.SetName(Apply, label);
            ToolTip.SetTip(Apply, detail.IsVisible ? $"{label}\n{detail.Text}" : label);
            if (theme == null) return;
            mode.Text = theme.Mode;
            sample.Child = AlbumSample.Create(theme);
            if (Variant == null) return;
            symbol.Data = (Geometry)Application.Current!.Resources[theme.Dark ? "MoonIcon" : "SunIcon"]!;
            ToolTip.SetTip(Variant, Preview!.ToggleHelp);
            AutomationProperties.SetName(Variant, Preview.ToggleHelp);
        }

        internal void Mark(Appearance appearance)
        {
            bool selected = Equals(Apply.Tag, appearance.Library.Selected);
            check.IsVisible = selected;
            mark.Classes.Set("chosen", selected);
            Apply.Classes.Set("chosen", selected);
            AutomationProperties.SetHelpText(Apply, (selected ? "Selected. " : "Apply this theme. ") + detail.Text);
            sample.IsVisible = !appearance.HighContrast;
        }

        internal void Focus()
        {
            Apply.Focus();
            Root.BringIntoView();
        }
    }
}

internal enum ThemeOperation { Add, Remove, Single, Pair, Split, Collection }

internal sealed class ThemeManager : Window
{
    private static readonly FilePickerFileType Json = new("JAM theme JSON") { Patterns = ["*.json"] };
    private readonly Appearance appearance;
    private readonly Button add = new() { Content = "Add themes…", Classes = { "accent" } };
    private readonly Button export = new() { Content = "Export collection…", Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button close = new() { Content = "Close", HorizontalAlignment = HorizontalAlignment.Right, TabIndex = 3 };
    private readonly StackPanel rows = new() { Spacing = 6, Margin = new Thickness(0, 0, 16, 0) };
    private readonly TextBlock status = new()
    {
        TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 3
    };
    private readonly WrapPanel actions = new() { HorizontalAlignment = HorizontalAlignment.Right };
    private bool busy, requested;
    internal Func<PickerOptions, Task<string?>> ChooseLocalPath { private get; set; }

    internal ThemeManager(Appearance appearance)
    {
        this.appearance = appearance;
        ChooseLocalPath = PickLocalPath;
        Title = "Add/remove themes";
        Width = Height = 560;
        MinWidth = 340;
        MinHeight = 405;
        if (Screens.Primary is { } monitor)
        {
            Width = Math.Clamp(Width, MinWidth, Math.Max(MinWidth, monitor.WorkingArea.Width / monitor.Scaling - 20));
            Height = Math.Clamp(Height, MinHeight, Math.Max(MinHeight, monitor.WorkingArea.Height / monitor.Scaling - 60));
        }
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var heading = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(0, 0, 0, 12),
            Children =
            {
                new TextBlock { Text = "Your themes", FontSize = 22, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    Text = "Add a JSON theme or collection. APImagen skips existing IDs and leaves the original file unchanged.",
                    TextWrapping = TextWrapping.Wrap
                },
                new WrapPanel { Children = { add, export } }
            }
        };
        var footer = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { status, actions, close }
        };
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        var viewport = new ScrollViewer
        {
            Content = rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
        };
        var layout = new DockPanel { Margin = new Thickness(20), Children = { heading, footer, viewport } };
        Content = new Panel { Children = { layout } };
        AutomationProperties.SetName(viewport, "Imported themes");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        add.Click += async (_, _) => await Import();
        export.Click += async (_, _) => await Export();
        close.Click += (_, _) => Close();
        Closing += (_, e) => e.Cancel = busy;
        Loaded += (_, _) =>
        {
            if (requested) actions.Children[0].Focus();
            else add.Focus();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (busy) return;
            if (requested) Close();
            else if (actions.IsVisible) Reset();
            else Close();
        };
        Populate();
        Reset(appearance.Warning);
    }

    private void Populate()
    {
        rows.Children.Clear();
        foreach (var theme in appearance.Library.Themes)
        {
            var labels = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = theme.Name.ReplaceLineEndings(" "), TextTrimming = TextTrimming.CharacterEllipsis,
                        FontWeight = FontWeight.SemiBold
                    },
                    new TextBlock { Classes = { "secondary" }, Text = $"{theme.Mode} · {theme.Id.ReplaceLineEndings(" ")}" }
                }
            };
            string identity = $"{theme.Name}, {theme.Mode} ({theme.Id})";
            ToolTip.SetTip(labels, identity);
            var commands = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            var row = new DockPanel { Children = { commands, labels } };
            row.SizeChanged += (_, e) =>
                DockPanel.SetDock(commands, e.NewSize.Width < 375 ? Dock.Bottom : Dock.Right);
            Button Command(string name)
            {
                var button = new Button
                {
                    Content = name + "…", Tag = theme.Id, VerticalAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(8, 5), Margin = new Thickness(6, 0, 0, 0), TabIndex = 1
                };
                AutomationProperties.SetName(button, $"{name} {identity}");
                commands.Children.Insert(0, button);
                return button;
            }
            Command("Remove").Click += (_, _) => ConfirmRemove(theme);
            Command("Export").Click += async (_, _) =>
            {
                if (appearance.Library.Partner(theme) is not { } partner) await Export(theme);
                else Ask($"Export {theme.Name} ({theme.Mode}) alone or with {partner.Name} ({partner.Mode})?",
                    ("Export theme…", () => _ = Export(theme)),
                    ("Export light and dark together…", () => _ = Export(theme, true)),
                    ("Export light and dark separately…", () => _ = ExportSeparate(theme)));
            };
            rows.Children.Add(new Border { Classes = { "panel" }, Padding = new Thickness(10), Child = row });
        }
    }

    private void ConfirmRemove(JamTheme theme)
    {
        string prompt = $"Remove “{theme.Name}” ({theme.Mode}) from your color themes?" +
            (appearance.Library.Current == theme ? " This will restore System Default." : "");
        Ask(prompt, ("Remove", () =>
        {
            string result = appearance.Remove(theme.Id);
            Populate();
            Reset(result);
        }));
    }

    // Local buttons are the only way to act on a paired browser's request.
    // Focus Cancel first so typing into the editor cannot approve a request.
    internal void PrepareRequest(ThemeOperation operation, JamTheme? theme, Action block)
    {
        requested = true;
        Title = "Paired browser request · Add/remove themes";
        string label = theme == null ? "" : $"“{theme.Name}” ({theme.Mode})";
        switch (operation)
        {
            case ThemeOperation.Add:
                Ask("Choose a local JSON theme or collection to add.", ("Add themes…", () => _ = Import()));
                break;
            case ThemeOperation.Remove:
                ConfirmRemove(theme!);
                break;
            case ThemeOperation.Single:
                Ask($"Export just {label} to a new JSON file?", ("Export theme…", () => _ = Export(theme)));
                break;
            case ThemeOperation.Pair:
                Ask($"Export {label} and its linked theme to one JSON file?",
                    ("Export light and dark together…", () => _ = Export(theme, true)));
                break;
            case ThemeOperation.Split:
                Ask($"Export {label} and its linked theme to two JSON files?",
                    ("Export light and dark separately…", () => _ = ExportSeparate(theme!)));
                break;
            case ThemeOperation.Collection:
                Ask("Export the whole library, including imported themes, to a new JSON file?",
                    ("Export collection…", () => _ = Export()));
                break;
        }
        var decline = new Button { Content = "Block theme requests", Margin = new Thickness(6, 5, 0, 0) };
        ToolTip.SetTip(decline, "Decline and block further theme management requests until the server restarts.");
        decline.Click += (_, _) => { block(); Close(); };
        actions.Children.Add(decline);
    }

    private void Feedback(string message)
    {
        status.Text = message.ReplaceLineEndings(" ");
        ToolTip.SetTip(status, message);
    }

    private void Ask(string message, params (string Caption, Action Run)[] commands)
    {
        add.IsEnabled = export.IsEnabled = rows.IsEnabled = close.IsVisible = false;
        Feedback(requested ? "Paired browser request. " + message : message);
        actions.IsVisible = true;
        var cancel = new Button { Content = "Cancel", Margin = new Thickness(0, 5, 0, 0) };
        actions.Children.Add(cancel);
        cancel.Click += (_, _) =>
        {
            if (requested) Close();
            else Reset();
        };
        foreach (var (caption, run) in commands)
        {
            var action = new Button { Content = caption, Margin = new Thickness(6, 5, 0, 0) };
            action.Click += (_, _) => run();
            actions.Children.Add(action);
        }
        if (IsLoaded) cancel.Focus();
    }

    private void Reset(string? message = null)
    {
        if (requested)
        {
            requested = false;
            Title = "Add/remove themes";
        }
        busy = actions.IsVisible = false;
        actions.Children.Clear();
        add.IsEnabled = rows.IsEnabled = close.IsVisible = close.IsEnabled = true;
        export.IsEnabled = rows.Children.Count > 0;
        Feedback(message ?? (export.IsEnabled ? "" : "No themes added yet."));
        if (IsLoaded) add.Focus();
    }

    private async Task Run(Func<Task<string?>> command)
    {
        if (busy) return;
        busy = true;
        add.IsEnabled = rows.IsEnabled = export.IsEnabled = close.IsEnabled = actions.IsVisible = false;
        string? result = null;
        try { result = await command(); }
        catch (OperationCanceledException) { }
        catch (Exception) { result = "Could not access the theme file. Choose a local JSON file and try again."; }
        finally { Reset(result); }
    }

    private async Task<string?> PickLocalPath(PickerOptions options)
    {
        using IStorageItem? item = options switch
        {
            FilePickerOpenOptions open => (await StorageProvider.OpenFilePickerAsync(open)).FirstOrDefault(),
            FilePickerSaveOptions save => await StorageProvider.SaveFilePickerAsync(save),
            FolderPickerOpenOptions folder => (await StorageProvider.OpenFolderPickerAsync(folder)).FirstOrDefault(),
            _ => throw new ArgumentException(nameof(options))
        };
        if (item == null) return null;
        return item.TryGetLocalPath() ?? throw new IOException();
    }

    internal Task Import(string? path = null) => Run(async () =>
    {
        path ??= await ChooseLocalPath(new FilePickerOpenOptions
        {
            Title = "Add themes", FileTypeFilter = [Json]
        });
        if (path == null) return null;
        Feedback("Adding themes…");
        var before = appearance.Library.Themes;
        string result = await appearance.ImportAsync(path);
        if (before != appearance.Library.Themes) Populate();
        return result;
    });

    private Task Export(JamTheme? theme = null, bool linked = false) => Run(async () =>
    {
        string name = theme == null ? "JAM Themes" : !linked && appearance.Library.Partner(theme)?.Name == theme.Name
            ? $"{theme.Name} {theme.Mode}" : theme.Name;
        string? path = await ChooseLocalPath(new FilePickerSaveOptions
        {
            Title = theme == null ? "Export collection" : linked ? "Export light and dark together" : "Export theme",
            SuggestedFileName = ThemeLibrary.FileName(name),
            DefaultExtension = "json", FileTypeChoices = [Json], ShowOverwritePrompt = true
        });
        return path == null ? null : appearance.Library.Export(path, theme?.Id, linked);
    });

    private Task ExportSeparate(JamTheme theme) => Run(async () =>
    {
        string? path = await ChooseLocalPath(new FolderPickerOpenOptions
        {
            Title = "Export light and dark as two JSON files"
        });
        return path == null ? null : appearance.Library.ExportSeparate(path, theme.Id);
    });
}

// A fictional album built exclusively from the candidate's color roles and swatches.
internal sealed class AlbumSample(JamTheme theme) : Control
{
    internal static Control Create(JamTheme theme)
    {
        var strip = new UniformGrid { Rows = 1, ColumnSpacing = 3, Height = 15 };
        foreach (var color in theme.Swatches)
            strip.Children.Add(new Border
            {
                Background = new SolidColorBrush(color), BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Colors.Gray, .45), CornerRadius = new CornerRadius(3)
            });
        return new StackPanel
        {
            Spacing = 8, Margin = new Thickness(0, 0, 0, 8),
            Children =
            {
                new Viewbox { Child = new AlbumSample(theme) { Width = 288, Height = 116 }, MaxHeight = 160 },
                strip
            }
        };
    }

    public override void Render(DrawingContext context)
    {
        SolidColorBrush Brush(string role) => new(theme[role]);
        void Box(string fill, double x, double y, double w, double h, double r = 4, string? border = null) =>
            context.DrawRectangle(Brush(fill), border == null ? null : new Pen(Brush(border)), new Rect(x, y, w, h), r, r);
        void Label(string text, double x, double y, string role, int size = 10, bool bold = false) =>
            context.DrawText(new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default, weight: bold ? FontWeight.Bold : FontWeight.Normal),
                size, Brush(role)), new Point(x, y));

        void Landscape(Rect area)
        {
            using var clip = context.PushClip(new RoundedRect(area, 4));
            using var scale = context.PushTransform(Matrix.CreateScale(area.Width / 600, area.Height / 300) *
                Matrix.CreateTranslation(area.X, area.Y));
            var colors = theme.Swatches.ToArray();
            var accent = theme["graphicAccent"];
            void Gradient(double y, double h, params GradientStop[] stops)
            {
                var brush = new LinearGradientBrush { StartPoint = RelativePoint.TopLeft,
                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative) };
                foreach (var stop in stops) brush.GradientStops.Add(stop);
                context.DrawRectangle(brush, null, new Rect(0, y, 600, h));
            }
            void Ridge(Color color, string path, double opacity = 1) =>
                context.DrawGeometry(new SolidColorBrush(color, opacity), null, Geometry.Parse(path));

            // A fixed mountain lake. Only the candidate's swatches and roles change.
            Gradient(0, 211, new(theme["alternateSurface"], 0), new(colors[3], .63), new(accent, 1));
            var random = new Random(1945);
            var stars = new SolidColorBrush(colors[0], .65);
            for (int i = 0; i < 43; ++i)
                context.DrawEllipse(stars, null, new Point(random.Next(600), random.Next(108)), 1.2, 1);
            double radius = OperatingSystem.IsWindows() ? 81 : 41;
            context.DrawEllipse(new SolidColorBrush(accent), null, new Point(410, 94), radius,
                radius * area.Width / (2 * area.Height));
            Ridge(colors[3], "M0 156L61 116 128 158 188 118 231 144 319 89 408 141 487 90 509 101 557 66 600 83V208H0Z");
            Ridge(colors[4], "M0 164L80 136 148 171 211 118 312 100 345 161 487 90 501 121 600 53V208H0Z", .54);
            Ridge(colors[4], "M0 178L45 133 73 141 115 102 137 119 213 56 238 81 259 87 292 120 307 113 458 191V208H0Z");
            Ridge(theme["primaryText"], "M82 132L115 102 137 119 213 56 238 81 259 87 292 120 249 106 221 81 214 100 205 94 190 116 157 116 134 131 118 113Z");
            Ridge(colors[1], "M0 130L92 160 128 151 198 176 220 168 325 205H0ZM600 106L562 99 487 147 464 142 302 206H600Z", .58);
            Gradient(203, 97, new(colors[3], 0), new(colors[4], 1));
            Ridge(colors[4], "M0 203H600L481 214 388 241 404 224 307 207 223 248 180 229 115 228 0 274Z", .55);
            var reflection = new SolidColorBrush(accent, .9);
            for (int i = 0; i < 24; ++i)
                context.DrawRectangle(reflection, null, new Rect(386 + random.Next(34), 205 + i * 3, random.Next(1, 51), 2));
            Ridge(colors[1], "M0 171L99 193 257 209 0 219ZM600 139L466 186 310 204 600 210ZM0 214L153 254 321 300H0ZM600 226L501 264 388 300H600Z");
            var trees = new StreamGeometry();
            using (var path = trees.Open())
            {
                foreach (int bank in new[] { 1, -1 })
                foreach (int y in new[] { 177, 234 })
                for (int x = 0; x < (y == 177 ? 210 : 154); x += 4)
                {
                    double left = bank == 1 ? x : 600 - x, bottom = y + x * (y == 177 ? .17 : .28);
                    double height = random.Next(18, 80) * (1 - x / 260d);
                    path.BeginFigure(new Point(left - height * .18, bottom), true);
                    path.LineTo(new Point(left, bottom - height));
                    path.LineTo(new Point(left + height * .18, bottom));
                    path.EndFigure(true);
                }
            }
            context.DrawGeometry(new SolidColorBrush(colors[1]), null, trees);
        }

        if (OperatingSystem.IsLinux())
        {
            Box("appBackground", .5, .5, 287, 115, 6);
            Label("Live preview", 9, 4, "primaryText", 12, true);
            Box("selectedBackground", 223, 5, 58, 16, 8);
            Label("Normal", 233, 6, "selectedForeground", 9, true);
            Box("surface", 6, 26, 276, 84, 5);
            Box("navigationBackground", 6, 26, 64, 84);
            Label("Gallery", 14, 31, "navigationText", 11, true);
            Label("Library", 14, 51, "navigationText", 9, true);
            Box("selectedBackground", 10, 66, 55, 17);
            Label("Albums", 14, 68, "selectedForeground", 9, true);
            Label("Favorites", 14, 88, "navigationText", 9, true);
            Label("Edit album", 75, 31, "primaryText", 11, true);
            Landscape(new Rect(75, 49, 103, 54));
            Label("Album name", 185, 49, "secondaryText", 9, true);
            Box("inputBackground", 185, 64, 90, 17);
            Label("Weekend away", 190, 66, "inputText", 9, true);
            Box("primaryAction", 229, 86, 46, 17);
            Label("Save", 239, 87, "onPrimaryAction", 10, true);
            return;
        }

        Box("appBackground", .5, .5, 287, 115, 6, "controlBorder");
        Box("navigationBackground", 1, 1, 72, 114, 5);
        Label("Gallery", 10, 8, "navigationText", 13, true);
        Label("Library", 10, 35, "navigationText");
        Box("selectedBackground", 6, 54, 61, 20);
        Label("Albums", 10, 57, "selectedForeground", 10, true);
        Label("Favorites", 10, 80, "navigationText");
        Label("Edit album", 81, 6, "primaryText", 12, true);
        Box("successBackground", 224, 5, 56, 16, 8);
        Label("✓  Synced", 230, 7, "successForeground", 9);
        Box("surface", 80, 27, 200, 82, 5, "decorativeBorder");
        Landscape(new Rect(85, 32, 90, 72));
        Label("Album name", 182, 35, "secondaryText", 10, true);
        Box("inputBackground", 182, 52, 92, 19, 3, "inputBorder");
        Label("Weekend away", 186, 55, "inputText");
        Box("secondaryAction", 182, 80, 46, 20, 3, "controlBorder");
        Label("Cancel", 188, 83, "onSecondaryAction");
        Box("primaryAction", 232, 80, 42, 20);
        Label("Save", 240, 83, "onPrimaryAction", 10, true);
    }
}
