using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia.Media;

namespace APImagen;

// Read only display data from JAM Theme Builder JSON. File names, descriptions,
// paths, treatments and unrecognized metadata don't belong in the local profile.
internal sealed class JamTheme
{
    internal static readonly string[] Roles = (
        "appBackground navigationBackground surface alternateSurface elevatedSurface " +
        "primaryText secondaryText navigationText disabledText decorativeBorder controlBorder " +
        "selectedBorder focusIndicator navigationFocus primaryAction onPrimaryAction " +
        "primaryHover onPrimaryHover primaryPressed onPrimaryPressed secondaryAction " +
        "onSecondaryAction inputBackground inputText placeholder inputBorder selectedBackground " +
        "selectedForeground linkText linkHover modalScrim graphicAccent successBackground " +
        "successForeground warningBackground warningForeground errorBackground errorForeground " +
        "informationBackground informationForeground").Split(' ');

    public string Id { get; }
    public string Name { get; }
    public bool Dark { get; }
    private readonly Dictionary<string, Color> colors = [];
    private readonly Dictionary<string, string> mappings = [];
    public IEnumerable<Color> Swatches => colors.Values;
    public Color this[string role] => colors[mappings[role]];

    internal JamTheme(JsonElement item)
    {
        if (item.GetProperty("schemaVersion").GetInt32() != 2) throw new InvalidDataException();
        Id = Label(item, "id");
        Name = Label(item, "name");
        Dark = item.GetProperty("appearance").GetString() switch
        {
            "dark" => true, "light" => false, _ => throw new InvalidDataException()
        };
        var swatches = item.GetProperty("swatches");
        for (int i = 1; i <= 5; i++)
        {
            string key = "s" + i;
            var hex = swatches.GetProperty(key).GetString();
            if (hex is not { Length: 7 } || hex[0] != '#' || !hex.Skip(1).All(char.IsAsciiHexDigit))
                throw new InvalidDataException();
            colors.Add(key, Color.Parse(hex));
        }
        var roles = item.GetProperty("roles");
        foreach (var role in Roles)
        {
            var source = roles.GetProperty(role).GetString();
            if (source == null || !colors.ContainsKey(source)) throw new InvalidDataException();
            mappings.Add(role, source);
        }
    }

    private static string Label(JsonElement item, string key)
    {
        string? value = item.GetProperty(key).GetString();
        if (string.IsNullOrWhiteSpace(value) || value.Length > 160 || value.Trim() != value ||
            value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is
                UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            throw new InvalidDataException();
        return value;
    }

    internal object DisplayData() => new
    {
        schemaVersion = 2, id = Id, name = Name, appearance = Dark ? "dark" : "light",
        swatches = colors.ToDictionary(p => p.Key, p => $"#{p.Value.R:X2}{p.Value.G:X2}{p.Value.B:X2}"),
        roles = mappings
    };
}

// Theme changes never read or rewrite the editor preferences or credential.
internal sealed class ThemeLibrary
{
    private const int MaxBytes = 2 * 1024 * 1024;
    private const int MaxCount = 256;
    private readonly string path;
    private readonly LocalProfile profile;
    private Guid? revision;
    private bool unreadable;
    public IReadOnlyList<JamTheme> Themes { get; private set; } = [];
    public string Selected { get; private set; } = "system";
    public bool HasSavedSelection => revision.HasValue;
    public JamTheme? Current => Themes.FirstOrDefault(t => t.Id == Selected);
    public string? Warning { get; private set; }

    public ThemeLibrary(string directory)
    {
        path = Path.Combine(directory, "appearance.dat");
        profile = new LocalProfile(directory, null);
        if (!File.Exists(path)) return;
        try
        {
            var root = ReadSaved();
            var entries = Parse(root);
            var selected = root.GetProperty("selected").GetString();
            revision = root.GetProperty("revision").GetGuid();
            Themes = entries;
            if (selected is "light" or "dark" or "system" || entries.Any(t => t.Id == selected))
                Selected = selected!;
        }
        catch (Exception)
        {
            unreadable = true;
            Warning = "Could not read saved themes. The previous file is safe. Check your profile and restart.";
        }
    }

