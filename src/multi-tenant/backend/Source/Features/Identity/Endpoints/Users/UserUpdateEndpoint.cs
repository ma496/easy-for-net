using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Core.Sessions;
using Backend.Features.Tenancy.Core;

namespace Backend.Features.Identity.Endpoints.Users;

/// <summary>
/// This endpoint that handles <c>PUT /users/{id}</c> to update a user's profile, active state, and role memberships.
/// </summary>
/// <remarks>
/// A session carries the grants it was minted with, so once the change has committed the sessions it
/// invalidates are ended: deactivating the account ends every session it holds, and changing its roles
/// ends its sessions in the scope those roles belong to - the tenant being acted in, or platform scope.
/// A change that would leave a tenant with no tenant administrator is refused.
/// <para>
/// The profile, the active state and the roles are one change: when another change to the account's roles or
/// active state overtook this one, all of it is refused with <see cref="ErrorCodes.ConcurrentModification"/>. One
/// to its profile is kept instead, unless this request changes the same field, and the answer reports it.
/// </para>
/// </remarks>
sealed class UserUpdateEndpoint(IUserService userService,
                                AppDbContext dbContext,
                                IUserChangeRules userChangeRules,
                                ITenantMembershipService tenantMembershipService,
                                ITenantAuthorizationService tenantAuthorizationService,
                                ITenantContext tenantContext,
                                ITenantAdministrationGuard tenantAdministrationGuard,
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
        // The account is read from the set the caller may administer, so one holding no membership of
        // the tenant being acted in answers exactly as an account that does not exist does, and nothing
        // below runs against it. A platform administrator administers every account.
        var entity = await userService.TenantUsers()
            .FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken);
        if (entity == null)
        {
            await Send.NotFoundAsync(cancellationToken);
            return;
        }

        // The fields written below are the account's own rather than this tenant's view of it, so a
        // system-created account, or one shared beyond the tenant being acted in, is refused.
        if (await userChangeRules.FindRefusalAsync(entity, ErrorCodes.SystemCreatedUserCannotBeUpdated, cancellationToken) is { } refusal)
        {
            this.ThrowError(refusal);
        }

        // The roles this endpoint may hand out and take away are the ones of the scope being acted in and no
        // others.
        var scopeTenantId = tenantContext.CurrentTenantId;
        var seenRoleIds = scopeTenantId is { } seenTenantId
            ? await tenantAuthorizationService.GetTenantRoleIdsAsync(seenTenantId, entity.Id, cancellationToken)
            : await userService.GetPlatformRoleIdsAsync(entity.Id, cancellationToken);
        var seenIsActive = entity.IsActive;
        var requestedRoleIds = request.Roles.Distinct().ToList();
        var changesRoles = !requestedRoleIds.ToHashSet().SetEquals(seenRoleIds);

        var requestMapper = new UserUpdateRequestMapper();
        requestMapper.Update(request, entity);

        // A new stamp on deactivation, so a refresh racing the revocation below is withdrawn by the stamp re-check in SessionIssuer.
        if (seenIsActive && !entity.IsActive)
        {
            entity.SecurityStamp = Guid.NewGuid();
        }

        if (changesRoles)
        {
            userService.MarkUpdated(entity);
        }

        // The active state and the roles are compared with the ones read above only now, under the locks, so a
        // change made in between is seen. The account is locked as well as its tenants, because activating one
        // locks no tenant. The save that stores the roles stores the profile with them, as one audit entry.
        var outcome = RoleReplacementOutcome.Applied;
        var allowed = await tenantAdministrationGuard.TryChangeAccountAsync(entity.Id, async () =>
        {
            outcome = await userService.LockAndReadActiveStateAsync(entity.Id, cancellationToken) switch
            {
                null => RoleReplacementOutcome.AccountNotFound,
                { } isActive when isActive != seenIsActive => RoleReplacementOutcome.ChangedMeanwhile,
                _ => scopeTenantId is { } tenantId
                    ? await tenantMembershipService.ReplaceRolesWithinChangeAsync(tenantId, entity.Id, requestedRoleIds, seenRoleIds, cancellationToken)
                    : await userService.ReplacePlatformRolesAsync(entity.Id, requestedRoleIds, seenRoleIds, cancellationToken)
            };
            if (outcome == RoleReplacementOutcome.Applied)
            {
                await userService.UpdateAsync(entity);

                // What somebody else changed meanwhile was kept, so the answer is read rather than assumed.
                await dbContext.Entry(entity).ReloadAsync(cancellationToken);
            }
            else
            {
                // Nothing was written, and the edits above are dropped so that no later save stores them.
                dbContext.ChangeTracker.Clear();
            }
        }, cancellationToken);

        if (outcome == RoleReplacementOutcome.AccountNotFound)
        {
            await Send.NotFoundAsync(cancellationToken);
            return;
        }

        // A role belonging to another tenant is not found, exactly as a role that does not exist, or no longer
        // does, is not, and all are refused the same way.
        if (outcome == RoleReplacementOutcome.RoleNotFound)
        {
            this.ThrowError(x => x.Roles, ErrorCodes.ReferencedRecordNotFound);
        }

        if (outcome == RoleReplacementOutcome.ChangedMeanwhile)
        {
            this.ThrowError(ErrorCodes.ConcurrentModification);
        }

        if (!allowed)
        {
            this.ThrowError(ErrorCodes.LastTenantAdministrator);
        }

        // Only after the change is saved, so a refused or failed update revokes nothing. The roles just
        // replaced are the ones of the scope being acted in, so its sessions carry the stale grants.
        if (!entity.IsActive)
        {
            await sessionRevocationService.RevokeNowOrLaterAsync(service => service.RevokeUserAsync(entity.Id, CancellationToken.None));
        }
        else if (changesRoles)
        {
            await sessionRevocationService.RevokeNowOrLaterAsync(service => service.RevokeUserInScopeAsync(entity.Id, scopeTenantId, CancellationToken.None));
        }

        var responseMapper = new UserUpdateResponseMapper();
        var response = responseMapper.Map(entity);
        // The roles echoed back are the tenant's own - the set just written - rather than every
        // assignment the account holds, so the response never names another tenant's role.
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
/// role ids are filled in by the endpoint rather than mapped, because only the roles the caller may see
/// are echoed back.
/// </summary>
[Mapper(RequiredMappingStrategy = RequiredMappingStrategy.Target)]
public partial class UserUpdateResponseMapper
{
    [MapperIgnoreTarget(nameof(UserUpdateResponse.Roles))]
    public partial UserUpdateResponse Map(User entity);
}


