using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Backend.Features.Audit.Core;

/// <summary>
/// What an entry says changed, stored as <see cref="Entities.AuditLog.Changes"/>.
/// </summary>
/// <example>
/// <code>
/// { "fields": [
///   { "name": "email", "old": "a@example.com", "new": "b@example.com" },
///   { "name": "passwordHash", "hidden": true },
///   { "name": "description", "new": "the first 1,000 characters", "cut": true },
///   { "name": "roles", "added": ["Editor"], "removed": ["Viewer"] } ] }
///
/// { "fields": [], "reason": "wrongPassword" }
/// </code>
/// </example>
public sealed class AuditChanges
{
    /// <summary>Why something was refused, as a stable code and never a message. Only a failed sign-in has one.</summary>
    [JsonPropertyOrder(1)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Reason { get; init; }

    /// <summary>The recorded fields, each named once.</summary>
    public List<AuditFieldChange> Fields { get; init; } = [];

    /// <summary>Writes the changes in the stored shape.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, AuditJson.Options);

    /// <summary>Reads the stored shape, or answers <see langword="null"/> for an entry that holds none.</summary>
    /// <param name="json">The stored <c>jsonb</c> text.</param>
    public static AuditChanges? FromJson(string? json)
        => json is null ? null : JsonSerializer.Deserialize<AuditChanges>(json, AuditJson.Options);
}

/// <summary>
/// One field of an entry. A member that does not apply is absent from the JSON: an update to or from no
/// value has no <c>new</c> or no <c>old</c>, a created record has only <c>new</c> values and a deleted
/// one only <c>old</c> values.
/// </summary>
[AllowOutside]
public sealed class AuditFieldChange
{
    /// <summary>The longest text an entry keeps of one value.</summary>
    public const int ValueMaxLength = 1000;

    /// <summary>The field's camelCase name.</summary>
    public string Name { get; init; } = null!;

    /// <summary>The value before, in its own JSON type.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonNode? Old { get; init; }

    /// <summary>The value after, in its own JSON type.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonNode? New { get; init; }

    /// <summary>For a field that is a set of names, the names it gained.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public IReadOnlyList<string>? Added { get; init; }

    /// <summary>For a field that is a set of names, the names it lost.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public IReadOnlyList<string>? Removed { get; init; }

    /// <summary>Whether the value is withheld: the entry says only that the field changed or was set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Hidden { get; init; }

    /// <summary>
    /// Whether a value was longer than <see cref="ValueMaxLength"/> and only its beginning was kept. An
    /// array or an object that long is kept as the beginning of its JSON text.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Cut { get; init; }

    /// <summary>A field whose value may be shown, cut when it is long.</summary>
    /// <param name="name">The field's camelCase name.</param>
    /// <param name="old">The value before, or <see langword="null"/> when there was none.</param>
    /// <param name="new">The value after, or <see langword="null"/> when there is none.</param>
    public static AuditFieldChange Value(string name, JsonNode? old, JsonNode? @new)
    {
        var (keptOld, oldCut) = Shorten(old);
        var (keptNew, newCut) = Shorten(@new);
        return new AuditFieldChange { Name = name, Old = keptOld, New = keptNew, Cut = oldCut || newCut };
    }

    /// <summary>A field whose value must never reach the log.</summary>
    /// <param name="name">The field's camelCase name.</param>
    public static AuditFieldChange Withheld(string name) => new() { Name = name, Hidden = true };

    /// <summary>A field that is a set of names, such as a user's roles.</summary>
    /// <param name="name">The field's camelCase name.</param>
    /// <param name="added">The names gained.</param>
    /// <param name="removed">The names lost.</param>
    public static AuditFieldChange Names(string name, IEnumerable<string> added, IEnumerable<string> removed)
    {
        var gained = added.Order(StringComparer.Ordinal).ToList();
        var lost = removed.Order(StringComparer.Ordinal).ToList();
        return new AuditFieldChange
        {
            Name = name,
            Added = gained.Count > 0 ? gained : null,
            Removed = lost.Count > 0 ? lost : null
        };
    }

    private static (JsonNode? Value, bool Cut) Shorten(JsonNode? value)
    {
        var text = value switch
        {
            JsonValue scalar when scalar.GetValueKind() == JsonValueKind.String => scalar.GetValue<string>(),
            JsonArray or JsonObject => value.ToJsonString(AuditJson.Options),
            _ => null
        };

        return text is null || text.Length <= ValueMaxLength
            ? (value, false)
            : (JsonValue.Create(AuditText.Cut(text, ValueMaxLength)), true);
    }
}

/// <summary>Cuts text copied into an entry.</summary>
static class AuditText
{
    /// <summary>
    /// The first <paramref name="maxLength"/> characters of <paramref name="text"/>. A surrogate pair is
    /// never split, because PostgreSQL refuses half of one.
    /// </summary>
    public static string Cut(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        return text[..(char.IsHighSurrogate(text[maxLength - 1]) ? maxLength - 1 : maxLength)];
    }

    /// <summary>Cuts text for a column, storing blank text as <see langword="null"/>.</summary>
    public static string? ForColumn(string? text, int maxLength)
        => string.IsNullOrWhiteSpace(text) ? null : Cut(text, maxLength);
}

/// <summary>The one JSON shape audit changes are written and read in.</summary>
static class AuditJson
{
    /// <summary>
    /// camelCase, enums as their names, and members that do not apply left out. The depth is above the
    /// default so that a deeply nested setting can never make the save it is recorded with fail.
    /// </summary>
    public static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            MaxDepth = 256,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver()
        };
        options.Converters.Add(new JsonStringEnumConverter());
        options.MakeReadOnly();
        return options;
    }
}
