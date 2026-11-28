namespace Backend.Features.Localization.Core;

/// <summary>
/// The shipped locale JSON files, parsed into an in-memory snapshot every read is answered from. In
/// production the snapshot is the files embedded in the assembly, loaded once - they never change
/// without a redeploy; in development it may be the source folder itself, reloaded when a file is
/// saved (<see cref="DiskLocalizationResourceStore"/>). Each culture's nested JSON object is
/// flattened to dotted keys (<c>common.save</c>), which is the shape both the resolution service and
/// the admin editor work with.
/// </summary>
public interface ILocalizationResourceStore
{
    /// <summary>The culture codes actually shipped - one per resource file found, fixed for the process's lifetime.</summary>
    IReadOnlyCollection<string> ShippedCultures { get; }

    /// <summary>
    /// The flattened dotted keys and shipped values for <paramref name="culture"/>, or
    /// <see langword="null"/> when that culture is not shipped.
    /// </summary>
    IReadOnlyDictionary<string, string>? GetResources(string culture);

    /// <summary>
    /// The shipped English resource. It declares the whole key universe every other shipped locale
    /// mirrors, and is the fallback value for a key a requested culture happens to be missing.
    /// </summary>
    IReadOnlyDictionary<string, string> EnglishResources { get; }

    /// <summary>
    /// Resolves the canonical shipped code for <paramref name="culture"/> by a case-insensitive match
    /// against <see cref="ShippedCultures"/> - <c>"EN"</c> and <c>"en"</c> resolve to the same stored
    /// culture - or <see langword="null"/> when <paramref name="culture"/> is not shipped at all. This
    /// is the one place an incoming culture is mapped to the form it is validated, stored, queried and
    /// compared against, so a caller's casing never fragments the same culture into several rows.
    /// </summary>
    string? TryCanonicalize(string culture);
}

/// <summary>
/// Default <see cref="ILocalizationResourceStore"/>, backed by the JSON files embedded from
/// <c>Features/Localization/Core/Resources</c> and parsed once by <see cref="LocalizationResourceParser"/>.
/// </summary>
[NoDirectUse]
public sealed class LocalizationResourceStore : ILocalizationResourceStore
{
    /// <summary>
    /// The manifest resource name prefix every shipped locale file is embedded under - the fixed
    /// <c>LogicalName</c> the project file gives them, so it does not follow the root namespace.
    /// </summary>
    private const string ResourceNamespace = "Localization.Resources.";

    private readonly LocalizationSnapshot _snapshot =
        LocalizationResourceParser.Parse(EmbeddedSources(), $"the embedded resources under '{ResourceNamespace}'");

    /// <inheritdoc />
    public IReadOnlyCollection<string> ShippedCultures => _snapshot.Cultures;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string>? GetResources(string culture) => _snapshot.Get(culture);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> EnglishResources => _snapshot.English;

    /// <inheritdoc />
    public string? TryCanonicalize(string culture) => _snapshot.Canonicalize(culture);

    /// <summary>
    /// Every embedded locale JSON file on the executing assembly's manifest, with the culture code
    /// taken from its file name.
    /// </summary>
    private static IEnumerable<LocalizationResourceSource> EmbeddedSources()
    {
        var assembly = typeof(LocalizationResourceStore).Assembly;

        return assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(ResourceNamespace, StringComparison.Ordinal)
                           && name.EndsWith(".json", StringComparison.Ordinal))
            .Select(name => new LocalizationResourceSource(
                name[ResourceNamespace.Length..^".json".Length],
                () => assembly.GetManifestResourceStream(name)
                      ?? throw new InvalidOperationException($"The embedded locale resource '{name}' could not be opened."),
                name));
    }
}