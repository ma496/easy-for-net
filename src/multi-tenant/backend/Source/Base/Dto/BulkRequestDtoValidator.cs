namespace Backend.Base.Dto;

/// <summary>
/// FluentValidation validator for <see cref="BulkRequestDto{TId}"/>, requiring between one and
/// <see cref="BulkRequestDto{TId}.MaxIds"/> identifiers and no empty one. A bulk endpoint's own validator
/// includes it.
/// </summary>
public class BulkRequestDtoValidator<TId> : Validator<BulkRequestDto<TId>>
{
    public BulkRequestDtoValidator()
    {
        // Stopping at the first failure keeps the later rules from reading a null list, and answers an
        // oversized one with a single error. The limit bounds what was sent, so repeats count towards it.
        RuleFor(x => x.Ids)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(ids => ids.Count <= BulkRequestDto<TId>.MaxIds)
            .WithMessage($"No more than {BulkRequestDto<TId>.MaxIds} IDs may be sent.")
            .Must(ids => !ids.Any(id => EqualityComparer<TId>.Default.Equals(id, default)))
            .WithMessage("An ID must not be empty.");
    }
}
