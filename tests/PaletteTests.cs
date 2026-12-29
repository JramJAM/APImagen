using System.Text.Json;
using System.Text.Json.Nodes;

namespace APImagen;

internal static partial class Program
{
    private static void TestPaletteLibrary(string root)
    {
        Directory.CreateDirectory(root);
        var library = new ThemeLibrary(Path.Combine(root, "fresh"));
        var dark = library.CreatePreviews(true);
        Check(library.Warning == null && library.Themes.Count == 26 && dark.Count == 13 &&
            dark.All(p => p.Current.Dark && p.Alternate?.Dark == false && p.Current.Bundled) &&
            dark.Select(p => p.Current.Name).SequenceEqual(dark.Select(p => p.Current.Name).Order()),
            "Fresh installation has 13 alphabetized pairs");
        var profile = new LocalProfile(root, null, root);
        string preference = Path.Combine(root, "appearance.dat");
        string local = Path.Combine(root, ThemeLibrary.Generation, "color-themes.json");
        string legacy = Path.Combine(root, "color-themes.json");
        var old = SampleTheme("theme:legacy", "Legacy", false, "#ffffff", "#aaaaaa", "#cccccc", "#999999", "#000000");
        var settings = new Preferences("", EditOptions.Default, Path.Combine(root, ParentMarker, LeafMarker));
        profile.SavePreferences(settings);
        var settingsFile = Path.Combine(root, "preferences.dat");
        byte[] before = File.ReadAllBytes(settingsFile);
        profile.Write(preference, new { schemaVersion = 2, revision = Guid.NewGuid(),
            selected = "theme:legacy", themes = new[] { old } });
        File.WriteAllText(legacy, JsonSerializer.Serialize(new { themes = new[] { old } }));
        byte[] previous = File.ReadAllBytes(preference), oldCollection = File.ReadAllBytes(legacy);
        library = new ThemeLibrary(root);
        Check(library.Themes.Count == 26 && library.Themes.All(t => t.Bundled) &&
            library.CreatePreviews(false).Count == 13 && library.Selected == "system" &&
            previous.SequenceEqual(File.ReadAllBytes(preference)) && oldCollection.SequenceEqual(File.ReadAllBytes(legacy)) &&
            File.Exists(local), "Upgrade replaces legacy themes without modifying originals");
        Check(library.Select("dark") && new ThemeLibrary(root).Selected == "dark", "Persist manual mode");
        var manualRoot = Path.Combine(root, "manual");
        new LocalProfile(manualRoot, null, manualRoot).Write(Path.Combine(manualRoot, "appearance.dat"),
            new { selected = "light", themes = new[] { old } });
        Check(new ThemeLibrary(manualRoot).Selected == "light" && new ThemeLibrary(manualRoot).Themes.All(t => t.Bundled),
            "Preserve standard mode alone");
        JsonObject Read(string path)
        {
            var raw = JsonNode.Parse(File.ReadAllBytes(path), documentOptions:
                new JsonDocumentOptions { AllowDuplicateProperties = false })!.AsObject();
            Check(raw["Source"]!.ToString() == "https://github.com/JramJAM" && !raw.ContainsKey("schemaVersion"),
                "Collection attribution");
            return raw;
        }

        var saved = Read(local);
        saved["extension"] = new JsonObject { ["Source"] = "fixture" };
        saved["Source"] = "older writer";
        saved["source"] = "case sensitive";
        File.WriteAllText(local, saved.ToJsonString());
        string source = Path.Combine(root, "import.json");
        var first = JsonSerializer.SerializeToNode(old)!.AsObject();
        first["id"] = "System";
        first["pairedThemeId"] = "OTHER";
        first["scrimOpacity"] = 0;
        first["treatments"]!["custom"] = "preserve";
        first["extra"] = new JsonObject { ["schemaVersion"] = 5 };
        var second = first.DeepClone();
        second["id"] = "other";
        second["pairedThemeId"] = "system";
        second["name"] = "Night";
        second["appearance"] = "dark";
        second.AsObject().Remove("scrimOpacity");
        File.WriteAllText(source, new JsonObject { ["themes"] = new JsonArray(first, second),
            ["author"] = "external collection only" }.ToJsonString());
        library = new ThemeLibrary(root);
        Check(library.Import(source).StartsWith("Added 2") && library.Import(source).StartsWith("Skipped 2"),
            "Deduplicate by ID");
        Check(library.Select("theme:System") && new ThemeLibrary(root).Current is { Id: "System", ScrimOpacity: 0 } &&
            library.Themes.Last().ScrimOpacity == .35, "Reserved ID and migrated opacity");
        var pair = library.CreatePreviews(false).Single(p => p.Current.Id == "System");
        pair.Toggle();
        Check(library.CreatePreviews(false, [pair]).Any(p => p.Current.Id == "other") &&
            !pair.FollowMode(false) && pair.Current.Id == "other", "Preserve manual preview");
        string both = Path.Combine(root, "pair.json"), single = Path.Combine(root, "single.json"),
            all = Path.Combine(root, "all.json");
        library.Export(both, "other");
        library.Export(single, "other", false);
        library.Export(all);
        foreach (string path in new[] { local, both, single, all })
        {
            var copy = Read(path);
            Check(copy["source"]!.ToString() == "case sensitive" && copy["extension"]!["Source"]!.ToString() == "fixture" &&
                !copy.ContainsKey("author") && (path == local) == copy.ContainsKey("jamDefaultThemes"), "Private markers and metadata");
            var last = copy["themes"]!.AsArray().Last()!;
            Check(last["extra"]!["schemaVersion"]!.GetValue<int>() == 5 &&
                last["treatments"]!["custom"]!.ToString() == "preserve" && last["scrimOpacity"]!.GetValue<double>() == .35 &&
                last["pairedThemeId"]!.ToString() == "system", "Round-trip links and extensions");
        }
        Check(Read(both)["themes"]![0]!["id"]!.ToString() == "System" &&
            Read(single)["themes"]!.AsArray().Count == 1 && Read(all)["themes"]!.AsArray().Count == 28,
            "Export single, light-first pair and complete collection");
        string separate = Directory.CreateDirectory(Path.Combine(root, "separate")).FullName;
        library.ExportSeparate(separate, dark[0].Current.Id);
        foreach (var variant in new[] { dark[0].Current, dark[0].Alternate! })
            Check(Read(Path.Combine(separate, $"{variant.Name} {variant.Mode}.json"))["themes"]![0]!["pairedThemeId"]!
                .ToString() == variant.PairedThemeId, "Separate exports retain links");
        Check(ThemeLibrary.FileName("CON") == "theme.json" && ThemeLibrary.FileName("../test") == "theme.json",
            "Safe suggestions for imported names");
        byte[] original = File.ReadAllBytes(single);
        library.Export(single);
        Check(original.SequenceEqual(File.ReadAllBytes(single)), "Refuse to overwrite existing exports");
        if (!OperatingSystem.IsWindows())
            Check(File.GetUnixFileMode(local) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "Owner-only library");

        var stale = new ThemeLibrary(root);
        library.Remove(dark[0].Current.Id);
        library = new ThemeLibrary(root);
        Check(library.Themes.Count == 27 && library.CreatePreviews(false).Any(p =>
            p.Current.Id == dark[0].Alternate!.Id && p.Alternate == null), "Removed variants stay removed");
        Check(library.Current?.Id == "System" && library.Themes.Any(t => t.Id == "other") &&
            previous.SequenceEqual(File.ReadAllBytes(preference)) && oldCollection.SequenceEqual(File.ReadAllBytes(legacy)),
            "Second launch keeps new additions, removals and selection, with untouched legacy files");
        stale.Remove("other");
        Check(stale.Warning != null && new ThemeLibrary(root).Themes.Count == 27, "Reject concurrent library change");
        library.Remove("System");
        Check(new ThemeLibrary(root).Selected == "system", "Removing active variant resets selection");
        library.Import(single);
        Check(library.CreatePreviews(true).Single(p => p.Current.Id == "other").Alternate == null, "Missing partner");
        library.Import(both);
        Check(library.CreatePreviews(true).Single(p => p.Current.Id == "other").Alternate?.Id == "System",
            "Separate imports recover links");

        saved = Read(local);
        var items = saved["themes"]!.AsArray();
        var lastItem = items.Last()!;
        lastItem["pairedThemeId"] = "unavailable";
        File.WriteAllText(local, saved.ToJsonString());
        Check(new ThemeLibrary(root).CreatePreviews(false).Count(p => p.Current.Id is "System" or "other") == 2,
            "One-way links are separate");
        lastItem["pairedThemeId"] = "other";
        lastItem["appearance"] = "dark";
        File.WriteAllText(local, saved.ToJsonString());
        Check(new ThemeLibrary(root).CreatePreviews(false).Count(p => p.Current.Id is "System" or "other") == 2,
            "Same-mode links are separate");
        File.WriteAllText(local, "broken");
        var damaged = new ThemeLibrary(root);
        damaged.Import(source);
        Check(damaged.Warning != null && File.ReadAllText(local) == "broken", "Leave unreadable collections untouched");
        File.WriteAllText(local, """{"themes":[],"jamDefaultThemes":true}""");
        Check(new ThemeLibrary(root).Themes.Count == 0, "Previously cleared library remains empty");
        Check(before.SequenceEqual(File.ReadAllBytes(settingsFile)) && profile.ReadPreferences() == settings &&
            !Directory.Exists(settings.Folder) && HasNoDestination(File.ReadAllText(all)) &&
            HasNoDestination(File.ReadAllText(both)), "No settings changes or destination data in exported files");
        Console.WriteLine("Passed bundled pairs, upgrade, metadata, conflicts, export, reimport and removal checks.");
    }
}
