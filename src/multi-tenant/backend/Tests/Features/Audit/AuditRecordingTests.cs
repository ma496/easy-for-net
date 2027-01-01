using Backend.Features.Audit.Core;
using Backend.Features.Audit.Core.Entities;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Endpoints.Account;
using Backend.Features.Identity.Endpoints.Roles;
using Backend.Features.Identity.Endpoints.Users;
using static Backend.Tests.Features.Audit.AuditEntries;

namespace Backend.Tests.Features.Audit;

/// <summary>
/// Tests that creating, updating and deleting users and roles through the API is recorded, once each,
/// with the actor and the values.
/// </summary>
public class AuditRecordingTests(App app) : AuditTestsBase(app)
{
    [Fact]
    public async Task Creating_A_User_Is_Recorded_With_Its_Values_And_Roles()
    {
        var administrator = await SignInAsAdministratorAsync();
        var role = await CreateRoleAsync();
        var request = new UserCreateRequest
        {
            Username = $"u{Guid.NewGuid():N}",
            Email = $"{Guid.NewGuid():N}@example.com",
            Password = $"Password{Guid.NewGuid():N}",
            FirstName = "Ayesha",
            IsActive = true,
            Roles = [role.Id]
        };

        var (response, created) = await Client.POSTAsync<UserCreateEndpoint, UserCreateRequest, UserCreateResponse>(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var entry = (await EntriesAsync<User>(created.Id)).Should().ContainSingle().Subject;
        entry.Action.Should().Be(AuditAction.Created);
        entry.EntityName.Should().Be(request.Username);
        AssertActor(entry, administrator);

        var fields = FieldsOf(entry);
        fields["username"].New!.GetValue<string>().Should().Be(request.Username);
        fields["username"].Old.Should().BeNull();
        fields["isActive"].New!.GetValue<bool>().Should().BeTrue();
        fields["roles"].Added.Should().Equal(role.Name);
        fields["roles"].Removed.Should().BeNull();
        AssertWithheld(fields["passwordHash"]);
        fields.Should().NotContainKeys("id", "lastName", "usernameNormalized", "emailNormalized", "securityStamp",
            "accessFailedCount", "createdAt", "createdBy", "updatedAt", "updatedBy");
        await AssertNowhereInTheLogAsync(DbContext, request.Password);
    }

    [Fact]
    public async Task Updating_A_User_Records_Only_What_Changed_And_Its_Roles_By_Name()
    {
        var administrator = await SignInAsAdministratorAsync();
        var kept = await CreateRoleAsync();
        var taken = await CreateRoleAsync();
        var given = await CreateRoleAsync();
        var user = await CreateMemberAsync(kept.Id, taken.Id);

        await UpdateUserAsync(user.Id, "Bilal", kept.Id, given.Id);

        var entry = (await EntriesAsync<User>(user.Id)).Should().ContainSingle().Subject;
        entry.Action.Should().Be(AuditAction.Updated);
        entry.EntityName.Should().Be(user.Username);
        AssertActor(entry, administrator);

        var fields = FieldsOf(entry);
        fields.Keys.Should().BeEquivalentTo("firstName", "roles");
        fields["firstName"].Old.Should().BeNull();
        fields["firstName"].New!.GetValue<string>().Should().Be("Bilal");
        fields["roles"].Added.Should().Equal(given.Name);
        fields["roles"].Removed.Should().Equal(taken.Name);

        var held = await DbContext.UserRoles.AsNoTracking()
            .Where(link => link.UserId == user.Id)
            .Select(link => link.RoleId)
            .ToListAsync(TestContext.Current.CancellationToken);
        held.Should().BeEquivalentTo([kept.Id, given.Id], "what is recorded is what was stored");
    }

    [Fact]
    public async Task Changing_Only_A_Users_Roles_Records_Only_The_Roles()
    {
        await SignInAsAdministratorAsync();
        var held = await CreateRoleAsync();
        var given = await CreateRoleAsync();
        var user = await CreateMemberAsync(held.Id);

        await UpdateUserAsync(user.Id, user.FirstName, held.Id);
        (await EntriesAsync<User>(user.Id)).Should().BeEmpty("a save that changes nothing records nothing");
        await UpdateUserAsync(user.Id, user.FirstName, held.Id, given.Id);

        var entry = (await EntriesAsync<User>(user.Id)).Should().ContainSingle().Subject;
        entry.Action.Should().Be(AuditAction.Updated);
        entry.EntityName.Should().Be(user.Username);
        var fields = FieldsOf(entry);
        fields.Keys.Should().Equal("roles");
        fields["roles"].Added.Should().Equal(given.Name);
    }

    [Fact]
    public async Task An_Update_That_Changes_Nothing_Is_Not_Recorded()
    {
        await SignInAsAdministratorAsync();
        var role = await CreateRoleAsync();
        var user = await CreateMemberAsync(role.Id);
        await UpdateUserAsync(user.Id, "Bilal", role.Id);

        await UpdateUserAsync(user.Id, "Bilal", role.Id);
        await UpdateRoleAsync(role.Id, role.Name, role.Description);

        (await EntriesAsync<User>(user.Id)).Should().ContainSingle();
        (await EntriesAsync<Role>(role.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task Deleting_A_User_Records_Its_Values_And_The_Roles_It_Held()
    {
        var administrator = await SignInAsAdministratorAsync();
        var role = await CreateRoleAsync();
        var user = await CreateMemberAsync(role.Id);

        var (response, _) = await Client.DELETEAsync<UserDeleteEndpoint, UserDeleteRequest, UserDeleteResponse>(new() { Id = user.Id });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var entry = (await EntriesAsync<User>(user.Id)).Should().ContainSingle().Subject;
        entry.Action.Should().Be(AuditAction.Deleted);
        entry.EntityName.Should().Be(user.Username);
        AssertActor(entry, administrator);

        var fields = FieldsOf(entry);
        fields["email"].Old!.GetValue<string>().Should().Be(user.Email);
        fields["email"].New.Should().BeNull();
        fields["roles"].Removed.Should().Equal(role.Name);
        AssertWithheld(fields["passwordHash"]);
    }

    [Fact]
    public async Task Deleting_Users_In_Bulk_Records_Each_With_The_Roles_It_Held()
    {
        var administrator = await SignInAsAdministratorAsync();
        var role = await CreateRoleAsync();
        var first = await CreateMemberAsync(role.Id);
        var second = await CreateMemberAsync();

        var (response, deleted) = await Client.POSTAsync<UserBulkDeleteEndpoint, UserBulkDeleteRequest, UserBulkDeleteResponse>(
            new() { Ids = [first.Id, second.Id] });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        deleted.Succeeded.Should().Be(2);
        foreach (var user in new[] { first, second })
        {
            var entry = (await EntriesAsync<User>(user.Id)).Should().ContainSingle().Subject;
            entry.Action.Should().Be(AuditAction.Deleted);
            entry.EntityName.Should().Be(user.Username);
            AssertActor(entry, administrator);
            FieldsOf(entry)["email"].Old!.GetValue<string>().Should().Be(user.Email);
        }

        FieldsOf((await EntriesAsync<User>(first.Id)).Single())["roles"].Removed.Should().Equal(role.Name);
        FieldsOf((await EntriesAsync<User>(second.Id)).Single()).Should().NotContainKey("roles");
    }

    [Fact]
    public async Task Deactivating_Users_In_Bulk_Records_Only_The_Ones_It_Changed()
    {
        var administrator = await SignInAsAdministratorAsync();
        var first = await CreateMemberAsync();
        var second = await CreateMemberAsync();
        var inactive = await CreateMemberAsync();
        await DbContext.Users.Where(user => user.Id == inactive.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.IsActive, false), TestContext.Current.CancellationToken);

        var (response, changed) = await Client.POSTAsync<UserBulkSetActiveEndpoint, UserBulkSetActiveRequest, UserBulkSetActiveResponse>(
            new() { Ids = [first.Id, second.Id, inactive.Id], IsActive = false });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        changed.Succeeded.Should().Be(3);
        foreach (var user in new[] { first, second })
        {
            var entry = (await EntriesAsync<User>(user.Id)).Should().ContainSingle().Subject;
            entry.Action.Should().Be(AuditAction.Updated);
            entry.EntityName.Should().Be(user.Username);
            AssertActor(entry, administrator);
            var fields = FieldsOf(entry);
            fields.Keys.Should().Equal("isActive");
            fields["isActive"].Old!.GetValue<bool>().Should().BeTrue();
            fields["isActive"].New!.GetValue<bool>().Should().BeFalse();
        }

        (await EntriesAsync<User>(inactive.Id)).Should().BeEmpty();
        (await DbContext.Users.AsNoTracking().CountAsync(
            user => (user.Id == first.Id || user.Id == second.Id) && !user.IsActive, TestContext.Current.CancellationToken))
            .Should().Be(2, "what is recorded is what was stored");
    }

    [Fact]
    public async Task A_Role_Is_Recorded_From_Creation_To_Deletion()
    {
        var administrator = await SignInAsAdministratorAsync();
        var name = $"Role {Guid.NewGuid():N}";

        var (_, role) = await Client.POSTAsync<RoleCreateEndpoint, RoleCreateRequest, RoleCreateResponse>(
            new() { Name = name, Description = "The first description" });
        await UpdateRoleAsync(role.Id, name, "The second description");
        var (response, _) = await Client.DELETEAsync<RoleDeleteEndpoint, RoleDeleteRequest, RoleDeleteResponse>(new() { Id = role.Id });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var entries = await EntriesAsync<Role>(role.Id);
        entries.Select(entry => entry.Action).Should().Equal(AuditAction.Created, AuditAction.Updated, AuditAction.Deleted);
        entries.Should().OnlyContain(entry => entry.EntityName == name);
        entries.ForEach(entry => AssertActor(entry, administrator));

        FieldsOf(entries[0])["description"].New!.GetValue<string>().Should().Be("The first description");

        var updated = FieldsOf(entries[1]);
        updated.Keys.Should().Equal("description");
        updated["description"].Old!.GetValue<string>().Should().Be("The first description");
        updated["description"].New!.GetValue<string>().Should().Be("The second description");

        var deleted = FieldsOf(entries[2]);
        deleted["description"].Old!.GetValue<string>().Should().Be("The second description");
        deleted.Should().NotContainKeys("isDeleted", "deletedAt", "deletedBy");

        var stored = await DbContext.Roles.AsNoTracking().IgnoreQueryFilters()
            .SingleAsync(candidate => candidate.Id == role.Id, TestContext.Current.CancellationToken);
        stored.IsDeleted.Should().BeTrue();
        stored.DeletedBy.Should().Be(administrator.Id);
    }

    [Fact]
    public async Task Permissions_Given_To_And_Taken_From_A_Role_Are_Recorded_By_Name()
    {
        await SignInAsAdministratorAsync();
        var role = await CreateRoleAsync(Allow.User_View, Allow.User_Delete);
        var requested = await DbContext.Permissions.AsNoTracking()
            .Where(permission => permission.Name == Allow.User_View || permission.Name == Allow.Role_View)
            .Select(permission => permission.Id)
            .ToListAsync(TestContext.Current.CancellationToken);

        var (response, _) = await Client.PUTAsync<ChangePermissionsEndpoint, ChangePermissionsRequest, ChangePermissionsResponse>(
            new() { Id = role.Id, Permissions = requested });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var entry = (await EntriesAsync<Role>(role.Id)).Should().ContainSingle().Subject;
        entry.Action.Should().Be(AuditAction.Updated);
        entry.EntityName.Should().Be(role.Name);
        var fields = FieldsOf(entry);
        fields.Keys.Should().Equal("permissions");
        fields["permissions"].Added.Should().Equal(Allow.Role_View);
        fields["permissions"].Removed.Should().Equal(Allow.User_Delete);
    }

    [Fact]
    public async Task A_Changed_Password_Says_Only_That_It_Changed()
    {
        await SignInAsAdministratorAsync();
        var user = await CreateMemberAsync();
        var oldHash = user.PasswordHash;
        var newPassword = $"Password{Guid.NewGuid():N}";
        var client = await ClientForAsync(user.Username);

        var (response, _) = await client.POSTAsync<ChangePasswordEndpoint, ChangePasswordRequest, EmptyResponse>(
            new() { CurrentPassword = TestUsers.DefaultPassword, NewPassword = newPassword });

        response.IsSuccessStatusCode.Should().BeTrue();
        var stored = await DbContext.Users.AsNoTracking()
            .SingleAsync(candidate => candidate.Id == user.Id, TestContext.Current.CancellationToken);
        stored.PasswordHash.Should().NotBe(oldHash);

        var entry = (await ChangesOfAccountAsync(DbContext, user.Id)).Should().ContainSingle().Subject;
        entry.Action.Should().Be(AuditAction.PasswordChanged);
        entry.ActorId.Should().Be(user.Id);
        var fields = FieldsOf(entry);
        fields.Keys.Should().Equal("passwordHash");
        AssertWithheld(fields["passwordHash"]);

        await AssertNowhereInTheLogAsync(DbContext, newPassword, oldHash, stored.PasswordHash, stored.SecurityStamp.ToString());
    }

    private async Task UpdateUserAsync(Guid id, string? firstName, params Guid[] roleIds)
    {
        var (response, _) = await Client.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, UserUpdateResponse>(
            new() { Id = id, FirstName = firstName, IsActive = true, Roles = [.. roleIds] });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task UpdateRoleAsync(Guid id, string name, string? description)
    {
        var (response, _) = await Client.PUTAsync<RoleUpdateEndpoint, RoleUpdateRequest, RoleUpdateResponse>(
            new() { Id = id, Name = name, Description = description });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private void AssertActor(AuditLog entry, User actor)
    {
        entry.ActorId.Should().Be(actor.Id);
        entry.ActorName.Should().Be(actor.Username);
        entry.UserAgent.Should().Be(Browser);
        entry.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
        entry.TenantId.Should().Be(TenantId);
        entry.ActorIsPlatform.Should().BeFalse();
    }
}
