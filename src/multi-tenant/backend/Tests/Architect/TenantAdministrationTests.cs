using System.Text.RegularExpressions;
using Backend.Features.Identity.Core;

namespace Backend.Tests.Architect;

/// <summary>
/// Holds every change able to take a tenant's last administrator away to going through
/// <see cref="ITenantAdministrationGuard"/>: a file that makes one either calls the guard or is listed here
/// with the reason it need not.
/// </summary>
/// <remarks>
/// It reads the source a file at a time, so it does not see a flag written by a mapper, or a change made beside a
/// guarded one in the same file.
/// </remarks>
public partial class TenantAdministrationTests
{
    /// <summary>The files that make such a change without the guard, and why each may.</summary>
    private static readonly Dictionary<string, string> _exempt = new()
    {
        ["Features/Identity/Core/UserService.cs"] = "the operations the guarded callers run",
        ["Features/Identity/Core/RoleService.cs"] = "the operations the guarded callers run",
        ["Features/Identity/Core/PermissionService.cs"] = "lets the seeder withdraw permissions the code no longer declares",
        ["Features/Identity/Core/TenantAuthorizationService.cs"] = "replaces roles for guarded callers and new members, and reconciles the built-in role to every tenant permission",
        ["Features/Tenancy/Core/TenantService.cs"] = "gives a new tenant its first member",
        ["ShareData/DataSeeder.cs"] = "reconciles the built-in roles, which hold every permission of their scope"
    };

    [Fact]
    public void A_Change_To_Administration_Goes_Through_The_Guard()
    {
        var source = TestDatabaseTemplate.FindSource()
            ?? throw new DirectoryNotFoundException("The backend's source is not above the test's output directory.");
        var changing = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Select(path => (Name: Path.GetRelativePath(source, path).Replace('\\', '/'), Path: path))
            .Where(file => !file.Name.StartsWith("bin/") && !file.Name.StartsWith("obj/") && !file.Name.StartsWith("Migrations/"))
            .Select(file => (file.Name, Source: Comment().Replace(File.ReadAllText(file.Path), "")))
            .Where(file => ChangesAdministration(file.Source))
            .ToList();

        changing.Select(file => file.Name).Should().Contain(_exempt.Keys, "an exemption that no longer changes anything is to be removed");
        changing.Where(file => !_exempt.ContainsKey(file.Name) && !GuardCall().IsMatch(file.Source))
            .Select(file => file.Name)
            .Should().BeEmpty("a tenant must keep at least one administrator");
    }

    [Theory]
    [InlineData("dbContext.Users.RemoveRange(users);", true)]
    [InlineData("entity.UserRoles.Remove(role);", true)]
    [InlineData("await dbContext.RolePermissions\n    .Where(grant => grant.RoleId == id)\n    .ExecuteDeleteAsync(ct);", true)]
    [InlineData("dbContext.TenantMemberships.Remove(membership);", true)]
    [InlineData("await dbContext.Users.ExecuteUpdateAsync(set => set.SetProperty(user => user.IsActive, false));", true)]
    [InlineData("await roleService.DeleteAsync(entity);", true)]
    [InlineData("await tenantAuthorizationService.ReplaceTenantRoleAssignmentsAsync(tenantId, userId, [], ct);", true)]
    [InlineData("await tenantMembershipService.ReplaceRolesWithinChangeAsync(tenantId, userId, roleIds, seenRoleIds, ct);", true)]
    [InlineData("await userService.ReplacePlatformRolesAsync(userId, roleIds, seenRoleIds, ct);", true)]
    [InlineData("dbContext.RemoveRange(assignments);", true)]
    [InlineData("dbContext.Set<UserRole>().RemoveRange(assignments);", true)]
    [InlineData("role.RolePermissions = [];", true)]
    [InlineData("user.IsActive = isActive;", true)]
    [InlineData("new User { IsActive = true }", false)]
    [InlineData("if (user.IsActive == false) return;", false)]
    [InlineData("await dbContext.Users.ExecuteUpdateAsync(set => set.SetProperty(user => user.LastSigninAt, now));", false)]
    [InlineData("dbContext.UserRoles.Add(assignment);", false)]
    public void The_Changes_It_Looks_For(string source, bool found)
        => ChangesAdministration(source).Should().Be(found);

    private static bool ChangesAdministration(string source)
        => Removal().IsMatch(source) || BulkDelete().IsMatch(source) || ServiceCall().IsMatch(source) || Deactivation().IsMatch(source);

    [GeneratedRegex(@"\b(Users|Roles|UserRoles|RolePermissions|TenantMemberships)\s*\.\s*(Remove|RemoveRange|RemoveAll|Clear)\(|\bdbContext\s*\.\s*(Remove|RemoveRange)\(|\bSet<(User|Role|UserRole|RolePermission|TenantMembership)>\(\)[^;]*\.\s*(Remove|RemoveRange)\(|\w\.(UserRoles|RolePermissions)\s*=(?![=>])")]
    private static partial Regex Removal();

    [GeneratedRegex(@"\b(Users|Roles|UserRoles|RolePermissions|TenantMemberships)\b[^;]*\bExecuteDelete(Async)?\b")]
    private static partial Regex BulkDelete();

    [GeneratedRegex(@"\b(userService\s*\.\s*(DeleteAsync|ReplacePlatformRolesAsync)|roleService\s*\.\s*(DeleteAsync|RemovePermissions?Async)|ReplaceTenantRoleAssignmentsAsync|ReplaceRolesWithinChangeAsync)\(")]
    private static partial Regex ServiceCall();

    [GeneratedRegex(@"\btenantAdministrationGuard\s*\.\s*(TryChange|Withdraw)")]
    private static partial Regex GuardCall();

    [GeneratedRegex(@"^\s*//.*$", RegexOptions.Multiline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"\w\.IsActive\s*=(?![=>])|SetProperty\(\s*\w+\s*=>\s*\w+\.IsActive\b")]
    private static partial Regex Deactivation();
}