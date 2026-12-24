using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backend.ShareData.Entities.Base;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Backend.Features.Audit.Core;

/// <summary>
/// How rows of one <see cref="AuditedAttribute">audited</see> entity type are read into an entry, worked
/// out from its attributes once per type.
/// </summary>
sealed class AuditedKind
{
    private static readonly ConcurrentDictionary<IEntityType, AuditedKind?> _kinds = new();

    private readonly IEntityType _type;
    private readonly IReadOnlyList<string> _nameProperties;
    private readonly string? _accountProperty;
    private readonly IReadOnlyList<Column> _columns;

    private AuditedKind(IEntityType type, AuditedAttribute declaration)
    {
        _type = type;
        _nameProperties = declaration.NameProperties;
        _accountProperty = declaration.Account;

        // Shadow properties (xmin) and keys are left out: the entry names the key itself.
        _columns = type.GetProperties()
            .Where(property => !property.IsPrimaryKey()
                               && property.PropertyInfo is { } info
                               && !info.IsDefined(typeof(AuditIgnoredAttribute)))
            .Select(property => new Column(
                property,
                JsonNamingPolicy.CamelCase.ConvertName(property.Name),
                property.PropertyInfo!.IsDefined(typeof(AuditHiddenAttribute)),
                property.GetColumnType() is "jsonb" or "json"))
            .ToList();
    }

    /// <summary>How an entity type is recorded, or <see langword="null"/> when it is not.</summary>
    public static AuditedKind? For(IEntityType type)
        => _kinds.GetOrAdd(type, static entityType =>
            entityType.ClrType.GetCustomAttribute<AuditedAttribute>(inherit: false) is { } declaration
                ? new AuditedKind(entityType, declaration)
                : null);

    /// <summary>
    /// Reads one row about to be saved. <see cref="AppDbContext"/> has already turned a soft delete into
    /// an update, which is turned back into a deletion here.
    /// </summary>
    /// <param name="row">An added, modified or deleted row of this kind.</param>
    public AuditDraft Read(EntityEntry row)
    {
        var action = row.State switch
        {
            EntityState.Added => AuditAction.Created,
            EntityState.Deleted => AuditAction.Deleted,
            _ when IsSoftDelete(row) => AuditAction.Deleted,
            _ => AuditAction.Updated
        };

        var draft = new AuditDraft(row, action, _type.ClrType.Name, ReadId(row))
        {
            RecordTenantId = TenantOf(row.Entity),
            AccountId = _accountProperty is null ? null : (Guid?)row.Property(_accountProperty).CurrentValue,
            EntityName = ReadName(row, action)
        };

        draft.Fields.AddRange(_columns.Select(column => ReadColumn(row, column, action)).OfType<AuditFieldChange>());
        return draft;
    }

    /// <summary>
    /// The row's name, its parts joined. One too long for its column loses the end of its first part, since
    /// the parts after it say which of several like it this row is.
    /// </summary>
    private string? ReadName(EntityEntry row, AuditAction action)
    {
        var parts = _nameProperties
            .Select(name => ToText(action == AuditAction.Deleted ? row.Property(name).OriginalValue : row.Property(name).CurrentValue))
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => part!)
            .ToList();
        if (parts.Count == 0)
        {
            return null;
        }

        var rest = string.Concat(parts.Skip(1).Select(part => AuditConstants.EntityNameSeparator + part));
        return AuditText.Cut(parts[0], Math.Max(1, AuditConstants.EntityNameMaxLength - rest.Length)) + rest;
    }

    private static AuditFieldChange? ReadColumn(EntityEntry row, Column column, AuditAction action)
    {
        var property = row.Property(column.Property);

        // A value the database generates is not known yet, and EF's stand-in for it must not be recorded.
        if (property.IsTemporary)
        {
            return null;
        }

        var old = action == AuditAction.Created ? null : property.OriginalValue;
        var current = action == AuditAction.Deleted ? null : property.CurrentValue;

        // Saving with Update() marks every column modified, so the values decide. IsModified is asked too,
        // because a column a caller excluded is not written however different its value is.
        var recorded = action == AuditAction.Updated
            ? property.IsModified && !AreEqual(column, old, current)
            : old is not null || current is not null;
        if (!recorded)
        {
            return null;
        }

        return column.IsHidden
            ? AuditFieldChange.Withheld(column.Name)
            : AuditFieldChange.Value(column.Name, ToNode(column, old), ToNode(column, current));
    }

    /// <summary>
    /// Compares with EF's own comparer, which compares a collection by content, and compares JSON text by
    /// content, since PostgreSQL gives <c>jsonb</c> back with its own spacing and key order.
    /// </summary>
    private static bool AreEqual(Column column, object? old, object? current)
    {
        if (column.Property.GetValueComparer().Equals(old, current))
        {
            return true;
        }

        if (!column.IsJson || old is not string oldText || current is not string currentText)
        {
            return false;
        }

        try
        {
            return JsonNode.DeepEquals(JsonNode.Parse(oldText), JsonNode.Parse(currentText));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static JsonNode? ToNode(Column column, object? value)
        => value is null ? null : JsonSerializer.SerializeToNode(value, column.Property.ClrType, AuditJson.Options);

    /// <summary>
    /// The row's key as text, or <see langword="null"/> when the database assigns it: it is unknown until
    /// the insert has run, and the entry is written with that insert.
    /// </summary>
    private string? ReadId(EntityEntry row)
    {
        var keys = _type.FindPrimaryKey()!.Properties.Select(row.Property).ToList();
        return keys.Any(key => key.IsTemporary) ? null : string.Join(',', keys.Select(key => ToText(key.CurrentValue)));
    }

    private static bool IsSoftDelete(EntityEntry row)
        => row.Entity is ISoftDelete { IsDeleted: true }
           && row.Property(nameof(ISoftDelete.IsDeleted)).OriginalValue is false;

    private static Guid? TenantOf(object entity) => entity switch
    {
        IMayHaveTenant record => record.TenantId,
        IHaveTenant record => record.TenantId,
        _ => null
    };

    private static string? ToText(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture);

    private sealed record Column(IProperty Property, string Name, bool IsHidden, bool IsJson);
}
