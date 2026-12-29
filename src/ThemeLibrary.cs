// SPDX-FileCopyrightText: 2026 JramJAM
// SPDX-License-Identifier: LicenseRef-MIT-Plus-Commons-Clause-1.0
// Picker semantics and upgrade markers shared with JAM Theme Builder.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;

namespace APImagen;

internal sealed class JamTheme(JsonObject theme, bool bundled = false)
{
    internal static IReadOnlyList<string> Roles => ThemeFile.Roles;
    internal bool Bundled => bundled;
    internal string Key => "theme:" + Id;
    internal string Id { get; } = theme["id"]!.GetValue<string>();
    internal string? PairedThemeId { get; } = theme["pairedThemeId"]?.GetValue<string>();
    internal string Name { get; } = theme["name"]!.GetValue<string>();
    internal string Description { get; } = theme["description"]?.GetValue<string>() ?? "";
    internal bool Dark { get; } = theme["appearance"]!.GetValue<string>() == "dark";
    internal string Mode => Dark ? "Dark" : "Light";
    internal double ScrimOpacity { get; } = theme["scrimOpacity"]?.GetValue<double>() ?? .48;
    private readonly Dictionary<string, Color> colors = ThemeFile.Swatches.ToDictionary(
        key => key, key => Color.Parse(theme["swatches"]![key]!.GetValue<string>()));
    internal IEnumerable<Color> Swatches => colors.Values;
    internal Color this[string role] => colors[theme["roles"]![role]!.GetValue<string>()];
}

// Each open picker owns these previews. Only selecting a card changes the library.
internal sealed class PalettePreview(JamTheme current, JamTheme? alternate, int libraryIndex)
{
    private bool? appDark;
    private int LibraryIndex { get; } = libraryIndex;
    internal JamTheme Current => current;
    internal JamTheme? Alternate => alternate;
    internal bool ChangesName => alternate != null && current.Name != alternate.Name;
    internal string ToggleHelp => alternate == null ? "" :
        $"Preview {alternate.Name} ({alternate.Mode}). Select the card to apply it.";

    internal void Toggle()
    {
        if (alternate != null) (current, alternate) = (alternate, current);
    }

    // Repeated notifications in the same mode must leave a manual preview alone.
    internal bool FollowMode(bool dark)
    {
        if (appDark == dark) return false;
        appDark = dark;
        if (alternate == null || current.Dark == dark) return false;
        Toggle();
        return true;
    }

    internal bool HasOverride(bool dark) => appDark == dark && alternate != null && current.Dark != dark;

    // The System Default card has no preview. Equal names keep their library
    // order even after switching between partners with different names.
    internal static int Compare(PalettePreview? left, PalettePreview? right)
    {
        if (left == right) return 0;
        if (left == null) return -1;
        if (right == null) return 1;
        int byName = StringComparer.CurrentCultureIgnoreCase.Compare(left.Current.Name, right.Current.Name);
        return byName != 0 ? byName : left.LibraryIndex.CompareTo(right.LibraryIndex);
    }
}

internal sealed class ThemeLibrary
{
    internal static string DefaultPath => Path.Combine(AppContext.BaseDirectory,
        OperatingSystem.IsWindows() && Directory.Exists(Path.Combine(AppContext.BaseDirectory, "app")) ? "app" : "",
        "assets", "JAM Themes.json");
    private readonly LocalProfile profile;
    private readonly string preferencePath, collectionPath;
    private JsonObject document = new() { ["themes"] = new JsonArray() };
    private JsonArray Items => document["themes"]!.AsArray();
    private Dictionary<string, JsonNode?> bundled = new(StringComparer.OrdinalIgnoreCase);
    private byte[]? original;
    private Guid? revision;
    // This generation intentionally replaces all earlier palettes. Keep the
    // old files intact and never import from them on later launches.
    internal const string Generation = "themes-v1";
    private bool unavailable;
    private string? defaultsWarning, warning;
    internal IReadOnlyList<JamTheme> Themes { get; private set; } = [];
    internal string Selected { get; private set; } = "system";
    internal bool HasSavedSelection => revision.HasValue;
    internal JamTheme? Current => Themes.FirstOrDefault(t => t.Key == Selected);
    internal string? Warning => warning ?? defaultsWarning;
    internal string SelectionLabel => Current is { } active
        ? Partner(active) != null ? $"{active.Name} ({active.Mode})" : active.Name
        : Selected switch { "light" => "Light mode", "dark" => "Dark mode", _ => "System Default" };

