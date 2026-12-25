using Avalonia.Controls;
using Avalonia.Interactivity;

namespace APImagen;

public partial class KeyWindow : Window
{
    private readonly LocalProfile profile;

    public KeyWindow() : this(LocalProfile.Current()) { }

    internal KeyWindow(LocalProfile profile)
    {
        this.profile = profile;
        InitializeComponent();
        bool removable = profile.HasSavedKey || profile.IsSessionKey;
        Forget.IsVisible = removable;
        Remember.IsVisible = LocalProfile.CanRemember;
        if (!LocalProfile.CanRemember)
            StorageNote.Text = "Your key stays in memory for this session. You can also set OPENAI_API_KEY before opening the app.";
        KeyStatus.Text = removable
            ? "Paste a replacement API key or remove the current one."
            : profile.HasEnvironmentKey ? "Using OPENAI_API_KEY. Paste a key here to override it."
            : "Paste your OpenAI API key";
        if (removable && profile.HasEnvironmentKey)
            KeyStatus.Text += " Removing it switches future edits to OPENAI_API_KEY.";
        Opened += (_, _) => Secret.Focus();
    }

    private void AcceptClick(object? sender, RoutedEventArgs e)
    {
        string key = Secret.Text?.Trim() ?? "";
        if (!ImageClient.IsValidKey(key))
        {
            Warn("Enter your API key without spaces or line breaks.");
            return;
        }
        Update(key, Remember.IsVisible && Remember.IsChecked == true);
    }

    private void ForgetClick(object? sender, RoutedEventArgs e) => Update(null, false);
    private void CancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void Update(string? key, bool remember)
    {
        try
        {
            profile.SetKey(key, remember);
            Secret.Text = "";
            Close(true);
        }
        catch (Exception) { Warn("Could not update the key. Check access to your user profile."); }
    }

    private async void OpenKeys(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (await Launcher.LaunchUriAsync(new Uri("https://platform.openai.com/api-keys"))) return;
        }
        catch (Exception) { }
        Warn("Open platform.openai.com/api-keys in your browser.");
    }

    private void Warn(string message)
    {
        Warning.Text = message;
        Warning.IsVisible = true;
    }
}
