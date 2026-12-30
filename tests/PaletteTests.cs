using System.Text.Json;
using System.Text.Json.Nodes;

namespace APImagen;

internal static partial class Program
{
    private static JsonObject PaletteSample(string id, string name, bool dark = false) =>
        JsonSerializer.SerializeToNode(SampleTheme(id, name, dark,
            "#ffffff", "#aaaaaa", "#cccccc", "#999999", "#000000"))!.AsObject();

    private static JsonObject ReadPalette(string path)
    {
        var raw = JsonNode.Parse(File.ReadAllBytes(path), documentOptions:
            new JsonDocumentOptions { AllowDuplicateProperties = false })!.AsObject();
        ThemeFile.Validate(raw);
        Check(raw["Source"]!.ToString() == "https://github.com/JramJAM" &&
            !raw.ContainsKey("schemaVersion") && !raw.ContainsKey("jamDefaultThemes") &&
            !raw.ContainsKey("jamThemeNames") && !raw.ContainsKey("jamThemeLinks") &&
            HasNoDestination(raw.ToJsonString()), "One attribution, no migration markers or private settings");
        return raw;
    }

    private static void TestPaletteLibrary(string root)
    {
        // All edits, including deleting installed defaults, use disposable files.
        string jam = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "assets")).FullName, "JAM Themes.json");
        File.WriteAllBytes(jam, File.ReadAllBytes(ThemeLibrary.DefaultPath));
        var library = new ThemeLibrary(Path.Combine(root, "fresh"), jam);
        var dark = library.CreatePreviews(true);
        Check(library.Warning == null && library.PublicDefaultLabels && dark.Count > 0 && library.Themes.Count == 2 * dark.Count &&
            dark.All(p => p.Current.Dark && p.Alternate?.Dark == false && p.Current.Bundled) &&
            dark.Select(p => p.Current.Name).SequenceEqual(dark.Select(p => p.Current.Name).Order()),
            "Shipped pairs are alphabetized");

        var profile = new LocalProfile(root, null, root);
        var settings = new Preferences("", EditOptions.Default, Path.Combine(root, ParentMarker, LeafMarker));
        profile.SavePreferences(settings);
        string settingsFile = Path.Combine(root, "preferences.dat");
        byte[] before = File.ReadAllBytes(settingsFile);
        string legacy = Path.Combine(root, "color-themes.json");
        string v1 = Directory.CreateDirectory(Path.Combine(root, "themes-v1")).FullName;
        string combined = Path.Combine(v1, "color-themes.json");
        string preference = Path.Combine(v1, "appearance.dat");
        string personal = Path.Combine(root, "User Themes.json");
        var previous = PaletteSample("retired", "Retired");
        File.WriteAllText(legacy, JsonSerializer.Serialize(new { themes = new[] { previous } }));
        File.Copy(legacy, combined);
        new LocalProfile(v1, null, root).Write(preference, new { revision = Guid.NewGuid(), selected = "theme:retired" });
        byte[] oldSelection = File.ReadAllBytes(preference), oldThemes = File.ReadAllBytes(combined);
        library = new ThemeLibrary(root, jam);
        Check(library.Selected == "system" && library.Themes.Count == dark.Count * 2 &&
            library.Themes.All(t => t.Bundled) && !Path.Exists(personal), "Ignore retired collections on first use");
        Check(library.Select("dark") && new ThemeLibrary(root, jam).Selected == "dark" && !Path.Exists(personal),
            "Mode changes do not create a collection");
        foreach (string mode in new[] { "light", "dark" })
        {
            string manual = Path.Combine(root, mode);
            string folder = Path.Combine(manual, "themes-v1");
            new LocalProfile(folder, null, root).Write(Path.Combine(folder, "appearance.dat"),
                new { revision = Guid.NewGuid(), selected = mode });
            Check(new ThemeLibrary(manual, jam).Selected == mode, "Keep a standard mode from themes-v1");
        }

        TestIndependentPalettes(root, jam, personal);
        TestPaletteOwnership(root, jam, personal);
        TestPaletteExports(root, jam, personal);
        Check(oldSelection.SequenceEqual(File.ReadAllBytes(preference)) &&
            oldThemes.SequenceEqual(File.ReadAllBytes(combined)) && oldThemes.SequenceEqual(File.ReadAllBytes(legacy)),
            "Legacy settings and libraries stay untouched");
        Check(before.SequenceEqual(File.ReadAllBytes(settingsFile)) && profile.ReadPreferences() == settings &&
            !Directory.Exists(settings.Folder), "Theme changes do not alter other settings or create a destination");
        Console.WriteLine("Passed independent theme files, replacement, ownership, conflict and export checks.");
    }

    private static void TestIndependentPalettes(string root, string jam, string personal)
    {
        static string Catalog(string prefix, int count) => JsonSerializer.Serialize(new
        {
            Source = "old writer", extension = new { retained = true },
            themes = Enumerable.Range(1, count).Select(i => PaletteSample($"{prefix}{i}", $"Sample {i}"))
        });
        string ten = Catalog("default", 10);
        File.WriteAllText(jam, ten);
        string source = Path.Combine(root, "import.json");
        var library = new ThemeLibrary(root, jam);
        File.WriteAllText(source, "invalid");
        library.Import(source);
        File.WriteAllText(source, ten);
        Check(library.Import(source).StartsWith("Skipped 10") && !Path.Exists(personal),
            "Neither failed imports nor identical defaults create a personal collection");
        File.WriteAllText(source, Catalog("local", 3));
        Check(library.Import(source).StartsWith("Added 3") && library.Import(source).StartsWith("Skipped 3") &&
            library.Themes.Count == 13 && library.CreatePreviews(false).Count(p => p.Current.Name == "Sample 1") == 2 &&
            ReadPalette(personal)["themes"]!.AsArray().Count == 3 && File.ReadAllText(jam) == ten,
            "Ten defaults plus three personal entries, allowing shared names");
        if (!OperatingSystem.IsWindows())
            Check(File.GetUnixFileMode(personal) == (UnixFileMode.UserRead | UnixFileMode.UserWrite),
                "Owner-only personal collection");
        byte[] additions = File.ReadAllBytes(personal);
        Check(library.Select("local1"), "Choose a personal theme");
        library.Remove("default1");
        library.Remove("default2");
        library = new ThemeLibrary(root, jam);
        var remaining = ReadPalette(jam);
        Check(library.Themes.Count == 11 && remaining["themes"]!.AsArray().Count == 8 &&
            remaining["extension"]!["retained"]!.GetValue<bool>() &&
            library.Themes.All(t => t.Id is not ("default1" or "default2")) &&
            additions.SequenceEqual(File.ReadAllBytes(personal)), "Only the installed file loses the two defaults");
        File.WriteAllText(jam, Catalog("new", 4));
        library.Reload();
        Check(library.Themes.Count == 7 && library.Current?.Id == "local1" &&
            library.Themes.Count(t => t.Id.StartsWith("new")) == 4, "Replacing ten defaults with four leaves seven");
        File.WriteAllText(jam, ten);
        library.Reload();
        Check(library.Themes.Count == 13 && library.Themes.Any(t => t.Id == "default1") &&
            library.Current?.Id == "local1", "Restoring the asset brings removed defaults back");
        var changed = JsonNode.Parse(ten)!;
        var item = changed["themes"]![0]!;
        item["name"] = "Updated";
        item["swatches"]!["s1"] = "#123456";
        File.WriteAllText(jam, changed.ToJsonString());
        library.Reload();
        var updated = library.Themes.Single(t => t.Id == "default1");
        Check(!library.PublicDefaultLabels && updated.Name == "Updated" &&
            updated["appBackground"] == Avalonia.Media.Color.Parse("#123456"),
            "Reload reads new names and colors for unchanged IDs");

        File.Delete(jam);
        library.Reload();
        Check(library.Themes.Count == 3 && library.Current?.Id == "local1" && !Path.Exists(jam) &&
            additions.SequenceEqual(File.ReadAllBytes(personal)), "Missing defaults leave personal choices intact");
        File.WriteAllText(source, PaletteSample("extra", "Extra").ToJsonString());
        Check(library.Import(source).StartsWith("Added 1") && !Path.Exists(jam), "Import without defaults");
        File.WriteAllText(jam, "broken");
        library = new ThemeLibrary(root, jam);
        Check(library.Warning != null && library.Current?.Id == "local1" && library.Themes.Count == 4,
            "An unreadable default file does not hide personal themes");
        library.Remove("extra");
        Check(ReadPalette(personal)["themes"]!.AsArray().Count == 3 && File.ReadAllText(jam) == "broken",
            "Edits to personal themes leave damaged defaults intact");
        File.WriteAllText(jam, Catalog("empty", 0));
        library.Reload();
        Check(library.Current?.Id == "local1" && library.Themes.Count == 3, "Empty defaults preserve selection");
        File.WriteAllText(jam, Catalog("new", 1));
        library.Reload();
        Check(library.Select("new1"), "Select an installed theme");
        File.WriteAllText(jam, Catalog("other", 1));
        library.Reload();
        Check(library.Selected == "system", "A replaced default falls back to system");
        File.WriteAllText(jam, Catalog("new", 1));
        library.Reload();
        Check(library.Selected == "system" && library.Select("local1"),
            "Restoring deleted defaults does not silently reactivate them");
        File.WriteAllText(personal, "broken");
        library.Reload();
        library.Import(source);
        Check(library.Warning != null && library.Selected == "system" && library.Themes.Single().Id == "new1" &&
            File.ReadAllText(personal) == "broken", "Corrupt personal file blocks imports and leaves defaults usable");
        File.WriteAllBytes(personal, additions);
        library.Reload();
        Check(library.Current?.Id == "local1", "Repairing a corrupt source recovers the saved preference");
        File.WriteAllText(personal, "broken");
        library.Reload();
        library.Remove("new1");
        Check(ReadPalette(jam)["themes"]!.AsArray().Count == 0 && File.ReadAllText(personal) == "broken",
            "Removing the last default preserves an empty collection and the damaged sibling");
        File.Delete(personal);
        File.Delete(jam);
        library.Reload();
        Check(library.Selected == "system" && library.CreatePreviews(true).Count == 0 &&
            library.Select("light") && library.Select("dark") && library.Select("system") &&
            !Path.Exists(jam) && !Path.Exists(personal), "No files means only system and manual modes");
        library.Export(jam);
        library.Export(personal);
        Check(!Path.Exists(jam) && !Path.Exists(personal), "Exports cannot create either working file");
    }

    private static void TestPaletteOwnership(string root, string jam, string personal)
    {
        var installed = PaletteSample("match", "Default");
        string initial = JsonSerializer.Serialize(new { themes = new[] { installed } });
        File.WriteAllText(jam, initial);
        string source = Path.Combine(root, "override.json");
        File.WriteAllText(source, PaletteSample("MATCH", "Personal").ToJsonString());
        var stale = new ThemeLibrary(root, jam);
        var library = new ThemeLibrary(root, jam);
        Check(library.Import(source).StartsWith("Added 1") && library.Themes.Single().Name == "Personal",
            "A different personal version overrides a default case-insensitively");
        byte[] original = File.ReadAllBytes(personal);
        stale.Remove("match");
        Check(stale.Warning != null && File.ReadAllText(jam) == initial && original.SequenceEqual(File.ReadAllBytes(personal)),
            "A new override prevents deletion using stale ownership");
        Check(library.Select("theme:MATCH"), "Select an override");
        stale.Reload();
        Check(stale.Current?.Name == "Personal", "Reload follows another window's saved appearance");
        library.Remove("MATCH");
        Check(library.Selected == "system" && new ThemeLibrary(root, jam).Selected == "system" &&
            library.Themes.Single().Name == "Default" && ReadPalette(personal)["themes"]!.AsArray().Count == 0 &&
            File.ReadAllText(jam) == initial, "Removing an active override reveals the default and resets selection");
        stale.Reload();
        library.Import(source);
        File.WriteAllText(source, PaletteSample("second", "Second").ToJsonString());
        stale.Import(source);
        Check(stale.Warning != null && ReadPalette(personal)["themes"]!.AsArray().Single()!["id"]!.ToString() == "MATCH",
            "A stale import cannot overwrite another window's changes");
        library.Remove("MATCH");
        File.WriteAllText(jam, initial + " ");
        library.Remove("match");
        Check(library.Warning != null && File.ReadAllText(jam) == initial + " ", "Changed defaults reject stale removal");

        foreach (string path in new[] { jam, personal })
        {
            var attributes = File.GetAttributes(path);
            try
            {
                File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
                var protectedLibrary = new ThemeLibrary(root, jam);
                if (path == jam) protectedLibrary.Remove("match");
                else protectedLibrary.Import(source);
                Check(protectedLibrary.Warning != null && protectedLibrary.Themes.Single().Name == "Default" &&
                    File.ReadAllText(jam) == initial + " " && ReadPalette(personal)["themes"]!.AsArray().Count == 0,
                    "Read-only collections stay unchanged without shadow writes");
            }
            finally { File.SetAttributes(path, attributes); }
        }
        library.Reload();
        library.Remove("match");
        Check(new ThemeLibrary(root, jam).Themes.Count == 0 && ReadPalette(jam)["themes"]!.AsArray().Count == 0 &&
            ReadPalette(personal)["themes"]!.AsArray().Count == 0, "Cleared files remain empty on restart");
    }

    private static void TestPaletteExports(string root, string jam, string personal)
    {
        var first = PaletteSample("System", "Pair");
        first["pairedThemeId"] = "OTHER";
        first["scrimOpacity"] = 0;
        first["treatments"]!["custom"] = "preserve";
        first["extra"] = new JsonObject { ["schemaVersion"] = 5 };
        var second = first.DeepClone().AsObject();
        second["id"] = "other";
        second["pairedThemeId"] = "system";
        second["appearance"] = "dark";
        second.Remove("scrimOpacity");
        File.WriteAllText(jam, new JsonObject { ["themes"] = new JsonArray(first, PaletteSample("solo", "Solo")),
            ["installedExtension"] = true }.ToJsonString());
        var saved = ReadPalette(personal);
        saved["extension"] = new JsonObject { ["Source"] = "fixture" };
        saved["Source"] = "older writer";
        saved["source"] = "case sensitive";
        File.WriteAllText(personal, saved.ToJsonString());
        string source = Path.Combine(root, "linked.json");
        File.WriteAllText(source, new JsonObject { ["themes"] = new JsonArray(second),
            ["author"] = "external collection only" }.ToJsonString());
        var library = new ThemeLibrary(root, jam);
        Check(library.Import(source).StartsWith("Added 1") && library.Select("theme:System") &&
            new ThemeLibrary(root, jam).Current is { Id: "System", ScrimOpacity: 0 } &&
            library.Themes.Single(t => t.Id == "other").ScrimOpacity == .35, "Reserved ID and migrated opacity");
        var pair = library.CreatePreviews(false).Single(p => p.Current.Id == "System");
        pair.Toggle();
        Check(library.CreatePreviews(false, [pair]).Any(p => p.Current.Id == "other") &&
            !pair.FollowMode(false) && pair.Current.Id == "other" && library.Current?.Id == "System",
            "Preserve a cross-file manual preview without applying it");

        string both = Path.Combine(root, "pair.json"), single = Path.Combine(root, "single.json"),
            all = Path.Combine(root, "all.json");
        library.Export(both, "other");
        library.Export(single, "other", false);
        library.Export(all);
        string separate = Directory.CreateDirectory(Path.Combine(root, "separate")).FullName;
        library.ExportSeparate(separate, "other");
        string light = Path.Combine(separate, "Pair Light.json"), dark = Path.Combine(separate, "Pair Dark.json");
        foreach (string path in new[] { personal, both, single, all, dark })
        {
            var copy = ReadPalette(path);
            Check(copy["source"]!.ToString() == "case sensitive" && copy["extension"]!["Source"]!.ToString() == "fixture" &&
                !copy.ContainsKey("author") && copy.ContainsKey("installedExtension") == (path == both || path == all),
                "Single exports keep owner metadata and combined exports preserve both sets");
            var item = copy["themes"]!.AsArray().Single(t => t!["id"]!.ToString() == "other")!;
            Check(item["extra"]!["schemaVersion"]!.GetValue<int>() == 5 &&
                item["treatments"]!["custom"]!.ToString() == "preserve" && item["scrimOpacity"]!.GetValue<double>() == .35 &&
                item["pairedThemeId"]!.ToString() == "system", "Round-trip links and extensions");
        }
        var splitLight = ReadPalette(light);
        Check(splitLight.ContainsKey("installedExtension") && !splitLight.ContainsKey("extension") &&
            splitLight["themes"]!.AsArray().Single()!["pairedThemeId"]!.ToString() == "OTHER" &&
            ReadPalette(dark)["themes"]!.AsArray().Count == 1 && Directory.GetFiles(separate).Length == 2,
            "Split both linked themes in one operation");
        Check(ReadPalette(both)["themes"]!.AsArray().Select(t => t!["id"]!.ToString()).SequenceEqual(["System", "other"]) &&
            ReadPalette(single)["themes"]!.AsArray().Count == 1 && ReadPalette(all)["themes"]!.AsArray().Count == 3,
            "Export single, light-first pair and complete collection");
        Check(ThemeLibrary.FileName("CON") == "theme.json" && ThemeLibrary.FileName("../test") == "theme.json",
            "Safe suggestions for imported names");
        byte[] original = File.ReadAllBytes(single);
        library.Export(single);
        Check(original.SequenceEqual(File.ReadAllBytes(single)), "Refuse to overwrite existing exports");

        library.Remove("System");
        Check(new ThemeLibrary(root, jam).Selected == "system" &&
            library.CreatePreviews(true).Single(p => p.Current.Id == "other").Alternate == null,
            "Removing the selected default keeps its personal partner");
        library.Import(both);
        Check(library.CreatePreviews(true).Single(p => p.Current.Id == "other").Alternate?.Id == "System",
            "Separate imports recover links");
        saved = ReadPalette(personal);
        var partner = saved["themes"]!.AsArray().Single(t => t!["id"]!.ToString() == "System")!;
        partner["pairedThemeId"] = "unavailable";
        File.WriteAllText(personal, saved.ToJsonString());
        library.Reload();
        Check(library.CreatePreviews(false).Count == 3, "One-way links are separate");
        partner["pairedThemeId"] = "other";
        partner["appearance"] = "dark";
        File.WriteAllText(personal, saved.ToJsonString());
        library.Reload();
        Check(library.CreatePreviews(false).Count == 3, "Same-mode links are separate");
    }
}