    internal ThemeLibrary(string directory)
    {
        string palettes = Path.Combine(directory, Generation);
        profile = new LocalProfile(palettes, null);
        preferencePath = Path.Combine(palettes, "appearance.dat");
        collectionPath = Path.Combine(palettes, "color-themes.json");
        try
        {
            foreach (string folder in new[] { directory, palettes })
                if (Directory.Exists(folder) && File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException();
            string selection = "system";
            if (Path.Exists(collectionPath)) document = ThemeFile.Read(collectionPath, out original);
            if (Path.Exists(preferencePath))
            {
                var saved = ReadPreference(preferencePath);
                revision = saved.GetProperty("revision").GetGuid();
                selection = saved.GetProperty("selected").GetString() ?? throw new InvalidDataException();
            }
            else if (original == null && File.Exists(Path.Combine(directory, "appearance.dat")))
            {
                try
                {
                    var old = ReadPreference(Path.Combine(directory, "appearance.dat")).GetProperty("selected").GetString();
                    if (old is "light" or "dark") selection = old;
                }
                catch (Exception) { /* A damaged legacy file cannot block the new library. */ }
            }
            try { LoadDefaults(); }
            catch (Exception) { defaultsWarning = "Cannot load JAM Themes.json. Check the app's assets folder."; }
            // The new collection itself is the one-time migration marker.
            if (original == null && defaultsWarning == null && Save(document))
            {
                if (!revision.HasValue && selection is "light" or "dark") Select(selection);
            }
            else Refresh();
            if (BuiltIn(selection)) Selected = selection;
            else if (selection.StartsWith("theme:", StringComparison.Ordinal) && Find(selection[6..]) is { } selected)
                Selected = selected.Key;
            else warning = "The selected color theme is unavailable. Using System Default.";
        }
        catch (Exception)
        {
            unavailable = true;
            warning = "Could not read saved themes. The previous files are safe. Check your profile and restart.";
        }
    }

    private static JsonElement ReadPreference(string preferencePath)
    {
        ThemeFile.CheckFile(preferencePath);
        if (new FileInfo(preferencePath).Length > ThemeFile.MaxBytes + 65536) throw new InvalidDataException();
        return LocalProfile.Read<JsonElement>(preferencePath);
    }

    private static bool BuiltIn(string id) => id is "system" or "dark" or "light";
    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private JamTheme? Find(string id) => Themes.FirstOrDefault(t => Same(t.Id, id));

    internal JamTheme? Partner(JamTheme theme)
    {
        if (theme.PairedThemeId is string id && Find(id) is { } other &&
            Same(other.PairedThemeId, theme.Id) && other.Dark != theme.Dark) return other;
        return null;
    }

    private void Refresh() => Themes = Items.Select(item => new JamTheme(item!.AsObject(),
        JsonNode.DeepEquals(item, bundled.GetValueOrDefault(item["id"]!.ToString())))).ToArray();

    // The original boolean marker covered these eight pairs. Match either
    // variant by the light ID, even when names or library order have changed.
    private static readonly HashSet<string> OriginalPairs = new(StringComparer.OrdinalIgnoreCase)
    {
        "421d13b7-38d0-4e08-b97b-f294af775769", // Strawberry
        "a7e0b427-a8d4-4789-b13d-6c8d03b95538", // Apple
        "a78d259f-5bd6-4ca9-82b3-183eef0a9a59", // Orange
        "50b3d83d-70a6-4294-8146-8dc857085077", // Pineapple
        "1b20d85d-8dc3-43f0-b81d-f991de8fb5fa", // Chocolate
        "cccd55e3-ff66-431a-b4fc-3b2db445fba2", // Vanilla
        "7da8a904-a1a1-4498-a356-f21a5690cf60", // Grape
        "1b429d03-6650-4ae0-bd10-5139b67e1ce8"  // Sky
    };

    private void LoadDefaults()
    {
        var defaults = ThemeFile.Read(DefaultPath, out var bytes);
        // Only exact shipped records can supply public labels to the browser.
        if (Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)) !=
            "df238752347d2ee49eba945cb3367971075f4983d7bc2478371c96f78cb1cc0f") throw new InvalidDataException();
        bundled = defaults["themes"]!.AsArray()
            .ToDictionary(t => t!["id"]!.ToString(), StringComparer.OrdinalIgnoreCase);
        var installed = document["themes"]!.AsArray();
        var ids = installed.Select(t => t!["id"]!.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (document["jamDefaultThemes"] is JsonArray previous)
        {
            foreach (var id in previous.OfType<JsonValue>())
                if (id.TryGetValue<string>(out var value)) seen.Add(value);
        }
        else if (document.ContainsKey("jamDefaultThemes"))
        {
            // Preserve a cleared library, removed originals and partial pairs.
            bool cleared = !ids.Overlaps(bundled.Keys);
            foreach (var (id, theme) in bundled)
            {
                string partner = theme!["pairedThemeId"]?.ToString() ?? "";
                if (cleared || OriginalPairs.Contains(id) || OriginalPairs.Contains(partner) || ids.Contains(partner))
                    seen.Add(id);
            }
        }

        // Remember every offered ID, even when removed later. After initial
        // setup, new defaults are recorded on the next library edit.
        foreach (var (id, theme) in bundled)
            if (seen.Add(id) && !ids.Contains(id)) installed.Add(theme!.DeepClone());
        document["jamDefaultThemes"] = new JsonArray(seen.Order(StringComparer.OrdinalIgnoreCase)
            .Select(id => JsonValue.Create(id)).ToArray());

        if (document.ContainsKey("jamThemeNames")) return;
        bool migrateLinks = !document.ContainsKey("jamThemeLinks");
        foreach (var theme in installed)
        {
            if (bundled.GetValueOrDefault(theme!["id"]!.ToString()) is not JsonNode original) continue;
            if (migrateLinks && theme["pairedThemeId"] == null && original["pairedThemeId"]?.ToString() is string partner)
                theme["pairedThemeId"] = partner;
            var name = original["name"]!.ToString();
            if (theme["name"]!.ToString() == $"{name} {(original["appearance"]!.ToString() == "dark" ? "Dark" : "Light")}")
                theme["name"] = name;
        }
        document["jamThemeLinks"] = true;
        document["jamThemeNames"] = true;
    }

