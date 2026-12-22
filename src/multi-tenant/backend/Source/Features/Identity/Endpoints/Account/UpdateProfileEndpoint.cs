using Backend.Features.Identity.Core;
using Backend.Features.FileManagement.Core;

namespace Backend.Features.Identity.Endpoints.Account;

/// <summary>
/// Authenticated POST endpoint that updates the current user's profile (name and profile image) and
/// cleans up the previously stored image when it changes.
/// </summary>
/// <remarks>
/// The email is not a profile field here: it changes only through <c>POST account/change-email</c> and
/// its confirmation by the new address (<see cref="ChangeEmailEndpoint"/>). The response still reports
/// the current email, read-only.
/// <para>
/// Usable with no tenant established, because editing one's own profile is account
/// self-service. The profile image is account-owned rather than tenant data and is attributed to no
/// tenant, so setting, replacing and clearing it works while the caller acts in any tenant or in
/// none. A new image is accepted only when it names a file the caller uploaded as its own (no tenant,
/// owned by the caller); anything else is refused with <c>profileImageInvalid</c> and nothing changes.
/// The replaced image is deleted only when it too is the caller's own file.
/// </para>
/// </remarks>
sealed class UpdateProfileEndpoint(AppDbContext dbContext, ICurrentUserService currentUserService,
    IFileService fileService)
    : Endpoint<UserUpdateProfileRequest, UserUpdateProfileResponse>
{
    public override void Configure()
    {
        Post("update-profile");
        Group<AccountGroup>();
    }

    public override async Task HandleAsync(UserUpdateProfileRequest request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetCurrentUserId();
        var user = await dbContext.Users.FindAsync([userId], cancellationToken);
        if (user is null)
        {
            await Send.NotFoundAsync(cancellationToken);
            return;
        }

        var oldImage = user.Image;
        var newImage = string.IsNullOrWhiteSpace(request.Image) ? null : request.Image;
        var imageChanged = !string.Equals(oldImage, newImage, StringComparison.Ordinal);

        // A new image must be the caller's own upload. A stored name is only an address, so without
        // this a caller could name any file it has heard of - and have it deleted by the next change.
        // The image already stored is not re-judged, so a profile saved unchanged keeps working.
        if (imageChanged && newImage is not null
            && !await fileService.IsOwnedByAccountAsync(newImage, user.Id, cancellationToken))
        {
            this.ThrowError(x => x.Image, ErrorCodes.ProfileImageInvalid);
        }

        // Only the caller's own file goes with the image it is replaced by. An image stored before
        // ownership was checked may name a file that belongs to somebody else, and stays in place.
        var imageToDelete = imageChanged && oldImage is { Length: > 0 }
            && await fileService.IsOwnedByAccountAsync(oldImage, user.Id, cancellationToken)
            ? oldImage
            : null;

        user.FirstName = request.FirstName;
        user.LastName = request.LastName;
        user.Image = newImage;

        await dbContext.SaveChangesAsync(cancellationToken);

        if (imageToDelete is not null)
        {
            await fileService.DeleteAsync(imageToDelete, cancellationToken);
        }

        await Send.ResponseAsync(new()
        {
            Id = user.Id,
            Email = user.Email,
            FirstName = user.FirstName,
            LastName = user.LastName,
            Image = user.Image,
        }, cancellation: cancellationToken);
    }
}

/// <summary>
/// Request payload for updating the current user's profile: optional first/last name and an optional
/// profile image reference. It carries no email; an <c>email</c> sent anyway is ignored.
/// </summary>
sealed class UserUpdateProfileRequest
{
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Image { get; set; }
}

/// <summary>
/// FluentValidation rules for <see cref="UserUpdateProfileRequest"/>, validating the optional length of
/// the first/last name fields and the image file name.
/// </summary>
sealed class UserUpdateProfileValidator : Validator<UserUpdateProfileRequest>
{
    public UserUpdateProfileValidator()
    {
        RuleFor(x => x.FirstName).MinimumLength(3).MaximumLength(50).When(x => !string.IsNullOrWhiteSpace(x.FirstName));
        RuleFor(x => x.LastName).MinimumLength(3).MaximumLength(50).When(x => !string.IsNullOrWhiteSpace(x.LastName));
        RuleFor(x => x.Image)
            .Must(image => string.IsNullOrWhiteSpace(image) || image == Path.GetFileName(image))
            .WithMessage("The image file name is invalid.");
    }
}

/// <summary>
/// Response payload for the profile update endpoint, returning the freshly saved profile fields and the
/// account's current email, which this endpoint never changes.
/// </summary>
sealed class UserUpdateProfileResponse
{
    public Guid Id { get; set; }
    public string Email { get; set; } = null!;
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Image { get; set; }
}


