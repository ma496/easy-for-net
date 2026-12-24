using System.Reflection;
using Backend.Features.Identity.Core.Entities;
using Backend.ShareData.Entities.Base;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Backend.Tests.Architect;

/// <summary>
/// Architectural check that a persisted kind cannot be added to the model without deciding whether the
/// audit log records it. Every entity type carries either <see cref="AuditedAttribute"/> or
/// <see cref="NotAuditedAttribute"/> with a written reason, so leaving a table out of the log is a
/// decision a reviewer can weigh rather than an omission nobody notices.
/// </summary>
public class AuditDeclarationTests(App app) : AppTestsBase(app)
{
    /// <summary>
    /// The columns <see cref="AppDbContext"/> maintains by itself, which say nothing the entry does not.
    /// </summary>
    private static readonly HashSet<string> _bookkeeping =
    [
        nameof(ICreatableEntity.CreatedAt), nameof(ICreatableEntity.CreatedBy),
        nameof(IUpdatableEntity.UpdatedAt), nameof(IUpdatableEntity.UpdatedBy),
        nameof(ISoftDelete.IsDeleted), nameof(ISoftDelete.DeletedAt), nameof(ISoftDelete.DeletedBy)
    ];

    /// <summary>
    /// Verifies that every persisted entity type is declared recorded or not recorded, never both, and
    /// that one left out says why.
    /// </summary>
    [Fact]
    public void Every_Entity_Is_Audited_Or_Not_With_A_Reason()
    {
        var entities = PersistedEntities().Select(e => e.ClrType).ToList();

        var undeclared = entities
            .Where(type => Audited(type) is null == NotAudited(type) is null)
            .Select(type => type.Name)
            .ToList();

        undeclared.Should().BeEmpty(
            "a persisted entity must carry exactly one of [Audited] and [NotAudited(reason)], but these carry neither or both: " +
            string.Join(", ", undeclared));

        var unreasoned = entities
            .Where(type => NotAudited(type) is { } declaration && string.IsNullOrWhiteSpace(declaration.Reason))
            .Select(type => type.Name)
            .ToList();

        unreasoned.Should().BeEmpty(
            "leaving a kind out of the audit log is only sanctioned when it states why, but these state nothing: " +
            string.Join(", ", unreasoned));
    }

    /// <summary>
    /// Verifies that the properties an audited entity is named by are ones the model stores, and ones whose
    /// values the log may show.
    /// </summary>
    [Fact]
    public void Every_Name_Property_Is_A_Visible_Column()
    {
        var wrong = PersistedEntities()
            .SelectMany(e => (Audited(e.ClrType)?.NameProperties ?? [])
                .Where(name => e.FindProperty(name)?.PropertyInfo is not { } property || IsHidden(property))
                .Select(name => $"{e.ClrType.Name}.{name}"))
            .ToList();

        wrong.Should().BeEmpty(
            "[Audited] must name mapped properties that are not hidden, but these are not: " + string.Join(", ", wrong));
    }

    /// <summary>
    /// Verifies that an audited entity leaves out its stamps, its soft-delete columns, its normalized
    /// copies and its concurrency tokens. One forgotten would turn every save into a recorded change.
    /// </summary>
    [Fact]
    public void Bookkeeping_Columns_Are_Ignored()
    {
        var recorded = PersistedEntities()
            .Where(e => Audited(e.ClrType) is not null)
            .SelectMany(e => e.GetProperties())
            .Where(p => p.PropertyInfo is { } property
                        && (_bookkeeping.Contains(p.Name)
                            || p.Name.EndsWith("Normalized", StringComparison.Ordinal)
                            || p.IsConcurrencyToken)
                        && !property.IsDefined(typeof(AuditIgnoredAttribute)))
            .Select(p => $"{p.DeclaringType.ClrType.Name}.{p.Name}")
            .ToList();

        recorded.Should().BeEmpty(
            "bookkeeping columns must carry [AuditIgnored], but these do not: " + string.Join(", ", recorded));
    }

    /// <summary>
    /// Verifies that a column whose name says it holds a secret is never recorded with its value.
    /// </summary>
    [Fact]
    public void Columns_Named_Like_Secrets_Are_Marked()
    {
        string[] endings = ["Hash", "Token", "Secret", "Password"];
        var unmarked = PersistedEntities()
            .Where(e => Audited(e.ClrType) is not null)
            .SelectMany(e => e.GetProperties())
            .Where(p => p.PropertyInfo is { } property
                        && endings.Any(ending => p.Name.EndsWith(ending, StringComparison.OrdinalIgnoreCase))
                        && !IsHidden(property))
            .Select(p => $"{p.DeclaringType.ClrType.Name}.{p.Name}")
            .ToList();

        unmarked.Should().BeEmpty(
            "a column that looks like a secret must carry [AuditHidden], or [AuditIgnored] when it is bookkeeping, but these carry neither: " +
            string.Join(", ", unmarked));
    }

    /// <summary>
    /// Verifies that an audited entity holding the account it is about says so, which is what keeps the
    /// account out of a tenant's log that must not name it.
    /// </summary>
    [Fact]
    public void Every_Entity_About_An_Account_Names_It()
    {
        var undeclared = PersistedEntities()
            .Where(e => Audited(e.ClrType) is { } declaration
                        && (declaration.Account is { } account
                            ? e.FindProperty(account)?.ClrType is not { } type || (Nullable.GetUnderlyingType(type) ?? type) != typeof(Guid)
                            : e.ClrType == typeof(User) || e.GetProperties().Any(p => p.Name.EndsWith("UserId", StringComparison.Ordinal))))
            .Select(e => e.ClrType.Name)
            .ToList();

        undeclared.Should().BeEmpty(
            "an audited entity about an account must name a mapped Guid with [Audited(Account = nameof(...))], but these do not: " +
            string.Join(", ", undeclared));
    }

    /// <summary>
    /// The entity types the model persists as tables in their own right. Owned types are declared with
    /// their owner.
    /// </summary>
    private IEnumerable<IEntityType> PersistedEntities()
        => DbContext.Model.GetEntityTypes().Where(e => !e.IsOwned());

    private static AuditedAttribute? Audited(Type type)
        => type.GetCustomAttribute<AuditedAttribute>(inherit: false);

    private static NotAuditedAttribute? NotAudited(Type type)
        => type.GetCustomAttribute<NotAuditedAttribute>(inherit: false);

    private static bool IsHidden(PropertyInfo property)
        => property.IsDefined(typeof(AuditHiddenAttribute)) || property.IsDefined(typeof(AuditIgnoredAttribute));
}