    internal IReadOnlyList<PalettePreview> CreatePreviews(bool dark, IEnumerable<PalettePreview?>? previous = null)
    {
        // Keep manual previews when adding or removing unrelated themes in this picker.
        var overrides = previous?.OfType<PalettePreview>().Where(p => p.HasOverride(dark))
            .Select(p => p.Current.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cards = new List<PalettePreview>();
        foreach (var (first, partner) in Groups())
        {
            var card = new PalettePreview(Themes[first], partner is int i ? Themes[i] : null, first);
            card.FollowMode(dark);
            if (card.Alternate != null && overrides?.Contains(card.Alternate.Id) == true) card.Toggle();
            cards.Add(card);
        }
        cards.Sort(PalettePreview.Compare);
        return cards;
    }

    // A one-way, absent or same-mode partner never hides an entry.
    private IEnumerable<(int First, int? Partner)> Groups()
    {
        var themes = Items;
        var indices = themes.Index().ToDictionary(entry => entry.Item!["id"]!.ToString(),
            entry => entry.Index, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < themes.Count; i++)
        {
            var theme = themes[i]!;
            if (theme["pairedThemeId"]?.ToString() is string target &&
                indices.TryGetValue(target, out int other) &&
                Same(themes[other]!["pairedThemeId"]?.ToString(), theme["id"]!.ToString()) &&
                Themes[other].Dark != Themes[i].Dark)
            {
                if (i < other) yield return (i, other);
            }
            else yield return (i, null);
        }
    }

    private const string ImportError = "Choose a valid JAM theme or collection in a local JSON file up to 16 MiB.";

    private static JsonArray ReadImport(string path)
    {
        if (!Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        return ThemeFile.Read(path, out _, allowSingle: true)["themes"]!.AsArray();
    }

    internal string Import(string path)
    {
        try { return Add(ReadImport(path)); }
        catch (Exception) { return ImportError; }
    }

    internal async Task<string> ImportAsync(string path)
    {
        try { return Add(await Task.Run(() => ReadImport(path))); }
        catch (Exception) { return ImportError; }
    }

    private string Add(JsonArray incoming)
    {
        if (unavailable) return Warning!;
        if (incoming.Count == 0) return "This collection has no themes.";
        var next = document.DeepClone().AsObject();
        var items = next["themes"]!.AsArray();
        var known = Themes.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in incoming)
            if (known.Add(item!["id"]!.GetValue<string>())) items.Add(item.DeepClone());
        int added = items.Count - Themes.Count;
        int skipped = incoming.Count - added;
        if (added == 0) return $"Skipped {skipped}. All theme IDs are already in your library.";
        if (!Save(next)) return Warning!;
        return (added == 1 ? "Added 1 theme." : $"Added {added} themes.") +
            (skipped == 0 ? "" : $" Skipped {skipped} existing {(skipped == 1 ? "ID" : "IDs")}.");
    }

    private bool Save(JsonObject next)
    {
        try
        {
            if (!PreferenceUnchanged()) return false;
            var directory = profile.ProfileDirectory;
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
            else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
            original = ThemeFile.Save(collectionPath, next, original);
            document = next;
            Refresh();
            warning = null;
            return true;
        }
        catch (Exception)
        {
            warning = "Could not save the library. Check permissions or restart if another window changed it.";
            return false;
        }
    }

    private bool PreferenceUnchanged()
    {
        if (unavailable) return false;
        if (Path.Exists(preferencePath) == revision.HasValue &&
            (!revision.HasValue || ReadPreference(preferencePath).GetProperty("revision").GetGuid() == revision)) return true;
        warning = "Saved themes changed in another window. Restart before changing themes.";
        return false;
    }

    internal bool Select(string key)
    {
        if (!BuiltIn(key))
        {
            var theme = Find(key.StartsWith("theme:", StringComparison.Ordinal) ? key[6..] : key);
            if (theme == null) return false;
            key = theme.Key;
        }
        try
        {
            if (!PreferenceUnchanged()) return false;
            var next = Guid.NewGuid();
            profile.Write(preferencePath, new { revision = next, selected = key });
            revision = next;
            Selected = key;
            warning = null;
            return true;
        }
        catch (Exception)
        {
            Selected = key;
            warning = "Could not remember the appearance. It applies only to this session.";
            return true;
        }
    }

    internal string Remove(string id)
    {
        if (unavailable) return Warning!;
        if (Find(id) is not { } match) return "Choose a theme in your library.";
        bool active = match == Current;
        var next = document.DeepClone().AsObject();
        next["themes"]!.AsArray().RemoveAt(Themes.TakeWhile(t => t != match).Count());
        if (!Save(next)) return Warning!;
        if (!active) return "Theme removed.";
        Selected = "system";
        Select("system");
        return Warning ?? "Theme removed. System Default selected.";
    }

    private static bool CanUseName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 250 ||
            name.Any(c => c < ' ' || "<>:\"/\\|?*".Contains(c))) return false;
        if (!OperatingSystem.IsWindows() && Encoding.UTF8.GetByteCount(name) > 250) return false;

