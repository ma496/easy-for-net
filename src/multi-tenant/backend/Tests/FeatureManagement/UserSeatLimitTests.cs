using Backend.Exceptions;
using Backend.Features.Identity.Endpoints.Users;
using Backend.Features.Tenancy.Core;
using Backend.Features.Tenancy.Endpoints.Tenants;

namespace Backend.Tests.FeatureManagement;

/// <summary>
/// Pins the seat limit <c>Identity.MaxUserCount</c> sets: an account beyond it is refused on every
/// path that brings one into a tenant, a platform account takes no seat, a removed member frees one,
/// and the users screen is told the same numbers the limit is enforced against.
/// </summary>
/// <remarks>
/// Every limit is written for a tenant the test created itself, so no other test's tenant is affected.
/// </remarks>
public class UserSeatLimitTests(App app) : FeatureTestsBase(app)
{
    [Fact]
    public async Task Creating_An_Account_Beyond_The_Limit_Is_Refused()
    {
        var tenant = await CreateTenantAsync();
        var roleId = await CreateTenantRoleAsync(tenant.Id, Allow.User_View, Allow.User_Create);
        var administrator = await CreateTenantUserAsync(tenant.Id, roleId);
        await SetForTenantAsync(tenant.Id, FeatureNames.Identity_MaxUserCount, "2");
        await SignInAsAsync(administrator.Username, tenant.Id);

        var (lastSeat, _) = await CreateUserAsync(roleId);
        lastSeat.StatusCode.Should().Be(HttpStatusCode.OK, "the administrator holds one seat and the plan allows two");

        var request = NewUserRequest(roleId);
        var (refused, problem) = await Client
            .POSTAsync<UserCreateEndpoint, UserCreateRequest, ProblemDetails>(request);

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        problem.Errors.Should().ContainSingle()
               .Which.Code.Should().Be(ErrorCodes.FeatureLimitExceeded.Value);
        (await DbContext.Users.AnyAsync(account => account.Username == request.Username, TestContext.Current.CancellationToken))
            .Should().BeFalse("a refused account is not left behind without its membership");
    }

    [Fact]
    public async Task Overlapping_Creations_Never_Share_The_Last_Seat()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tenant = await CreateTenantAsync();
        var roleId = await CreateTenantRoleAsync(tenant.Id, Allow.User_Create);
        var administrator = await CreateTenantUserAsync(tenant.Id, roleId);
        await SetForTenantAsync(tenant.Id, FeatureNames.Identity_MaxUserCount, "2");
        var client = await ClientForAsync(administrator.Username, tenant.Id);
        UserCreateRequest[] requests = [NewUserRequest(roleId), NewUserRequest(roleId)];

        // Both are let past every check made before the lock, and only then decided one after the other.
        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await Service<ITenantLock>().AcquireAsync([tenant.Id], cancellationToken);
        var creations = requests
            .Select(request => client.POSTAsync<UserCreateEndpoint, UserCreateRequest, ProblemDetails>(request))
            .ToList();
        await WaitUntilBlockedByThisTestAsync(Task.WhenAny(creations), requests: 2);
        await transaction.CommitAsync(cancellationToken);
        var answers = await Task.WhenAll(creations);

