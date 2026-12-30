// SPDX-FileCopyrightText: 2026 JramJAM
// SPDX-License-Identifier: LicenseRef-MIT-Plus-Commons-Clause-1.0
// Independent installed and personal collections with JAM Theme Builder previews.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;

namespace APImagen;

internal sealed class JamTheme(JsonObject theme, bool bundled = false)
{
    internal static IReadOnlyList<string> Roles => ThemeFile.Roles;
    internal bool Bundled => bundled;
    internal JsonObject Record => theme;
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
    // Only the single-file Windows launcher sits one level above app/.
    // Linux binaries and development builds sit beside assets/.
#pragma warning disable IL3000 // A bundled assembly deliberately has no Location.
    internal static string DefaultPath => Path.Combine(AppContext.BaseDirectory,
        OperatingSystem.IsWindows() && typeof(ThemeLibrary).Assembly.Location.Length == 0 ? "app" : "",
        "assets", "JAM Themes.json");
#pragma warning restore IL3000

    private sealed class Collection(string path)
    {
        internal readonly string FilePath = path;
        internal JsonObject Document = new() { ["themes"] = new JsonArray() };
        internal JsonArray Items => Document["themes"]!.AsArray();
        internal byte[]? Bytes;
        internal bool Failed;
        internal string? Error => Failed
            ? $"Cannot read {Path.GetFileName(FilePath)}. Repair the file and reopen Color themes." : null;

        internal static Collection Load(string path)
        {
            var source = new Collection(path);
            try
            {
                CheckDirectory(path);
                File.GetAttributes(path);
                source.Document = ThemeFile.Read(path, out source.Bytes);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception) { source.Failed = true; }
            return source;
        }

        internal bool Matches(Collection other) => Failed == other.Failed &&
            (Bytes == null ? other.Bytes == null : other.Bytes != null && Bytes.AsSpan().SequenceEqual(other.Bytes));

        internal void CheckCurrent()
        {
            if (!Matches(Load(FilePath))) throw new IOException();
        }
    }

    private readonly LocalProfile profile;
    private readonly string preferencePath, defaultsPath, personalPath;
    private Collection defaults = null!, personal = null!;
    private Guid? revision;
    internal const string Generation = "themes-v2";
    private bool preferenceError;
    private string? warning;
    internal IReadOnlyList<JamTheme> Themes { get; private set; } = [];
    internal string Selected { get; private set; } = "system";
    internal bool HasSavedSelection => revision.HasValue || Selected != "system";
    internal JamTheme? Current => Themes.FirstOrDefault(t => t.Key == Selected);
    internal string? Warning
    {
        get
        {
            string message = string.Join(" ", new[] { personal.Error, defaults.Error, warning }.OfType<string>());
            return message.Length == 0 ? null : message;
        }
    }
    internal string SelectionLabel => Current is { } active
        ? Partner(active) != null ? $"{active.Name} ({active.Mode})" : active.Name
        : Selected switch { "light" => "Light mode", "dark" => "Dark mode", _ => "System Default" };

    // This digest authorizes sending public labels only. It never gates loading,
    // previewing, editing or exporting a replacement catalog.
    internal bool PublicDefaultLabels { get; private set; }

    internal ThemeLibrary(string directory, string? defaultPath = null)
    {
        defaultsPath = defaultPath ?? DefaultPath;
        personalPath = Path.Combine(directory, "User Themes.json");
        profile = new LocalProfile(Path.Combine(directory, Generation), null);
        preferencePath = Path.Combine(profile.ProfileDirectory, "appearance.dat");
        Reload();
    }

