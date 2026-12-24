using Backend.Features.Audit.Core;
using Backend.Features.Identity.Core.Sessions;

namespace Backend.Features.Identity.Core;

/// <summary>
/// The tenant a session acts in, as the entry of an event that enters or leaves it says it. It matters for a
/// platform account, whose entries are all in the platform's log.
/// </summary>
static class SessionAuditFields
{
    /// <summary>The field naming the tenant, by its identifier.</summary>
    public const string Tenant = "tenant";

    /// <summary>The tenant a new session acts in, if any. It never says which tenant the account came from.</summary>
    public static AuditFieldChange[] Entered(SessionRecord session)
        => session.TenantIdentifier is { } identifier ? [AuditFieldChange.Value(Tenant, null, identifier)] : [];

    /// <summary>The tenant a session that is gone acted in. It never says where the account went next.</summary>
    public static AuditFieldChange[] Left(SessionRecord session)
        => session.TenantIdentifier is { } identifier ? [AuditFieldChange.Value(Tenant, identifier, null)] : [];
}
