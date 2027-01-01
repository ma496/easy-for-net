using AwesomeAssertions.Execution;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Endpoints.Account;
using Backend.Features.Identity.Endpoints.Users;
using Backend.Features.Tenancy.Core;
using Backend.Tests.Features.Tenancy;
using TokenRequest = Backend.Features.Identity.Endpoints.Account.TokenRequest;

namespace Backend.Tests.Features.Identity.Endpoints.Users;

/// <summary>
/// Tests for the <see cref="UserUpdateEndpoint"/> covering updating users, non-existent users,
/// protected system-created users, and the account of another tenant that is out of reach.
/// </summary>
public class UserUpdateTests(App app) : TenancyTestsBase(app)
{
    /// <summary>
    /// Verifies that a created user can be successfully updated with new first name, last name, active status, and roles.
    /// </summary>
    [Fact]
    public async Task Update_User()
    {
        await SetAuthTokenAsync();

        var roleService = Service<IRoleService>();
        var faker = new Faker<UserCreateRequest>()
            .RuleFor(u => u.Username, f => f.Internet.UserName() + f.UniqueIndex)
            .RuleFor(u => u.Email, f => f.Internet.Email() + f.UniqueIndex)
            .RuleFor(u => u.Password, f => f.Internet.Password())
            .RuleFor(u => u.FirstName, f => f.Name.FirstName().PadRight(3, 'x'))
            .RuleFor(u => u.LastName, f => f.Name.LastName().PadRight(3, 'x'))
            .RuleFor(u => u.IsActive, f => true);
        var request = faker.Generate();
        request.Roles = [TestRoles.TestRoleId];
        var (createRsp, createRes) = await Client.POSTAsync<UserCreateEndpoint, UserCreateRequest, UserCreateResponse>(request);

        createRsp.StatusCode.Should().Be(HttpStatusCode.OK);

        var updateFaker = new Faker<UserUpdateRequest>()
            .RuleFor(u => u.Id, f => createRes.Id)
            .RuleFor(u => u.FirstName, f => f.Name.FirstName().PadRight(3, 'x'))
            .RuleFor(u => u.LastName, f => f.Name.LastName().PadRight(3, 'x'))
            .RuleFor(u => u.IsActive, f => false);
        var updateRequest = updateFaker.Generate();
        updateRequest.Roles = [TestRoles.TestOneRoleId, TestRoles.TestTwoRoleId];
        var (updateRsp, updateRes) = await Client.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, UserUpdateResponse>(updateRequest);

        updateRsp.StatusCode.Should().Be(HttpStatusCode.OK);
        updateRes.FirstName.Should().Be(updateRequest.FirstName);
        updateRes.LastName.Should().Be(updateRequest.LastName);
        updateRes.IsActive.Should().Be(updateRequest.IsActive);
        updateRes.Roles.Should().Equal(updateRequest.Roles);
    }

