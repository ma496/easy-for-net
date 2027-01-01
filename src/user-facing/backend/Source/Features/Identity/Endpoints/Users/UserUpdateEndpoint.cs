using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Core.Sessions;

namespace Backend.Features.Identity.Endpoints.Users;

/// <summary>
/// This endpoint that handles <c>PUT /users/{id}</c> to update a user's profile, active state, and role memberships.
/// </summary>
/// <remarks>
/// A session carries the grants it was minted with, so once the change has committed the sessions it
/// invalidates are ended: deactivating the account ends every session it holds, and changing its roles
/// ends its sessions too.
/// <para>
/// The roles and the active state are compared and written under a lock on the account's row. When they are no
/// longer what they were as the request began, somebody else changed them meanwhile: the save is refused whole with
/// <see cref="ErrorCodes.ConcurrentModification"/> rather than mixed with theirs. A change somebody made to the
/// profile is kept instead, unless this request changes the same field, and the answer reports it.
/// </para>
/// </remarks>
sealed class UserUpdateEndpoint(IUserService userService,
                                AppDbContext dbContext,
                                IUserChangeRules userChangeRules,
                                ISessionRevocationService sessionRevocationService)
    : Endpoint<UserUpdateRequest, UserUpdateResponse>
{
    public override void Configure()
    {
        Put("{id}");
        Group<UsersGroup>();
        Permissions(Allow.User_Update);
    }

    public override async Task HandleAsync(UserUpdateRequest request, CancellationToken cancellationToken)
    {
        var entity = await userService.Users()
            .FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken);
        if (entity == null)
        {
            await Send.NotFoundAsync(cancellationToken);
            return;
        }

        if (userChangeRules.FindRefusal(entity, ErrorCodes.SystemCreatedUserCannotBeUpdated) is { } refusal)
        {
            this.ThrowError(refusal);
        }

        var requestedRoleIds = request.Roles.Distinct().ToList();
        var seenRoleIds = await userService.GetRoleIdsAsync(entity.Id, cancellationToken);
        var seenIsActive = entity.IsActive;
        var changesRoles = !requestedRoleIds.ToHashSet().SetEquals(seenRoleIds);

        await using (var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken))
        {
            if (await userService.LockAndReadActiveStateAsync(entity.Id, cancellationToken) is not { } isActive)
            {
                // Deleted since it was read above.
                await Send.NotFoundAsync(cancellationToken);
                return;
            }

            var existingRoleCount = await dbContext.Roles
                .AsNoTracking()
                .CountAsync(role => requestedRoleIds.Contains(role.Id), cancellationToken);
            if (existingRoleCount != requestedRoleIds.Count)
            {
                this.ThrowError(x => x.Roles, ErrorCodes.ReferencedRecordNotFound);
            }

            // Only the roles and the active state are read again. The account keeps what it was read with, so that a
            // change somebody else made to its other columns while this waited is not taken for one of this request's.
            var heldRoleIds = await userService.GetRoleIdsAsync(entity.Id, cancellationToken);
            if (isActive != seenIsActive || !heldRoleIds.ToHashSet().SetEquals(seenRoleIds))
            {
                this.ThrowError(ErrorCodes.ConcurrentModification);
            }

            var requestMapper = new UserUpdateRequestMapper();
            requestMapper.Update(request, entity);

            // An assignment to a deleted role is in neither set, and is left alone.
            if (changesRoles)
            {
                var withdrawnRoleIds = heldRoleIds.Except(requestedRoleIds).ToList();
                dbContext.UserRoles.RemoveRange(await dbContext.UserRoles
                    .Where(userRole => userRole.UserId == entity.Id && withdrawnRoleIds.Contains(userRole.RoleId))
                    .ToListAsync(cancellationToken));
                dbContext.UserRoles.AddRange(requestedRoleIds
                    .Except(heldRoleIds)
                    .Select(roleId => new UserRole { UserId = entity.Id, RoleId = roleId }));
                userService.MarkUpdated(entity);
            }

            // A new stamp on deactivation, so a refresh racing the revocation below is withdrawn by the stamp re-check in SessionIssuer.
            if (seenIsActive && !entity.IsActive)
            {
                entity.SecurityStamp = Guid.NewGuid();
            }

            await userService.UpdateAsync(entity);

            // What somebody else changed meanwhile was kept, so the answer is read rather than assumed.
            await dbContext.Entry(entity).ReloadAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        // Only after the change has committed, so a refused or failed update revokes nothing.
        if (!entity.IsActive || changesRoles)
        {
            await sessionRevocationService.RevokeNowOrLaterAsync(service => service.RevokeUserAsync(entity.Id, CancellationToken.None));
        }

        var responseMapper = new UserUpdateResponseMapper();
        var response = responseMapper.Map(entity);
        response.Roles = requestedRoleIds;
        await Send.ResponseAsync(response, cancellation: cancellationToken);
    }

}

/// <summary>
/// Request payload for updating an existing user, including the new set of role assignments.
/// </summary>
public sealed class UserUpdateRequest : BaseDto<Guid>
{
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public bool IsActive { get; set; }
    public List<Guid> Roles { get; set; } = [];
}

/// <summary>
/// FluentValidation rules for an update-user request, requiring at least one role and length-bounding optional name fields.
/// </summary>
sealed class UserUpdateValidator : Validator<UserUpdateRequest>
{
    public UserUpdateValidator()
    {
        RuleFor(x => x.FirstName).MinimumLength(3).MaximumLength(50).When(x => !x.FirstName.IsNullOrEmpty());
        RuleFor(x => x.LastName).MinimumLength(3).MaximumLength(50).When(x => !x.LastName.IsNullOrEmpty());
        RuleFor(x => x.Roles).NotEmpty();
    }
}

/// <summary>
/// Response payload returned after a successful user update, echoing the user's id and updated fields.
/// </summary>
public sealed class UserUpdateResponse : BaseDto<Guid>
{
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public bool IsActive { get; set; }
    public List<Guid> Roles { get; set; } = [];
}

/// <summary>
/// This mapper that updates a <see cref="User"/> entity in-place from a <see cref="UserUpdateRequest"/>, ignoring the role list which is handled separately.
/// </summary>
[Mapper(RequiredMappingStrategy = RequiredMappingStrategy.Source)]
public partial class UserUpdateRequestMapper
{
    [MapperIgnoreSource(nameof(UserUpdateRequest.Roles))]
    public partial void Update(UserUpdateRequest request, User entity);
}

/// <summary>
/// This mapper that projects a <see cref="User"/> entity into a <see cref="UserUpdateResponse"/>. The
/// role ids are filled in by the endpoint rather than mapped: the set just written is echoed back.
/// </summary>
[Mapper(RequiredMappingStrategy = RequiredMappingStrategy.Target)]
public partial class UserUpdateResponseMapper
{
    [MapperIgnoreTarget(nameof(UserUpdateResponse.Roles))]
    public partial UserUpdateResponse Map(User entity);
}
