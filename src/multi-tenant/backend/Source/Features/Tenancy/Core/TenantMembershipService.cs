using System.Globalization;
using Backend.Features.Identity.Core;
using Backend.Features.Tenancy.Core.Entities;
using Backend.Features.Tenancy.Core.FeatureManagement;

namespace Backend.Features.Tenancy.Core;

/// <summary>
/// Owns who belongs to a tenant: whether an account holds a membership there, and the changes
/// that can be made to one - added, for an account that exists or a new one, re-roled, removed. A
/// membership carries no state beyond its own existence, so every question below is answered by the row and never by a status column: an
/// account is a member of a tenant while a membership row for the pair exists and has not been
/// removed, and a removed membership is soft-deleted, which is what makes re-adding the same account
/// an ordinary creation rather than a special case.
/// </summary>
/// <remarks>
/// Every member names the tenant it acts for and none of them reads the active tenant scope, because
/// membership is administered both from inside a tenant and from the platform, and the two must not
/// behave differently.
/// <para>
/// Removing a member and replacing a member's roles go through <see cref="ITenantAdministrationGuard"/>, which
/// refuses to leave the tenant with no tenant administrator.
/// </para>
/// <para>
/// A tenant's own lifecycle is not this service's question. An active membership is a live membership
/// row <c>and</c> a tenant that is neither suspended nor deleted, and the second half belongs to
/// <see cref="ITenantService"/>: a deleted tenant is not visible there at all, and a suspended one is
/// refused by the caller that must refuse it. That separation is deliberate - removing a member from
/// a suspended tenant is permitted, so a lookup here that quietly required the tenant to be active
/// would report a membership that exists as missing.
/// </para>
/// </remarks>
[AllowOutside]
public interface ITenantMembershipService
{
    /// <summary>
    /// Tells whether an account holds a membership of a tenant right now. A membership that was
    /// removed is soft-deleted and so is not one, which is what lets an account that once belonged to
    /// a tenant be added to it again without its earlier removal standing in the way.
    /// </summary>
    /// <param name="tenantId">The tenant being asked about.</param>
    /// <param name="userId">The account being asked about.</param>
    /// <param name="cancellationToken">Token used to cancel the read.</param>
    /// <returns><see langword="true"/> when the account is currently a member of that tenant.</returns>
    Task<bool> IsMemberAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The account's membership of a tenant, or <see langword="null"/> when it holds none - which an
    /// account that was removed from the tenant holds, exactly as one that never joined it does.
    /// </summary>
    /// <param name="tenantId">The tenant the membership belongs to.</param>
    /// <param name="userId">The account whose membership is read.</param>
    /// <param name="cancellationToken">Token used to cancel the read.</param>
    /// <returns>The membership, or <see langword="null"/> when there is none.</returns>
    /// <remarks>
    /// The row is tracked, so a caller may read the membership's identity and its per-tenant audit
    /// values from it - a membership's audit values are the tenant's own history of the account,
    /// distinct from the account's.
    /// </remarks>
    Task<TenantMembership?> GetAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes an account a member of a tenant and grants it exactly the roles named, and nothing else,
    /// inside that tenant. The account's memberships of other tenants, and the roles it holds there,
    /// lie outside everything this writes.
    /// </summary>
    /// <param name="tenantId">The tenant the account is joining.</param>
    /// <param name="userId">The account being made a member.</param>
    /// <param name="roleIds">The roles the new member is to hold in that tenant.</param>
    /// <param name="cancellationToken">Token used to cancel the reads and the writes.</param>
    /// <returns>
    /// The membership created and the roles it was actually granted, or the reason it was refused, in which case
    /// nothing is written: <see cref="ErrorCodes.TenantNotFound"/>, <see cref="ErrorCodes.DuplicateTenantMembership"/>
    /// or, for a role that is not the tenant's, <see cref="ErrorCodes.ReferencedRecordNotFound"/>.
    /// </returns>
    /// <remarks>
    /// The caller checks first that the account exists. The tenant, the membership and the roles are checked here
    /// with the tenant locked, whatever the caller checked before, because each may change while the lock is
    /// waited for.
    /// <para>
    /// A tenant that has no member yet gets one more role than was asked for: its system-created
    /// administrator role is added to the set, so that the first member of a tenant can always
    /// administer it and the last-administrator guard can never be violated at the moment a tenant
    /// gains its first member. That is why the granted roles are returned rather than assumed to be
    /// the ones supplied. For every later member the set is taken exactly as given.
    /// </para>
    /// </remarks>
    /// <para>
    /// The tenant's <c>Identity.MaxUserCount</c> limit is enforced here, inside the tenant lock, so two
    /// accounts joining at the same moment cannot both take the last seat. An account that would take
    /// the tenant past its limit is refused with <see cref="FeatureLimitExceededException"/> and nothing
    /// is written. A platform account takes no seat and is never refused on this ground.
    /// </para>
    Task<TenantMembershipAddResult> AddAsync(Guid tenantId, Guid userId, IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates an account as a member of a tenant: the account, the roles it is created with, its membership and
    /// its seat are stored together or not at all.
    /// </summary>
    /// <param name="tenantId">The tenant the new account joins.</param>
    /// <param name="roleIds">The roles of the tenant the account is created with, checked with the tenant locked.</param>
    /// <param name="createAccount">
    /// Creates and saves an ordinary account under the identifier it is given, holding the roles named and no
    /// others. It runs in the tenant's scope.
    /// </param>
    /// <param name="cancellationToken">Token used to cancel the reads, the writes and the transaction.</param>
    /// <returns>
    /// <see langword="null"/> when the account was created, or the reason it was not:
    /// <see cref="ErrorCodes.TenantNotFound"/> or <see cref="ErrorCodes.ReferencedRecordNotFound"/>.
    /// </returns>
    /// <exception cref="FeatureLimitExceededException">Every seat the tenant's <c>Identity.MaxUserCount</c> limit allows is taken; the account was not created.</exception>
    /// <remarks>
    /// The creation runs in a transaction opened here, with the tenant locked, so two accounts created at the same
    /// moment cannot both take the last seat. When it is refused or fails it is all rolled back and this scope's
    /// <see cref="AppDbContext"/> tracks nothing.
    /// <para>
    /// Unlike <see cref="AddAsync"/> it grants nothing of its own, not even to a tenant's first member.
    /// </para>
    /// </remarks>
    Task<ErrorCode?> AddNewAccountAsync(Guid tenantId, IReadOnlyCollection<Guid> roleIds, Func<Guid, Task> createAccount, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reports how many seats a tenant has taken and how many its <c>Identity.MaxUserCount</c> limit
    /// allows - the same reading <see cref="AddAsync"/> and <see cref="AddNewAccountAsync"/> enforce, so
    /// a screen showing it and the refusal it predicts cannot disagree.
    /// </summary>
    /// <param name="tenantId">The tenant being asked about.</param>
    /// <param name="cancellationToken">Token used to cancel the reads.</param>
    /// <returns>The seats taken, and the limit, or <see langword="null"/> when none applies.</returns>
    Task<TenantSeats> GetSeatsAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces a member's roles inside one tenant with exactly the set supplied, unless doing so
    /// would leave the tenant with no member holding tenant administration, in which case nothing is
    /// written at all. The member's roles in every other tenant are untouched, so a change made in
    /// one tenant never alters what the same account may do in another.
    /// </summary>
    /// <param name="tenantId">The tenant whose assignments are being replaced.</param>
    /// <param name="userId">The member whose assignments are being replaced.</param>
    /// <param name="roleIds">The roles the member is to hold in that tenant, and no others.</param>
    /// <param name="cancellationToken">Token used to cancel the reads and the writes.</param>
    /// <returns>
    /// <see cref="TenantMembershipChangeOutcome.Applied"/> when the replacement was persisted,
    /// <see cref="TenantMembershipChangeOutcome.MembershipNotFound"/> when the account is not a member
    /// of the tenant, <see cref="TenantMembershipChangeOutcome.LastTenantAdministrator"/> when the
    /// change was refused and rolled back, <see cref="TenantMembershipChangeOutcome.RoleNotFound"/> when a role
    /// named is not the tenant's, or <see cref="TenantMembershipChangeOutcome.ChangedMeanwhile"/> when
    /// another change to the member overtook it.
    /// </returns>
    /// <remarks>
    /// This ends no session, and a session keeps the grants it was created with. Once the change has committed,
    /// the caller ends the member's sessions in this tenant through
    /// <see cref="Identity.Core.Sessions.ISessionRevocationService"/>.
    /// <para>
    /// The membership row is written along with the assignments, so of two callers replacing the same
    /// member's roles at once the later one is refused instead of silently overwriting a set it never saw.
    /// </para>
    /// </remarks>
    Task<TenantMembershipChangeOutcome> ReplaceRolesAsync(Guid tenantId, Guid userId, IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces a member's roles inside one tenant as <see cref="ReplaceRolesAsync"/> does, as part of a change
    /// the caller is already making through <see cref="ITenantAdministrationGuard"/>.
    /// </summary>
    /// <param name="tenantId">The tenant whose assignments are being replaced, locked by the change under way.</param>
    /// <param name="userId">The member whose assignments are being replaced.</param>
    /// <param name="roleIds">The roles the member is to hold in that tenant, and no others.</param>
    /// <param name="seenRoleIds">The member's roles in that tenant as the caller read them before the tenant was locked.</param>
    /// <param name="cancellationToken">Token used to cancel the reads and the writes.</param>
    /// <returns>What became of it. On anything but <see cref="RoleReplacementOutcome.Applied"/> nothing was written, and the caller abandons its change.</returns>
    /// <exception cref="InvalidOperationException">No transaction is open.</exception>
    /// <remarks>
    /// When it changes the roles it saves the context, whatever else the caller has changed on it included. It
    /// writes the membership row then, so a <see cref="ReplaceRolesAsync"/> that overlapped it is refused. It ends
    /// no session either: the caller does, once its own change has committed.
    /// </remarks>
    Task<RoleReplacementOutcome> ReplaceRolesWithinChangeAsync(Guid tenantId, Guid userId, IReadOnlyCollection<Guid> roleIds, IReadOnlyCollection<Guid> seenRoleIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes a member from a tenant: the membership is revoked and the roles the member held inside
    /// that tenant are withdrawn, unless the removal would leave the tenant with no member holding
    /// tenant administration, in which case nothing is written at all. The user account itself, its
    /// memberships of other tenants and the roles it holds there all survive untouched.
    /// </summary>
    /// <param name="tenantId">The tenant the account is being removed from.</param>
    /// <param name="userId">The member being removed.</param>
    /// <param name="cancellationToken">Token used to cancel the reads and the writes.</param>
    /// <returns>
    /// <see cref="TenantMembershipChangeOutcome.Applied"/> when the removal was persisted,
    /// <see cref="TenantMembershipChangeOutcome.MembershipNotFound"/> when the account is not a member
    /// of the tenant, or <see cref="TenantMembershipChangeOutcome.LastTenantAdministrator"/> when the
    /// removal was refused and nothing was written.
    /// </returns>
    /// <remarks>
    /// This ends no session, and a session keeps the tenant and the grants it was created with. Once the removal
    /// has committed, the caller ends the member's sessions in this tenant through
    /// <see cref="Identity.Core.Sessions.ISessionRevocationService"/>; the ones in the account's other tenants
    /// go on working.
    /// </remarks>
    Task<TenantMembershipChangeOutcome> RemoveAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>
/// EF Core-backed implementation of <see cref="ITenantMembershipService"/>. Membership rows are
/// themselves tenant-scoped, so every read here relaxes tenant restriction by name and states the
/// tenant it means in its own predicate - the caller may be a platform administrator acting on a
/// tenant their session is not in, or acting in no tenant at all - while the soft-delete filter stays
/// in force throughout, which is what makes a removed membership keep nobody inside a tenant. The
/// role graph belongs to the identity slice and is reached only through the contracts that slice
/// publishes, so no account, role or assignment type is named here.
/// </summary>
[NoDirectUse]
public class TenantMembershipService(AppDbContext dbContext,
                                     ITenantAuthorizationService tenantAuthorizationService,
                                     ITenantAdministrationGuard tenantAdministrationGuard,
                                     ITenantLock tenantLock,
                                     ITenantContext tenantContext,
                                     IFeatureValueResolver featureValueResolver) : ITenantMembershipService
{
    /// <inheritdoc />
    public Task<bool> IsMemberAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default)
        => Memberships(tenantId)
            .AsNoTracking()
            .AnyAsync(membership => membership.UserId == userId, cancellationToken);

    /// <inheritdoc />
    public Task<TenantMembership?> GetAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default)
        => Memberships(tenantId)
            .FirstOrDefaultAsync(membership => membership.UserId == userId, cancellationToken);

    /// <inheritdoc />
    public async Task<TenantMembershipAddResult> AddAsync(Guid tenantId, Guid userId, IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken = default)
    {
        var grantedRoleIds = roleIds.Distinct().ToList();

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // Every membership change of a tenant is serialized against the tenant's own row, so two
        // accounts joining an empty tenant at the same moment cannot both be its first member. What the caller
        // checked may have changed while the lock was waited for, so it is asked here.
        if (await LockForJoiningAsync(tenantId, roleIds, userId, cancellationToken) is { } refusal)
        {
            return new TenantMembershipAddResult { Refusal = refusal };
        }

        // Counted inside the lock, so the seats counted cannot change before this membership is saved.
        if (!await tenantAuthorizationService.IsPlatformAccountAsync(userId, cancellationToken))
        {
            await EnsureSeatAvailableAsync(tenantId, cancellationToken);
        }

        // Asked inside the lock and before the new row exists, so "the tenant has no member" describes
        // the tenant as it stands rather than a state this very membership has already ended.
        var tenantHasNoMember = !await Memberships(tenantId).AsNoTracking().AnyAsync(cancellationToken);

        if (tenantHasNoMember)
        {
            // Provisioning is idempotent: a tenant that already has its administrator role has that
            // role's permissions reconciled rather than a second role created, so asking for it here
            // is safe whether the tenant was created a moment ago or a year ago.
            var administratorRoleId = await tenantAuthorizationService.ProvisionTenantAdministratorRoleAsync(tenantId, cancellationToken);

            if (!grantedRoleIds.Contains(administratorRoleId))
            {
                grantedRoleIds.Add(administratorRoleId);
            }
        }

        var membership = new TenantMembership { UserId = userId };

        // Inside the tenant's own scope the row is attributed to it on save, so the tenant is named
        // once here rather than written onto the row by hand - and the row is saved before the
        // assignments are replaced, because replacing them saves this context as well.
        using (tenantContext.BeginTenant(tenantId))
        {
            dbContext.TenantMemberships.Add(membership);
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        // Replacement rather than a plain grant, so that an account rejoining a tenant it was once
        // removed from ends up holding exactly the roles this request names: an assignment left over
        // from the membership it held before is revoked here rather than silently inherited.
        await tenantAuthorizationService.ReplaceTenantRoleAssignmentsAsync(tenantId, userId, grantedRoleIds, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return new TenantMembershipAddResult { Membership = membership, RoleIds = grantedRoleIds };
    }

    /// <inheritdoc />
    public async Task<ErrorCode?> AddNewAccountAsync(Guid tenantId, IReadOnlyCollection<Guid> roleIds, Func<Guid, Task> createAccount, CancellationToken cancellationToken = default)
    {
        ErrorCode? refusal = null;
        await dbContext.TryInTransactionAsync(async () =>
        {
            refusal = await LockForJoiningAsync(tenantId, roleIds, existingUserId: null, cancellationToken);
            if (refusal is not null)
            {
                return false;
            }

            // Counted inside the lock, so the seats counted cannot change before this membership is saved.
            await EnsureSeatAvailableAsync(tenantId, cancellationToken);

            using (tenantContext.BeginTenant(tenantId))
            {
                // Staged first, so that the save storing the account stores its membership too: the audit log
                // records an account in the tenant's log only when it is a member as it is saved.
                var userId = Guid.CreateVersion7();
                dbContext.TenantMemberships.Add(new TenantMembership { UserId = userId });
                await createAccount(userId);
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            return true;
        }, cancellationToken);

        return refusal;
    }

    /// <inheritdoc />
    public async Task<TenantSeats> GetSeatsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        // A value that will not read as a positive number imposes no limit: the management screen
        // validates what it stores, so such a value is a mistake someone made, and refusing every new
        // account over it would be the wrong way to find out.
        var values = await featureValueResolver.ResolveAsync(FeatureTarget.ForTenant(tenantId), cancellationToken);
        long? limit = long.TryParse(values.GetOrNull(FeatureNames.Identity_MaxUserCount), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                      && parsed > 0
            ? parsed
            : null;

        return new TenantSeats
        {
            Used = await tenantAuthorizationService.CountTenantSeatsAsync(tenantId, cancellationToken),
            Limit = limit
        };
    }

    /// <inheritdoc />
    public async Task<TenantMembershipChangeOutcome> ReplaceRolesAsync(Guid tenantId, Guid userId, IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken = default)
    {
        // Read before the lock is waited for, so that the row's concurrency token dates from before whatever
        // change this one waits behind.
        if (await GetAsync(tenantId, userId, cancellationToken) is null)
        {
            return TenantMembershipChangeOutcome.MembershipNotFound;
        }

        try
        {
            var outcome = RoleReplacementOutcome.Applied;
            var allowed = await tenantAdministrationGuard.TryChangeTenantAsync(tenantId, async () =>
            {
                outcome = await ReplaceRolesUnderLockAsync(tenantId, userId, roleIds, seenRoleIds: null, cancellationToken);
            }, cancellationToken);

            return outcome switch
            {
                RoleReplacementOutcome.AccountNotFound => TenantMembershipChangeOutcome.MembershipNotFound,
                RoleReplacementOutcome.RoleNotFound => TenantMembershipChangeOutcome.RoleNotFound,
                RoleReplacementOutcome.ChangedMeanwhile => TenantMembershipChangeOutcome.ChangedMeanwhile,
                _ => allowed ? TenantMembershipChangeOutcome.Applied : TenantMembershipChangeOutcome.LastTenantAdministrator
            };
        }
        catch (DbUpdateConcurrencyException)
        {
            return TenantMembershipChangeOutcome.ChangedMeanwhile;
        }
    }

    /// <inheritdoc />
    public async Task<RoleReplacementOutcome> ReplaceRolesWithinChangeAsync(Guid tenantId, Guid userId, IReadOnlyCollection<Guid> roleIds, IReadOnlyCollection<Guid> seenRoleIds, CancellationToken cancellationToken = default)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A member's roles are replaced within a change only inside its transaction.");
        }

        return await ReplaceRolesUnderLockAsync(tenantId, userId, roleIds, seenRoleIds, cancellationToken);
    }

    /// <summary>
    /// The one place a member's roles are replaced. The tenant is locked by the change under way. The roles first
    /// seen are <see langword="null"/> when the membership was read then instead, whose token tells as much.
    /// </summary>
    private async Task<RoleReplacementOutcome> ReplaceRolesUnderLockAsync(Guid tenantId, Guid userId, IReadOnlyCollection<Guid> roleIds, IReadOnlyCollection<Guid>? seenRoleIds, CancellationToken cancellationToken)
    {
        // A membership this unit of work read before the lock keeps the token it was read with, which is what
        // makes the save below fail when somebody wrote the row in between. A deleted account leaves its
        // membership row behind, so the account is asked for too.
        var membership = await GetAsync(tenantId, userId, cancellationToken);
        if (membership is null || !await tenantAuthorizationService.UserExistsAsync(userId, cancellationToken))
        {
            return RoleReplacementOutcome.AccountNotFound;
        }

        // Asked under the lock, because a role deleted while it was waited for would be dropped without a word.
        if (!await tenantAuthorizationService.AllRolesBelongToTenantAsync(tenantId, roleIds, cancellationToken))
        {
            return RoleReplacementOutcome.RoleNotFound;
        }

        if (seenRoleIds is not null)
        {
            var heldRoleIds = (await tenantAuthorizationService.GetTenantRoleIdsAsync(tenantId, userId, cancellationToken)).ToHashSet();
            if (!heldRoleIds.SetEquals(seenRoleIds))
            {
                return RoleReplacementOutcome.ChangedMeanwhile;
            }

            // Nothing to replace, so the membership row is left alone too: writing it would refuse a
            // member-screen save over a change that never touched the roles.
            if (heldRoleIds.SetEquals(roleIds))
            {
                return RoleReplacementOutcome.Applied;
            }
        }

        await tenantAuthorizationService.ReplaceTenantRoleAssignmentsAsync(tenantId, userId, roleIds, cancellationToken);

        // The membership row is written with the assignments rather than left alone: it is what the
        // concurrency token sits on, so a second caller replacing the same member's roles at the same
        // moment loses visibly instead of overwriting a set it never saw. The audit stamp it takes is
        // also how a change is recorded against a membership that carries no state of its own.
        dbContext.TenantMemberships.Update(membership);
        await dbContext.SaveChangesAsync(cancellationToken);

        return RoleReplacementOutcome.Applied;
    }

    /// <inheritdoc />
    public async Task<TenantMembershipChangeOutcome> RemoveAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default)
    {
        var membership = await GetAsync(tenantId, userId, cancellationToken);
        if (membership is null)
        {
            return TenantMembershipChangeOutcome.MembershipNotFound;
        }

        var applied = await tenantAdministrationGuard.TryChangeTenantAsync(tenantId, async () =>
        {
            // Soft-deleted rather than erased: the row is retained as the record that this account was
            // once a member, it stops satisfying every membership read from this moment on, and the
            // partial unique index skips it, so the same account may be added to this tenant again.
            dbContext.TenantMemberships.Remove(membership);
            await dbContext.SaveChangesAsync(cancellationToken);

            // Access to the tenant's data goes with the membership, so the roles that conferred it are
            // withdrawn too. Only this tenant's roles are in the set being emptied, which is what leaves
            // the account, its memberships of other tenants and everything it may do inside them intact.
            await tenantAuthorizationService.ReplaceTenantRoleAssignmentsAsync(tenantId, userId, [], cancellationToken);
        }, cancellationToken);

        return applied ? TenantMembershipChangeOutcome.Applied : TenantMembershipChangeOutcome.LastTenantAdministrator;
    }

    /// <summary>
    /// Locks a tenant an account is joining, and only then checks what the joining rests on.
    /// </summary>
    /// <param name="tenantId">The tenant being joined.</param>
    /// <param name="roleIds">The roles the account is to hold there.</param>
    /// <param name="existingUserId">The account, or <see langword="null"/> when it is yet to be created.</param>
    /// <param name="cancellationToken">Token used to cancel the reads.</param>
    /// <returns>The reason to refuse, or <see langword="null"/> when there is none.</returns>
    private async Task<ErrorCode?> LockForJoiningAsync(Guid tenantId, IReadOnlyCollection<Guid> roleIds, Guid? existingUserId, CancellationToken cancellationToken)
    {
        if ((await tenantLock.AcquireAsync([tenantId], cancellationToken)).Count == 0)
        {
            return ErrorCodes.TenantNotFound;
        }

        if (existingUserId is { } userId && await IsMemberAsync(tenantId, userId, cancellationToken))
        {
            return ErrorCodes.DuplicateTenantMembership;
        }

        return await tenantAuthorizationService.AllRolesBelongToTenantAsync(tenantId, roleIds, cancellationToken)
            ? null
            : ErrorCodes.ReferencedRecordNotFound;
    }

    /// <summary>
    /// The live memberships of one tenant. Tenant restriction is relaxed by name and the tenant is
    /// stated in the predicate instead, so this reads the same for a caller acting inside the tenant
    /// and for one acting on it from the platform; the soft-delete filter stays in force, so removed
    /// memberships are absent from every question asked through it.
    /// </summary>
    /// <param name="tenantId">The tenant whose memberships are read.</param>
    /// <returns>A composable query over that tenant's live memberships.</returns>
    private IQueryable<TenantMembership> Memberships(Guid tenantId)
        => dbContext.TenantMemberships
            .AcrossAllTenants()
            .Where(membership => membership.TenantId == tenantId);

    /// <summary>
    /// Refuses when the tenant already holds as many accounts as its plan allows. The limit is resolved
    /// for the tenant named rather than for the one the request acts in, because a platform
    /// administrator adds members to a tenant their session is not in - and the limit is a fact about
    /// the tenant, so it binds that administrator exactly as it binds the tenant's own.
    /// </summary>
    /// <param name="tenantId">The tenant a seat is wanted in.</param>
    /// <param name="cancellationToken">Token used to cancel the reads.</param>
    /// <exception cref="FeatureLimitExceededException">Every seat is taken.</exception>
    /// <remarks>
    /// Call it only with the tenant locked, so the seats counted cannot change before the caller writes.
    /// </remarks>
    private async Task EnsureSeatAvailableAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var seats = await GetSeatsAsync(tenantId, cancellationToken);
        if (seats.IsFull)
        {
            throw new FeatureLimitExceededException(FeatureNames.Identity_MaxUserCount, seats.Limit!.Value);
        }
    }
}

/// <summary>
/// The membership created by <see cref="ITenantMembershipService.AddAsync"/>, together with the roles
/// it was granted. The two are returned as a pair because the granted set is not always the set that
/// was asked for: the first member of a tenant is also given that tenant's administrator role, and
/// the caller reports what was actually granted rather than what it requested.
/// </summary>
public sealed class TenantMembershipAddResult
{
    /// <summary>
    /// Gets the reason the account was not added, or <see langword="null"/> when it was. Nothing else here is set
    /// when there is one.
    /// </summary>
    public ErrorCode? Refusal { get; init; }

    /// <summary>
    /// Gets the membership row that was created, carrying its assigned identity and audit values.
    /// </summary>
    public TenantMembership Membership { get; init; } = null!;

    /// <summary>
    /// Gets the roles the new member holds in the tenant, without duplicates.
    /// </summary>
    public List<Guid> RoleIds { get; init; } = [];
}

/// <summary>
/// The seats a tenant has taken and the number its plan allows, as
/// <see cref="ITenantMembershipService.GetSeatsAsync"/> reports them.
/// </summary>
[AllowOutside]
public sealed class TenantSeats
{
    /// <summary>
    /// Gets the number of accounts holding a seat. Platform accounts take none.
    /// </summary>
    public int Used { get; init; }

    /// <summary>
    /// Gets the number of seats the plan allows, or <see langword="null"/> when no limit applies.
    /// </summary>
    public long? Limit { get; init; }

    /// <summary>
    /// Gets a value indicating whether every seat the plan allows is taken, so another account would be refused.
    /// </summary>
    public bool IsFull => Limit is { } limit && Used >= limit;
}
