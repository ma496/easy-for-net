using Backend.Base.Dto;
using Backend.Features.Audit.Core;
using Backend.Features.Audit.Core.Entities;
using Backend.Features.Tenancy.Core;

namespace Backend.Features.Audit.Endpoints.AuditLogs;

/// <summary>
/// This endpoint that handles <c>GET /audit-logs</c> to return a page of the acting scope's audit log, newest
/// first, narrowed by date, action, record and actor and searchable by the record's and the actor's name.
/// </summary>
/// <remarks>
/// Inside a tenant it is that tenant's log, and in platform scope the platform's own and no tenant's: the
/// query filter sees to both. A tenant's log never identifies a platform account, so there the
/// statement itself leaves out who such an actor was and where from, and neither the actor filter nor the
/// search matches it, which keeps the total from giving it away.
/// </remarks>
sealed class AuditLogListEndpoint(AppDbContext dbContext, ITenantContext tenantContext) : Endpoint<AuditLogListRequest, AuditLogListResponse>
{
    private const string LikeEscape = "\\";

    public override void Configure()
    {
        Get("");
        Group<AuditLogsGroup>();
        Permissions(Allow.AuditLog_View);
    }

    public override async Task HandleAsync(AuditLogListRequest request, CancellationToken cancellationToken)
    {
        var withholdsPlatformActors = tenantContext.CurrentTenantId is not null;
        var query = Filter(dbContext.AuditLogs.AsNoTracking(), request, withholdsPlatformActors);

        // Counted before paging, so an export cut at its cap still says how many entries match.
        var total = await query.CountAsync(cancellationToken);
        var items = await Order(query, request)
            .Process(request, applyDefaultOrdering: false)
            .Select(entry => new AuditLogListDto
            {
                Id = entry.Id,
                CreatedAt = entry.CreatedAt,
                Action = entry.Action,
                EntityType = entry.EntityType,
                EntityId = entry.EntityId,
                EntityName = entry.EntityName,
                Changes = AuditChanges.FromJson(entry.Changes),
                ActorWithheld = withholdsPlatformActors && entry.ActorIsPlatform,
                ActorId = withholdsPlatformActors && entry.ActorIsPlatform ? null : entry.ActorId,
                ActorName = withholdsPlatformActors && entry.ActorIsPlatform ? null : entry.ActorName,
                IpAddress = withholdsPlatformActors && entry.ActorIsPlatform ? null : entry.IpAddress,
                UserAgent = withholdsPlatformActors && entry.ActorIsPlatform ? null : entry.UserAgent
            })
            .ToListAsync(cancellationToken);

        await Send.ResponseAsync(new AuditLogListResponse { Items = items, Total = total }, cancellation: cancellationToken);
    }

    private static IQueryable<AuditLog> Filter(IQueryable<AuditLog> query, AuditLogListRequest request, bool withholdsPlatformActors)
    {
        if (request.From is { } from)
        {
            query = query.Where(entry => entry.CreatedAt >= from);
        }

        if (request.To is { } to)
        {
            query = query.Where(entry => entry.CreatedAt < to);
        }

        if (request.Action is { } action)
        {
            query = query.Where(entry => entry.Action == action);
        }

        if (!string.IsNullOrWhiteSpace(request.EntityType))
        {
            query = query.Where(entry => entry.EntityType == request.EntityType);
        }

        if (!string.IsNullOrWhiteSpace(request.EntityId))
        {
            query = query.Where(entry => entry.EntityId == request.EntityId);
        }

        if (request.ActorId is { } actorId)
        {
            query = query.Where(entry => entry.ActorId == actorId && !(withholdsPlatformActors && entry.ActorIsPlatform));
        }

        var search = request.Search?.Trim();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{EscapeLike(search)}%";
            query = query.Where(entry =>
                EF.Functions.ILike(entry.EntityName!, pattern, LikeEscape)
                || (!(withholdsPlatformActors && entry.ActorIsPlatform) && EF.Functions.ILike(entry.ActorName!, pattern, LikeEscape)));
        }

