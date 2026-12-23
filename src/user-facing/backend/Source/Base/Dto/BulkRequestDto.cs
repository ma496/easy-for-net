namespace Backend.Base.Dto;

/// <summary>
/// Standard request DTO for an endpoint that acts on many rows at once, naming them by identifier. An
/// endpoint's own request derives from it, adding whatever else the action needs.
/// </summary>
public class BulkRequestDto<TId>
{
    /// <summary>The most identifiers one request may carry, counted before repeated ones are collapsed.</summary>
    public const int MaxIds = 100;

    public List<TId> Ids { get; set; } = [];

    /// <summary>
    /// The identifiers to act on, in the order they were sent with repeated ones collapsed, so that a row
    /// named twice is changed, counted or skipped once.
    /// </summary>
    public IReadOnlyList<TId> DistinctIds() => [.. Ids.Distinct()];
}
