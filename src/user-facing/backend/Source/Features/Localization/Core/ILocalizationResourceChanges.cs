namespace Backend.Features.Localization.Core;

/// <summary>
/// A resource store whose shipped locale files can change while the process runs - the development
/// store reading the source folder - telling a caller which content it serves now and when that
/// changes. The embedded store never changes, so it does not implement this, and nothing that needs it
/// is served where it is used.
/// </summary>
interface ILocalizationResourceChanges
{
    /// <summary>
    /// A content hash of the resources served now: the same files give the same version, in this
    /// process and the next, and any change to a culture, key or value gives another.
    /// </summary>
    string Version { get; }

    /// <summary>
    /// Completes with the current <see cref="Version"/> at once when it differs from
    /// <paramref name="knownVersion"/>, and otherwise when a reload next changes it. Cancelled by
    /// <paramref name="cancellationToken"/>, and when the store is disposed.
    /// </summary>
    Task<string> WaitForChangeAsync(string knownVersion, CancellationToken cancellationToken);
}
