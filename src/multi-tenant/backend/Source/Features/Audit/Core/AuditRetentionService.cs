using Backend.Features.Settings.Core;

namespace Backend.Features.Audit.Core;

/// <summary>
/// Maintenance service run daily as a recurring job: removes audit entries past their retention period. It is
/// the only thing that ever removes one.
/// </summary>
public interface IAuditRetentionService
{
    /// <summary>
    /// Deletes every entry, of every tenant and of the platform, older than <see cref="AuditLogSettings.RetentionDays"/>.
    /// An entry exactly that old is kept. A stored period outside the setting's limits deletes nothing and is logged.
    /// </summary>
    /// <param name="cancellationToken">
    /// Stops the work between batches; Hangfire supplies its shutdown token. What was deleted stays deleted,
    /// and the next run continues.
    /// </param>
    Task DeleteExpiredAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Default <see cref="IAuditRetentionService"/> implementation, written as batched hand-written <c>DELETE</c>
/// statements so that no run holds a long lock or one huge transaction: each statement removes at most
/// <see cref="BatchSize"/> rows, oldest first, and commits on its own.
/// </summary>
/// <remarks>
/// A job runs in no tenant scope. The statement carries no tenant predicate, so it spans every log, and the
/// period is read for the platform by name.
/// </remarks>
public class AuditRetentionService(AppDbContext dbContext, ISettingProvider settingProvider, ILogger<AuditRetentionService> logger, TimeProvider? timeProvider = null)
    : IAuditRetentionService
{
    /// <summary>The most rows a single delete statement removes.</summary>
    public const int BatchSize = 5_000;

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task DeleteExpiredAsync(CancellationToken cancellationToken = default)
    {
        var settings = await settingProvider.GetAsync<AuditLogSettings>(tenantId: null, cancellationToken);

        var retentionDays = settings.RetentionDays;

        // Only a save is validated, and deleted entries cannot be brought back, so a period changed in the
        // database to one the setting refuses deletes nothing rather than being guessed at.
        if (retentionDays is < AuditLogSettings.MinRetentionDays or > AuditLogSettings.MaxRetentionDays)
        {
            logger.LogError(
                "The audit log's stored retention period of {RetentionDays} days is outside {Minimum} to {Maximum}, so no entry was deleted. Save a valid period in the settings.",
                retentionDays, AuditLogSettings.MinRetentionDays, AuditLogSettings.MaxRetentionDays);
            return;
        }

        var cutoff = _timeProvider.GetUtcNow().UtcDateTime.AddDays(-retentionDays);

        var total = 0;
        int deleted;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The order lets the index on "CreatedAt" find each batch, and leaves the newest when a run is cut
            // short. An array rather than IN (SELECT ...), for which the planner may read the whole table.
            deleted = await dbContext.Database.ExecuteSqlAsync($"""
                DELETE FROM audit."AuditLogs"
                WHERE "Id" = ANY(ARRAY(
                    SELECT "Id" FROM audit."AuditLogs"
                    WHERE "CreatedAt" < {cutoff}
                    ORDER BY "CreatedAt"
                    LIMIT {BatchSize}))
                """, cancellationToken);
            total += deleted;
        }
        while (deleted >= BatchSize);

        if (total > 0)
            logger.LogInformation("Deleted {Count} audit entries written before {Cutoff:O}, past the retention period of {RetentionDays} days.", total, cutoff, retentionDays);
    }
}
