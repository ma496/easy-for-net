using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Core.Sessions;

namespace Backend.Features.Identity.Endpoints.Users;

/// <summary>
/// This endpoint that handles <c>POST /users/bulk-set-active</c> to activate or deactivate many users at once.
/// </summary>
/// <remarks>
/// An account the caller cannot see - another tenant's, or a platform account named from inside a tenant - is
/// skipped exactly as an identifier that does not exist. The caller's own account, a
/// system-created one, one shared beyond the tenant being acted in and the last administrator left to a tenant
/// are skipped with their own codes. The accounts that may be changed are saved together, so an unexpected failure
/// leaves none of them changed.
/// <para>
/// Deactivating an account ends every session it holds; activating ends none. An account already in the
/// requested state counts as succeeded and is not written, but one already inactive still has its sessions
/// ended, so repeating a deactivation whose session store was unreachable finishes the job.
/// </para>
/// </remarks>
sealed class UserBulkSetActiveEndpoint(AppDbContext dbContext,
                                       IUserChangeRules userChangeRules,
                                       ITenantAdministrationGuard tenantAdministrationGuard,
                                       ISessionRevocationService sessionRevocationService) : Endpoint<UserBulkSetActiveRequest, UserBulkSetActiveResponse>
{
    public override void Configure()
    {
        Post("bulk-set-active");
        Group<UsersGroup>();
        Permissions(Allow.User_Update);
    }

    public override async Task HandleAsync(UserBulkSetActiveRequest request, CancellationToken cancellationToken)
    {
        var isActive = request.IsActive!.Value;
        var response = new UserBulkSetActiveResponse();
        var users = await userChangeRules.SelectChangeableAsync(
            request.DistinctIds(), ErrorCodes.SystemCreatedUserCannotBeUpdated, response, cancellationToken);

        if (isActive)
        {
            await SetActiveAsync(users, isActive, cancellationToken);
        }
        else
        {
            var kept = await tenantAdministrationGuard.WithdrawAccountsAsync([.. users.Select(user => user.Id)], async lastAdministrators =>
            {
                users.RemoveAll(user => lastAdministrators.Contains(user.Id));
                await SetActiveAsync(users, isActive, cancellationToken);
            }, cancellationToken);

            foreach (var id in kept)
            {
                response.Skip(id, ErrorCodes.LastTenantAdministrator);
            }

            // Not cancellable: the change has committed, so the caller going away must not leave a
            // deactivated account signed in. All the accounts, not only the ones changed here: an earlier
            // attempt may have saved the change and then failed to reach the session store.
            var userIds = users.Select(user => user.Id).ToList();
            await sessionRevocationService.RevokeNowOrLaterAsync(service => service.RevokeUsersAsync(userIds, CancellationToken.None));
        }

        response.Succeeded = users.Count;
        await Send.ResponseAsync(response, cancellation: cancellationToken);
    }

    /// <summary>
    /// Saves the state on the accounts that are not in it already.
    /// </summary>
    private async Task SetActiveAsync(List<User> users, bool isActive, CancellationToken cancellationToken)
    {
        foreach (var user in users.Where(user => user.IsActive != isActive))
        {
            user.IsActive = isActive;

            // A new stamp on deactivation, so a refresh racing the revocation is withdrawn by the stamp re-check in TokenService.
            if (!isActive)
            {
                user.SecurityStamp = Guid.NewGuid();
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// Request payload containing the identifiers of the users to activate or deactivate.
/// </summary>
sealed class UserBulkSetActiveRequest : BulkRequestDto<Guid>
{
    /// <summary>
    /// The state to put the users in. Nullable so that a request leaving it out is refused rather than read
    /// as a deactivation.
    /// </summary>
    public bool? IsActive { get; set; }
}

/// <summary>
/// FluentValidation rules requiring an acceptable set of user identifiers and the state to put them in.
/// </summary>
sealed class UserBulkSetActiveValidator : Validator<UserBulkSetActiveRequest>
{
    public UserBulkSetActiveValidator()
    {
        Include(new BulkRequestDtoValidator<Guid>());
        RuleFor(x => x.IsActive).NotNull();
    }
}

/// <summary>
/// Response payload reporting how many users are now in the requested state and which were skipped.
/// </summary>
public sealed class UserBulkSetActiveResponse : BulkResponseDto<Guid>
{
}
