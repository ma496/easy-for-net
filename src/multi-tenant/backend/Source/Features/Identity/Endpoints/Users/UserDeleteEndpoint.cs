using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Sessions;

namespace Backend.Features.Identity.Endpoints.Users;

/// <summary>
/// This endpoint that handles <c>DELETE /users/{id}</c> to remove an existing user, refusing a system-created
/// one and the last tenant administrator of any tenant.
/// </summary>
sealed class UserDeleteEndpoint(IUserService userService,
                                IUserChangeRules userChangeRules,
                                ITenantAdministrationGuard tenantAdministrationGuard,
                                ISessionRevocationService sessionRevocationService) : Endpoint<UserDeleteRequest, UserDeleteResponse>
{
    public override void Configure()
    {
        Delete("{id}");
        Group<UsersGroup>();
        Permissions(Allow.User_Delete);
    }

    public override async Task HandleAsync(UserDeleteRequest request, CancellationToken cancellationToken)
    {
        // The account is read from the set the caller may administer, so one holding no membership of
        // the tenant being acted in answers exactly as an account that does not exist does and is left
        // in place. A platform administrator administers every account.
        var entity = await userService.TenantUsers()
            .FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken);
        if (entity == null)
        {
            await Send.NotFoundAsync(cancellationToken);
            return;
        }

        // A system-created account, or one shared beyond the tenant being acted in, is refused.
        if (await userChangeRules.FindRefusalAsync(entity, ErrorCodes.SystemCreatedUserCannotBeDeleted, cancellationToken) is { } refusal)
        {
            this.ThrowError(refusal);
        }

        // Delete the entity from the db - the account already read above, so the deletion cannot reach
        // one the caller may not administer.
        if (!await tenantAdministrationGuard.TryChangeAccountAsync(entity.Id, () => userService.DeleteAsync(entity), cancellationToken))
        {
            this.ThrowError(ErrorCodes.LastTenantAdministrator);
        }

        // A deleted account keeps no session anywhere, ended once the deletion has been saved.
        await sessionRevocationService.RevokeNowOrLaterAsync(service => service.RevokeUserAsync(entity.Id, CancellationToken.None));
        await Send.ResponseAsync(new() { Success = true }, cancellation: cancellationToken);
    }
}

/// <summary>
/// Request payload identifying the user to delete by id.
/// </summary>
sealed class UserDeleteRequest : BaseDto<Guid>
{
}

/// <summary>
/// FluentValidation rules requiring a non-empty id for user deletion.
/// </summary>
sealed class UserDeleteValidator : Validator<UserDeleteRequest>
{
    public UserDeleteValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
    }
}

/// <summary>
/// Response payload indicating the outcome of a user deletion attempt.
/// </summary>
sealed class UserDeleteResponse
{
    public bool Success { get; set; }
    public string Message { get; set; } = null!;
}


