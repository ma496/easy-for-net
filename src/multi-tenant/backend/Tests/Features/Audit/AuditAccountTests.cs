using Backend.Features.Audit.Core;
using Backend.Features.Audit.Core.Entities;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Endpoints.Account;
using Backend.Features.Tenancy.Core.Entities;
using static Backend.Tests.Features.Audit.AuditEntries;

namespace Backend.Tests.Features.Audit;

/// <summary>
/// Tests that a tenant's log never names an account that is none of the tenant's business: a platform
/// account, or one that is not its member, whoever's session the change was made in.
/// </summary>
/// <remarks>
/// That a tenant administrator creating, updating and deleting a member stays in the tenant's log is held by
/// <see cref="AuditRecordingTests"/>, and account-owned files by <c>StoredFileAuditTests</c>.
/// </remarks>
public class AuditAccountTests(App app) : AuditTestsBase(app)
{
    [Fact]
    public async Task A_Platform_Member_Changing_Its_Own_Account_Inside_A_Tenant_Is_In_The_Platforms_Log()
    {
        var tenant = await CreateTenantAsync();
        var account = await SignInAsPlatformAdministratorEnteringAsync(tenant.Id);

        await ChangeOwnAccountAsync(Client);

        var entries = await ChangesOfAccountAsync(DbContext, account.Id);
        entries.Should().HaveCount(3).And.OnlyContain(entry => entry.TenantId == null && entry.EntityName == account.Username);
        await AssertTenantLogNeverNamesAsync(tenant.Id, account);
    }

    [Fact]
    public async Task An_Ordinary_Member_Changing_Its_Own_Account_Is_In_The_Log_Of_The_Tenant_It_Acts_In()
    {
        var tenant = await CreateTenantAsync();
        var member = await CreateTenantUserAsync(tenant.Id);

        await ChangeOwnAccountAsync(await ClientForAsync(member.Username, tenant.Id));

        (await ChangesOfAccountAsync(DbContext, member.Id)).Should().HaveCount(3).And.OnlyContain(entry => entry.TenantId == tenant.Id);
    }

    /// <summary>
    /// Verifies that opening a mailed link while signed in to a tenant does not put the account it was mailed
    /// to in that tenant's log.
    /// </summary>
    [Fact]
    public async Task A_Stranger_Confirmed_Through_A_Tenants_Session_Is_In_The_Platforms_Log()
    {
        await SignInAsAdministratorAsync();
        var stranger = await CreateTenantUserAsync((await CreateTenantAsync()).Id);
        var newEmail = $"{Guid.NewGuid():N}@example.com";
        await DbContext.Users.Where(user => user.Id == stranger.Id)
            .ExecuteUpdateAsync(set => set
                .SetProperty(user => user.PendingEmail, newEmail)
                .SetProperty(user => user.PendingEmailNormalized, newEmail), TestContext.Current.CancellationToken);
        var tokens = Service<ITokenService>();
        var emailToken = await tokens.GenerateTokenAsync(stranger.Id, TokenPurpose.EmailChange, newEmail);
        var passwordToken = await tokens.GenerateTokenAsync(stranger.Id, TokenPurpose.PasswordReset);

        (await Client.POSTAsync<ConfirmEmailChangeEndpoint, ConfirmEmailChangeRequest>(new() { Token = emailToken.Value }))
            .IsSuccessStatusCode.Should().BeTrue();
        (await Client.POSTAsync<ResetPasswordEndpoint, ResetPasswordRequest>(new() { Token = passwordToken.Value, Password = "Another#123" }))
            .IsSuccessStatusCode.Should().BeTrue();

        var entries = await EntriesAsync<User>(stranger.Id);
        entries.Should().HaveCount(2).And.OnlyContain(entry => entry.TenantId == null);
        FieldsOf(entries[0]).Keys.Should().Contain("email");
        FieldsOf(entries[1]).Keys.Should().Equal("passwordHash");
        await AssertTenantLogNeverNamesAsync(TenantId, stranger);
    }

    [Fact]
    public async Task Signing_Up_With_No_Session_Is_In_The_Platforms_Log()
    {
        var (user, tenant, membership) = await SignUpAsync(SignupVisitorClient());

        user.TenantId.Should().BeNull();
        tenant.TenantId.Should().BeNull();
        membership.TenantId.Should().BeNull();
    }

    /// <summary>
    /// Verifies that signing up a new tenant while signed in to another tells the other nothing: the account
    /// joins no tenant when it is created, and the new tenant's own records are in the new tenant's log.
    /// </summary>
    [Fact]
    public async Task Signing_Up_Through_A_Tenants_Session_Leaves_Nothing_In_That_Tenants_Log()
    {
        await SignInAsAdministratorAsync();

        var (user, tenant, membership) = await SignUpAsync(AllowSignup(Client));

        user.TenantId.Should().BeNull();
        tenant.TenantId.Should().Be(Guid.Parse(tenant.EntityId!));
        membership.TenantId.Should().Be(tenant.TenantId);
        (await DbContext.AuditLogs.AsNoTracking().AcrossAllTenants()
            .AnyAsync(entry => entry.TenantId == TenantId && entry.Action != AuditAction.SignedIn, TestContext.Current.CancellationToken)).Should().BeFalse();
    }

