using AwesomeAssertions.Execution;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Endpoints.Account;
using Backend.Features.Identity.Endpoints.Users;
using TokenRequest = Backend.Features.Identity.Endpoints.Account.TokenRequest;

namespace Backend.Tests.Features.Identity.Endpoints.Users;

/// <summary>
/// Tests for the <see cref="UserUpdateEndpoint"/> covering updating users, non-existent users
/// and protected system-created users.
/// </summary>
public class UserUpdateTests(App app) : UsersTestsBase(app)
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
            .FirstAsync(u => u.Username == TestUsers.AdminUsername, cancellationToken: TestContext.Current.CancellationToken);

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
    /// Verifies that an update which read the account before its holder changed the password, and saves after,
    /// stores the administrator's edit and leaves the new password and its security stamp in place.
    /// </summary>
    /// <remarks>
    /// The password change, not committed yet, holds the account's row: the update reads the account as it was
    /// before the change, then has to wait for it to save.
    /// </remarks>
    [Fact]
    public async Task An_Update_Overlapping_A_Password_Change_Keeps_The_New_Password()
    {
        const string newPassword = "Changed#123";
        var cancellationToken = TestContext.Current.CancellationToken;
        var roleId = await CreateRoleAsync(Allow.User_Update);
        var administrator = await ClientForAsync((await CreateUserAsync(roleId)).Username);
        var target = await CreateUserAsync(roleId);

        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        var changedStamp = (await UserService.UpdatePasswordAsync(target, newPassword)).SecurityStamp;
        var update = administrator.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, UserUpdateResponse>(
            new() { Id = target.Id, FirstName = "Renamed", IsActive = true, Roles = [roleId] });
        await WaitUntilBlockedByThisTestAsync(update);
        await transaction.CommitAsync(cancellationToken);
        var (response, _) = await update;

        var stored = await StoredAsync(target.Id);
        var newPasswordStatus = await SignInStatusAsync(target.Username, newPassword);
        var oldPasswordStatus = await SignInStatusAsync(target.Username, TestUsers.DefaultPassword);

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
        var roleId = await CreateRoleAsync(Allow.User_Update);
        var administrator = await ClientForAsync((await CreateUserAsync(roleId)).Username);
        var target = await CreateUserAsync(roleId);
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
        var roleId = await CreateRoleAsync(Allow.User_Update);
        var otherRoleId = await CreateRoleAsync();
        var administrator = await CreateUserAsync(roleId);
        var client = await ClientForAsync(administrator.Username);
        var target = await CreateUserAsync(roleId);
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
    private async Task<HttpStatusCode> SignInStatusAsync(string username, string password)
    {
        var visitor = App.CreateClient(new ClientOptions { HandleCookies = false });
        var (response, _) = await visitor.POSTAsync<TokenEndpoint, TokenRequest, ProblemDetails>(
            new() { Username = username, Password = password });
        return response.StatusCode;
    }

    private async Task<User> StoredAsync(Guid userId)
        => await DbContext.Users.AsNoTracking().SingleAsync(user => user.Id == userId, TestContext.Current.CancellationToken);
}
