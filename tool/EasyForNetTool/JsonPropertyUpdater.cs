using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EasyForNetTool;

/// <summary>
/// Provides methods to read, update and write JSON properties in a file by a dot-separated path.
/// </summary>
public static class JsonPropertyUpdater
{
    /// <summary>
    /// Updates a JSON property at the specified path with a new value, preserving the file structure.
    /// A file without that property is left alone: the templates do not all have the same settings.
    /// </summary>
    /// <param name="filePath">The path to the JSON file.</param>
    /// <param name="propertyPath">Dot-separated path to the property (e.g., "ConnectionStrings.DefaultConnection").</param>
    /// <param name="value">The new value to set (auto-detected as bool, number, null, or string).</param>
    public static async Task UpdateJsonPropertyAsync(string filePath, string propertyPath, string value)
    {
        if (!File.Exists(filePath))
            return;

        var text = File.ReadAllText(filePath);
        var json = JsonNode.Parse(text)!;
        if (!IsPropertyExist(json, propertyPath))
            return;

        SetProperty(json, propertyPath, ConvertValue(value));
        await WriteAsync(filePath, text, json);
    }

    /// <summary>
    /// Passes every string directly inside the object at <paramref name="sectionPath"/> - its string
    /// properties, and the strings of its array properties - through <paramref name="transform"/>, and
    /// writes the file back only when one changed. A missing file or section is left alone.
    /// </summary>
    /// <param name="filePath">The path to the JSON file.</param>
    /// <param name="sectionPath">Dot-separated path to an object (e.g., "Web").</param>
    /// <param name="transform">The new value for a string; returning it unchanged leaves it as it is.</param>
    public static async Task TransformStringsAsync(string filePath, string sectionPath, Func<string, string> transform)
    {
        if (!File.Exists(filePath))
            return;

        var text = File.ReadAllText(filePath);
        var json = JsonNode.Parse(text)!;
        JsonNode? section = json;
        foreach (var part in sectionPath.Split('.'))
            section = section is JsonObject parent ? parent[part] : null;
        if (section is not JsonObject obj)
            return;

        var changed = false;
        string? Apply(JsonNode? node)
        {
            if (node is not JsonValue value || !value.TryGetValue<string>(out var current))
                return null;
            var next = transform(current);
            return next == current ? null : next;
        }

        foreach (var (key, node) in obj.ToList())
        {
            if (Apply(node) is { } replaced)
            {
                obj[key] = replaced;
                changed = true;
            }
            else if (node is JsonArray array)
            {
                for (var i = 0; i < array.Count; i++)
                {
                    if (Apply(array[i]) is { } item)
                    {
                        array[i] = item;
                        changed = true;
                    }
                }
            }
        }

        if (changed)
            await WriteAsync(filePath, text, json);
    }

    private static async Task WriteAsync(string filePath, string originalText, JsonNode json)
    {
        // The default encoder HTML-escapes <, >, &, ', + and every non-ASCII character (">=24" becomes
        // ">=24"), so the relaxed one keeps the file's untouched values as written. LF and the
        // trailing newline keep the rewrite from touching lines it did not change.
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            NewLine = "\n",
        };
        var output = json.ToJsonString(options);
        if (originalText.EndsWith('\n'))
            output += "\n";

        await File.WriteAllTextAsync(filePath, output);
    }

    /// <summary>
    /// Converts a raw string value to a JSON value, auto-detecting boolean, integer, long, double, null or string.
    /// </summary>
    private static JsonValue? ConvertValue(string raw)
    {
        // Try boolean
        if (bool.TryParse(raw, out var boolVal))
            return JsonValue.Create(boolVal);

        // Try number (int, long, double)
        if (int.TryParse(raw, out var intVal))
            return JsonValue.Create(intVal);

        if (long.TryParse(raw, out var longVal))
            return JsonValue.Create(longVal);

        if (double.TryParse(raw, out var doubleVal))
            return JsonValue.Create(doubleVal);

        // Try null
        if (raw.Equals("null", StringComparison.OrdinalIgnoreCase))
            return null;

        // Default = string
        return JsonValue.Create(raw);
    }

    /// <summary>
    /// Checks whether a dot-separated property path exists in the JSON tree.
    /// </summary>
    private static bool IsPropertyExist(JsonNode root, string path)
    {
        var parts = path.Split('.');
        var current = root;

        for (var i = 0; i < parts.Length - 1; i++)
        {
            var key = parts[i];

            if (current[key] == null || current[key] is not JsonObject)
            {
                return false;
            }

            current = current[key]!;
        }

        return current is JsonObject parent && parent.ContainsKey(parts[^1]);
    }

    /// <summary>
    /// Sets a value at the specified dot-separated path in the JSON tree, creating intermediate objects as needed.
    /// </summary>
    private static void SetProperty(JsonNode root, string path, JsonNode? newValue)
    {
        var parts = path.Split('.');
        var current = root;

        for (var i = 0; i < parts.Length - 1; i++)
        {
            var key = parts[i];

            if (current[key] == null || current[key] is not JsonObject)
            {
                current[key] = new JsonObject();
            }

            current = current[key]!;
        }

        var finalKey = parts[^1];
        current.AsObject()[finalKey] = newValue;
    }
}

