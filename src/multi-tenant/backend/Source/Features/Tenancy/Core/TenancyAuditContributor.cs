using Backend.Features.Audit.Core;
using Backend.Features.Identity.Core;
using Backend.Features.Tenancy.Core.Entities;

namespace Backend.Features.Tenancy.Core;

/// <summary>
/// Names a membership's entry by its account's username, which the membership row does not hold, and puts
/// a tenant's own entry in that tenant's log.
/// </summary>
/// <param name="accountNameLookup">Names the accounts, which belong to another slice.</param>
sealed class TenancyAuditContributor(IAccountNameLookup accountNameLookup) : IAuditContributor
{
    /// <inheritdoc />
    public async Task ContributeAsync(AuditSave save, CancellationToken cancellationToken)
    {
        // A tenant row names no tenant, being one, so it would land in whichever tenant the session is in.
        // Signing up a new tenant while signed in to another must not tell the other about it.
        foreach (var draft in save.Of<Tenant>())
        {
            if (draft.Row?.Entity is Tenant tenant)
            {
                draft.TenantId = save.LogTenant(tenant.Id);
            }
        }

        // Replacing a member's roles saves the membership with nothing changed, which writes no entry
        // and needs no name.
        var memberships = save.Of<TenantMembership>()
            .Where(draft => draft.Row is not null && (draft.Action != AuditAction.Updated || draft.Fields.Count > 0))
            .Select(draft => (Draft: draft, ((TenantMembership)draft.Row!.Entity).UserId))
            .ToList();
        if (memberships.Count == 0)
        {
            return;
        }

        var accounts = await accountNameLookup.FindAsync(
            save.DbContext, memberships.Select(membership => membership.UserId).ToHashSet(), cancellationToken);
        foreach (var (draft, userId) in memberships)
        {
            draft.EntityName = accounts.GetValueOrDefault(userId)?.Username;
        }
    }
}
