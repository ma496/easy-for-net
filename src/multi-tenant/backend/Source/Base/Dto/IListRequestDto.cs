namespace Backend.Base.Dto;

/// <summary>
/// What every list request carries whatever its id type: whether it asks for every row rather than a
/// page. <see cref="ListRequestDto{TId}"/> implements it, so code that only needs to know that - the
/// export rate limit (<c>ExportRateLimitProcessor</c>) - reads it without knowing the id type.
/// </summary>
public interface IListRequestDto
{
    /// <summary>Whether the request asks for every row, unpaged.</summary>
    bool All { get; }
}
