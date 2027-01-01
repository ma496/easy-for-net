using System.Text.RegularExpressions;
using Backend.Features.Identity.Core.Sessions;

namespace Backend.Tests.Architect;

/// <summary>
/// Holds every access change to ending the sessions it affects: a file that makes one either revokes through
/// <see cref="ISessionRevocationService.RevokeNowOrLaterAsync"/> or is listed here with the reason it need not.
/// </summary>
/// <remarks>
/// <para>
/// An access change is one to an account's active state, credentials or deletion; to who holds a role, what it
/// grants or its deletion; to a membership; to a tenant's status, plan, identifier or deletion; or to the feature
/// values of a tenant or an edition.
/// </para>
/// <para>
/// It works per file. A missing revocation beside a correct one in the same file gets past it, and so does one that
/// names the wrong sessions, so the behaviour tests of each endpoint still have to cover those. It reads text, by
/// the names this code uses: a change written in raw SQL, or through a service held under another name, is not seen.
/// </para>
/// </remarks>
public partial class AccessChangeRevocationTests
{
    /// <summary>The files that make an access change without revoking, and why each may.</summary>
    private static readonly Dictionary<string, string> _exempt = new()
    {
        ["Features/Identity/Core/UserService.cs"] = "the operations its callers run, which revoke once they have committed",
        ["Features/Identity/Core/RoleService.cs"] = "the operations its callers run, which revoke once they have committed",
        ["Features/Identity/Core/PermissionService.cs"] = "lets the seeder withdraw permissions the code no longer declares",
        ["Features/Identity/Core/TenantAuthorizationService.cs"] = "the operations the membership and tenant services run inside their own transactions",
        ["Features/Tenancy/Core/TenantMembershipService.cs"] = "the operations its callers run, which revoke once the outermost transaction has committed",
        ["Features/Tenancy/Core/TenantService.cs"] = "creates a tenant and its first member, and nobody has a session in a tenant that is new",
        ["Features/Tenancy/Core/EditionService.cs"] = "the deletion EditionDeleteEndpoint runs, which revokes once it has committed",
        ["Features/Tenancy/Core/FeatureManagement/FeatureValueStore.cs"] = "the operations its callers run, which revoke once they have committed",
        ["Features/Tenancy/Endpoints/Tenants/TenantMemberAddEndpoint.cs"] = "only an account that is no member is added, and it has no session in the tenant to end",
        ["Features/Tenancy/Endpoints/Tenants/TenantReactivateEndpoint.cs"] = "only gives access back, and suspending the tenant ended every session in it",
        ["ShareData/DataSeeder.cs"] = "reconciles what the code declares as the API starts, which reaches a session when it is next replaced"
    };

    [Fact]
    public void An_Access_Change_Ends_The_Sessions_It_Affects()
    {
        var source = TestDatabaseTemplate.FindSource()
            ?? throw new DirectoryNotFoundException("The backend's source is not above the test's output directory.");
        var unrevoked = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Select(path => (Name: Path.GetRelativePath(source, path).Replace('\\', '/'), Path: path))
            .Where(file => !file.Name.StartsWith("bin/") && !file.Name.StartsWith("obj/") && !file.Name.StartsWith("Migrations/"))
            .Select(file => (file.Name, Source: Comment().Replace(File.ReadAllText(file.Path), "")))
            .Where(file => ChangesAccess(file.Source) && !Revokes(file.Source))
            .Select(file => file.Name)
            .ToList();

        // Joined, so that a failure names every file rather than the first.
        string.Join(", ", unrevoked.Except(_exempt.Keys))
            .Should().BeEmpty("an access change ends the affected sessions through ISessionRevocationService.RevokeNowOrLaterAsync once it has committed");
        string.Join(", ", _exempt.Keys.Except(unrevoked))
            .Should().BeEmpty("an exemption for a file that changes no access, or that revokes, is to be removed");
        _exempt.Values.Should().NotContain(reason => string.IsNullOrWhiteSpace(reason), "an exemption states its reason");
    }

