using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Endpoints.Users;
using Backend.Features.Tenancy.Core;
using Backend.Features.Tenancy.Endpoints.Tenants;

namespace Backend.Tests.Features.Identity.Endpoints.Users;

/// <summary>
/// Tests for a <see cref="UserUpdateEndpoint"/> save that overlaps another change to the same account: of two
/// overlapping changes to its roles the later is refused whole, and no mixture of the two is ever stored.
/// </summary>
/// <remarks>
/// Each test holds the row the save locks, lets the save read the account and wait, makes the competing change
/// in the transaction holding the lock, and commits it.
/// </remarks>
public class UserUpdateConcurrencyTests(App app) : SessionRevocationTestsBase(app)
{
    /// <summary>The roles held at first, the ones the competing change leaves, and the ones the waiting save asks for.</summary>
    public static TheoryData<string, string, string> Overlaps => new()
    {
        { "A", "AB", "AC" }, // the other change added a different role
        { "AB", "A", "A" }, // it removed a role this save also removes
        { "A", "AB", "AB" }, // it added a role this save also adds
        { "AB", "A", "AB" } // it removed a role this save keeps
    };

    [Theory]
    [MemberData(nameof(Overlaps))]
    public async Task A_Save_In_A_Tenant_That_Lost_To_Another_Role_Change_Stores_Nothing(string held, string stored, string requested)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var (tenantId, administrator) = await ArrangeTenantAsync();
        var roles = await RolesAsync(() => CreateTenantRoleAsync(tenantId));
        var target = await CreateTenantUserAsync(tenantId, Pick(roles, held));
        var session = await SessionForAsync(target.Username, tenantId);

        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await Service<ITenantLock>().AcquireAsync([tenantId], cancellationToken);
        var save = SaveAsync(administrator, target.Id, isActive: false, Pick(roles, requested));
        await WaitUntilBlockedByThisTestAsync(save);
        await TenantAuthorizationService.ReplaceTenantRoleAssignmentsAsync(tenantId, target.Id, Pick(roles, stored), cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await AssertRefusedAsync(await save, target.Id, Pick(roles, stored));
        await AssertAliveAsync(session);
    }

    [Theory]
    [MemberData(nameof(Overlaps))]
    public async Task A_Save_In_Platform_Scope_That_Lost_To_Another_Role_Change_Stores_Nothing(string held, string stored, string requested)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var roles = await RolesAsync(CreatePlatformRoleAsync);
        var target = await CreatePlatformAccountAsync(Pick(roles, held));
        var session = await SessionForAsync(target.Username);
        await SetPlatformAdminAuthTokenAsync();

        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await LockAccountAsync(target.Id);
        var save = SaveAsync(Client, target.Id, isActive: false, Pick(roles, requested));
        await WaitUntilBlockedByThisTestAsync(save);
        var removed = Pick(roles, held).Except(Pick(roles, stored)).ToList();
        await DbContext.UserRoles
            .Where(assignment => assignment.UserId == target.Id && removed.Contains(assignment.RoleId))
            .ExecuteDeleteAsync(cancellationToken);
        foreach (var added in Pick(roles, stored).Except(Pick(roles, held)))
        {
            await UserService.AssignRoleAsync(target.Id, added);
        }
        await transaction.CommitAsync(cancellationToken);

