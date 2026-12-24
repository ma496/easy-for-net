using System.Data.Common;
using System.Text.Json.Nodes;
using Backend.Features.Audit.Core;
using Backend.Tests.Features.Settings;
using Hangfire;
using Hangfire.Storage;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Entry = Backend.Features.Audit.Core.Entities.AuditLog;

namespace Backend.Tests.Features.Audit.Core;

/// <summary>
/// Tests for <see cref="IAuditRetentionService"/>: the daily job that deletes audit entries past their
/// retention period.
/// </summary>
/// <remarks>
/// The job deletes from the whole log, so every test asserts only on entries it wrote. The class shares the
/// <c>Settings</c> collection because it stores the period for the platform, which also keeps two of these runs
/// apart. A test elsewhere that dates an entry more than <see cref="AuditLogSettings.MinRetentionDays"/> days
/// back can lose it to a run here.
/// </remarks>
public class AuditRetentionServiceTests(App app) : SettingsTestsBase(app)
{
    private const string AuditLog = AuditLogSettingsProvider.AuditLogSettingName;

    /// <summary>The moment each run takes as now, whole milliseconds so that PostgreSQL stores it exactly.</summary>
    private readonly DateTime _now = new(DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);

    /// <summary>Verifies that entries of two tenants and of the platform go once past the default period, and newer ones stay.</summary>
    [Fact]
    public async Task Deletes_Expired_Entries_Of_Every_Log_And_Keeps_Newer_Ones()
    {
        Guid?[] logs = [(await CreateTenantAsync()).Id, (await CreateTenantAsync()).Id, null];
        var expired = new List<Guid>();
        var kept = new List<Guid>();
        foreach (var log in logs)
        {
            expired.Add(await ArrangeAsync(TimeSpan.FromDays(181), log));
            kept.Add(await ArrangeAsync(TimeSpan.FromDays(179), log));
        }

        await RunAsync();

        (await RemainingAsync([.. expired, .. kept])).Should().BeEquivalentTo(kept);
    }

    [Fact]
    public async Task An_Entry_Exactly_At_The_Period_Is_Kept()
    {
        var atThePeriod = await ArrangeAsync(TimeSpan.FromDays(180));
        var justPastIt = await ArrangeAsync(TimeSpan.FromDays(180) + TimeSpan.FromMilliseconds(1));

        await RunAsync();

        (await RemainingAsync(atThePeriod, justPastIt)).Should().Equal(atThePeriod);
    }

    [Fact]
    public async Task A_Changed_Period_Is_Honoured()
    {
        var older = await ArrangeAsync(TimeSpan.FromDays(400));
        var newer = await ArrangeAsync(TimeSpan.FromDays(300));
        await StoreAsync(365);

        await RunAsync();
        (await RemainingAsync(older, newer)).Should().Equal([newer], "the period is longer than the default");

        await StoreAsync(200);

        await RunAsync();
        (await RemainingAsync(older, newer)).Should().BeEmpty();
    }

    /// <summary>Verifies that a tenant's own row, written by hand since the API refuses one, shortens nothing.</summary>
    [Fact]
    public async Task A_Tenants_Row_Does_Not_Shorten_Its_History()
    {
        var tenant = await CreateTenantAsync();
        await SetTenantValuesAsync(tenant.Id, AuditLog, Period(30));
        var entry = await ArrangeAsync(TimeSpan.FromDays(100), tenant.Id);

        await RunAsync();

        (await RemainingAsync(entry)).Should().Equal(entry);
    }

    /// <summary>Verifies that a stored period outside the limits, which no save would accept, deletes nothing at all.</summary>
    [Theory]
    [InlineData("29")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("-2147483648")]
    [InlineData("3651")]
    [InlineData("2147483647")]
    public async Task A_Stored_Period_Outside_The_Limits_Deletes_Nothing(string stored)
    {
        var entry = await ArrangeAsync(TimeSpan.FromDays(4_000));
        await StoreAsync(JsonNode.Parse(stored));

        await RunAsync();

        (await RemainingAsync(entry)).Should().Equal(entry);
    }

    /// <summary>Verifies that a stored value that is no whole number leaves the default period in force.</summary>
    [Theory]
    [InlineData("99999999999")]
    [InlineData("0.5")]
    [InlineData("null")]
    [InlineData("\"soon\"")]
    [InlineData("[1]")]
    public async Task A_Stored_Value_That_Is_No_Period_Means_The_Default(string stored)
    {
        var kept = await ArrangeAsync(TimeSpan.FromDays(180));
        var expired = await ArrangeAsync(TimeSpan.FromDays(181));
        await StoreAsync(JsonNode.Parse(stored));

        await RunAsync();

        (await RemainingAsync(kept, expired)).Should().Equal(kept);
    }