    /// <summary>
    /// Verifies that updating a non-existent user returns 404 NotFound.
    /// </summary>
    [Fact]
    public async Task Update_NonExistent_User()
    {
        await SetAuthTokenAsync();

        var roleService = Service<IRoleService>();
        var updateFaker = new Faker<UserUpdateRequest>()
            .RuleFor(u => u.Id, f => Guid.NewGuid())
            .RuleFor(u => u.FirstName, f => f.Name.FirstName().PadRight(3, 'x'))
            .RuleFor(u => u.LastName, f => f.Name.LastName().PadRight(3, 'x'))
            .RuleFor(u => u.IsActive, f => true);
        var updateRequest = updateFaker.Generate();
        updateRequest.Roles = [TestRoles.TestRoleId];
        var (updateRsp, _) = await Client.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, UserUpdateResponse>(updateRequest);

        updateRsp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// Verifies that updating the system-created admin user returns 400 Bad Request with <see cref="ErrorCodes.SystemCreatedUserCannotBeUpdated"/>.
    /// </summary>
    [Fact]
    public async Task Update_Admin_User_Should_Fail()
    {
        await SetAuthTokenAsync();

        // Get the system-created user
        var systemCreatedUser = await Service<IUserService>()
            .Users()
            .FirstAsync(u => u.Username == TestUsers.TenantAdminUsername, cancellationToken: TestContext.Current.CancellationToken);

        var roleService = Service<IRoleService>();
        var (updateRsp, res) = await Client.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, ProblemDetails>(
            new()
            {
                Id = systemCreatedUser.Id,
                FirstName = "Modified",
                LastName = "Default",
                IsActive = false,
                Roles = [TestRoles.TestRoleId]
            });

        updateRsp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        res.Errors.Should().ContainSingle();
        res.Errors.First().Code.Should().Be(ErrorCodes.SystemCreatedUserCannotBeUpdated.Value);
    }

    /// <summary>
    /// Verifies that updating an account holding no membership in the tenant being acted in answers
    /// exactly as updating an account that does not exist does, and leaves it untouched.
    /// </summary>
    /// <remarks>
    /// The request asks for a change to the account's profile and for it to be deactivated, so the
    /// stored values compared afterwards say whether any part of it was applied: an account reached by
    /// an administrator of another tenant would come back renamed, and - the more dangerous half -
    /// an account whose active flag was reached from outside its tenant would be one deactivation away
    /// from losing the access it was meant to keep.
    /// </remarks>
    [Fact]
    public async Task Cross_Tenant_User_Responds_As_Missing()
    {
        var acted = await CreateTenantAsync();
        var other = await CreateTenantAsync();
        var actedRoleId = await CreateTenantRoleAsync(acted.Id, Allow.User_View, Allow.User_Update);
        var administrator = await CreateTenantUserAsync(acted.Id, actedRoleId);
        var stranger = await CreateTenantUserAsync(
            other.Id, await CreateTenantRoleAsync(other.Id, Allow.User_View));

        var stored = await DbContext.Users
            .AsNoTracking()
            .SingleAsync(account => account.Id == stranger.Id, TestContext.Current.CancellationToken);
        var before = (stored.Username, stored.Email, stored.FirstName, stored.LastName, stored.IsActive);

        var client = await ClientForAsync(administrator.Username);

        var (refused, _) = await client
            .PUTAsync<UserUpdateEndpoint, UserUpdateRequest, UserUpdateResponse>(new()
            {
                Id = stranger.Id,
                FirstName = "Changed",
                LastName = "Changed",
                IsActive = false,
                Roles = [actedRoleId]
            });

        var (unknown, _) = await client
            .PUTAsync<UserUpdateEndpoint, UserUpdateRequest, UserUpdateResponse>(new()
            {
                Id = Guid.NewGuid(),
                FirstName = "Changed",
                LastName = "Changed",
                IsActive = false,
                Roles = [actedRoleId]
            });

        refused.StatusCode.Should().Be(unknown.StatusCode,
            "an account of another tenant and an account that never existed are one answer, not two");
        refused.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var refusedBody = await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var unknownBody = await unknown.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        refusedBody.Should().Be(unknownBody,
            "nothing in the answer distinguishes an account the caller may not administer from one that is not there");

        var after = await DbContext.Users
            .AsNoTracking()
            .SingleAsync(account => account.Id == stranger.Id, TestContext.Current.CancellationToken);
        after.IsActive.Should().BeTrue("the request asked for the account to be deactivated from outside its tenant, and was refused before reaching it");
        (after.Username, after.Email, after.FirstName, after.LastName, after.IsActive).Should().Be(before,
            "no part of the update was applied to the account of another tenant");
    }

    /// <summary>
    /// Verifies that an account belonging to another tenant as well is not one tenant's to change:
    /// the refusal names the shared standing, and the account is left active. An account is one
    /// identity across every tenant it belongs to, so deactivating it here would lock it out of the
    /// other tenant too - and anybody can reach this standing unaided, by creating a tenant of their
    /// own and adding somebody else's member to it.
    /// </summary>
    [Fact]
    public async Task Account_Shared_With_Another_Tenant_Cannot_Be_Updated()
    {
        var acted = await CreateTenantAsync();
        var other = await CreateTenantAsync();
        var administrator = await CreateTenantUserAsync(
            acted.Id, await CreateTenantRoleAsync(acted.Id, Allow.User_Update));
        var ordinaryRoleId = await CreateTenantRoleAsync(acted.Id, Allow.User_View);
        var shared = await CreateTenantUserAsync(acted.Id, ordinaryRoleId);
        var cancellationToken = TestContext.Current.CancellationToken;

        await MembershipService.AddAsync(other.Id, shared.Id, [], cancellationToken);

        var client = await ClientForAsync(administrator.Username, acted.Id);

        var (response, problem) = await client.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, ProblemDetails>(
            new() { Id = shared.Id, FirstName = "Locked", LastName = "Out", IsActive = false, Roles = [ordinaryRoleId] });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        problem.Errors.Should().ContainSingle();
        problem.Errors.First().Code.Should().Be(ErrorCodes.UserSharedAcrossTenants.Value);

        var stored = await DbContext.Users
            .AsNoTracking()
            .SingleAsync(account => account.Id == shared.Id, cancellationToken);

        stored.IsActive.Should().BeTrue("nothing of the request was applied, so the account is still usable in the tenant it also belongs to");
        stored.FirstName.Should().NotBe("Locked");
    }

    /// <summary>
    /// Verifies the other half of that rule: an account that belongs to this tenant alone is
    /// administered here exactly as before, so the refusal above is about the account being shared
    /// rather than about the surface being closed.
    /// </summary>
    [Fact]
    public async Task Account_Of_This_Tenant_Alone_Is_Still_Updated()
    {
        var acted = await CreateTenantAsync();
        var administrator = await CreateTenantUserAsync(
            acted.Id, await CreateTenantRoleAsync(acted.Id, Allow.User_Update));
        var ordinaryRoleId = await CreateTenantRoleAsync(acted.Id, Allow.User_View);
        var member = await CreateTenantUserAsync(acted.Id, ordinaryRoleId);

        var client = await ClientForAsync(administrator.Username, acted.Id);

        var (response, updated) = await client.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, UserUpdateResponse>(
            new() { Id = member.Id, FirstName = "Still", LastName = "Administered", IsActive = true, Roles = [ordinaryRoleId] });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        updated.FirstName.Should().Be("Still");
    }

    /// <summary>
    /// Verifies that an update which read the account before its holder changed the password, and saves after,
    /// stores the administrator's edit and leaves the new password and its security stamp in place.
    /// </summary>
    /// <remarks>The tenant's lock, held here, keeps the update waiting between its read and its save.</remarks>
    [Fact]
    public async Task An_Update_Overlapping_A_Password_Change_Keeps_The_New_Password()
    {
        const string newPassword = "Changed#123";
        var cancellationToken = TestContext.Current.CancellationToken;
        var tenantId = (await CreateTenantAsync()).Id;
        var roleId = await CreateTenantRoleAsync(tenantId, Allow.User_Update);
        var administrator = await ClientForAsync((await CreateTenantUserAsync(tenantId, roleId)).Username, tenantId);
        var target = await CreateTenantUserAsync(tenantId, roleId);
        var holder = await ClientForAsync(target.Username, tenantId);

        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await Service<ITenantLock>().AcquireAsync([tenantId], cancellationToken);
        var update = administrator.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, UserUpdateResponse>(
            new() { Id = target.Id, FirstName = "Renamed", IsActive = true, Roles = [roleId] });
        await WaitUntilBlockedByThisTestAsync(update);
        var (changed, _) = await holder.POSTAsync<ChangePasswordEndpoint, ChangePasswordRequest, EmptyResponse>(
            new() { CurrentPassword = TestUsers.DefaultPassword, NewPassword = newPassword });
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        var changedStamp = (await StoredAsync(target.Id)).SecurityStamp;
        await transaction.CommitAsync(cancellationToken);
        var (response, _) = await update;

        var stored = await StoredAsync(target.Id);
        var tenantIdentifier = await TenantIdentifierOfAsync(tenantId);
        var newPasswordStatus = await SignInStatusAsync(target.Username, newPassword, tenantIdentifier);
        var oldPasswordStatus = await SignInStatusAsync(target.Username, TestUsers.DefaultPassword, tenantIdentifier);

        using var _ = new AssertionScope();
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        stored.FirstName.Should().Be("Renamed", "the administrator's edit is stored");
        stored.SecurityStamp.Should().Be(changedStamp, "the stamp the password change set still ends the old sessions");
        newPasswordStatus.Should().Be(HttpStatusCode.OK);
        oldPasswordStatus.Should().Be(HttpStatusCode.BadRequest, "a password its holder replaced never works again");
    }

    /// <summary>
    /// Verifies that deactivating an account renews its security stamp, which is what refuses a renewal
    /// racing the revocation.
    /// </summary>
    [Fact]
    public async Task Deactivating_An_Account_Renews_Its_Security_Stamp()
    {
        var tenantId = (await CreateTenantAsync()).Id;
        var roleId = await CreateTenantRoleAsync(tenantId, Allow.User_Update);
        var administrator = await ClientForAsync((await CreateTenantUserAsync(tenantId, roleId)).Username, tenantId);
        var target = await CreateTenantUserAsync(tenantId, roleId);
        var before = await StoredAsync(target.Id);

        var (response, _) = await administrator.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, UserUpdateResponse>(
            new() { Id = target.Id, IsActive = false, Roles = [roleId] });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var after = await StoredAsync(target.Id);
        after.IsActive.Should().BeFalse();
        after.SecurityStamp.Should().NotBe(before.SecurityStamp);
    }

    /// <summary>
    /// Verifies that the account says who changed it last and when after a save that changed only its roles, and
    /// that a save changing nothing leaves that alone, on an inactive account too.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task A_Save_Stamps_The_Account_Only_When_It_Changes_Something(bool isActive, bool changesRoles)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tenantId = (await CreateTenantAsync()).Id;
        var roleId = await CreateTenantRoleAsync(tenantId, Allow.User_Update);
        var otherRoleId = await CreateTenantRoleAsync(tenantId);
        var administrator = await CreateTenantUserAsync(tenantId, roleId);
        var client = await ClientForAsync(administrator.Username, tenantId);
        var target = await CreateTenantUserAsync(tenantId, roleId);
        await DbContext.Users
            .Where(user => user.Id == target.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.IsActive, isActive), cancellationToken);
        var before = await StoredAsync(target.Id);

