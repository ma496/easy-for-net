using Backend.Features.Audit.Core;
using Backend.Features.Audit.Core.Entities;

namespace Backend.Tests.Features.Audit.Core;

/// <summary>
/// Tests that <see cref="AppDbContext"/> lets an <see cref="AuditLog"/> entry be added and nothing else.
/// </summary>
public class AuditLogAppendOnlyTests(App app) : AppTestsBase(app)
{
    /// <summary>
    /// Verifies that an updated or removed entry is refused by every way of saving, and that the stored
    /// entry is left as it was.
    /// </summary>
    /// <param name="remove">Whether the entry is removed rather than updated.</param>
    /// <param name="saving">Which save overload is called.</param>
    [Theory]
    [InlineData(false, "SaveChanges")]
    [InlineData(false, "SaveChanges(bool)")]
    [InlineData(false, "SaveChangesAsync")]
    [InlineData(false, "SaveChangesAsync(bool)")]
    [InlineData(true, "SaveChanges")]
    [InlineData(true, "SaveChanges(bool)")]
    [InlineData(true, "SaveChangesAsync")]
    [InlineData(true, "SaveChangesAsync(bool)")]
    public async Task Changing_An_Entry_Is_Refused(bool remove, string saving)
    {
        using var platformScope = TenantContext.BeginPlatformScope();
        var entry = await CreateEntryAsync();

        if (remove)
        {
            DbContext.AuditLogs.Remove(entry);
        }
        else
        {
            entry.EntityName = "Rewritten";
        }

        var save = () => SaveAsync(saving);

        await save.Should().ThrowAsync<InvalidOperationException>().WithMessage("*append-only*");

        var stored = await DbContext.AuditLogs
            .AsNoTracking()
            .SingleAsync(log => log.Id == entry.Id, TestContext.Current.CancellationToken);
        stored.EntityName.Should().Be("Original");
    }

    /// <summary>
    /// Verifies that a refused change takes the rest of the save down with it.
    /// </summary>
    [Fact]
    public async Task A_Refused_Change_Saves_Nothing()
    {
        using var platformScope = TenantContext.BeginPlatformScope();
        var entry = await CreateEntryAsync();

        var other = NewEntry();
        DbContext.AuditLogs.Add(other);
        DbContext.AuditLogs.Remove(entry);

        var save = () => SaveAsync("SaveChangesAsync");

        await save.Should().ThrowAsync<InvalidOperationException>();
        (await DbContext.AuditLogs.AnyAsync(log => log.Id == other.Id, TestContext.Current.CancellationToken))
            .Should().BeFalse();
    }

    private async Task<AuditLog> CreateEntryAsync()
    {
        var entry = NewEntry();
        DbContext.AuditLogs.Add(entry);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return entry;
    }

    private static AuditLog NewEntry() => new()
    {
        CreatedAt = DateTime.UtcNow,
        Action = AuditAction.Created,
        EntityType = "Example",
        EntityId = Guid.NewGuid().ToString(),
        EntityName = "Original",
        Changes = "{}"
    };

    private async Task SaveAsync(string saving)
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        switch (saving)
        {
            case "SaveChanges":
                DbContext.SaveChanges();
                break;
            case "SaveChanges(bool)":
                DbContext.SaveChanges(acceptAllChangesOnSuccess: true);
                break;
            case "SaveChangesAsync":
                await DbContext.SaveChangesAsync(cancellationToken);
                break;
            case "SaveChangesAsync(bool)":
                await DbContext.SaveChangesAsync(acceptAllChangesOnSuccess: true, cancellationToken);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(saving), saving, null);
        }
    }
}