    private static void CheckDirectory(string file)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(file))!;
        if (Directory.Exists(directory) && File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException();
    }

    // Keep an unchanged list's identity for browser revisions and open previews.
    internal bool Reload()
    {
        var installed = Collection.Load(defaultsPath);
        var user = Collection.Load(personalPath);
        bool changed = defaults == null || !defaults.Matches(installed) || !personal.Matches(user);
        string? oldWarning = defaults == null ? null : Warning;
        string before = Selected;
        if (changed)
        {
            defaults = installed;
            personal = user;
            Refresh();
        }
        warning = null;
        revision = null;
        preferenceError = false;
        string selection = "system";
        try
        {
            CheckDirectory(personalPath);
            CheckDirectory(preferencePath);
            if (Path.Exists(preferencePath))
            {
                var saved = ReadPreference(preferencePath);
                revision = saved.GetProperty("revision").GetGuid();
                selection = saved.GetProperty("selected").GetString() ?? throw new InvalidDataException();
            }
            else
            {
                // Carry forward only the built-in mode. Never open any previous library.
                string prior = Path.Combine(Path.GetDirectoryName(personalPath)!, "themes-v1", "appearance.dat");
                if (File.Exists(prior))
                {
                    try
                    {
                        CheckDirectory(prior);
                        var mode = ReadPreference(prior).GetProperty("selected").GetString();
                        if (mode is "light" or "dark") selection = mode;
                    }
                    catch (Exception) { }
                }
            }
        }
        catch (Exception)
        {
            preferenceError = true;
            warning = "Cannot read the saved appearance. Check your settings and reopen Color themes.";
        }
        Selected = "system";
        if (BuiltIn(selection)) Selected = selection;
        else if (selection.StartsWith("theme:", StringComparison.Ordinal) && Find(selection[6..]) is { } active)
            Selected = active.Key;
        else
        {
            // A temporarily unreadable collection may still contain the choice.
            // A valid replacement without it retires that choice permanently.
            if (!installed.Failed && !user.Failed) Select("system");
            warning = "The selected color theme is unavailable. Using System Default.";
        }
        return changed || Selected != before || oldWarning != Warning;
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

    private void Refresh()
    {
        PublicDefaultLabels = defaults.Bytes != null && !defaults.Failed &&
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(defaults.Bytes)) ==
                "df238752347d2ee49eba945cb3367971075f4983d7bc2478371c96f78cb1cc0f";
        var visible = new Dictionary<string, JamTheme>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in new[] { defaults, personal })
            foreach (var item in source.Items)
            {
                var theme = new JamTheme(item!.AsObject(), source == defaults);
                visible[theme.Id] = theme;
            }
        Themes = visible.Values.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        if (Current == null && Selected.StartsWith("theme:", StringComparison.Ordinal))
            Selected = Find(Selected[6..])?.Key ?? "system";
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
        var themes = Themes;
        var indices = themes.Index().ToDictionary(entry => entry.Item.Id,
            entry => entry.Index, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < themes.Count; i++)
        {
            var theme = themes[i];
            if (theme.PairedThemeId is string target &&
                indices.TryGetValue(target, out int other) &&
                Same(themes[other].PairedThemeId, theme.Id) &&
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
        if (personal.Failed) return personal.Error!;
        if (incoming.Count == 0) return "This collection has no themes.";
        var next = personal.Document.DeepClone().AsObject();
        var items = next["themes"]!.AsArray();
        var known = Themes.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var item in incoming)
        {
            string id = item!["id"]!.GetValue<string>();
            if (known.TryGetValue(id, out var existing) &&
                (!existing.Bundled || JsonNode.DeepEquals(existing.Record, item))) continue;
            items.Add(item.DeepClone());
        }
        int added = items.Count - personal.Items.Count;
        int skipped = incoming.Count - added;
        if (added == 0) return $"Skipped {skipped}. All themes are already in your library.";
        if (!Save(personal, next)) return Warning!;
        return (added == 1 ? "Added 1 theme." : $"Added {added} themes.") +
            (skipped == 0 ? "" : $" Skipped {skipped} existing {(skipped == 1 ? "ID" : "IDs")}.");
    }

    // Serialize the recheck and atomic rename across app processes. No lock
    // file or shadow collection remains in either directory.
    private sealed class WriteGuard : IDisposable
    {
        private readonly Mutex mutex = new(false, "JAM.APImagen.ThemeWriter");
        internal WriteGuard()
        {
            try { if (mutex.WaitOne(0)) return; }
            catch (AbandonedMutexException) { return; }
            mutex.Dispose();
            throw new IOException();
        }
        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }

    private bool Save(Collection owner, JsonObject next)
    {
        if (owner.Failed) return false;
        try
        {
            using var guard = new WriteGuard();
            // Only an installed removal can be redirected by a new override.
            // Personal writes remain independent of changes to the catalog.
            if (owner == defaults) personal.CheckCurrent();
            CheckDirectory(owner.FilePath);
            if (owner == personal && owner.Bytes == null)
            {
                var directory = Path.GetDirectoryName(personalPath)!;
                if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
                else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            owner.Bytes = ThemeFile.Save(owner.FilePath, next, owner.Bytes, installed: owner == defaults);
            owner.Document = next;
            Refresh();
            warning = null;
            return true;
        }
        catch (Exception)
        {
            warning = $"Could not save {Path.GetFileName(owner.FilePath)}. Check permissions and reopen Color themes.";
            return false;
        }
    }

    private bool PreferenceUnchanged()
    {
        if (preferenceError) return false;
        CheckDirectory(personalPath);
        CheckDirectory(preferencePath);
        if (Path.Exists(preferencePath) == revision.HasValue &&
            (!revision.HasValue || ReadPreference(preferencePath).GetProperty("revision").GetGuid() == revision)) return true;
        warning = "Saved themes changed in another window. Reopen Color themes.";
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
            using var guard = new WriteGuard();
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
        if (Find(id) is not { } match) return "Choose a theme in your library.";
        bool active = match == Current;
        var owner = match.Bundled ? defaults : personal;
        var next = owner.Document.DeepClone().AsObject();
        next["themes"]!.AsArray().RemoveAt(owner.Items.IndexOf(match.Record));
        if (!Save(owner, next)) return Warning!;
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
        if (targets.Any(IsLibrary)) return "Choose a folder outside the library.";
        if (targets.Any(Path.Exists)) return "A file already exists. Choose a different folder.";
        string result = Export(targets[0], first.Id, false);
        if (result != Exported) return result;
        return Export(targets[1], second.Id, false) == Exported ? "Exported both themes." :
            "Only the first theme was exported. Check the folder and export the other theme separately.";
    }

    private const string Exported = "Exported successfully.";

    private bool IsLibrary(string path)
    {
        string full = Path.GetFullPath(path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return full.Equals(Path.GetFullPath(defaultsPath), comparison) ||
            full.Equals(Path.GetFullPath(personalPath), comparison);
    }

    internal string Export(string path, string? id = null, bool includePartner = true)
    {
        try
        {
            if (!Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase) || IsLibrary(path))
                return "Choose a new JSON file outside the library.";
            IReadOnlyList<JamTheme> records = Themes;
            if (id != null)
            {
                if (Find(id) is not { } match) return "Choose a theme in your library.";
                var partner = includePartner ? Partner(match) : null;
                records = partner == null ? [match] : match.Dark ? [partner, match] : [match, partner];
            }
            var copy = new JsonObject();
            foreach (var source in new[] { defaults, personal })
                if (id == null || records.Any(t => t.Bundled == (source == defaults)))
                    foreach (var (key, value) in source.Document)
                        if (key != "themes") copy[key] = value?.DeepClone();
            copy["themes"] = new JsonArray(records.Select(t => t.Record.DeepClone()).ToArray());
            ThemeFile.Save(path, copy, null);
            return Exported;
        }
        catch (Exception) { return "Could not export. Choose a new file in a writable folder."; }
    }
}
