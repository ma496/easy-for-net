using Backend.Features.Audit.Core;
using Backend.Features.Audit.Core.Entities;

namespace Backend.Tests.Features.Audit;

/// <summary>
/// What the tests of several slices ask about recorded entries.
/// </summary>
internal static class AuditEntries
{
    /// <summary>The recorded fields of an entry by name.</summary>
    public static Dictionary<string, AuditFieldChange> FieldsOf(AuditLog entry)
        => (AuditChanges.FromJson(entry.Changes)?.Fields ?? []).ToDictionary(field => field.Name);

    /// <summary>What was recorded about one record, in every log, oldest first.</summary>
    public static async Task<List<AuditLog>> EntriesOfAsync<TEntity>(AppDbContext dbContext, Guid id)
    {
        var entityId = id.ToString();
        return await dbContext.AuditLogs
            .AsNoTracking()
            .AcrossAllTenants()
            .Where(entry => entry.EntityType == typeof(TEntity).Name && entry.EntityId == entityId)
            .OrderBy(entry => entry.CreatedAt)
            .ThenBy(entry => entry.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Asserts that a field says only that it changed.</summary>
    public static void AssertWithheld(AuditFieldChange field)
    {
        field.Hidden.Should().BeTrue();
        field.Old.Should().BeNull();
        field.New.Should().BeNull();
    }

    /// <summary>Asserts that no entry of the whole log holds any of the texts, in any column.</summary>
    public static async Task AssertNowhereInTheLogAsync(AppDbContext dbContext, params string[] texts)
    {
        foreach (var text in texts)
        {
            var count = await dbContext.Database
                .SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM audit."AuditLogs" AS entry WHERE strpos(entry::text, {text}) > 0""")
                .SingleAsync(TestContext.Current.CancellationToken);
            count.Should().Be(0);
        }
    }
}