        await AssertRefusedAsync(await save, target.Id, Pick(roles, stored));
        await AssertAliveAsync(session);
    }

    /// <summary>
    /// Verifies the member screen loses to a role change the user screen made while it waited, and only to that:
    /// a save that leaves the roles alone does not stand in its way.
    /// </summary>
    [Theory]
    [InlineData("AB", HttpStatusCode.BadRequest, "AB")]
    [InlineData("A", HttpStatusCode.OK, "AC")]
    public async Task A_Member_Save_Loses_To_The_Role_Change_It_Waited_For(string userScreen, HttpStatusCode expected, string stored)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var (tenantId, administrator) = await ArrangeTenantAsync();
        var roles = await RolesAsync(() => CreateTenantRoleAsync(tenantId));
        var target = await CreateTenantUserAsync(tenantId, Pick(roles, "A"));

        // The two queue for the tenant's row, so the user screen's save goes first.
        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await Service<ITenantLock>().AcquireAsync([tenantId], cancellationToken);
        var userSave = SaveAsync(administrator, target.Id, isActive: true, Pick(roles, userScreen));
        await WaitUntilBlockedByThisTestAsync(userSave);
        var memberSave = administrator.PUTAsync<TenantMemberUpdateRolesEndpoint, TenantMemberUpdateRolesRequest, ProblemDetails>(
            new() { TenantId = tenantId, UserId = target.Id, Roles = [.. Pick(roles, "AC")] });
        await WaitUntilBlockedByThisTestAsync(memberSave, requests: 2);
        await transaction.CommitAsync(cancellationToken);

        (await userSave).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var (response, problem) = await memberSave;
        response.StatusCode.Should().Be(expected);
        if (expected != HttpStatusCode.OK)
        {
            problem.Errors.First().Code.Should().Be(ErrorCodes.ConcurrentModification.Value);
        }
        (await RoleIdsOfAsync(target.Id)).Should().BeEquivalentTo(Pick(roles, stored));
    }

    [Fact]
    public async Task A_Member_Removed_While_The_Save_Waited_Is_A_Missing_Account()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var (tenantId, administrator) = await ArrangeTenantAsync();
        var roles = await RolesAsync(() => CreateTenantRoleAsync(tenantId));
        var target = await CreateTenantUserAsync(tenantId, Pick(roles, "A"));

        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await Service<ITenantLock>().AcquireAsync([tenantId], cancellationToken);
        var userSave = SaveAsync(administrator, target.Id, isActive: false, Pick(roles, "AB"));
        await WaitUntilBlockedByThisTestAsync(userSave);
        var memberSave = administrator.PUTAsync<TenantMemberUpdateRolesEndpoint, TenantMemberUpdateRolesRequest, ProblemDetails>(
            new() { TenantId = tenantId, UserId = target.Id, Roles = [.. Pick(roles, "AB")] });
        await WaitUntilBlockedByThisTestAsync(memberSave, requests: 2);
        DbContext.TenantMemberships.Remove((await MembershipService.GetAsync(tenantId, target.Id, cancellationToken))!);
        await DbContext.SaveChangesAsync(cancellationToken);
        await TenantAuthorizationService.ReplaceTenantRoleAssignmentsAsync(tenantId, target.Id, [], cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        (await userSave).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await memberSave).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, "both screens answer alike");
        await AssertUntouchedAsync(target.Id, []);
    }

    /// <summary>
    /// Verifies that a role deleted while a save waited to grant it is not reported as granted, on either screen.
    /// </summary>
    [Fact]
    public async Task A_Role_Deleted_While_The_Save_Waited_Is_Not_Reported_As_Granted()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var (tenantId, administrator) = await ArrangeTenantAsync();
        var roles = await RolesAsync(() => CreateTenantRoleAsync(tenantId));
        var target = await CreateTenantUserAsync(tenantId, Pick(roles, "A"));
        var deletedRoleId = Pick(roles, "B").Single();

        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await Service<ITenantLock>().AcquireAsync([tenantId], cancellationToken);
        var userSave = SaveAsync(administrator, target.Id, isActive: false, Pick(roles, "AB"));
        await WaitUntilBlockedByThisTestAsync(userSave);
        var memberSave = administrator.PUTAsync<TenantMemberUpdateRolesEndpoint, TenantMemberUpdateRolesRequest, ProblemDetails>(
            new() { TenantId = tenantId, UserId = target.Id, Roles = [.. Pick(roles, "AB")] });
        await WaitUntilBlockedByThisTestAsync(memberSave, requests: 2);
        DbContext.Roles.Remove(await DbContext.Roles.AcrossAllTenants().SingleAsync(role => role.Id == deletedRoleId, cancellationToken));
        await DbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await AssertRefusedAsync(await userSave, target.Id, Pick(roles, "A"), ErrorCodes.ReferencedRecordNotFound);
        await AssertRefusedAsync(await memberSave, target.Id, Pick(roles, "A"), ErrorCodes.ReferencedRecordNotFound);
    }

    /// <summary>
    /// Verifies that a role the account holds, deleted while the save waited, counts as a change to its roles; a
    /// save that still names it is told so instead.
    /// </summary>
    [Theory]
    [InlineData(false, "A", "concurrentModification")]
    [InlineData(false, "AB", "referencedRecordNotFound")]
    [InlineData(true, "A", "concurrentModification")]
    [InlineData(true, "AB", "referencedRecordNotFound")]
    public async Task A_Held_Role_Deleted_While_The_Save_Waited_Refuses_It(bool platformScope, string requested, string code)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var (tenantId, administrator) = await ArrangeTenantAsync();
        var roles = await RolesAsync(() => platformScope ? CreatePlatformRoleAsync() : CreateTenantRoleAsync(tenantId));
        var target = platformScope
            ? await CreatePlatformAccountAsync(Pick(roles, "AB"))
            : await CreateTenantUserAsync(tenantId, Pick(roles, "AB"));
        var deletedRoleId = Pick(roles, "B").Single();
        await SetPlatformAdminAuthTokenAsync();

        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await Service<ITenantLock>().AcquireAsync([tenantId], cancellationToken);
        await LockAccountAsync(target.Id);
        var save = SaveAsync(platformScope ? Client : administrator, target.Id, isActive: false, Pick(roles, requested));
        await WaitUntilBlockedByThisTestAsync(save);
        // Deleting a role leaves its assignments behind, which a save through this test's context would not.
        await DbContext.Roles.AcrossAllTenants()
            .Where(role => role.Id == deletedRoleId)
            .ExecuteUpdateAsync(set => set.SetProperty(role => role.IsDeleted, true), cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await AssertRefusedAsync(await save, target.Id, Pick(roles, "AB"), new ErrorCode(code));
    }

    /// <summary>
    /// Verifies that a save is refused whole when somebody else activated or deactivated the account while it
    /// waited, whether or not it asked for a change of that itself.
    /// </summary>
    [Theory]
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public async Task A_Save_Overlapping_A_Change_Of_The_Active_State_Is_Refused_Whole(bool platformScope, bool wasActive, bool requested)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var (tenantId, administrator) = await ArrangeTenantAsync();
        var roles = await RolesAsync(() => platformScope ? CreatePlatformRoleAsync() : CreateTenantRoleAsync(tenantId));
        var target = platformScope
            ? await CreatePlatformAccountAsync(Pick(roles, "A"))
            : await CreateTenantUserAsync(tenantId, Pick(roles, "A"));
        await SetPlatformAdminAuthTokenAsync();
        await SetActiveAsync(target.Id, wasActive);

        // Only the account's row is held: activating an account locks no tenant.
        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await SetActiveAsync(target.Id, !wasActive);
        var save = SaveAsync(platformScope ? Client : administrator, target.Id, requested, Pick(roles, "AB"));
        await WaitUntilBlockedByThisTestAsync(save);
        await transaction.CommitAsync(cancellationToken);

        var (response, problem) = await save;
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        problem.Errors.First().Code.Should().Be(ErrorCodes.ConcurrentModification.Value);
        var stored = await DbContext.Users.AsNoTracking().SingleAsync(user => user.Id == target.Id, cancellationToken);
        stored.IsActive.Should().Be(!wasActive, "the change that committed first stands");
        stored.FirstName.Should().NotBe("Renamed", "a refused save stores nothing");
        (await RoleIdsOfAsync(target.Id)).Should().BeEquivalentTo(Pick(roles, "A"));
    }

    /// <summary>
    /// Verifies that a name somebody else changed while the save waited survives a save that left it alone, and is
    /// what the save answers with.
    /// </summary>
    [Fact]
    public async Task A_Save_Answers_With_The_Profile_That_Is_Stored()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var (tenantId, administrator) = await ArrangeTenantAsync();
        var roles = await RolesAsync(() => CreateTenantRoleAsync(tenantId));
        var target = await CreateTenantUserAsync(tenantId, Pick(roles, "A"));

        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await DbContext.Users
            .Where(user => user.Id == target.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.LastName, "Meanwhile"), cancellationToken);
        var save = administrator.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, UserUpdateResponse>(
            new() { Id = target.Id, FirstName = "Renamed", LastName = target.LastName, IsActive = true, Roles = [.. Pick(roles, "A")] });
        await WaitUntilBlockedByThisTestAsync(save);
        await transaction.CommitAsync(cancellationToken);

        var (response, updated) = await save;
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var stored = await DbContext.Users.AsNoTracking().SingleAsync(user => user.Id == target.Id, cancellationToken);
        (stored.FirstName, stored.LastName).Should().Be(("Renamed", "Meanwhile"));
        (updated.FirstName, updated.LastName).Should().Be(("Renamed", "Meanwhile"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_Account_Deleted_While_The_Save_Waited_Is_A_Missing_Account(bool platformScope)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var (tenantId, administrator) = await ArrangeTenantAsync();
        var roleId = platformScope ? await CreatePlatformRoleAsync() : await CreateTenantRoleAsync(tenantId);
        var target = platformScope ? await CreatePlatformAccountAsync(roleId) : await CreateTenantUserAsync(tenantId, roleId);
        await SetPlatformAdminAuthTokenAsync();

        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await Service<ITenantLock>().AcquireAsync([tenantId], cancellationToken);
        await LockAccountAsync(target.Id);
        var save = SaveAsync(platformScope ? Client : administrator, target.Id, isActive: false, roleId);
        await WaitUntilBlockedByThisTestAsync(save);
        await DbContext.Users.Where(user => user.Id == target.Id).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        (await save).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// Verifies a save in platform scope takes the account's row only once it holds the rows of the account's
    /// tenants: the opposite order can deadlock with a change made inside one of them.
    /// </summary>
    [Fact]
    public async Task The_Account_Is_Locked_Only_After_Its_Tenants()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tenantId = (await CreateTenantAsync()).Id;
        var roles = await RolesAsync(CreatePlatformRoleAsync);
        var target = await CreatePlatformAccountAsync(Pick(roles, "A"));
        using (TenantContext.BeginTenant(tenantId))
        {
            DbContext.TenantMemberships.Add(new() { UserId = target.Id });
            await DbContext.SaveChangesAsync(cancellationToken);
        }
        await SetPlatformAdminAuthTokenAsync();

        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await Service<ITenantLock>().AcquireAsync([tenantId], cancellationToken);
        var save = SaveAsync(Client, target.Id, isActive: true, Pick(roles, "AB"));
        await WaitUntilBlockedByThisTestAsync(save);
        var lockAccount = () => LockAccountAsync(target.Id);
        await lockAccount.Should().NotThrowAsync("the save waiting for the tenant does not hold the account yet");
        await transaction.CommitAsync(cancellationToken);

        (await save).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await RoleIdsOfAsync(target.Id)).Should().BeEquivalentTo(Pick(roles, "AB"));
    }

    [Fact]
    public async Task A_Save_Refused_For_The_Last_Administrator_Stores_None_Of_It()
    {
        var tenantId = (await CreateTenantAsync()).Id;
        var editorRoleId = await CreateTenantRoleAsync(tenantId, Allow.User_Update);
        var administrator = await ClientForAsync((await CreateTenantUserAsync(tenantId, editorRoleId)).Username, tenantId);
        var target = await AddTenantAdministratorAsync(tenantId);
        var held = await RoleIdsOfAsync(target.Id);

        var (response, problem) = await SaveAsync(administrator, target.Id, isActive: true, await CreateTenantRoleAsync(tenantId));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        problem.Errors.First().Code.Should().Be(ErrorCodes.LastTenantAdministrator.Value);
        await AssertUntouchedAsync(target.Id, held);
    }

    [Fact]
    public async Task Roles_Are_Replaced_Within_A_Change_Only_In_Its_Transaction()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tenantId = (await CreateTenantAsync()).Id;
        var target = await CreateTenantUserAsync(tenantId);

        var inTenant = () => MembershipService.ReplaceRolesWithinChangeAsync(tenantId, target.Id, [], [], cancellationToken);
        var inPlatform = () => UserService.ReplacePlatformRolesAsync(target.Id, [], [], cancellationToken);

        await inTenant.Should().ThrowAsync<InvalidOperationException>();
        await inPlatform.Should().ThrowAsync<InvalidOperationException>();
    }

    /// <summary>A tenant, and a client able to use both the user screen and the member screen in it.</summary>
    private async Task<(Guid TenantId, HttpClient Administrator)> ArrangeTenantAsync()
    {
        var tenantId = (await CreateTenantAsync()).Id;
        var roleId = await CreateTenantRoleAsync(tenantId, Allow.User_Update, Allow.TenantMember_UpdateRoles);
        return (tenantId, await ClientForAsync((await CreateTenantUserAsync(tenantId, roleId)).Username, tenantId));
    }

    private async Task<User> CreatePlatformAccountAsync(params Guid[] roleIds)
    {
        var account = await CreateAccountWithoutMembershipAsync();
        await MarkAsPlatformAccountAsync(account.Id);
        foreach (var roleId in roleIds)
        {
            await UserService.AssignRoleAsync(account.Id, roleId);
        }

        return account;
    }

    private static async Task<Guid[]> RolesAsync(Func<Task<Guid>> create) => [await create(), await create(), await create()];

    /// <summary>The roles named by letter: A is the first, B the second, C the third.</summary>
    private static Guid[] Pick(Guid[] roles, string letters) => [.. letters.Select(letter => roles[letter - 'A'])];

    private static Task<TestResult<ProblemDetails>> SaveAsync(HttpClient client, Guid userId, bool isActive, params Guid[] roleIds)
        => client.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, ProblemDetails>(
            new() { Id = userId, FirstName = "Renamed", IsActive = isActive, Roles = [.. roleIds] });

    private async Task SetActiveAsync(Guid userId, bool isActive)
        => await DbContext.Users
            .Where(user => user.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.IsActive, isActive), TestContext.Current.CancellationToken);

    /// <summary>Locks the account's row in the test's transaction, failing at once when somebody else holds it.</summary>
    private async Task LockAccountAsync(Guid userId)
        => await DbContext.Database
            .SqlQuery<Guid>($"""SELECT "Id" FROM identity."Users" WHERE "Id" = {userId} FOR UPDATE NOWAIT""")
            .ToListAsync(TestContext.Current.CancellationToken);

    private async Task AssertRefusedAsync(TestResult<ProblemDetails> result, Guid userId, IEnumerable<Guid> roleIds, ErrorCode? code = null)
    {
        result.Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        result.Result.Errors.First().Code.Should().Be((code ?? ErrorCodes.ConcurrentModification).Value);
        await AssertUntouchedAsync(userId, roleIds);
    }

    /// <summary>Asserts that neither the name, the active state nor the roles of a refused save were stored.</summary>
    private async Task AssertUntouchedAsync(Guid userId, IEnumerable<Guid> roleIds)
    {
        var account = await DbContext.Users.AsNoTracking().SingleAsync(user => user.Id == userId, TestContext.Current.CancellationToken);
        account.FirstName.Should().NotBe("Renamed");
        account.IsActive.Should().BeTrue();
        (await RoleIdsOfAsync(userId)).Should().BeEquivalentTo(roleIds);
    }

    private async Task<List<Guid>> RoleIdsOfAsync(Guid userId)
        => await DbContext.UserRoles
            .AsNoTracking()
            .Where(assignment => assignment.UserId == userId)
            .Select(assignment => assignment.RoleId)
            .ToListAsync(TestContext.Current.CancellationToken);
}