    /// <summary>
    /// Verifies that a platform account stays out of a tenant's log even through records that name the tenant:
    /// its membership, and the tenant's roles it is given.
    /// </summary>
    [Fact]
    public async Task A_Platform_Accounts_Membership_And_Roles_Are_In_The_Platforms_Log()
    {
        var actor = await SignInAsAdministratorAsync();
        var role = await CreateRoleAsync();
        var platform = await CreateAccountWithoutMembershipAsync();
        await MarkAsPlatformAccountAsync(platform.Id);
        var ordinary = await CreateAccountWithoutMembershipAsync();
        DbContext.ChangeTracker.Clear();

        var memberships = new[] { platform, ordinary }.Select(account => new TenantMembership { UserId = account.Id }).ToList();
        using (BeginRequest(actor))
        {
            DbContext.TenantMemberships.AddRange(memberships);
            DbContext.UserRoles.AddRange(memberships.Select(membership => new UserRole { UserId = membership.UserId, RoleId = role.Id }));
            await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        foreach (var (membership, logTenantId) in new[] { (memberships[0], (Guid?)null), (memberships[1], TenantId) })
        {
            (await EntriesAsync<TenantMembership>(membership.Id)).Should().ContainSingle().Which.TenantId.Should().Be(logTenantId);
            var roles = (await EntriesAsync<User>(membership.UserId)).Should().ContainSingle().Subject;
            roles.TenantId.Should().Be(logTenantId);
            FieldsOf(roles)["roles"].Added.Should().Equal(role.Name);
        }

        await AssertTenantLogNeverNamesAsync(TenantId, platform);
    }

    [Fact]
    public async Task A_Member_Changed_By_The_Save_That_Removes_It_Is_Still_The_Tenants()
    {
        var actor = await SignInAsAdministratorAsync();
        var member = await CreateMemberAsync();
        DbContext.ChangeTracker.Clear();

        using (BeginRequest(actor))
        {
            var account = await DbContext.Users.SingleAsync(user => user.Id == member.Id, TestContext.Current.CancellationToken);
            account.FirstName = "Bilal";
            DbContext.TenantMemberships.Remove(await DbContext.TenantMemberships
                .SingleAsync(membership => membership.UserId == member.Id, TestContext.Current.CancellationToken));
            await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

            account.FirstName = "Ayesha";
            await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        (await EntriesAsync<User>(member.Id)).Select(entry => entry.TenantId)
            .Should().Equal([TenantId, null], "once it has left, the account is not the tenant's");
    }

    /// <summary>Changes the profile and asks for a new email address, then changes the password.</summary>
    private static async Task ChangeOwnAccountAsync(HttpClient client)
    {
        var (profile, _) = await client.POSTAsync<UpdateProfileEndpoint, UserUpdateProfileRequest, UserUpdateProfileResponse>(
            new() { FirstName = "Bilal", LastName = "Khan" });
        profile.StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.POSTAsync<ChangeEmailEndpoint, ChangeEmailRequest>(
            new() { NewEmail = $"{Guid.NewGuid():N}@example.com", CurrentPassword = TestUsers.DefaultPassword }))
            .IsSuccessStatusCode.Should().BeTrue();
        (await client.POSTAsync<ChangePasswordEndpoint, ChangePasswordRequest>(
            new() { CurrentPassword = TestUsers.DefaultPassword, NewPassword = "Another#123" }))
            .IsSuccessStatusCode.Should().BeTrue();
    }

    /// <summary>Signs up an account and its tenant, and returns the entry each of the three records left.</summary>
    private async Task<(AuditLog User, AuditLog Tenant, AuditLog Membership)> SignUpAsync(HttpClient client)
    {
        var username = $"signup-{Guid.NewGuid():N}";
        var identifier = NewTenantIdentifier();
        var (response, _) = await client.POSTAsync<SignupEndpoint, SignupRequest, SignupResponse>(new()
        {
            Username = username,
            Email = $"{username}@example.com",
            Password = "Signup#123",
            ConfirmPassword = "Signup#123",
            TenantName = $"Tenant {Guid.NewGuid():N}",
            TenantIdentifier = identifier
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var membership = await DbContext.TenantMemberships.AsNoTracking().AcrossAllTenants()
            .Join(DbContext.Users.Where(user => user.UsernameNormalized == username), row => row.UserId, user => user.Id, (row, _) => row)
            .SingleAsync(TestContext.Current.CancellationToken);
        var user = (await EntriesAsync<User>(membership.UserId)).Single(entry => entry.Action == AuditAction.SignedUp);
        return (user,
            (await EntriesAsync<Tenant>(membership.TenantId!.Value)).Should().ContainSingle().Subject,
            (await EntriesAsync<TenantMembership>(membership.Id)).Should().ContainSingle().Subject);
    }

    /// <summary>
    /// Asserts that no entry of a tenant's log is about an account: by its id, its username or its email.
    /// </summary>
    private async Task AssertTenantLogNeverNamesAsync(Guid tenantId, User account)
    {
        var id = account.Id.ToString();
        var entries = await DbContext.AuditLogs.AsNoTracking().AcrossAllTenants()
            .Where(entry => entry.TenantId == tenantId)
            .ToListAsync(TestContext.Current.CancellationToken);
        entries.Should().NotContain(entry => entry.EntityId == id || entry.EntityName == account.Username
                                             || (entry.Changes ?? "").Contains(id) || (entry.Changes ?? "").Contains(account.Username));
    }
}
