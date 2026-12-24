using Backend.ShareData.Entities;
using Backend.Features.Identity.Core.Sessions;
using Backend.Features.Tenancy.Core.Entities;
using Backend.Features.Tenancy.Core;
using Backend.Settings;

namespace Backend.Features.Tenancy.Endpoints.Tenants;

/// <summary>
/// This endpoint that handles <c>PUT /tenants/{id}</c> to rename a tenant - its display name, its
/// url-safe identifier, or both - refusing the system-created bootstrap tenant and an identifier
/// another tenant already holds.
/// </summary>
/// <remarks>
/// A tenant is the scope rather than a row inside one, so this endpoint needs no active tenant and
/// authorizes the tenant it addresses itself: a tenant the caller may not see is refused exactly as
/// an absent or a deleted one is, so the response never betrays that the tenant exists for somebody
/// else. Nothing is written before all three guards have passed, so a rejected rename persists no
/// part of itself.
/// <para>
/// Moving the tenant onto another plan, or off one, changes what its sessions were minted with, so once
/// the change is saved every session acting in the tenant is ended and its members come back under the
/// new plan. Changing its identifier ends them the same way, since every session is bound to the host the
/// old identifier named. Renaming the display name alone ends nothing, and no session in another tenant or in platform scope is
/// touched either way.
/// </para>
/// </remarks>
sealed class TenantUpdateEndpoint(ITenantService tenantService,
                                  IEditionService editionService,
                                  AppDbContext dbContext,
                                  ISessionRevocationService sessionRevocationService)
    : Endpoint<TenantUpdateRequest, TenantUpdateResponse>
{
    public override void Configure()
    {
        Put("{id}");
        Group<TenantsGroup>();
        Permissions(Allow.Tenant_Update);
    }

    public override async Task HandleAsync(TenantUpdateRequest request, CancellationToken cancellationToken)
    {
        // Visibility first. A tenant that never existed, one that has been deleted and one that belongs
        // to somebody else are all the same answer here, which is what keeps this surface from
        // disclosing which of the three it was.
        var entity = await tenantService.GetByIdAsync(request.Id, cancellationToken);
        if (entity == null)
        {
            this.ThrowError(ErrorCodes.TenantNotFound);
        }

        // The bootstrap tenant that every pre-existing row was attributed to cannot be renamed: the
        // seeded data and the upgrade path are pinned to the identifier it was created with. Only the
        // renaming is refused, though - the plan it is on is ordinary operational data, and in a real
        // deployment the bootstrap tenant is a customer like any other, so refusing that too would
        // make it the one tenant nothing could ever be sold to.
        if (entity.SystemCreated && IsRenamed(entity, request))
        {
            this.ThrowError(ErrorCodes.SystemCreatedTenantCannotBeModified);
        }

        // Compared on the stored normalized lower-case form and across retained rows, so an identifier
        // freed only by deleting a tenant stays taken, while this tenant keeping its own identifier is
        // not reported as a duplicate of itself. The unique index on that column is the backstop when
        // two renames ask at once. Raised against the identifier field, so the caller is told which
        // value was refused.
        if (await tenantService.IdentifierExistsAsync(request.Identifier, request.Id, cancellationToken))
        {
            this.ThrowError(x => x.Identifier, ErrorCodes.TenantIdentifierAlreadyExists);
        }

        if (request.EditionId is { } editionId
            && !await editionService.Editions().AnyAsync(edition => edition.Id == editionId, cancellationToken))
        {
            this.ThrowError(x => x.EditionId, ErrorCodes.EditionNotFound);
        }

        var previousEditionId = entity.EditionId;
        var previousIdentifierNormalized = entity.IdentifierNormalized;

        var requestMapper = new TenantUpdateRequestMapper();
        requestMapper.Update(request, entity);

        // Stored trimmed as entered, exactly as creation stores it, so the value read back is the one
        // the length and shape rules were applied to. The normalized identifier beside it is recomputed
        // by the entity on save, and the updating account and the update time are stamped centrally
        // there too.
        entity.Name = entity.Name.Trim();
        entity.Identifier = entity.Identifier.Trim();

        await dbContext.SaveChangesAsync(cancellationToken);

        // Not cancellable: the change has committed, so the caller going away must not leave the sessions
        // minted under the old plan or for the old identifier running.
        // A new identifier moves the tenant to another host, and every session in it is bound to the host
        // it was minted for (TenantHostSessionMiddleware compares the identifier the session recorded), so
        // they are ended too and their members sign in again on the new host. Compared normalized: a change
        // of case or padding is not a new identifier and ends nothing.
        if (entity.EditionId != previousEditionId
            || !string.Equals(entity.IdentifierNormalized, previousIdentifierNormalized, StringComparison.Ordinal))
        {
            await sessionRevocationService.RevokeNowOrLaterAsync(service => service.RevokeTenantAsync(entity.Id, CancellationToken.None));
        }

        var responseMapper = new TenantUpdateResponseMapper();
        await Send.ResponseAsync(responseMapper.Map(entity), cancellation: cancellationToken);
    }

    /// <summary>
    /// Whether the request would change what the tenant is called or addressed by, as opposed to
    /// changing only the plan it is on.
    /// </summary>
    /// <param name="entity">The tenant as it stands.</param>
    /// <param name="request">The change being asked for.</param>
    /// <returns><see langword="true"/> when the name or the identifier would change.</returns>
    /// <remarks>
    /// Compared on the trimmed values, because that is the form the update would store: resubmitting
    /// the name a tenant already has, padded differently, is not a rename.
    /// </remarks>
    private static bool IsRenamed(Tenant entity, TenantUpdateRequest request)
        => !string.Equals(entity.Name, request.Name.Trim(), StringComparison.Ordinal)
           || !string.Equals(entity.Identifier, request.Identifier.Trim(), StringComparison.Ordinal);
}

