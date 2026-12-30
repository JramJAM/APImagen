// SPDX-FileCopyrightText: 2026 JramJAM
// SPDX-License-Identifier: LicenseRef-MIT-Plus-Commons-Clause-1.0
// Adapted from JAM Theme Builder's collection reader and atomic writer.
using System.Text.Json;
using System.Text.Json.Nodes;

namespace APImagen;

internal static class ThemeFile
{
    private const string SourceUrl = "https://github.com/JramJAM";
    private static readonly string[] LegacyStates = ["hover", "pressed", "selected", "focus", "disabled"];
    private static readonly JsonNode DefaultOpacity = JsonNode.Parse("0.48")!;
    internal const int MaxBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true };

    public static IReadOnlyList<string> Swatches { get; } = ["s1", "s2", "s3", "s4", "s5"];
    public static IReadOnlyList<string> Roles { get; } =
    [
        "appBackground", "navigationBackground", "surface", "alternateSurface", "elevatedSurface",
        "primaryText", "secondaryText", "navigationText", "disabledText", "decorativeBorder",
        "controlBorder", "selectedBorder", "focusIndicator", "navigationFocus", "primaryAction",
        "onPrimaryAction", "primaryHover", "onPrimaryHover", "primaryPressed", "onPrimaryPressed",
        "secondaryAction", "onSecondaryAction", "inputBackground", "inputText", "placeholder",
        "inputBorder", "selectedBackground", "selectedForeground", "linkText", "linkHover",
        "modalScrim", "graphicAccent", "successBackground", "successForeground", "warningBackground",
        "warningForeground", "errorBackground", "errorForeground", "informationBackground", "informationForeground"
    ];

    private static byte[] ReadBytes(FileStream file)
    {
        if (file.Length > MaxBytes)
            throw new InvalidDataException("Choose a JSON file no larger than 16 MiB.");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    public static JsonObject Read(string path, out byte[] original, bool allowSingle = false)
    {
        CheckFile(path);
        using var file = File.OpenRead(path);
        original = ReadBytes(file);
        ReadOnlySpan<byte> json = original;
        if (json.StartsWith("\uFEFF"u8)) json = json[3..];
        try
        {
            // JsonNode decodes strings lazily. Check unknown metadata too, before adopting the document.
            var reader = new Utf8JsonReader(json);
            while (reader.Read())
                if (reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName)
                    _ = reader.GetString();
            var options = new JsonDocumentOptions { AllowDuplicateProperties = false };
            if (JsonNode.Parse(json, documentOptions: options) is not JsonObject root)
                throw new InvalidDataException("Expected a JSON object.");
            if (allowSingle && !root.ContainsKey("themes") && root.ContainsKey("swatches"))
                root = new JsonObject { ["themes"] = new JsonArray(root) };
            Normalize(root);
            return root;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException($"Invalid JSON. {ex.Message}", ex);
        }
    }

    private static string Text(JsonObject obj, string key, string context, bool allowEmpty = false)
    {
        if (obj[key] is JsonValue v && v.TryGetValue<string>(out var text)
            && (allowEmpty || !string.IsNullOrWhiteSpace(text)))
            return text;
        throw new InvalidDataException($"{context} needs a text value for {key}.");
    }

    private static int Number(JsonObject obj, string key, string context)
    {
        if (obj[key] is JsonValue v && v.TryGetValue<int>(out var n) && n > 0) return n;
        throw new InvalidDataException($"{context} needs a positive whole number for {key}.");
    }

    private static void CheckSchema(JsonObject obj, string context)
    {
        if (obj.ContainsKey("schemaVersion") && Number(obj, "schemaVersion", context) != 2)
            throw new InvalidDataException($"{context} has an unsupported schemaVersion. Only 2 is supported when specified.");
    }

    public static void Validate(JsonObject collection)
    {
        CheckSchema(collection, "Collection");
        if (collection.ContainsKey("collectionVersion")) Text(collection, "collectionVersion", "Collection");
        if (collection["themes"] is not JsonArray themes)
            throw new InvalidDataException("Expected a themes array. Use Import for a single theme.");

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < themes.Count; i++)
        {
            var label = $"Theme {i + 1}";
            if (themes[i] is not JsonObject theme)
                throw new InvalidDataException($"{label} must be an object.");
            CheckSchema(theme, label);
            var id = Text(theme, "id", label);
            if (id.Trim() != id || !ids.Add(id))
                throw new InvalidDataException($"{label} needs a unique ID without leading or trailing spaces.");
            CheckTheme(theme, label);
        }
    }

    private static void CheckTheme(JsonObject theme, string label)
    {
        Text(theme, "name", label);
        // A single-theme export can reference a partner in another file.
        if (theme.ContainsKey("pairedThemeId"))
        {
            var partner = Text(theme, "pairedThemeId", label);
            if (partner.Trim() != partner)
                throw new InvalidDataException($"{label} needs a paired theme ID without surrounding spaces.");
        }
        if (theme.ContainsKey("description")) Text(theme, "description", label, allowEmpty: true);
        if (theme.ContainsKey("sourceOrder")) Number(theme, "sourceOrder", label);
        if (Text(theme, "appearance", label) is not ("light" or "dark"))
            throw new InvalidDataException($"{label} appearance must be light or dark.");
        if (theme["swatches"] is not JsonObject colors || theme["roles"] is not JsonObject roles)
            throw new InvalidDataException($"{label} needs swatches and roles objects.");
        foreach (string key in Swatches)
        {
            var hex = Text(colors, key, label);
            if (hex.Length != 7 || hex[0] != '#' || hex.AsSpan(1).ContainsAnyExcept("0123456789abcdefABCDEF"))
                throw new InvalidDataException($"{label} needs a #RRGGBB color for {key}.");
        }
        foreach (string key in Roles)
        {
            if (Text(roles, key, label) is not ("s1" or "s2" or "s3" or "s4" or "s5"))
                throw new InvalidDataException($"{label} needs a swatch from s1 to s5 for {key}.");
        }
        CheckOpacity(theme, label);
        if (theme.ContainsKey("treatments"))
        {
            if (theme["treatments"] is not JsonObject treatments)
                throw new InvalidDataException($"{label} needs an object for treatments when provided.");
            foreach (string key in LegacyStates)
                if (treatments.ContainsKey(key)) Text(treatments, key, label);
            CheckOpacity(treatments, label);
        }
    }

    private static void CheckOpacity(JsonObject obj, string label)
    {
        if (!ValidOpacity(obj))
            throw new InvalidDataException($"{label} needs a number from 0 to 1 for dialog background dimming.");
    }

    internal static bool ValidOpacity(JsonObject obj)
    {
        return !obj.TryGetPropertyValue("scrimOpacity", out var opacity) || opacity is JsonValue value && InRange(value);

        static bool InRange(JsonValue value)
        {
            if (value.TryGetValue<JsonElement>(out var number) && number.ValueKind == JsonValueKind.Number)
            {
                // Check the original digits at the boundaries. A very small negative
                // can round to zero and fractions on either side of 1 can round to 1.
                double parsed = number.GetDouble();
                if (parsed == 0) return !double.IsNegative(parsed) || JsonNode.DeepEquals(value, 0);
                if (parsed == 1)
                {
                    var digits = number.GetRawText().AsSpan().TrimStart("0.");
                    return digits.StartsWith("9") || JsonNode.DeepEquals(value, 1);
                }
                return parsed is > 0 and < 1;
            }
            if (value.TryGetValue<decimal>(out var m)) return m is >= 0 and <= 1;
            if (value.TryGetValue<int>(out var n)) return n is 0 or 1;
            return value.TryGetValue<double>(out var d) && d is >= 0 and <= 1;
        }
    }

    // Normalize only validated, detached data. Preserve array order, the original
    // file bytes used for conflict detection and all unrelated extension fields.
    internal static void Normalize(JsonObject document)
    {
        Validate(document);
        // Source identifies the writer of a file and is independent of the editable collection.
        document.Remove("Source");
        document.Remove("schemaVersion");
        document.Remove("collectionVersion");
        foreach (var theme in document["themes"]!.AsArray()) NormalizeTheme(theme!.AsObject());
    }

    internal static void NormalizeTheme(JsonObject theme)
    {
        theme.Remove("schemaVersion");
        theme.Remove("collectionVersion");
        theme.Remove("sourceOrder");
        if (theme["description"]?.GetValue<string>() == "") theme.Remove("description");

        if (theme["treatments"] is JsonObject treatments)
        {
            foreach (string key in LegacyStates) treatments.Remove(key);
            if (treatments.Remove("scrimOpacity", out var legacy) && !theme.ContainsKey("scrimOpacity"))
                theme["scrimOpacity"] = legacy;
            if (treatments.Count == 0) theme.Remove("treatments");
        }
        if (JsonNode.DeepEquals(theme["scrimOpacity"], DefaultOpacity)) theme.Remove("scrimOpacity");
    }

    internal static byte[] Serialize(JsonObject document)
    {
        var copy = document.DeepClone().AsObject();
        Normalize(copy);
        copy.Insert(0, "Source", SourceUrl);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(copy, Format);
        if (bytes.Length > MaxBytes)
            throw new InvalidDataException("The collection exceeds 16 MiB. Export individual themes or reduce its size.");

        return bytes;
    }

    internal static void CheckFile(string path)
    {
        if (!ImageFiles.IsRegularFile(path) ||
            (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException();
    }

    internal static byte[] Save(string path, JsonObject document, byte[]? expected, bool installed = false)
    {
        var bytes = Serialize(document);
        string target = Path.GetFullPath(path);
        if (expected == null && Path.Exists(target)) throw new IOException();
        string temp = Path.Combine(Path.GetDirectoryName(target)!, Path.GetRandomFileName());
        bool created = false;
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var output = new FileStream(temp, options))
            {
                created = true;
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            if (expected is null) File.Move(temp, target);
            else
            {
                CheckFile(target);
                if (File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly)) throw new UnauthorizedAccessException();
                using var existing = File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (!expected.AsSpan().SequenceEqual(ReadBytes(existing))) throw new IOException();
                if (!OperatingSystem.IsWindows())
                {
                    var mode = File.GetUnixFileMode(target);
                    const UnixFileMode write = UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;
                    if ((mode & write) == 0) throw new UnauthorizedAccessException();
                    if (installed) File.SetUnixFileMode(temp, mode & (UnixFileMode)0x1ff);
                }
                File.Replace(temp, target, null);
            }
            created = false;
            return bytes;
        }
        finally
        {
            if (created) File.Delete(temp);
        }
    }
}
