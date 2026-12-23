using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Sessions;

namespace Backend.Features.Identity.Endpoints.Users;

/// <summary>
/// This endpoint that handles <c>POST /users/bulk-delete</c> to remove many users at once.
/// </summary>
/// <remarks>
/// An account the caller cannot see - another tenant's, or a platform account named from inside a tenant - is
/// skipped exactly as an identifier that does not exist. The caller's own account, a
/// system-created one and one shared beyond the tenant being acted in are skipped with their own codes. The
/// accounts that may be deleted are saved together, so an unexpected failure leaves none of them changed.
/// </remarks>
sealed class UserBulkDeleteEndpoint(AppDbContext dbContext,
                                    IUserChangeRules userChangeRules,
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
            dbContext.Users.RemoveRange(users);
            await dbContext.SaveChangesAsync(cancellationToken);

            // Not cancellable: the deletion has committed, so the caller going away must not leave a deleted
            // account signed in.
            await sessionRevocationService.RevokeUsersAsync([.. users.Select(user => user.Id)], CancellationToken.None);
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
