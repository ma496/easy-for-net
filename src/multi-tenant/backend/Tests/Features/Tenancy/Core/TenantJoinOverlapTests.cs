using Backend.Features.Identity.Endpoints.Users;
using Backend.Features.Tenancy.Core;
using Backend.Features.Tenancy.Endpoints.Tenants;

namespace Backend.Tests.Features.Tenancy.Core;

/// <summary>
/// Tests for an account joining a tenant, added as a member or created in it, while something it was checked
/// against changes: the join is refused whole and stores nothing.
/// </summary>
/// <remarks>
/// Each test holds the tenant's row, lets the request pass its first checks and wait, makes the competing change
/// in the transaction holding the lock, and commits it.
/// </remarks>
public class TenantJoinOverlapTests(App app) : TenancyTestsBase(app)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Role_Deleted_While_The_Request_Waited_Refuses_It(bool newAccount)
    {
        var (tenantId, roleId, client) = await ArrangeAsync();
        var deletedRoleId = await CreateTenantRoleAsync(tenantId);

        var (status, error, joined) = await JoinAsync(client, tenantId, newAccount, [roleId, deletedRoleId], async () =>
        {
            DbContext.Roles.Remove(await DbContext.Roles.AcrossAllTenants().SingleAsync(role => role.Id == deletedRoleId, TestContext.Current.CancellationToken));
            await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        status.Should().Be(HttpStatusCode.BadRequest);
        error.Code.Should().Be(ErrorCodes.ReferencedRecordNotFound.Value);
        error.Name.Should().Be("roles");
        joined.Should().BeFalse("a refused request stores nothing");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Tenant_Deleted_While_The_Request_Waited_Gets_No_Account(bool newAccount)
    {
        var (tenantId, roleId, client) = await ArrangeAsync();

        var (status, error, joined) = await JoinAsync(client, tenantId, newAccount, [roleId], async () =>
        {
            DbContext.Tenants.Remove(await DbContext.Tenants.SingleAsync(tenant => tenant.Id == tenantId, TestContext.Current.CancellationToken));
            await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        status.Should().Be(HttpStatusCode.BadRequest);
        error.Code.Should().Be(ErrorCodes.TenantNotFound.Value);
        joined.Should().BeFalse("a refused request stores nothing");
    }

    [Fact]
    public async Task Of_Two_Overlapping_Additions_Of_One_Account_The_Later_Is_A_Duplicate()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var (tenantId, roleId, client) = await ArrangeAsync();
        var account = await CreateAccountWithoutMembershipAsync();
        var otherRoleId = await CreateTenantRoleAsync(tenantId);

        // The two queue for the tenant's row, so the first one sent goes first.
        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await Service<ITenantLock>().AcquireAsync([tenantId], cancellationToken);
        var first = AddAsync(client, tenantId, account.Id, roleId);
        await WaitUntilBlockedByThisTestAsync(first);
        var second = AddAsync(client, tenantId, account.Id, otherRoleId);
        await WaitUntilBlockedByThisTestAsync(second, requests: 2);
        await transaction.CommitAsync(cancellationToken);

        (await first).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var (response, problem) = await second;
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var error = problem.Errors.Should().ContainSingle().Subject;
        error.Code.Should().Be(ErrorCodes.DuplicateTenantMembership.Value);
        error.Name.Should().Be("userId");
        (await TenantAuthorizationService.GetTenantRoleIdsAsync(tenantId, account.Id, cancellationToken)).Should().Equal(roleId);
    }

    /// <summary>A tenant, a role of it, and an administrator able to bring accounts in both ways.</summary>
    private async Task<(Guid TenantId, Guid RoleId, HttpClient Client)> ArrangeAsync()
    {
        var tenantId = (await CreateTenantAsync()).Id;
        var roleId = await CreateTenantRoleAsync(tenantId, Allow.User_Create, Allow.TenantMember_Add);
        return (tenantId, roleId, await ClientForAsync((await CreateTenantUserAsync(tenantId, roleId)).Username, tenantId));
    }

    /// <summary>
    /// Brings an account into the tenant while this test makes a competing change, and reports the refusal and
    /// whether anything of the account reached the tenant.
    /// </summary>
    private async Task<(HttpStatusCode Status, ProblemDetails.Error Error, bool Joined)> JoinAsync(
        HttpClient client, Guid tenantId, bool newAccount, Guid[] roleIds, Func<Task> change)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var username = $"u{Guid.NewGuid():N}";
        var existing = newAccount ? null : await CreateAccountWithoutMembershipAsync();

        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await Service<ITenantLock>().AcquireAsync([tenantId], cancellationToken);
        var request = existing is null
            ? client.POSTAsync<UserCreateEndpoint, UserCreateRequest, ProblemDetails>(new()
            {
                Username = username,
                Email = $"{username}@example.com",
                Password = TestUsers.DefaultPassword,
                IsActive = true,
                Roles = [.. roleIds]
            })
            : AddAsync(client, tenantId, existing.Id, roleIds);
        await WaitUntilBlockedByThisTestAsync(request);
        await change();
        await transaction.CommitAsync(cancellationToken);
        var (response, problem) = await request;

        var joined = existing is null
            ? await DbContext.Users.AnyAsync(account => account.Username == username, cancellationToken)
            : await MembershipService.IsMemberAsync(tenantId, existing.Id, cancellationToken)
              || await DbContext.UserRoles.AnyAsync(assignment => assignment.UserId == existing.Id, cancellationToken);
        return (response.StatusCode, problem?.Errors?.FirstOrDefault() ?? new(), joined);
    }

    private static Task<TestResult<ProblemDetails>> AddAsync(HttpClient client, Guid tenantId, Guid userId, params Guid[] roleIds)
        => client.POSTAsync<TenantMemberAddEndpoint, TenantMemberAddRequest, ProblemDetails>(
            new() { TenantId = tenantId, UserId = userId, Roles = [.. roleIds] });
}
