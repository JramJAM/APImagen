using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace APImagen;

internal sealed record Preferences(string Prompt, EditOptions Options, string Folder)
{
    // Record formatting must not disclose the prompt or even part of the destination.
    public override string ToString() => "Preferences (private)";

    public static Preferences Default
    {
        get
        {
            string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures,
                Environment.SpecialFolderOption.DoNotVerify);
            if (!IsValidFolder(pictures))
                pictures = Path.Combine(Home, "Pictures");
            return new("", EditOptions.Default, Path.Combine(pictures, "JAM APImagen"));
        }
    }

    internal static string Home
    {
        get
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolderOption.DoNotVerify);
            return IsValidFolder(home) ? home : throw new DirectoryNotFoundException("Cannot locate the user profile.");
        }
    }

    internal static bool IsValidFolder(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
        path.IndexOfAny(Path.GetInvalidPathChars()) < 0;
}

// Keep the optional key independent so saving preferences can never persist a session key.
internal sealed class LocalProfile(string directory, string? environmentKey, string? defaultFolder = null)
{
    private sealed record LinuxPreferences(EditOptions Options, string Folder)
    {
        public override string ToString() => "LinuxPreferences (private)";
    }

    // Captures and offline tests supply their own folder before opening the editor.
    public Preferences Defaults => defaultFolder == null ? Preferences.Default : new("", EditOptions.Default, defaultFolder);
    internal string ProfileDirectory => directory;
    public static bool CanRemember => OperatingSystem.IsWindows();

    public static LocalProfile Current()
    {
        string? root = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify)
            : Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!Preferences.IsValidFolder(root)) root = Path.Combine(Preferences.Home, ".config");
        return new(Path.Combine(root!, "JAM APImagen"), Environment.GetEnvironmentVariable("OPENAI_API_KEY")?.Trim());
    }

    private string SettingsPath => Path.Combine(directory, "preferences.dat");
    private string KeyPath => Path.Combine(directory, "credential.dat");
    public bool HasSavedKey => CanRemember && File.Exists(KeyPath);
    public bool HasEnvironmentKey => ImageClient.IsValidKey(environmentKey);
    public string? Key { get; private set; }
    public bool IsSessionKey { get; private set; }
    public bool RecoveredSettings { get; private set; }

    public Preferences ReadPreferences()
    {
        RecoveredSettings = false;
        if (!File.Exists(SettingsPath)) return Defaults;
        Preferences settings;
        if (OperatingSystem.IsWindows()) settings = Read<Preferences>(SettingsPath);
        else
        {
            var saved = Read<LinuxPreferences>(SettingsPath);
            settings = new("", saved.Options, saved.Folder);
        }
        var restored = new Preferences(settings.Prompt ?? "", EditOptions.Restore(settings.Options),
            Preferences.IsValidFolder(settings.Folder) ? settings.Folder : Defaults.Folder);
        RecoveredSettings = restored != settings;
        return restored;
    }

    public void SavePreferences(Preferences settings)
    {
        if (!Preferences.IsValidFolder(settings.Folder)) throw new InvalidDataException("Invalid output folder.");
        if (OperatingSystem.IsWindows()) Write(SettingsPath, settings);
        else Write(SettingsPath, new LinuxPreferences(settings.Options, settings.Folder));
    }

    public void LoadKey()
    {
        IsSessionKey = false;
        Key = HasSavedKey ? Read<string>(KeyPath) : HasEnvironmentKey ? environmentKey : null;
        if (Key != null && !ImageClient.IsValidKey(Key))
        {
            Key = null;
            throw new InvalidDataException();
        }
    }

    public void SetKey(string? key, bool remember)
    {
        if (key != null && !ImageClient.IsValidKey(key)) throw new ArgumentException("Invalid API key.");
        remember &= CanRemember;
        if (remember && key != null) Write(KeyPath, key);
        else if (HasSavedKey) File.Delete(KeyPath);
        IsSessionKey = key != null && !remember;
        Key = key ?? (HasEnvironmentKey ? environmentKey : null);
    }

    internal static T Read<T>(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        if (OperatingSystem.IsWindows())
            data = ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<T>(data) ?? throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    internal void Write<T>(string path, T value)
    {
        const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, owner | UnixFileMode.UserExecute);
        string temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(value);
        try
        {
            if (OperatingSystem.IsWindows())
                File.WriteAllBytes(temporary, ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser));
            else
            {
                using var file = new FileStream(temporary, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                    UnixCreateMode = owner
                });
                file.Write(data);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
            File.Delete(temporary);
        }
    }
}
