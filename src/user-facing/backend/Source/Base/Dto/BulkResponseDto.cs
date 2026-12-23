namespace Backend.Base.Dto;

/// <summary>
/// Standard response DTO of an endpoint that acts on many rows at once: how many rows are now in the
/// requested state, and which were left alone and why.
/// </summary>
public class BulkResponseDto<TId>
{
    /// <summary>The number of rows that succeeded, a row already in the requested state included.</summary>
    public int Succeeded { get; set; }

    /// <summary>The rows left unchanged, each with its reason.</summary>
    public List<BulkSkippedDto<TId>> Skipped { get; set; } = [];

    /// <summary>
    /// Reports a row as left unchanged.
    /// </summary>
    /// <param name="id">Identifier of the row, as the request named it.</param>
    /// <param name="code">
    /// Why it was skipped. A row the caller may not see is given exactly the code an identifier that does
    /// not exist gets, <see cref="ErrorCodes.ReferencedRecordNotFound"/>, so the answer never reveals it.
    /// </param>
    public void Skip(TId id, ErrorCode code) => Skipped.Add(new BulkSkippedDto<TId> { Id = id, Code = code.Value });
}

/// <summary>
/// A row a bulk action left unchanged.
/// </summary>
public class BulkSkippedDto<TId>
{
    public TId Id { get; set; } = default!;

    /// <summary>The value of the <see cref="ErrorCodes"/> member naming the reason, never a message.</summary>
    public string Code { get; set; } = null!;
}
