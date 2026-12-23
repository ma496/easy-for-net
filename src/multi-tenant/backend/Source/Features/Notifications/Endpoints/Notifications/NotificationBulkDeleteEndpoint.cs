using Backend.Features.Identity.Core;
using Backend.Features.Notifications.Core;
using Backend.Features.Notifications.Core.Push;
using Backend.Features.Tenancy.Core;

namespace Backend.Features.Notifications.Endpoints.Notifications;

/// <summary>
/// POST endpoint that removes many user-targeted notifications owned by the current user.
/// </summary>
/// <remarks>
/// Only the caller's personal notifications raised in the active scope are deleted, together. A
/// tenant-wide or platform-wide notification the caller can see is skipped with a reason of its own, since the row belongs to
/// everyone who can see it; anything else is skipped exactly as an identifier that does not exist.
/// </remarks>
sealed class NotificationBulkDeleteEndpoint(AppDbContext dbContext, ICurrentUserService currentUserService, ITenantContext tenantContext, INotificationPublisher publisher) : Endpoint<NotificationBulkDeleteRequest, NotificationBulkDeleteResponse>
{
    public override void Configure()
    {
        Post("bulk-delete");
        Group<NotificationsGroup>();
    }

    public override async Task HandleAsync(NotificationBulkDeleteRequest request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetCurrentUserId();
        if (userId == null)
        {
            await Send.UnauthorizedAsync(cancellationToken);
            return;
        }

        var activeTenantId = tenantContext.CurrentTenantId;
        var ids = request.DistinctIds();

        // What the caller can see is their personal notifications of this scope and the shared ones, so a row found
        // here is deletable exactly when it names a user.
        var visible = await dbContext.Notifications
            .AcrossAllTenants()
            .VisibleTo(userId.Value, activeTenantId)
            .Where(notification => ids.Contains(notification.Id))
            .ToDictionaryAsync(notification => notification.Id, cancellationToken);

        var response = new NotificationBulkDeleteResponse();
        foreach (var id in ids)
        {
            if (!visible.TryGetValue(id, out var notification))
            {
                response.Skip(id, ErrorCodes.ReferencedRecordNotFound);
            }
            else if (notification.UserId == null)
            {
                response.Skip(id, ErrorCodes.SharedNotificationCannotBeDeleted);
            }
            else
            {
                dbContext.Notifications.Remove(notification);
                response.Succeeded++;
            }
        }

        if (response.Succeeded > 0)
        {
            // One save, so one transaction: either every deletable row is deleted or none is. The count is
            // published once for the whole request, after it.
            await dbContext.SaveChangesAsync(cancellationToken);
            await publisher.PublishUnreadCountAsync(userId.Value, activeTenantId, cancellationToken);
        }

        await Send.ResponseAsync(response, cancellation: cancellationToken);
    }
}

/// <summary>
/// Request payload containing the identifiers of the notifications to delete.
/// </summary>
sealed class NotificationBulkDeleteRequest : BulkRequestDto<Guid>
{
}

/// <summary>
/// Validates that the <see cref="NotificationBulkDeleteRequest"/> names an acceptable set of notifications.
/// </summary>
sealed class NotificationBulkDeleteValidator : Validator<NotificationBulkDeleteRequest>
{
    public NotificationBulkDeleteValidator()
    {
        Include(new BulkRequestDtoValidator<Guid>());
    }
}

/// <summary>
/// Response payload reporting how many notifications were deleted and which were skipped.
/// </summary>
public sealed class NotificationBulkDeleteResponse : BulkResponseDto<Guid>
{
}