    [Theory]
    // An account's active state, credentials or deletion.
    [InlineData("user.IsActive = isActive;", true)]
    [InlineData("IUserService userService; entity.PasswordHash = hash;", true)]
    [InlineData("user.SecurityStamp = Guid.NewGuid();", true)]
    [InlineData("user.Email = user.PendingEmail;", true)]
    [InlineData("await dbContext.Users\n    .Where(user => user.Id == id)\n    .ExecuteUpdateAsync(set => set.SetProperty(user => user.IsActive, false));", true)]
    [InlineData("public partial void Update(UserUpdateRequest request, User entity);", true)]
    [InlineData("await userService.UpdatePasswordAsync(user, request.NewPassword);", true)]
    [InlineData("await _userService.DeleteAsync(entity);", true)]
    [InlineData("dbContext.Users.RemoveRange(users);", true)]
    [InlineData("await dbContext.Users.Where(user => ids.Contains(user.Id)).ExecuteDeleteAsync(ct);", true)]
    [InlineData("dbContext.Remove(user);", true)]
    // Who holds a role, what it grants, and its deletion.
    [InlineData("entity.UserRoles.Add(new UserRole { RoleId = roleId });", true)]
    [InlineData("dbContext.Set<UserRole>().RemoveRange(assignments);", true)]
    [InlineData("role.RolePermissions = [];", true)]
    [InlineData("await dbContext.RolePermissions\n    .Where(grant => grant.RoleId == id)\n    .ExecuteDeleteAsync(ct);", true)]
    [InlineData("await userService.AssignRoleAsync(userId, roleId);", true)]
    [InlineData("await userService.ReplacePlatformRolesAsync(userId, roleIds, seenRoleIds, ct);", true)]
    [InlineData("await tenantAuthorizationService.ReplaceTenantRoleAssignmentsAsync(tenantId, userId, [], ct);", true)]
    [InlineData("await roleService.AssignPermissionsAsync(roleId, permissionIds);", true)]
    [InlineData("await permissionService.RemovePermissionFromAllRoles(permissionId);", true)]
    [InlineData("await guard.TryChangeTenantAsync(tenantId, () => roleService.DeleteAsync(entity), ct);", true)]
    // A membership.
    [InlineData("dbContext.TenantMemberships.Add(membership);", true)]
    [InlineData("dbContext.TenantMemberships.Remove(membership);", true)]
    [InlineData("await tenantMembershipService.AddAsync(tenantId, userId, roleIds, ct);", true)]
    [InlineData("await tenantMembershipService.ReplaceRolesAsync(tenantId, userId, roleIds, ct);", true)]
    [InlineData("await tenantMembershipService.ReplaceRolesWithinChangeAsync(tenantId, userId, roleIds, seenRoleIds, ct);", true)]
    [InlineData("await tenantMembershipService.RemoveAsync(tenantId, userId, ct);", true)]
    // A tenant's status, plan, identifier or deletion.
    [InlineData("tenant.Status = TenantStatus.Suspended;", true)]
    [InlineData("bootstrapTenant.EditionId ??= TenancyConstants.DefaultEditionId; Tenant other;", true)]
    [InlineData("ITenantService tenantService; entity.Identifier = entity.Identifier.Trim();", true)]
    [InlineData("public partial void Update(TenantUpdateRequest request, Tenant entity);", true)]
    [InlineData("await dbContext.Tenants.ExecuteUpdateAsync(set => set.SetProperty(tenant => tenant.EditionId, (Guid?)null));", true)]
    [InlineData("dbContext.Tenants.Remove(entity);", true)]
    // The feature values of a tenant or an edition.
    [InlineData("await featureValueStore.SetAsync(name, value, providerName, providerKey, ct);", true)]
    [InlineData("dbContext.FeatureValues.RemoveRange(values);", true)]
    [InlineData("await editionService.DeleteAsync(entity, ct);", true)]
    // Reads, new records, and changes to what no session was created from.
    [InlineData("if (user.IsActive == false) return;", false)]
    [InlineData("var active = users.Where(user => user.IsActive != isActive);", false)]
    [InlineData("new User { IsActive = true, PasswordHash = hash }", false)]
    [InlineData("user.FirstName = request.FirstName; await userService.UpdateAsync(user);", false)]
    [InlineData("user.PendingEmail = newEmail;", false)]
    [InlineData("await userService.CreateAsync(user, request.Password);", false)]
    [InlineData("await dbContext.Users.ExecuteUpdateAsync(set => set.SetProperty(user => user.LastSigninAt, now));", false)]
    [InlineData("await rows.ExecuteUpdateAsync(set => set.SetProperty(token => token.SecurityStamp, stamp));", false)]
    [InlineData("await dbContext.UserRoles.AnyAsync(assignment => assignment.UserId == userId);", false)]
    [InlineData("await roleService.CreateAsync(role); await roleService.UpdateAsync(role);", false)]
    [InlineData("await tenantMembershipService.AddNewAccountAsync(tenantId, createAccount, ct);", false)]
    [InlineData("await editionService.UpdateAsync(entity, ct);", false)]
    // The same field names on a record that is no account or tenant.
    [InlineData("customer.Email = request.Email; customer.IsActive = false;", false)]
    [InlineData("order.Status = OrderStatus.Paid;", false)]
    public void What_Counts_As_An_Access_Change(string source, bool found)
        => ChangesAccess(source).Should().Be(found);

    [Theory]
    [InlineData("await sessionRevocationService.RevokeNowOrLaterAsync(service => service.RevokeUserAsync(id, CancellationToken.None));", true)]
    [InlineData("await _sessionRevocationService.RevokeNowOrLaterAsync(\n    service => service.RevokeTenantsAsync(tenantIds, CancellationToken.None));", true)]
    // Injected and never called, or called without the job that covers a session store outage.
    [InlineData("sealed class E(ISessionRevocationService sessionRevocationService)", false)]
    [InlineData("await sessionRevocationService.RevokeUserAsync(id, ct);", false)]
    // Ends the sessions it names, as signing out does, and not the ones an access change affects.
    [InlineData("await sessionRevocationService.RevokeNowOrLaterAsync(service => service.EndSessionsAsync(ids, CancellationToken.None));", false)]
    public void What_Counts_As_Revoking(string source, bool found)
        => Revokes(source).Should().Be(found);

