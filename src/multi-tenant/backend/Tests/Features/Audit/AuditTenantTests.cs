using Backend.Features.Audit.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Tenancy.Core.Entities;
using Backend.Features.Tenancy.Endpoints.Editions;
using Backend.Features.Tenancy.Endpoints.Tenants;
using static Backend.Tests.Features.Audit.AuditEntries;

namespace Backend.Tests.Features.Audit;

/// <summary>
/// Tests which log a change goes to, and the kinds of the <c>Tenancy</c> slice.
/// </summary>
public class AuditTenantTests(App app) : AuditTestsBase(app)
{
    [Fact]
    public async Task A_Platform_Administrators_Change_To_A_Tenant_Is_In_The_Platforms_Log_Only()
    {
        var tenant = await CreateTenantAsync();
        await SetPlatformAdminAuthTokenAsync();
        var name = $"Renamed {Guid.NewGuid():N}";

        var (response, _) = await Client.PUTAsync<TenantUpdateEndpoint, TenantUpdateRequest, TenantUpdateResponse>(
            new() { Id = tenant.Id, Name = name, Identifier = tenant.Identifier });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var entry = (await EntriesAsync<Tenant>(tenant.Id)).Should().ContainSingle().Subject;
        entry.TenantId.Should().BeNull();
        entry.EntityName.Should().Be(name);
        entry.ActorId.Should().Be(TestUsers.PlatformAdminUserId);
        entry.ActorIsPlatform.Should().BeTrue();
        FieldsOf(entry).Keys.Should().Equal("name");
    }

    [Fact]
    public async Task A_Platform_Administrators_Change_To_A_Member_Is_In_The_Platforms_Log_Only()
    {
        var tenant = await CreateTenantAsync();
        await CreateAdministratorAsync(tenant.Id);
        var joining = await CreateAccountWithoutMembershipAsync();
        var roleId = await CreateTenantRoleAsync(tenant.Id);
        await SetPlatformAdminAuthTokenAsync();

        var (response, added) = await Client.POSTAsync<TenantMemberAddEndpoint, TenantMemberAddRequest, TenantMemberAddResponse>(
            new() { TenantId = tenant.Id, UserId = joining.Id, Roles = [roleId] });

        response.IsSuccessStatusCode.Should().BeTrue();
        var membership = (await EntriesAsync<TenantMembership>(added.Id)).Should().ContainSingle().Subject;
        membership.TenantId.Should().BeNull();
        membership.EntityName.Should().Be(joining.Username, "a membership is named by its account");
        FieldsOf(membership)["tenantId"].New!.GetValue<Guid>().Should().Be(tenant.Id);
        (await EntriesAsync<User>(joining.Id)).Should().ContainSingle().Which.TenantId.Should().BeNull();
    }

    /// <summary>
    /// Verifies that the changed tenant's log is the one written, when an administrator of two tenants
    /// changes one while their session is in the other.
    /// </summary>
    [Fact]
    public async Task An_Administrator_Of_Two_Tenants_Changing_One_From_The_Other_Writes_To_The_Changed_One()
    {
        var acting = await CreateTenantAsync();
        var changed = await CreateTenantAsync();
        var administrator = await CreateDualTenantMemberAsync(acting.Id, changed.Id);
        var member = await CreateTenantUserAsync(changed.Id);
        var roleId = await CreateTenantRoleAsync(changed.Id);
        var client = await ClientForAsync(administrator.Username, acting.Id);

        var (response, updated) = await client.PUTAsync<TenantMemberUpdateRolesEndpoint, TenantMemberUpdateRolesRequest, TenantMemberUpdateRolesResponse>(
            new() { TenantId = changed.Id, UserId = member.Id, Roles = [roleId] });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var (removal, _) = await client.DELETEAsync<TenantMemberRemoveEndpoint, TenantMemberRemoveRequest, TenantMemberRemoveResponse>(
            new() { TenantId = changed.Id, UserId = member.Id });
        removal.StatusCode.Should().Be(HttpStatusCode.OK);

        var roleName = await DbContext.Roles.AsNoTracking().AcrossAllTenants()
            .Where(role => role.Id == roleId).Select(role => role.Name).SingleAsync(TestContext.Current.CancellationToken);
        var entries = await EntriesAsync<User>(member.Id);
        entries.Should().HaveCount(2).And.OnlyContain(entry => entry.TenantId == changed.Id
                                                               && entry.ActorId == administrator.Id
                                                               && entry.EntityName == member.Username);
        FieldsOf(entries[0])["roles"].Added.Should().Equal(roleName);
        FieldsOf(entries[1])["roles"].Removed.Should().Equal(roleName);

        var membership = (await EntriesAsync<TenantMembership>(updated.Id)).Should().ContainSingle(
            "replacing the roles saves the membership without changing it").Subject;
        membership.Action.Should().Be(AuditAction.Deleted);
        membership.TenantId.Should().Be(changed.Id);
    }

