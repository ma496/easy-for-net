using Backend.Base.Dto;
using Backend.Features.Audit.Core;
using Backend.Features.Audit.Core.Entities;

namespace Backend.Features.Audit.Endpoints.AuditLogs;

/// <summary>
/// This endpoint that handles <c>GET /audit-logs</c> to return a page of the audit log, newest
/// first, narrowed by date, action, record and actor and searchable by the record's and the actor's name.
/// </summary>
sealed class AuditLogListEndpoint(AppDbContext dbContext) : Endpoint<AuditLogListRequest, AuditLogListResponse>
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
        var query = Filter(dbContext.AuditLogs.AsNoTracking(), request);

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
                ActorId = entry.ActorId,
                ActorName = entry.ActorName,
                IpAddress = entry.IpAddress,
                UserAgent = entry.UserAgent
            })
            .ToListAsync(cancellationToken);

        await Send.ResponseAsync(new AuditLogListResponse { Items = items, Total = total }, cancellation: cancellationToken);
    }

    private static IQueryable<AuditLog> Filter(IQueryable<AuditLog> query, AuditLogListRequest request)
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
            query = query.Where(entry => entry.ActorId == actorId);
        }

        var search = request.Search?.Trim();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{EscapeLike(search)}%";
            query = query.Where(entry =>
                EF.Functions.ILike(entry.EntityName!, pattern, LikeEscape)
                || EF.Functions.ILike(entry.ActorName!, pattern, LikeEscape));
        }

        return query;
    }

    /// <summary>Orders newest first, unless the request names a sort, which <c>Process</c> then applies.</summary>
    private static IQueryable<AuditLog> Order(IQueryable<AuditLog> query, AuditLogListRequest request)
        => string.IsNullOrWhiteSpace(request.SortField)
            ? query.OrderByDescending(entry => entry.CreatedAt).ThenByDescending(entry => entry.Id)
            : query;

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

    /// <summary>The account that acted, or <see langword="null"/> when nobody was signed in.</summary>
    public Guid? ActorId { get; set; }
    public string? ActorName { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
}