    private static bool ChangesAccess(string source)
        => (Account().IsMatch(source) && AccountField().IsMatch(source))
           || (Tenant().IsMatch(source) && TenantField().IsMatch(source))
           || Mapper().IsMatch(source)
           || RowWrite().IsMatch(source)
           || Deletion().IsMatch(source)
           || BulkWrite().IsMatch(source)
           || ServiceCall().IsMatch(source);

    private static bool Revokes(string source) => Revocation().IsMatch(source);

    /// <summary>A sign that the file handles accounts, without which a field of that name is another record's.</summary>
    [GeneratedRegex(@"\b(Users?|user|account|IUserService)\b")]
    private static partial Regex Account();

    [GeneratedRegex(@"\w\.(IsActive|PasswordHash|SecurityStamp|Email)\s*([?][?]|[&|^])?=(?![=>])|\bUsers\b[^;]*\bSetProperty\(\s*\w+\s*=>\s*\w+\.(IsActive|PasswordHash|SecurityStamp|Email)\b")]
    private static partial Regex AccountField();

    /// <summary>A sign that the file handles tenants, without which a field of that name is another record's.</summary>
    [GeneratedRegex(@"\b(Tenants?|tenant|ITenantService|TenantStatus)\b")]
    private static partial Regex Tenant();

    [GeneratedRegex(@"\w\.(Status|EditionId|Edition|Identifier)\s*([?][?]|[&|^])?=(?![=>])|\bTenants\b[^;]*\bSetProperty\(\s*\w+\s*=>\s*\w+\.(Status|EditionId|Identifier|IsDeleted)\b")]
    private static partial Regex TenantField();

    /// <summary>A mapper that writes a request onto a loaded account or tenant, whichever fields it carries.</summary>
    [GeneratedRegex(@"\bvoid\s+\w+\(\s*\w+\s+\w+\s*,\s*(User|Tenant)\s+\w+\s*\)")]
    private static partial Regex Mapper();

    /// <summary>A row whose existence is itself access, added, changed or removed.</summary>
    [GeneratedRegex(@"(\b(UserRoles|RolePermissions|TenantMemberships|FeatureValues)|\bSet<(UserRole|RolePermission|TenantMembership|FeatureValue)>\(\))\s*\.\s*(Add|Update|Remove|RemoveAll|RemoveWhere|Clear)(Range)?(Async)?\(|\w\.(UserRoles|RolePermissions)\s*=(?![=>])")]
    private static partial Regex RowWrite();

    /// <summary>A record other access hangs from, deleted, or an account or tenant written back whole.</summary>
    [GeneratedRegex(@"(\b(Users|Roles|Tenants|Editions)|\bSet<(User|Role|Tenant|Edition)>\(\))\s*\.\s*Remove(Range)?\(|\b(Users|Tenants)\s*\.\s*Update(Range)?\(|\bdbContext\s*\.\s*Remove(Range)?\(")]
    private static partial Regex Deletion();

    [GeneratedRegex(@"(\b(Users|Roles|UserRoles|RolePermissions|TenantMemberships|Tenants|Editions|FeatureValues)\b|\bSet<(User|Role|UserRole|RolePermission|TenantMembership|Tenant|Edition|FeatureValue)>)[^;]*\bExecuteDelete(Async)?\b|\b(UserRoles|RolePermissions|TenantMemberships|FeatureValues)\b[^;]*\bExecuteUpdate(Async)?\b")]
    private static partial Regex BulkWrite();

    /// <summary>The operations that make one of these changes for their caller.</summary>
    [GeneratedRegex("""
        [uU]serService\s*\.\s*(DeleteAsync|UpdatePasswordAsync|AssignRoleAsync|ReplacePlatformRolesAsync)\(
        |[rR]oleService\s*\.\s*(DeleteAsync|(Assign|Remove)Permissions?Async)\(
        |[pP]ermissionService\s*\.\s*(DeleteAsync|RemovePermissions?FromAllRoles)\(
        |\b(ReplaceTenantRoleAssignmentsAsync|ProvisionTenantAdministratorRoleAsync)\(
        |[mM]embershipService\s*\.\s*(AddAsync|ReplaceRolesAsync|ReplaceRolesWithinChangeAsync|RemoveAsync)\(
        |[eE]ditionService\s*\.\s*DeleteAsync\(
        |[fF]eatureValueStore\s*\.\s*(SetAsync|DeleteAllAsync|PruneUnknownAsync)\(
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex ServiceCall();

    [GeneratedRegex(@"[sS]essionRevocationService\s*\.\s*RevokeNowOrLaterAsync\(\s*\w+\s*=>\s*\w+\s*\.\s*Revoke\w+\(")]
    private static partial Regex Revocation();

    [GeneratedRegex(@"^\s*//.*$", RegexOptions.Multiline)]
    private static partial Regex Comment();
}