        // Windows also reserves device names followed by an extension.
        string stem = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") return false;
        return !(stem.Length == 4 && (stem[..3] is "COM" or "LPT") && "123456789¹²³".Contains(stem[3]));
    }

    internal static string FileName(string name) => CanUseName(name) ? name + ".json" : "theme.json";

    internal string ExportSeparate(string directory, string id)
    {
        if (Find(id) is not { } first || Partner(first) is not { } second)
            return "Choose a linked light and dark theme.";
        string Stem(JamTheme t) => Same(first.Name, second.Name) ? $"{t.Name} {t.Mode}" : t.Name;
        if (!CanUseName(Stem(first)) || !CanUseName(Stem(second))) return "Export the themes individually to choose file names.";
        var targets = new[] { first, second }.Select(t => Path.Combine(directory, FileName(Stem(t)))).ToArray();
        if (targets.Any(Path.Exists)) return "A file already exists. Choose a different folder.";
        string result = Export(targets[0], first.Id, false);
        if (result != Exported) return result;
        return Export(targets[1], second.Id, false) == Exported ? "Exported both themes." :
            "Only the first theme was exported. Check the folder and export the other theme separately.";
    }

    private const string Exported = "Exported successfully.";

    internal string Export(string path, string? id = null, bool includePartner = true)
    {
        if (unavailable) return Warning!;
        try
        {
            if (!Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFullPath(path).Equals(Path.GetFullPath(collectionPath),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return "Choose a new JSON file outside the library.";
            var copy = document.DeepClone().AsObject();
            foreach (string marker in new[] { "jamDefaultThemes", "jamThemeNames", "jamThemeLinks" })
                copy.Remove(marker);
            if (id != null)
            {
                if (Find(id) is not { } match) return "Choose a theme in your library.";
                var partner = includePartner ? Partner(match) : null;
                JsonNode Record(JamTheme t) => Items.First(item => Same(item!["id"]!.ToString(), t.Id))!.DeepClone();
                copy["themes"] = partner == null ? new JsonArray(Record(match)) :
                    match.Dark ? new JsonArray(Record(partner), Record(match)) : new JsonArray(Record(match), Record(partner));
            }
            ThemeFile.Save(path, copy, null);
            return Exported;
        }
        catch (Exception) { return "Could not export. Choose a new file in a writable folder."; }
    }
}
