using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Backend.Features.Localization.Core;

/// <summary>
/// One locale file to parse: the culture code it ships, how to open its content, and a description of
/// where it came from (an embedded resource name, a file path) for the error that names it when it breaks.
/// </summary>
readonly record struct LocalizationResourceSource(string Culture, Func<Stream> Open, string Description);

/// <summary>
/// The parsed shipped resources at one moment: each culture's nested JSON flattened to dotted keys
/// (<c>common.save</c>). Culture codes are matched case-insensitively, keys ordinally, and nothing in a
/// snapshot changes once it is built - a store that reloads swaps in a whole new snapshot instead.
/// </summary>
sealed class LocalizationSnapshot
{
    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _resourcesByCulture;

    public LocalizationSnapshot(Dictionary<string, IReadOnlyDictionary<string, string>> resourcesByCulture)
    {
        _resourcesByCulture = resourcesByCulture;
        Cultures = new ReadOnlyCollection<string>([.. resourcesByCulture.Keys]);
        English = resourcesByCulture[LocalizationResourceParser.EnglishCulture];
    }

    /// <summary>The culture codes in this snapshot, in the order their files were read.</summary>
    public IReadOnlyCollection<string> Cultures { get; }

    /// <summary>The English resource, which every snapshot is guaranteed to hold.</summary>
    public IReadOnlyDictionary<string, string> English { get; }

    /// <summary>The flattened resources for <paramref name="culture"/>, or <see langword="null"/> when it is not in this snapshot.</summary>
    public IReadOnlyDictionary<string, string>? Get(string culture)
        => _resourcesByCulture.TryGetValue(culture, out var resources) ? resources : null;

    /// <summary>The code in this snapshot matching <paramref name="culture"/> case-insensitively, or <see langword="null"/>.</summary>
    public string? Canonicalize(string culture)
        => Cultures.FirstOrDefault(shipped => string.Equals(shipped, culture, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The lowercase hex SHA-256 of every culture, key and value in this snapshot. Cultures and keys are
    /// hashed in ordinal order and every string is length-prefixed, so the result depends on the content
    /// alone - not on the order files were read in or a dictionary's enumeration order - and no two
    /// different contents can encode to the same bytes.
    /// </summary>
    public string ComputeVersion()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        foreach (var culture in Cultures.Order(StringComparer.Ordinal))
        {
            var resources = _resourcesByCulture[culture];
            AppendString(hash, culture);
            AppendInt32(hash, resources.Count);

            foreach (var key in resources.Keys.Order(StringComparer.Ordinal))
            {
                AppendString(hash, key);
                AppendString(hash, resources[key]);
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static void AppendString(IncrementalHash hash, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        AppendInt32(hash, bytes.Length);
        hash.AppendData(bytes);
    }

    private static void AppendInt32(IncrementalHash hash, int value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        hash.AppendData(buffer);
    }
}

/// <summary>
/// A shipped locale file that could not be read or parsed, or a set of files missing English. Derives
/// from <see cref="InvalidOperationException"/>, which is what a broken shipped resource has always
/// stopped startup with.
/// </summary>
sealed class LocalizationResourceException(string source, string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException)
{
    /// <summary>The embedded resource name or file path that broke, or the location English was missing from.</summary>
    public string ResourceSource { get; } = source;
}

/// <summary>
/// The one parser of shipped locale files, shared by every <see cref="ILocalizationResourceStore"/> so
/// the embedded and the on-disk stores cannot drift apart in what a file means.
/// </summary>
static class LocalizationResourceParser
{
    /// <summary>The culture every snapshot must hold: the key set every other locale and override is checked against.</summary>
    public const string EnglishCulture = "en";

    /// <summary>
    /// Opens, parses and flattens every source into a snapshot. Throws a
    /// <see cref="LocalizationResourceException"/> naming the source that broke, or naming
    /// <paramref name="location"/> when no source is English.
    /// </summary>
    public static LocalizationSnapshot Parse(IEnumerable<LocalizationResourceSource> sources, string location)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var source in sources)
        {
            result[source.Culture] = ParseOne(source);
        }

        if (!result.ContainsKey(EnglishCulture))
        {
            throw new LocalizationResourceException(location,
                $"No '{EnglishCulture}.json' locale resource was found in '{location}'. English is the key set every other locale and every override is checked against, so it must always ship.");
        }

        return new LocalizationSnapshot(result);
    }

    /// <summary>Reads one source and flattens it, wrapping whatever breaks in an exception that names the source.</summary>
    private static Dictionary<string, string> ParseOne(LocalizationResourceSource source)
    {
        try
        {
            using var stream = source.Open();
            using var document = JsonDocument.Parse(stream);

            var flattened = new Dictionary<string, string>(StringComparer.Ordinal);
            Flatten(document.RootElement, prefix: null, flattened);
            return flattened;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new LocalizationResourceException(source.Description,
                $"The locale resource '{source.Description}' could not be read: {exception.Message}", exception);
        }
    }

    /// <summary>
    /// Recursively flattens a nested JSON object into <paramref name="destination"/>, joining each
    /// level's property name with a dot (<c>common.save</c>).
    /// </summary>
    private static void Flatten(JsonElement element, string? prefix, Dictionary<string, string> destination)
    {
        foreach (var property in element.EnumerateObject())
        {
            var key = prefix is null ? property.Name : $"{prefix}.{property.Name}";

            if (property.Value.ValueKind == JsonValueKind.Object)
            {
                Flatten(property.Value, key, destination);
            }
            else
            {
                destination[key] = property.Value.GetString() ?? string.Empty;
            }
        }
    }
}