        return query;
    }

    /// <summary>
    /// Orders by date, with <c>Id</c> settling equal times. The tenant comes first although one log has only
    /// one: PostgreSQL does not see that <c>"TenantId" IS NULL</c> fixes the index's first column, so without it a
    /// page of the platform's log is found by reading past every tenant's newer entries.
    /// </summary>
    private static IQueryable<AuditLog> Order(IQueryable<AuditLog> query, AuditLogListRequest request)
    {
        var isOldestFirst = !string.IsNullOrWhiteSpace(request.SortField) && request.SortDirection == SortDirection.Asc;

        // Process would replace this ordering with one that leaves the tenant out.
        request.SortField = null;

        return isOldestFirst
            ? query.OrderByDescending(entry => entry.TenantId).ThenBy(entry => entry.CreatedAt).ThenBy(entry => entry.Id)
            : query.OrderBy(entry => entry.TenantId).ThenByDescending(entry => entry.CreatedAt).ThenByDescending(entry => entry.Id);
    }

    /// <summary>Makes the wildcards of a search term stand for themselves, so <c>a_b</c> finds only <c>a_b</c>.</summary>
    private static string EscapeLike(string text)
        => text.Replace(LikeEscape, LikeEscape + LikeEscape).Replace("%", LikeEscape + "%").Replace("_", LikeEscape + "_");
}

/// <summary>
/// Request payload for the audit log list, adding a date range and exact filters to the standard list options.
/// </summary>
sealed class AuditLogListRequest : ListRequestDto<Guid>
{
    /// <summary>The first moment to include, in UTC when the text names no offset.</summary>
    public DateTime? From { get; set => field = ToUtc(value); }

    /// <summary>The moment to stop before, in UTC when the text names no offset.</summary>
    public DateTime? To { get; set => field = ToUtc(value); }

    public AuditAction? Action { get; set; }

    /// <summary>The kind of record, by code. One nothing is recorded under matches nothing.</summary>
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    public Guid? ActorId { get; set; }

    /// <summary>
    /// Binding turns a text with an offset into the server's local time and leaves one without unspecified,
    /// and PostgreSQL is sent neither.
    /// </summary>
    private static DateTime? ToUtc(DateTime? value) => value switch
    {
        null => null,
        { Kind: DateTimeKind.Unspecified } moment => DateTime.SpecifyKind(moment, DateTimeKind.Utc),
        { } moment => moment.ToUniversalTime()
    };
}

/// <summary>
/// FluentValidation rules for the audit log list: only the date sorts, a date range ends after it starts, and
/// no filter is longer than what it is compared with.
/// </summary>
sealed class AuditLogListValidator : Validator<AuditLogListRequest>
{
    private const string NulMessage = "The text holds a character that is not allowed.";

    public AuditLogListValidator()
    {
        Include(new ListRequestDtoValidator<Guid>());
        RuleFor(request => request.SortField)
            .Must(field => string.IsNullOrWhiteSpace(field) || field.Equals(nameof(AuditLog.CreatedAt), StringComparison.OrdinalIgnoreCase))
            .WithMessage("The sort field is not supported.");
        RuleFor(request => request.To)
            .GreaterThan(request => request.From)
            .When(request => request.From.HasValue && request.To.HasValue)
            .WithErrorCode(ErrorCodes.AuditLogDateRangeInvalid.Value);
        RuleFor(request => request.Action).IsInEnum();
        RuleFor(request => request.EntityType).MaximumLength(AuditConstants.EntityTypeMaxLength).Must(HoldNoNul).WithMessage(NulMessage);
        RuleFor(request => request.EntityId).MaximumLength(AuditConstants.EntityIdMaxLength).Must(HoldNoNul).WithMessage(NulMessage);
        RuleFor(request => request.Search).MaximumLength(AuditConstants.EntityNameMaxLength).Must(HoldNoNul).WithMessage(NulMessage);
    }

    /// <summary>PostgreSQL refuses a NUL in a text, which would answer 500.</summary>
    private static bool HoldNoNul(string? text) => text?.Contains('\0') != true;
}

/// <summary>Response payload of the audit log list: a page of entries and how many match in all.</summary>
public sealed class AuditLogListResponse : ListDto<AuditLogListDto>
{
}

/// <summary>One entry of the audit log. Kinds, actions, fields and reasons are codes the web app words.</summary>
public sealed class AuditLogListDto : BaseDto<Guid>
{
    public DateTime CreatedAt { get; set; }
    public AuditAction Action { get; set; }
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    public string? EntityName { get; set; }
    public AuditChanges? Changes { get; set; }

    /// <summary>The account that acted, or <see langword="null"/> when nobody was signed in, or it is withheld.</summary>
    public Guid? ActorId { get; set; }
    public string? ActorName { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }

    /// <summary>
    /// Whether the actor is a platform account, which a tenant's log does not identify: who it was and where
    /// from are then left out. Always false in the platform's log.
    /// </summary>
    public bool ActorWithheld { get; set; }
}
