using Backend.Base.Dto;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Endpoints.Users;

namespace Backend.Tests.Features.Identity.Endpoints.Users;

/// <summary>
/// Tests for the <see cref="UserBulkDeleteEndpoint"/> covering the users it changes, the ones it skips and with which
/// code, the sessions it ends, its permission and the limits on what it accepts.
/// </summary>
public class UserBulkDeleteTests(App app) : SessionRevocationTestsBase(app)
{
    /// <summary>
    /// Verifies that every user named is deleted and loses its sessions, that a repeated identifier counts
    /// once, and that a deleted user is unknown to the next request.
    /// </summary>
    [Fact]
    public async Task Users_Are_Deleted_And_Signed_Out()
    {
        var (_, client) = await ArrangeAsync(Allow.User_Delete);
        var first = await CreateUserAsync();
        var second = await CreateUserAsync();
        var untouched = await CreateUserAsync();
        var firstSession = await SessionForAsync(first.Username);
        var otherFirstSession = await SessionForAsync(first.Username);
        var secondSession = await SessionForAsync(second.Username);
        var bystander = await SessionForAsync(untouched.Username);

        var (rsp, res) = await BulkAsync(client, first.Id, second.Id, first.Id);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(2, "the repeated identifier names one user");
        res.Skipped.Should().BeEmpty();
        (await StoredAsync(first.Id, second.Id)).Should().BeEmpty();
        await AssertEndedAsync(firstSession);
        await AssertEndedAsync(otherFirstSession);
        await AssertEndedAsync(secondSession);
        await AssertAliveAsync(bystander);

        var (_, again) = await BulkAsync(client, first.Id);

        again.Succeeded.Should().Be(0);
        again.Skipped.Should().ContainSingle().Which.Code.Should().Be(ErrorCodes.ReferencedRecordNotFound.Value);
    }

    /// <summary>
    /// Verifies that a request mixing users changes the ones it may, and skips the caller's own account, a
    /// system-created one and an unknown identifier with a code each, leaving them and their
    /// sessions as they were.
    /// </summary>
    [Fact]
    public async Task Users_That_May_Not_Be_Deleted_Are_Skipped()
    {
        var (caller, client) = await ArrangeAsync(Allow.User_Delete);
        var allowed = await CreateUserAsync();
        var systemCreated = await CreateUserAsync();
        await MarkAsSystemCreatedAsync(systemCreated.Id);
        var systemCreatedSession = await SessionForAsync(systemCreated.Username);
        var callerSession = await SessionForAsync(caller.Username);
        var unknownId = Guid.NewGuid();

        var (rsp, res) = await BulkAsync(client, systemCreated.Id, caller.Id, allowed.Id, unknownId);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(1);
        res.Skipped.Select(row => (row.Id, row.Code)).Should().Equal(
            (systemCreated.Id, ErrorCodes.SystemCreatedUserCannotBeDeleted.Value),
            (caller.Id, ErrorCodes.OwnAccountCannotBeChangedInBulk.Value),
            (unknownId, ErrorCodes.ReferencedRecordNotFound.Value));
        (await StoredAsync(allowed.Id)).Should().BeEmpty();
        (await StoredAsync(systemCreated.Id, caller.Id)).Should().HaveCount(2).And.OnlyContain(user => user.IsActive);
        await AssertAliveAsync(systemCreatedSession);
        await AssertAliveAsync(callerSession);
    }

    /// <summary>
    /// Verifies which reason is reported when several apply: the caller's own account before a system-created
    /// one.
    /// </summary>
    [Fact]
    public async Task The_First_Reason_That_Applies_Is_Reported()
    {
        var (caller, client) = await ArrangeAsync(Allow.User_Delete);
        await MarkAsSystemCreatedAsync(caller.Id);

        var (rsp, res) = await BulkAsync(client, caller.Id);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(0);
        res.Skipped.Select(row => row.Code).Should().Equal(
            ErrorCodes.OwnAccountCannotBeChangedInBulk.Value);
    }

    /// <summary>
    /// Verifies that a caller holding only the other user permissions is refused with 403, and nothing changes.
    /// </summary>
    [Fact]
    public async Task Without_The_Permission_Is_Forbidden()
    {
        var (_, client) = await ArrangeAsync(Allow.User_View, Allow.User_Create, Allow.User_Update);
        var target = await CreateUserAsync();

        var (rsp, _) = await BulkAsync(client, target.Id);

        rsp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await StoredAsync(target.Id)).Should().ContainSingle().Which.IsActive.Should().BeTrue();
    }

    /// <summary>
    /// Verifies that a missing or empty list, an empty identifier and more than 100 identifiers are refused -
    /// repeats counting towards the limit - and that exactly 100 are accepted.
    /// </summary>
    [Fact]
    public async Task Identifier_Limits()
    {
        var (_, client) = await ArrangeAsync(Allow.User_Delete);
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
            var (rsp, problem) = await client.POSTAsync<UserBulkDeleteEndpoint, UserBulkDeleteRequest, ProblemDetails>(new() { Ids = ids! });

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

    /// <summary>
    /// Creates a caller holding exactly the permissions named, and a client signed in as it.
    /// </summary>
    private async Task<(User Caller, HttpClient Client)> ArrangeAsync(params string[] permissions)
    {
        var caller = await CreateUserAsync(await CreateRoleAsync(permissions));

        return (caller, await ClientForAsync(caller.Username));
    }

    /// <summary>Reads the accounts named that still exist, as stored, ordered by identifier.</summary>
    private async Task<List<User>> StoredAsync(params Guid[] ids)
        => await DbContext.Users
            .AsNoTracking()
            .Where(user => ids.Contains(user.Id))
            .OrderBy(user => user.Id)
            .ToListAsync(TestContext.Current.CancellationToken);

    /// <summary>Marks an account the test created as system-created, which no endpoint can do.</summary>
    private async Task MarkAsSystemCreatedAsync(Guid userId)
        => await DbContext.Users
            .Where(user => user.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.SystemCreated, true), TestContext.Current.CancellationToken);

    /// <summary>Sends the bulk request through a caller's own client.</summary>
    private static async Task<TestResult<UserBulkDeleteResponse>> BulkAsync(HttpClient client, params Guid[] ids)
        => await client.POSTAsync<UserBulkDeleteEndpoint, UserBulkDeleteRequest, UserBulkDeleteResponse>(new() { Ids = [.. ids] });
}
