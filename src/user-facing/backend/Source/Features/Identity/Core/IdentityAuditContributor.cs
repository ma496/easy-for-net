using Backend.Features.Audit.Core;
using Backend.Features.Identity.Core.Entities;

namespace Backend.Features.Identity.Core;

/// <summary>
/// Records the roles an account gains and loses as a <c>roles</c> field of the account's entry, and the
/// permissions a role gains and loses as a <c>permissions</c> field of the role's, by name. The join rows
/// themselves get no entry.
/// </summary>
sealed class IdentityAuditContributor : IAuditContributor
{
    internal const string RolesField = "roles";
    internal const string PermissionsField = "permissions";

    /// <inheritdoc />
    public async Task ContributeAsync(AuditSave save, CancellationToken cancellationToken)
    {
        await FoldRolesAsync(save, cancellationToken);
        await FoldPermissionsAsync(save, cancellationToken);
    }

    private static async Task FoldRolesAsync(AuditSave save, CancellationToken cancellationToken)
    {
        var links = Links<UserRole>(save, link => (link.UserId, link.RoleId));

        // Deleting an account takes its roles with it in the database, where the change tracker does not
        // see it, so they are read while they are still there.
        var deletedUserIds = save.Of<User>()
            .Where(draft => draft.Row?.State == EntityState.Deleted)
            .Select(draft => ((User)draft.Row!.Entity).Id)
            .ToList();
        if (deletedUserIds.Count > 0)
        {
            var held = await save.DbContext.UserRoles
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(link => deletedUserIds.Contains(link.UserId))
                .Select(link => new { link.UserId, link.RoleId })
                .ToListAsync(cancellationToken);
            links = links.Union(held.Select(link => new Link(link.UserId, link.RoleId, IsAdded: false))).ToList();
        }

        if (links.Count == 0)
        {
            return;
        }

        var roles = await FindRolesAsync(save.DbContext, links.Select(link => link.OtherId).ToHashSet(), cancellationToken);
        var usernames = await FindUsernamesAsync(save.DbContext, links.Select(link => link.OwnerId).ToHashSet(), cancellationToken);

        foreach (var group in links.GroupBy(link => link.OwnerId))
        {
            var draft = save.EntryFor<User>(group.Key);
            draft.EntityName ??= usernames.GetValueOrDefault(group.Key);
            draft.Fields.Add(ToField(RolesField, group, roles.GetValueOrDefault));
        }
    }

    private static async Task FoldPermissionsAsync(AuditSave save, CancellationToken cancellationToken)
    {
        var links = Links<RolePermission>(save, link => (link.RoleId, link.PermissionId));
        if (links.Count == 0)
        {
            return;
        }

        var permissionIds = links.Select(link => link.OtherId).ToHashSet();
        var permissions = await save.DbContext.Permissions
            .AsNoTracking()
            .Where(permission => permissionIds.Contains(permission.Id))
            .Select(permission => new { permission.Id, permission.Name })
            .ToDictionaryAsync(permission => permission.Id, permission => permission.Name, cancellationToken);
        var roles = await FindRolesAsync(save.DbContext, links.Select(link => link.OwnerId).ToHashSet(), cancellationToken);

        foreach (var group in links.GroupBy(link => link.OwnerId))
        {
            var draft = save.EntryFor<Role>(group.Key);
            draft.EntityName ??= roles.GetValueOrDefault(group.Key);
            draft.Fields.Add(ToField(PermissionsField, group, permissions.GetValueOrDefault));
        }
    }

    /// <summary>
    /// Takes the entries of a join kind as links. An updated join row links what it linked before, so it
    /// is dropped: saving an owner with <c>Update()</c> marks every loaded one updated.
    /// </summary>
    private static List<Link> Links<TJoin>(AuditSave save, Func<TJoin, (Guid OwnerId, Guid OtherId)> read)
        => save.Take<TJoin>()
            .Where(draft => draft.Row is not null && draft.Action != AuditAction.Updated)
            .Select(draft =>
            {
                var (ownerId, otherId) = read((TJoin)draft.Row!.Entity);
                return new Link(ownerId, otherId, draft.Action == AuditAction.Created);
            })
            .ToList();

    /// <summary>The names of roles, deleted ones included.</summary>
    private static async Task<Dictionary<Guid, string>> FindRolesAsync(AppDbContext dbContext, HashSet<Guid> roleIds, CancellationToken cancellationToken)
    {
        // A role the same save creates is not in the database yet, so the tracked ones answer first.
        var roles = dbContext.ChangeTracker.Entries<Role>()
            .Where(entry => roleIds.Contains(entry.Entity.Id))
            .ToDictionary(entry => entry.Entity.Id, entry => entry.Entity.Name);

        var missing = roleIds.Where(id => !roles.ContainsKey(id)).ToList();
        if (missing.Count > 0)
        {
            var stored = await dbContext.Roles
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(role => missing.Contains(role.Id))
                .Select(role => new { role.Id, role.Name })
                .ToListAsync(cancellationToken);
            foreach (var role in stored)
            {
                roles[role.Id] = role.Name;
            }
        }

        return roles;
    }

    /// <summary>The usernames of accounts, one the same save creates included.</summary>
    private static async Task<Dictionary<Guid, string>> FindUsernamesAsync(AppDbContext dbContext, HashSet<Guid> userIds, CancellationToken cancellationToken)
    {
        var usernames = dbContext.ChangeTracker.Entries<User>()
            .Where(entry => userIds.Contains(entry.Entity.Id))
            .ToDictionary(entry => entry.Entity.Id, entry => entry.Entity.Username);

        var missing = userIds.Where(id => !usernames.ContainsKey(id)).ToList();
        if (missing.Count > 0)
        {
            var stored = await dbContext.Users
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(user => missing.Contains(user.Id))
                .Select(user => new { user.Id, user.Username })
                .ToListAsync(cancellationToken);
            foreach (var user in stored)
            {
                usernames[user.Id] = user.Username;
            }
        }

        return usernames;
    }

    private static AuditFieldChange ToField(string field, IEnumerable<Link> links, Func<Guid, string?> nameOf)
    {
        var names = links.ToLookup(link => link.IsAdded, link => nameOf(link.OtherId) ?? link.OtherId.ToString());
        return AuditFieldChange.Names(field, names[true], names[false]);
    }

    /// <summary>One join row given to or taken from its owner.</summary>
    private sealed record Link(Guid OwnerId, Guid OtherId, bool IsAdded);
}
