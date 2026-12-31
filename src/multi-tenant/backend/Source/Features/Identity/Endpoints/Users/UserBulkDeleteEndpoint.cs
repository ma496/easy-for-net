using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Sessions;

namespace Backend.Features.Identity.Endpoints.Users;

/// <summary>
/// This endpoint that handles <c>POST /users/bulk-delete</c> to remove many users at once.
/// </summary>
/// <remarks>
/// An account the caller cannot see - another tenant's, or a platform account named from inside a tenant - is
/// skipped exactly as an identifier that does not exist. The caller's own account, a
/// system-created one, one shared beyond the tenant being acted in and the last administrator left to a tenant
/// are skipped with their own codes. The accounts that may be deleted are saved together, so an unexpected failure
/// leaves none of them changed.
/// </remarks>
sealed class UserBulkDeleteEndpoint(AppDbContext dbContext,
                                    IUserChangeRules userChangeRules,
                                    ITenantAdministrationGuard tenantAdministrationGuard,
                                    ISessionRevocationService sessionRevocationService) : Endpoint<UserBulkDeleteRequest, UserBulkDeleteResponse>
{
    public override void Configure()
    {
        Post("bulk-delete");
        Group<UsersGroup>();
        Permissions(Allow.User_Delete);
    }

    public override async Task HandleAsync(UserBulkDeleteRequest request, CancellationToken cancellationToken)
    {
        var response = new UserBulkDeleteResponse();
        var users = await userChangeRules.SelectChangeableAsync(
            request.DistinctIds(), ErrorCodes.SystemCreatedUserCannotBeDeleted, response, cancellationToken);

        if (users.Count > 0)
        {
            var kept = await tenantAdministrationGuard.WithdrawAccountsAsync([.. users.Select(user => user.Id)], async lastAdministrators =>
            {
                users.RemoveAll(user => lastAdministrators.Contains(user.Id));
                dbContext.Users.RemoveRange(users);
                await dbContext.SaveChangesAsync(cancellationToken);
            }, cancellationToken);

            foreach (var id in kept)
            {
                response.Skip(id, ErrorCodes.LastTenantAdministrator);
            }

            var userIds = users.Select(user => user.Id).ToList();
            await sessionRevocationService.RevokeNowOrLaterAsync(service => service.RevokeUsersAsync(userIds, CancellationToken.None));
        }

        response.Succeeded = users.Count;
        await Send.ResponseAsync(response, cancellation: cancellationToken);
    }
}

/// <summary>
/// Request payload containing the identifiers of the users to delete.
/// </summary>
sealed class UserBulkDeleteRequest : BulkRequestDto<Guid>
{
}

/// <summary>
/// FluentValidation rules requiring an acceptable set of user identifiers.
/// </summary>
sealed class UserBulkDeleteValidator : Validator<UserBulkDeleteRequest>
{
    public UserBulkDeleteValidator()
    {
        Include(new BulkRequestDtoValidator<Guid>());
    }
}

/// <summary>
/// Response payload reporting how many users were deleted and which were skipped.
/// </summary>
public sealed class UserBulkDeleteResponse : BulkResponseDto<Guid>
{
}