    private JsonElement ReadSaved()
    {
        // Leave room for the Windows protection envelope.
        if (new FileInfo(path).Length > MaxBytes + 65536 || !ImageFiles.IsRegularFile(path) ||
            File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
        return LocalProfile.Read<JsonElement>(path);
    }

    private static List<JamTheme> Parse(JsonElement root)
    {
        if (root.GetProperty("schemaVersion").GetInt32() != 2) throw new InvalidDataException();
        if (!root.TryGetProperty("themes", out var items))
            items = JsonSerializer.SerializeToElement(new[] { root });
        if (items.GetArrayLength() > MaxCount) throw new InvalidDataException();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "system", "dark", "light" };
        var themes = new List<JamTheme>();
        foreach (var item in items.EnumerateArray())
        {
            var theme = new JamTheme(item);
            if (!ids.Add(theme.Id)) throw new InvalidDataException();
            themes.Add(theme);
        }
        return themes;
    }

    public string Import(string file)
    {
        List<JamTheme> incoming;
        try
        {
            if (!Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                !ImageFiles.IsRegularFile(file) || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                return "Choose a local JSON file.";
            using var input = File.OpenRead(file);
            if (input.Length > MaxBytes) return "Choose a JSON file no larger than 2 MiB.";
            var data = new byte[input.Length];
            input.ReadExactly(data);
            int offset = data.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0;
            using var document = JsonDocument.Parse(data.AsMemory(offset),
                new JsonDocumentOptions { AllowDuplicateProperties = false });
            incoming = Parse(document.RootElement);
        }
        catch (Exception)
        {
            return "Choose a readable JAM version 2 theme or collection. Check the IDs, colors and roles.";
        }
        if (incoming.Count == 0) return "This collection is empty.";
        var ids = Themes.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = incoming.Where(t => !ids.Contains(t.Id)).ToArray();
        if (added.Length == 0) return "All these themes are already in your library.";
        if (Themes.Count + added.Length > MaxCount) return "You can keep up to 256 themes.";
        if (!Save([.. Themes, .. added], Selected)) return Warning!;
        int skipped = incoming.Count - added.Length;
        return $"Added {added.Length} theme{(added.Length == 1 ? "" : "s")}." +
            (skipped == 0 ? "" : $" Skipped {skipped} already in your library.");
    }

    public bool Remove(string id) => Themes.Any(t => t.Id == id) &&
        Save(Themes.Where(t => t.Id != id).ToList(), id == Selected ? "system" : Selected);

    public bool Select(string id) => (id is "system" or "light" or "dark" || Themes.Any(t => t.Id == id)) &&
        Save(Themes, id);

    private bool Save(IReadOnlyList<JamTheme> entries, string selected)
    {
        if (unreadable) return false;
        try
        {
            Guid next = Guid.NewGuid();
            var data = JsonSerializer.SerializeToElement(new
            {
                schemaVersion = 2, revision = next, selected, themes = entries.Select(t => t.DisplayData())
            });
            if (Encoding.UTF8.GetByteCount(data.GetRawText()) > MaxBytes)
            {
                Warning = "The theme library would exceed 2 MiB. Choose a smaller collection.";
                return false;
            }
            if (File.Exists(path) != revision.HasValue ||
                (revision.HasValue && ReadSaved().GetProperty("revision").GetGuid() != revision))
            {
                Warning = "Saved themes changed in another window. Restart before changing themes.";
                return false;
            }
            profile.Write(path, data);
            revision = next;
            Themes = entries;
            Selected = selected;
            Warning = null;
            return true;
        }
        catch (Exception)
        {
            Warning = "Could not save the theme change. Check your profile permissions and try again.";
            return false;
        }
    }
}