        var (response, _) = await client.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, UserUpdateResponse>(new()
        {
            Id = target.Id,
            FirstName = target.FirstName,
            LastName = target.LastName,
            IsActive = isActive,
            Roles = changesRoles ? [roleId, otherRoleId] : [roleId]
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var after = await StoredAsync(target.Id);
        if (changesRoles)
        {
            after.UpdatedAt.Should().BeAfter(before.UpdatedAt!.Value);
            after.UpdatedBy.Should().Be(administrator.Id);
        }
        else
        {
            (after.UpdatedAt, after.UpdatedBy, after.SecurityStamp).Should().Be((before.UpdatedAt, before.UpdatedBy, before.SecurityStamp));
        }
    }

    /// <summary>The status a sign-in with the given password answers with.</summary>
    private async Task<HttpStatusCode> SignInStatusAsync(string username, string password, string? tenantIdentifier)
    {
        var visitor = App.CreateClient(new ClientOptions { HandleCookies = false });
        var (response, _) = await visitor.POSTAsync<TokenEndpoint, TokenRequest, ProblemDetails>(
            new() { Username = username, Password = password, TenantIdentifier = tenantIdentifier });
        return response.StatusCode;
    }

    private async Task<User> StoredAsync(Guid userId)
        => await DbContext.Users.AsNoTracking().SingleAsync(user => user.Id == userId, TestContext.Current.CancellationToken);
}
