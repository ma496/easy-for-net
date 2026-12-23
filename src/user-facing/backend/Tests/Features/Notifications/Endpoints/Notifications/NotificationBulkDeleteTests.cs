using Backend.Base.Dto;
using Backend.Features.Notifications.Endpoints.Notifications;

namespace Backend.Tests.Features.Notifications.Endpoints.Notifications;

/// <summary>
/// Tests for the <see cref="NotificationBulkDeleteEndpoint"/> covering the rows it changes, the ones it skips and
/// with which code, and the limits on the identifiers it accepts.
/// </summary>
public class NotificationBulkDeleteTests(App app) : NotificationsTestsBase(app)
{
    /// <summary>
    /// Verifies that every personal notification named is soft-deleted, read or unread, and that a repeated
    /// identifier counts once.
    /// </summary>
    [Fact]
    public async Task Personal_Notifications_Are_Deleted()
    {
        var caller = await CreateUserAsync();
        var client = await ClientForAsync(caller.Username);
        var first = await CreateUserNotificationAsync(caller.Id);
        var second = await CreateUserNotificationAsync(caller.Id);
        var untouched = await CreateUserNotificationAsync(caller.Id);

        var (rsp, res) = await BulkAsync(client, first.Id, second.Id, first.Id);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(2, "the repeated identifier names one row");
        res.Skipped.Should().BeEmpty();
        foreach (var id in new[] { first.Id, second.Id })
        {
            var deleted = await DbContext.Notifications
                .IgnoreQueryFilters()
                .AsNoTracking()
                .SingleAsync(notification => notification.Id == id, TestContext.Current.CancellationToken);
            deleted.IsDeleted.Should().BeTrue("a bulk delete soft-deletes as the single one does");
            deleted.DeletedAt.Should().NotBeNull();
        }

        (await StoredNotificationAsync(untouched.Id)).IsDeleted.Should().BeFalse("it was not named");

        var (againRsp, again) = await BulkAsync(client, first.Id);

        againRsp.StatusCode.Should().Be(HttpStatusCode.OK);
        again.Succeeded.Should().Be(0);
        again.Skipped.Should().ContainSingle().Which.Code.Should().Be(ErrorCodes.ReferencedRecordNotFound.Value);
    }

    /// <summary>
    /// Verifies that a request mixing rows deletes the caller's own, leaves the shared ones in place with a
    /// code of their own, and skips another user's exactly as an identifier that does not exist.
    /// </summary>
    [Fact]
    public async Task Rows_That_May_Not_Be_Deleted_Are_Skipped()
    {
        var caller = await CreateUserAsync();
        var client = await ClientForAsync(caller.Username);
        var stranger = await CreateUserAsync();
        var own = await CreateUserNotificationAsync(caller.Id);
        var broadcast = await CreateGlobalNotificationAsync();
        var strangers = await CreateUserNotificationAsync(stranger.Id);
        var unknownId = Guid.NewGuid();

        var (rsp, res) = await BulkAsync(client, broadcast.Id, own.Id, strangers.Id, unknownId);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(1);
        res.Skipped.Select(row => (row.Id, row.Code)).Should().Equal(
            (broadcast.Id, ErrorCodes.SharedNotificationCannotBeDeleted.Value),
            (strangers.Id, ErrorCodes.ReferencedRecordNotFound.Value),
            (unknownId, ErrorCodes.ReferencedRecordNotFound.Value));
        (await DbContext.Notifications.AnyAsync(notification => notification.Id == own.Id, TestContext.Current.CancellationToken)).Should().BeFalse();
        (await StoredNotificationAsync(broadcast.Id)).IsDeleted.Should().BeFalse();
        (await StoredNotificationAsync(strangers.Id)).IsDeleted.Should().BeFalse();
    }

    /// <summary>
    /// Verifies that a missing or empty list, an empty identifier and more than 100 identifiers are refused -
    /// repeats counting towards the limit - and that exactly 100 are accepted.
    /// </summary>
    [Fact]
    public async Task Identifier_Limits()
    {
        var caller = await CreateUserAsync();
        var client = await ClientForAsync(caller.Username);
        var repeated = Guid.NewGuid();
        List<Guid>?[] refused =
        [
            null,
            [],
            [Guid.NewGuid(), Guid.Empty],
            [.. Enumerable.Range(0, BulkRequestDto<Guid>.MaxIds + 1).Select(_ => Guid.NewGuid())],
            [.. Enumerable.Repeat(repeated, BulkRequestDto<Guid>.MaxIds + 1)]
        ];

        foreach (var ids in refused)
        {
            var (rsp, problem) = await client.POSTAsync<NotificationBulkDeleteEndpoint, NotificationBulkDeleteRequest, ProblemDetails>(new() { Ids = ids! });

            rsp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            problem.Errors.Select(error => error.Name).Should().Equal("ids");
        }

        var (acceptedRsp, accepted) = await BulkAsync(client, [.. Enumerable.Range(0, BulkRequestDto<Guid>.MaxIds).Select(_ => Guid.NewGuid())]);

        acceptedRsp.StatusCode.Should().Be(HttpStatusCode.OK);
        accepted.Succeeded.Should().Be(0);
        accepted.Skipped.Should().HaveCount(BulkRequestDto<Guid>.MaxIds);
    }

    /// <summary>
    /// Verifies that unauthenticated requests return 401 Unauthorized.
    /// </summary>
    [Fact]
    public async Task Unauthenticated()
    {
        ClearAuthToken();

        var (rsp, _) = await BulkAsync(Client, Guid.NewGuid());

        rsp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>Sends the bulk request through a caller's own client.</summary>
    private static async Task<TestResult<NotificationBulkDeleteResponse>> BulkAsync(HttpClient client, params Guid[] ids)
        => await client.POSTAsync<NotificationBulkDeleteEndpoint, NotificationBulkDeleteRequest, NotificationBulkDeleteResponse>(new() { Ids = [.. ids] });
}