        answers.Select(answer => answer.Response.StatusCode)
            .Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Forbidden]);
        var refused = Array.FindIndex(answers, answer => answer.Response.StatusCode == HttpStatusCode.Forbidden);
        answers[refused].Result.Errors.Should().ContainSingle()
            .Which.Code.Should().Be(ErrorCodes.FeatureLimitExceeded.Value);
        var created = requests[1 - refused].Username;
        (await MembersAsync(tenant.Id)).Should().BeEquivalentTo([administrator.Username, created],
            "the refused creation left no account, membership or role behind");

        await SetForTenantAsync(tenant.Id, FeatureNames.Identity_MaxUserCount, "3");
        var (retried, _) = await client.POSTAsync<UserCreateEndpoint, UserCreateRequest, ProblemDetails>(requests[refused]);
        retried.StatusCode.Should().Be(HttpStatusCode.OK, "the refused username and email address are free to use again");
    }

    [Fact]
    public async Task Adding_A_Member_Beyond_The_Limit_Is_Refused_Even_From_The_Platform()
    {
        var tenant = await CreateTenantAsync();
        await CreateTenantUserAsync(tenant.Id);
        await SetForTenantAsync(tenant.Id, FeatureNames.Identity_MaxUserCount, "1");
        var newcomer = await CreateAccountWithoutMembershipAsync();
        await SetPlatformAdminAuthTokenAsync();

        var (response, problem) = await AddMemberAsync(tenant.Id, newcomer.Id);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            "the limit is a fact about the tenant, so it binds a platform administrator too");
        problem.Errors.Should().ContainSingle()
               .Which.Code.Should().Be(ErrorCodes.FeatureLimitExceeded.Value);
        (await MembershipService.IsMemberAsync(tenant.Id, newcomer.Id, TestContext.Current.CancellationToken))
            .Should().BeFalse();
    }

    [Fact]
    public async Task A_Platform_Account_Takes_No_Seat()
    {
        var tenant = await CreateTenantAsync();
        await CreateTenantUserAsync(tenant.Id);
        await SetForTenantAsync(tenant.Id, FeatureNames.Identity_MaxUserCount, "1");
        var platformAccount = await CreateAccountWithoutMembershipAsync();
        await MarkAsPlatformAccountAsync(platformAccount.Id);
        await SetPlatformAdminAuthTokenAsync();

        var (response, _) = await AddMemberAsync(tenant.Id, platformAccount.Id);

        response.StatusCode.Should().Be(HttpStatusCode.OK, "every seat is taken, but a platform account needs none");
        (await TenantAuthorizationService.CountTenantSeatsAsync(tenant.Id, TestContext.Current.CancellationToken))
            .Should().Be(1);
    }

    [Fact]
    public async Task Removing_A_Member_Frees_A_Seat()
    {
        var tenant = await CreateTenantAsync();
        // Joined through the service so it becomes the tenant's administrator, which is what lets the
        // other member leave without tripping the last-administrator guard.
        var administrator = await CreateAccountWithoutMembershipAsync();
        await MembershipService.AddAsync(tenant.Id, administrator.Id, [], TestContext.Current.CancellationToken);
        var leaving = await CreateAccountWithoutMembershipAsync();
        await MembershipService.AddAsync(tenant.Id, leaving.Id, [], TestContext.Current.CancellationToken);
        await SetForTenantAsync(tenant.Id, FeatureNames.Identity_MaxUserCount, "2");
        var newcomer = await CreateAccountWithoutMembershipAsync();

        var full = async () => await MembershipService.AddAsync(tenant.Id, newcomer.Id, [], TestContext.Current.CancellationToken);
        (await full.Should().ThrowAsync<FeatureLimitExceededException>())
            .Which.Limit.Should().Be(2);

        (await MembershipService.RemoveAsync(tenant.Id, leaving.Id, TestContext.Current.CancellationToken))
            .Should().Be(TenantMembershipChangeOutcome.Applied);

        await MembershipService.AddAsync(tenant.Id, newcomer.Id, [], TestContext.Current.CancellationToken);
        (await MembershipService.IsMemberAsync(tenant.Id, newcomer.Id, TestContext.Current.CancellationToken))
            .Should().BeTrue();
    }

    [Fact]
    public async Task The_Seats_Endpoint_Reports_Usage_And_The_Limit()
    {
        var tenant = await CreateTenantAsync();
        var roleId = await CreateTenantRoleAsync(tenant.Id, Allow.User_View);
        var viewer = await CreateTenantUserAsync(tenant.Id, roleId);
        await CreateTenantUserAsync(tenant.Id);
        await SetForTenantAsync(tenant.Id, FeatureNames.Identity_MaxUserCount, "5");
        await SignInAsAsync(viewer.Username, tenant.Id);

        var (response, seats) = await Client.GETAsync<UserSeatsEndpoint, UserSeatsResponse>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        seats.Used.Should().Be(2);
        seats.Limit.Should().Be(5);
    }

    [Fact]
    public async Task The_Seats_Endpoint_Reports_No_Limit_In_Platform_Scope()
    {
        await SetPlatformAdminAuthTokenAsync();

        var (response, seats) = await Client.GETAsync<UserSeatsEndpoint, UserSeatsResponse>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        seats.Limit.Should().BeNull("platform scope is inside nobody's plan");
        seats.Used.Should().BePositive("the platform administrator itself is a platform account");
    }

    [Fact]
    public async Task The_Tenant_Seats_Endpoint_Reports_The_Route_Tenant_To_The_Platform()
    {
        var tenant = await CreateTenantAsync();
        await CreateTenantUserAsync(tenant.Id);
        await SetForTenantAsync(tenant.Id, FeatureNames.Identity_MaxUserCount, "1");
        await SetPlatformAdminAuthTokenAsync();

        var (response, seats) = await Client
            .GETAsync<TenantMemberSeatsEndpoint, TenantMemberSeatsRequest, TenantMemberSeatsResponse>(new() { TenantId = tenant.Id });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        seats.Used.Should().Be(1);
        seats.Limit.Should().Be(1, "the limit is the route tenant's, though the platform acts in no tenant");
    }

    [Fact]
    public async Task The_Tenant_Seats_Endpoint_Refuses_A_Caller_With_No_Standing_There()
    {
        var own = await CreateTenantAsync();
        var other = await CreateTenantAsync();
        var roleId = await CreateTenantRoleAsync(own.Id, Allow.TenantMember_View);
        var viewer = await CreateTenantUserAsync(own.Id, roleId);
        await SignInAsAsync(viewer.Username, own.Id);

        var (response, problem) = await Client
            .GETAsync<TenantMemberSeatsEndpoint, TenantMemberSeatsRequest, ProblemDetails>(new() { TenantId = other.Id });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        problem.Errors.Should().ContainSingle().Which.Code.Should().Be(ErrorCodes.NotTenantMember.Value);
    }

    /// <summary>
    /// The usernames behind a tenant's memberships; a membership whose account is missing shows as <see langword="null"/>.
    /// </summary>
    private async Task<List<string?>> MembersAsync(Guid tenantId)
        => await DbContext.TenantMemberships
            .AcrossAllTenants()
            .Where(membership => membership.TenantId == tenantId)
            .Select(membership => DbContext.Users
                .Where(account => account.Id == membership.UserId)
                .Select(account => account.Username)
                .FirstOrDefault())
            .ToListAsync(TestContext.Current.CancellationToken);

    private Task<TestResult<ProblemDetails>> AddMemberAsync(Guid tenantId, Guid userId)
        => Client.POSTAsync<TenantMemberAddEndpoint, TenantMemberAddRequest, ProblemDetails>(new()
        {
            TenantId = tenantId,
            UserId = userId,
            Roles = []
        });

    private Task<TestResult<UserCreateResponse>> CreateUserAsync(Guid roleId)
        => Client.POSTAsync<UserCreateEndpoint, UserCreateRequest, UserCreateResponse>(NewUserRequest(roleId));

    private static UserCreateRequest NewUserRequest(Guid roleId)
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        return new UserCreateRequest
        {
            Username = $"seat{suffix}",
            Email = $"seat{suffix}@example.com",
            Password = "Password#123",
            IsActive = true,
            Roles = [roleId]
        };
    }
}
