namespace Backend.Base.Dto;

/// <summary>Validation rules for the texts a request sends to the database.</summary>
public static class TextRules
{
    /// <summary>
    /// Refuses a NUL. PostgreSQL holds none in a text and fails the query, which would answer 500.
    /// </summary>
    public static IRuleBuilderOptions<T, string?> HoldsNoNul<T>(this IRuleBuilder<T, string?> rule)
        => rule.Must(text => text?.Contains('\0') != true)
            .WithMessage("The text holds a character that is not allowed.");
}
