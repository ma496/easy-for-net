using Backend.Base.Dto;
using Backend.Features.Notifications.Endpoints.Notifications;

namespace Backend.Tests.Features.Notifications.Endpoints.Notifications;

/// <summary>
/// Tests for the <see cref="NotificationBulkMarkAsUnreadEndpoint"/> covering the rows it changes, the ones it skips and
/// with which code, and the limits on the identifiers it accepts.
/// </summary>
public class NotificationBulkMarkAsUnreadTests(App app) : NotificationsTestsBase(app)
{
    /// <summary>
    /// Verifies that every personal notification named is marked, one already in the requested state included,
    /// and that a repeated identifier counts once.
    /// </summary>
    [Fact]
    public async Task Personal_Notifications_Are_Marked()
    {
        var tenant = await CreateTenantAsync();
        var caller = await CreateTenantUserAsync(tenant.Id);
        var client = await ClientForAsync(caller.Username, tenant.Id);
        var first = await CreateUserNotificationAsync(caller.Id, tenantId: tenant.Id);
        var second = await CreateUserNotificationAsync(caller.Id, tenantId: tenant.Id);
        var untouched = await CreateUserNotificationAsync(caller.Id, tenantId: tenant.Id);
        (await client.POSTAsync<NotificationMarkAllAsReadEndpoint, NotificationMarkAllAsReadResponse>()).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var (rsp, res) = await BulkAsync(client, first.Id, second.Id, first.Id);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(2, "the repeated identifier names one row");
        res.Skipped.Should().BeEmpty();
        (await StoredNotificationAsync(first.Id)).IsRead.Should().BeFalse();
        (await StoredNotificationAsync(second.Id)).IsRead.Should().BeFalse();
        (await StoredNotificationAsync(untouched.Id)).IsRead.Should().BeTrue("it was not named");

        var (againRsp, again) = await BulkAsync(client, first.Id);

        againRsp.StatusCode.Should().Be(HttpStatusCode.OK);
        again.Succeeded.Should().Be(1, "a row already in the requested state succeeds");
        again.Skipped.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies that marking shared notifications changes the caller's read state alone: another reader's is
    /// left as it was, and so is the row they share.
    /// </summary>
    [Fact]
    public async Task Shared_Notifications_Change_Only_The_Callers_Read_State()
    {
        var tenant = await CreateTenantAsync();
        var caller = await CreateTenantUserAsync(tenant.Id);
        var client = await ClientForAsync(caller.Username, tenant.Id);
        var otherReader = await CreateTenantUserAsync(tenant.Id);
        var otherClient = await ClientForAsync(otherReader.Username, tenant.Id);
        Guid[] shared = [(await CreateTenantNotificationAsync(tenantId: tenant.Id)).Id, (await CreateGlobalNotificationAsync()).Id];
        (await client.POSTAsync<NotificationMarkAllAsReadEndpoint, NotificationMarkAllAsReadResponse>()).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await otherClient.POSTAsync<NotificationMarkAllAsReadEndpoint, NotificationMarkAllAsReadResponse>()).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var (rsp, res) = await BulkAsync(client, shared);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(2);
        res.Skipped.Should().BeEmpty();
        foreach (var id in shared)
        {
            (await IsReadForAsync(client, id)).Should().BeFalse();
            (await IsReadForAsync(otherClient, id)).Should().BeTrue("another reader's state is their own");
            (await StoredNotificationAsync(id)).IsRead.Should().BeFalse("the shared row's own flag is never used");
        }

        var (againRsp, again) = await BulkAsync(client, shared);

        againRsp.StatusCode.Should().Be(HttpStatusCode.OK);
        again.Succeeded.Should().Be(2, "marking again updates the visit rows already there");
        (await VisitCountAsync(caller.Id)).Should().Be(2);
    }

