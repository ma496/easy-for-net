using Backend.Features.Identity.Core;
using Backend.Features.Notifications.Core;
using Backend.Features.Notifications.Core.Push;
using Backend.Features.Tenancy.Core;

namespace Backend.Features.Notifications.Endpoints.Notifications;

/// <summary>
/// POST endpoint that marks many notifications as unread for the current user.
/// </summary>
/// <remarks>
/// Each row follows the rules of <see cref="NotificationMarkAsUnreadEndpoint"/>, and the rows are saved
/// together. One the caller cannot see in the active scope is skipped exactly as an identifier that does not exist.
/// </remarks>
sealed class NotificationBulkMarkAsUnreadEndpoint(AppDbContext dbContext, ICurrentUserService currentUserService, ITenantContext tenantContext, INotificationPublisher publisher) : Endpoint<NotificationBulkMarkAsUnreadRequest, NotificationBulkMarkAsUnreadResponse>
{
    public override void Configure()
    {
        Post("bulk-mark-as-unread");
        Group<NotificationsGroup>();
    }

    public override async Task HandleAsync(NotificationBulkMarkAsUnreadRequest request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetCurrentUserId();
        if (userId == null)
        {
            await Send.UnauthorizedAsync(cancellationToken);
            return;
        }

        var activeTenantId = tenantContext.CurrentTenantId;
        var ids = request.DistinctIds();
        var marked = await NotificationQueries.SetReadStateAsync(dbContext, ids, userId.Value, activeTenantId, isRead: false, cancellationToken);

        if (marked.Count > 0)
        {
            // Once for the whole request, after its transaction has committed.
            await publisher.PublishUnreadCountAsync(userId.Value, activeTenantId, cancellationToken);
        }

        var response = new NotificationBulkMarkAsUnreadResponse { Succeeded = marked.Count };
        foreach (var id in ids.Where(id => !marked.Contains(id)))
        {
            response.Skip(id, ErrorCodes.ReferencedRecordNotFound);
        }

        await Send.ResponseAsync(response, cancellation: cancellationToken);
    }
}

/// <summary>
/// Request payload containing the identifiers of the notifications to mark as unread.
/// </summary>
sealed class NotificationBulkMarkAsUnreadRequest : BulkRequestDto<Guid>
{
}

/// <summary>
/// Validates that the <see cref="NotificationBulkMarkAsUnreadRequest"/> names an acceptable set of notifications.
/// </summary>
sealed class NotificationBulkMarkAsUnreadValidator : Validator<NotificationBulkMarkAsUnreadRequest>
{
    public NotificationBulkMarkAsUnreadValidator()
    {
        Include(new BulkRequestDtoValidator<Guid>());
    }
}

/// <summary>
/// Response payload reporting how many notifications are now unread and which were skipped.
/// </summary>
public sealed class NotificationBulkMarkAsUnreadResponse : BulkResponseDto<Guid>
{
}