    /// <summary>
    /// Verifies that a run cancelled between batches stops there, keeps what it deleted, oldest first, and
    /// that the next run deletes the rest, which takes more than one batch.
    /// </summary>
    [Fact]
    public async Task A_Cancelled_Run_Stops_After_Its_Batch_And_The_Next_One_Finishes()
    {
        const int total = AuditRetentionService.BatchSize * 2 + 1;
        var marker = $"Retention{Guid.NewGuid():N}";
        await ArrangeManyAsync(marker, total);

        using var cancellation = new CancellationTokenSource();
        await using (var scope = App.Services.CreateAsyncScope())
        {
            var options = new DbContextOptionsBuilder<AppDbContext>(scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>())
                .AddInterceptors(new CancelAfterFirstDelete(cancellation))
                .Options;
            await using var dbContext = ActivatorUtilities.CreateInstance<AppDbContext>(scope.ServiceProvider, options);
            var service = ActivatorUtilities.CreateInstance<AuditRetentionService>(scope.ServiceProvider, dbContext, new FixedClock(_now));

            var run = () => service.DeleteExpiredAsync(cancellation.Token);

            await run.Should().ThrowAsync<OperationCanceledException>();
        }

        // Another test's leftovers may have taken a place in the batch.
        var left = await MarkedAsync(marker);
        left.Should().HaveCountGreaterThanOrEqualTo(total - AuditRetentionService.BatchSize).And.HaveCountLessThan(total);
        left.Max().Should().Be(_now.AddDays(-200), "the newest go last");
        left.Min().Should().BeAfter(_now.AddDays(-200).AddSeconds(-(total - 1)), "the oldest go first");

        await RunAsync();
        (await MarkedAsync(marker)).Should().BeEmpty();
    }

    [Fact]
    public async Task Runs_Daily_Through_The_Registered_Service()
    {
        using var connection = App.Services.GetRequiredService<JobStorage>().GetConnection();

        var job = connection.GetRecurringJobs().Should().ContainSingle(x => x.Id == "delete-expired-audit-entries").Subject;

        job.Cron.Should().Be(Cron.Daily());
        job.LoadException.Should().BeNull();
        job.Job.Type.Should().Be<IAuditRetentionService>();
        job.Job.Method.Name.Should().Be(nameof(IAuditRetentionService.DeleteExpiredAsync));

        var expired = await ArrangeAsync(TimeSpan.FromDays(181));
        await using var scope = App.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IAuditRetentionService>().DeleteExpiredAsync(TestContext.Current.CancellationToken);
        (await RemainingAsync(expired)).Should().BeEmpty();
    }

    /// <summary>Runs the job at <see cref="_now"/> in a scope of its own, as the worker does, with no tenant established.</summary>
    private async Task RunAsync()
    {
        await using var scope = App.Services.CreateAsyncScope();
        await ActivatorUtilities.CreateInstance<AuditRetentionService>(scope.ServiceProvider, new FixedClock(_now))
            .DeleteExpiredAsync(TestContext.Current.CancellationToken);
    }

    private static JsonObject Period(JsonNode? days) => new() { ["retentionDays"] = days };

    /// <summary>Stores the platform's period directly, which no validator sees.</summary>
    private async Task StoreAsync(JsonNode? days)
    {
        var row = await DbContext.SettingValues.AcrossAllTenants()
            .SingleOrDefaultAsync(x => x.Name == AuditLog && x.TenantId == null, TestContext.Current.CancellationToken);
        if (row is null)
        {
            await SetPlatformValuesAsync(AuditLog, Period(days));
            return;
        }

        row.Values = Period(days).ToJsonString();
        using var platformScope = TenantContext.BeginPlatformScope();
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Writes an entry <paramref name="age"/> old, in a tenant's log or the platform's.</summary>
    private async Task<Guid> ArrangeAsync(TimeSpan age, Guid? tenantId = null)
    {
        var entry = new Entry
        {
            TenantId = tenantId,
            CreatedAt = _now - age,
            Action = AuditAction.Created,
            EntityType = "Example",
            EntityName = "Retention"
        };

        using var logScope = tenantId is { } id ? TenantContext.BeginTenant(id) : TenantContext.BeginPlatformScope();
        DbContext.AuditLogs.Add(entry);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return entry.Id;
    }

    /// <summary>Writes many entries a second apart, the newest of them 200 days old.</summary>
    private async Task ArrangeManyAsync(string marker, int count)
    {
        var newest = _now.AddDays(-200);
        await DbContext.Database.ExecuteSqlAsync($"""
            INSERT INTO audit."AuditLogs" ("Id", "CreatedAt", "Action", "EntityType", "EntityName", "ActorIsPlatform")
            SELECT gen_random_uuid(), {newest} - n * interval '1 second', 'Created', 'Example', {marker}, false
            FROM generate_series(0, {count} - 1) AS n
            """, TestContext.Current.CancellationToken);
    }

    private async Task<List<DateTime>> MarkedAsync(string marker)
        => await DbContext.AuditLogs.AsNoTracking().AcrossAllTenants()
            .Where(entry => entry.EntityName == marker)
            .Select(entry => entry.CreatedAt)
            .ToListAsync(TestContext.Current.CancellationToken);

    private async Task<List<Guid>> RemainingAsync(params Guid[] ids)
        => await DbContext.AuditLogs.AsNoTracking().AcrossAllTenants()
            .Where(entry => ids.Contains(entry.Id))
            .Select(entry => entry.Id)
            .ToListAsync(TestContext.Current.CancellationToken);

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Cancels the run's token once its first delete statement has finished.</summary>
    private sealed class CancelAfterFirstDelete(CancellationTokenSource cancellation) : DbCommandInterceptor
    {
        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            cancellation.Cancel();
            return ValueTask.FromResult(result);
        }
    }
}
