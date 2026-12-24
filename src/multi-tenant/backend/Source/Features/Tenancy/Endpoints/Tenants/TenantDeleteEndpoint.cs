using Backend.Features.Identity.Core.Sessions;
using Backend.Features.Tenancy.Core;

namespace Backend.Features.Tenancy.Endpoints.Tenants;

/// <summary>
/// This endpoint that handles <c>DELETE /tenants/{id}</c> to retire a tenant, refusing the
/// system-created bootstrap tenant. The tenant is soft-deleted: its row and everything attributed to
/// it stay in storage and simply stop being reachable.
/// </summary>
/// <remarks>
/// A tenant is the scope rather than a row inside one, so this endpoint needs no active tenant and
/// authorizes the tenant it addresses itself: a tenant that never existed, one already deleted and
/// one the caller may not see are all refused with the same message and the same
/// <see cref="ErrorCodes.TenantNotFound"/>, so the response never betrays that the tenant exists for
/// somebody else. Once the deletion is saved, every session acting in the tenant is ended: access
/// tokens answer 401 on the next request and refresh tokens are refused. Sessions in other tenants
/// and in platform scope are untouched.
/// </remarks>
sealed class TenantDeleteEndpoint(ITenantService tenantService, AppDbContext dbContext, ISessionRevocationService sessionRevocationService)
    : Endpoint<TenantDeleteRequest, TenantDeleteResponse>
{
    public override void Configure()
    {
        Delete("{id}");
        Group<TenantsGroup>();
        Permissions(Allow.Tenant_Delete);
    }

    public override async Task HandleAsync(TenantDeleteRequest request, CancellationToken cancellationToken)
    {
        // Visibility first, read through the service so this surface agrees with the list and the
        // read about which tenants exist for this caller at all.
        var entity = await tenantService.GetByIdAsync(request.Id, cancellationToken);
        if (entity == null)
        {
            this.ThrowError(ErrorCodes.TenantNotFound);
        }

        // The bootstrap tenant that every pre-existing row was attributed to cannot be deleted: the
        // seeded data and the upgrade path are pinned to it.
        if (entity.SystemCreated)
        {
            this.ThrowError(ErrorCodes.SystemCreatedTenantCannotBeModified);
        }

        // Removing an ISoftDelete entity is turned into a soft delete by AppDbContext, so the row is
        // retained with its identifier still reserved while the soft-delete query filter takes it out
        // of every query - and the tenant filter then takes everything attributed to it out too.
        dbContext.Tenants.Remove(entity);
        await dbContext.SaveChangesAsync(cancellationToken);
        await sessionRevocationService.RevokeNowOrLaterAsync(service => service.RevokeTenantAsync(entity.Id, CancellationToken.None));

        await Send.ResponseAsync(new() { Success = true }, cancellation: cancellationToken);
    }
}

/// <summary>
/// Request payload identifying the tenant to delete by id.
/// </summary>
sealed class TenantDeleteRequest : BaseDto<Guid>
{
}

/// <summary>
/// FluentValidation rules requiring a non-empty id for tenant deletion.
/// </summary>
sealed class TenantDeleteValidator : Validator<TenantDeleteRequest>
{
    public TenantDeleteValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
    }
}

/// <summary>
/// Response payload indicating the outcome of a tenant deletion attempt.
/// </summary>
public sealed class TenantDeleteResponse
{
    public bool Success { get; set; }
    public string Message { get; set; } = null!;
}