/// <summary>
/// Request payload for renaming a tenant, carrying the tenant's id from the route and the display
/// name and identifier it should carry from here on.
/// </summary>
public sealed class TenantUpdateRequest : BaseDto<Guid>
{
    public string Name { get; set; } = null!;
    public string Identifier { get; set; } = null!;

    /// <summary>
    /// The plan to put the tenant on, or <see langword="null"/> to take it off one. Changing it ends
    /// every session acting in the tenant, so its callers sign in again under the new plan.
    /// </summary>
    public Guid? EditionId { get; set; }
}

/// <summary>
/// FluentValidation rules for a tenant update request. The display-name and identifier rules are the
/// shared ones, so a rename is held to exactly the bounds and the shape creation and self-service
/// sign-up are held to, and every failure names the field that broke them.
/// </summary>
sealed class TenantUpdateValidator : Validator<TenantUpdateRequest>
{
    public TenantUpdateValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Name).NotEmpty().TenantName();
        RuleFor(x => x.Identifier).NotEmpty().TenantIdentifier(Resolve<IOptions<WebSetting>>().Value);
    }
}

/// <summary>
/// Response payload returned after a successful rename, echoing the tenant as it now stands -
/// including the normalized identifier the uniqueness rule is enforced on.
/// </summary>
public sealed class TenantUpdateResponse : BaseDto<Guid>, ISystemCreatedDto
{
    public bool SystemCreated { get; set; }
    public string Name { get; set; } = null!;
    public string Identifier { get; set; } = null!;
    public string IdentifierNormalized { get; set; } = null!;
    public TenantStatus Status { get; set; }
    public Guid? EditionId { get; set; }
}

/// <summary>
/// This mapper that updates a <see cref="Tenant"/> entity in-place from a
/// <see cref="TenantUpdateRequest"/>.
/// </summary>
[Mapper(RequiredMappingStrategy = RequiredMappingStrategy.Source)]
public partial class TenantUpdateRequestMapper
{
    public partial void Update(TenantUpdateRequest request, Tenant entity);
}

/// <summary>
/// This mapper that projects a <see cref="Tenant"/> entity into a <see cref="TenantUpdateResponse"/>.
/// </summary>
[Mapper(RequiredMappingStrategy = RequiredMappingStrategy.Target)]
public partial class TenantUpdateResponseMapper
{
    public partial TenantUpdateResponse Map(Tenant entity);
}