    [Fact]
    public async Task One_Save_Changing_An_Account_In_Two_Tenants_Writes_To_Each_Its_Own()
    {
        var actor = await SignInAsAdministratorAsync();
        var other = await CreateTenantAsync();
        var member = await CreateMemberAsync();
        var otherRoleId = await CreateTenantRoleAsync(other.Id);

        using (BeginRequest(actor))
        {
            var account = await DbContext.Users.SingleAsync(user => user.Id == member.Id, TestContext.Current.CancellationToken);
            account.FirstName = "Bilal";
            DbContext.UserRoles.Add(new UserRole { UserId = member.Id, RoleId = otherRoleId });
            await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var entries = await EntriesAsync<User>(member.Id);
        entries.Should().HaveCount(2);
        FieldsOf(entries.Single(entry => entry.TenantId == TenantId)).Keys.Should().Equal("firstName");
        FieldsOf(entries.Single(entry => entry.TenantId == other.Id)).Keys.Should().Equal("roles");
    }

    [Fact]
    public async Task A_Refused_Change_That_Was_Rolled_Back_Is_Not_Recorded()
    {
        var administrator = await SignInAsAdministratorAsync();
        var role = await CreateRoleAsync();

        var (response, _) = await Client.PUTAsync<TenantMemberUpdateRolesEndpoint, TenantMemberUpdateRolesRequest, ProblemDetails>(
            new() { TenantId = TenantId, UserId = administrator.Id, Roles = [role.Id] });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "the tenant would be left with no administrator");
        (await ChangesOfAccountAsync(DbContext, administrator.Id)).Should().BeEmpty();
    }

    /// <summary>
    /// Verifies that an update, which records only the value, still says whose value it was.
    /// </summary>
    [Fact]
    public async Task Changing_A_Feature_Value_Says_Which_Edition_It_Belongs_To()
    {
        var edition = await CreateEditionAsync();
        var value = new FeatureValue
        {
            Name = FeatureNames.Identity_MaxUserCount,
            Value = "7",
            ProviderName = FeatureValueProviderNames.Edition,
            ProviderKey = edition.Id.ToString()
        };
        DbContext.FeatureValues.Add(value);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        using (BeginRequest(await SignInAsAdministratorAsync()))
        {
            value.Value = "8";
            await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var entry = (await EntriesAsync<FeatureValue>(value.Id)).Should().ContainSingle().Subject;
        entry.EntityName.Should().Be($"{FeatureNames.Identity_MaxUserCount} | {FeatureValueProviderNames.Edition} | {edition.Id}");
        FieldsOf(entry).Keys.Should().Equal("value");
    }

    [Fact]
    public async Task Deleting_An_Edition_Records_The_Feature_Values_It_Takes_With_It()
    {
        var edition = await CreateEditionAsync();
        var value = new FeatureValue
        {
            Name = FeatureNames.Identity_MaxUserCount,
            Value = "7",
            ProviderName = FeatureValueProviderNames.Edition,
            ProviderKey = edition.Id.ToString()
        };
        DbContext.FeatureValues.Add(value);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        await SetPlatformAdminAuthTokenAsync();

        var (response, _) = await Client.DELETEAsync<EditionDeleteEndpoint, EditionDeleteRequest, EditionDeleteResponse>(new() { Id = edition.Id });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await EntriesAsync<Edition>(edition.Id)).Should().ContainSingle().Which.Action.Should().Be(AuditAction.Deleted);
        var entry = (await EntriesAsync<FeatureValue>(value.Id)).Should().ContainSingle().Subject;
        entry.Action.Should().Be(AuditAction.Deleted);
        entry.EntityName.Should().Be($"{FeatureNames.Identity_MaxUserCount} | {FeatureValueProviderNames.Edition} | {edition.Id}");
        FieldsOf(entry)["value"].Old!.GetValue<string>().Should().Be("7");
        FieldsOf(entry)["providerKey"].Old!.GetValue<string>().Should().Be(edition.Id.ToString());
    }
}