    /// <summary>
    /// Verifies that a request mixing rows marks the visible ones, and skips another user's notification
    /// exactly as it does an identifier that does not exist.
    /// </summary>
    [Fact]
    public async Task Rows_The_Caller_Cannot_See_Are_Skipped_As_Unknown()
    {
        var tenant = await CreateTenantAsync();
        var caller = await CreateTenantUserAsync(tenant.Id);
        var client = await ClientForAsync(caller.Username, tenant.Id);
        var stranger = await CreateTenantUserAsync(tenant.Id);
        var own = await CreateUserNotificationAsync(caller.Id, tenantId: tenant.Id);
        var shared = await CreateTenantNotificationAsync(tenantId: tenant.Id);
        var strangers = await CreateUserNotificationAsync(stranger.Id, tenantId: tenant.Id);
        var unknownId = Guid.NewGuid();
        (await client.POSTAsync<NotificationMarkAllAsReadEndpoint, NotificationMarkAllAsReadResponse>()).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await (await ClientForAsync(stranger.Username, tenant.Id)).POSTAsync<NotificationMarkAllAsReadEndpoint, NotificationMarkAllAsReadResponse>()).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var (rsp, res) = await BulkAsync(client, strangers.Id, own.Id, unknownId, shared.Id);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(2);
        res.Skipped.Select(row => (row.Id, row.Code)).Should().Equal(
            (strangers.Id, ErrorCodes.ReferencedRecordNotFound.Value),
            (unknownId, ErrorCodes.ReferencedRecordNotFound.Value));
        (await IsReadForAsync(client, own.Id)).Should().BeFalse();
        (await IsReadForAsync(client, shared.Id)).Should().BeFalse();
        (await StoredNotificationAsync(strangers.Id)).IsRead.Should().BeTrue();
    }

    /// <summary>
    /// Verifies that notifications of another tenant are skipped as unknown and left alone, though the caller
    /// is their recipient and a member there, while a platform-wide one is marked from inside a tenant.
    /// </summary>
    [Fact]
    public async Task Another_Tenants_Notifications_Are_Skipped_As_Unknown()
    {
        var acted = await CreateTenantAsync();
        var other = await CreateTenantAsync();
        var caller = await CreateDualTenantMemberAsync(acted.Id, other.Id);
        var client = await ClientForAsync(caller.Username, acted.Id);
        var otherClient = await ClientForAsync(caller.Username, other.Id);
        var personalInOther = await CreateUserNotificationAsync(caller.Id, tenantId: other.Id);
        var sharedInOther = await CreateTenantNotificationAsync(tenantId: other.Id);
        var platformWide = await CreateGlobalNotificationAsync();

        foreach (var scoped in new[] { client, otherClient })
        {
            (await scoped.POSTAsync<NotificationMarkAllAsReadEndpoint, NotificationMarkAllAsReadResponse>()).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var (rsp, res) = await BulkAsync(client, personalInOther.Id, sharedInOther.Id, platformWide.Id);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(1);
        res.Skipped.Select(row => (row.Id, row.Code)).Should().Equal(
            (personalInOther.Id, ErrorCodes.ReferencedRecordNotFound.Value),
            (sharedInOther.Id, ErrorCodes.ReferencedRecordNotFound.Value));
        (await IsReadForAsync(client, platformWide.Id)).Should().BeFalse();
        (await IsReadForAsync(otherClient, personalInOther.Id)).Should().BeTrue();
        (await IsReadForAsync(otherClient, sharedInOther.Id)).Should().BeTrue();
    }

    /// <summary>
    /// Verifies that a missing or empty list, an empty identifier and more than 100 identifiers are refused -
    /// repeats counting towards the limit - and that exactly 100 are accepted.
    /// </summary>
    [Fact]
    public async Task Identifier_Limits()
    {
        var tenant = await CreateTenantAsync();
        var caller = await CreateTenantUserAsync(tenant.Id);
        var client = await ClientForAsync(caller.Username, tenant.Id);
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
            var (rsp, problem) = await client.POSTAsync<NotificationBulkMarkAsUnreadEndpoint, NotificationBulkMarkAsUnreadRequest, ProblemDetails>(new() { Ids = ids! });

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
    private static async Task<TestResult<NotificationBulkMarkAsUnreadResponse>> BulkAsync(HttpClient client, params Guid[] ids)
        => await client.POSTAsync<NotificationBulkMarkAsUnreadEndpoint, NotificationBulkMarkAsUnreadRequest, NotificationBulkMarkAsUnreadResponse>(new() { Ids = [.. ids] });
}
