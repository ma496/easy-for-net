using Backend.Features.Tenancy.Core.Entities;

namespace Backend.Features.Tenancy.Core.FeatureManagement;

/// <summary>
/// Default <see cref="IFeatureValueStore"/> implementation, and the only type that touches the
/// <see cref="FeatureValue"/> set.
/// </summary>
/// <remarks>
/// Concentrating every read and write here is what makes the entity's exemption from tenant
/// restriction safe: there is exactly one place that could forget to state a provider key, and it
/// never does.
/// </remarks>
[NoDirectUse]
public class FeatureValueStore(AppDbContext dbContext) : IFeatureValueStore
{
    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<string, string>> GetAllAsync(string providerName,
                                                                       string providerKey,
                                                                       CancellationToken ct = default)
    {
        var values = await dbContext.FeatureValues
            .AsNoTracking()
            .Where(value => value.ProviderName == providerName && value.ProviderKey == providerKey)
            .Select(value => new { value.Name, value.Value })
            .ToListAsync(ct);

        return values.ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal);
    }

    /// <inheritdoc/>
    public async Task SetAsync(string name,
                               string? value,
                               string providerName,
                               string providerKey,
                               CancellationToken ct = default)
    {
        var existing = await dbContext.FeatureValues
            .FirstOrDefaultAsync(row => row.Name == name
                                        && row.ProviderName == providerName
                                        && row.ProviderKey == providerKey, ct);

        if (value is null)
        {
            if (existing is not null)
            {
                dbContext.FeatureValues.Remove(existing);
                await dbContext.SaveChangesAsync(ct);
            }
            return;
        }

        if (existing is null)
        {
            dbContext.FeatureValues.Add(new FeatureValue
            {
                Name = name,
                Value = value,
                ProviderName = providerName,
                ProviderKey = providerKey
            });
        }
        else
        {
            existing.Value = value;
        }

        await dbContext.SaveChangesAsync(ct);
    }

    /// <inheritdoc/>
    public async Task DeleteAllAsync(string providerName, string providerKey, CancellationToken ct = default)
    {
        // The caller's transaction is joined when there is one, and only one opened here is committed here.
        await using var transaction = dbContext.Database.CurrentTransaction is null
            ? await dbContext.Database.BeginTransactionAsync(ct)
            : null;

        // Loaded and removed rather than deleted in one statement, which the audit log would not see. The
        // rows are locked as they are read, so one that another request is deleting is waited for and then
        // absent, instead of failing the save. The order keeps two of these from deadlocking.
        var values = await dbContext.FeatureValues
            .FromSql($"""
                SELECT * FROM tenancy."FeatureValues"
                WHERE "ProviderName" = {providerName} AND "ProviderKey" = {providerKey}
                ORDER BY "Id"
                FOR UPDATE
                """)
            .ToListAsync(ct);
        dbContext.FeatureValues.RemoveRange(values);
        await dbContext.SaveChangesAsync(ct);

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }
    }

    /// <inheritdoc/>
    public async Task<int> PruneUnknownAsync(IReadOnlySet<string> knownNames, CancellationToken ct = default)
    {
        var names = knownNames.ToList();
        return await dbContext.FeatureValues
            .Where(value => !names.Contains(value.Name))
            .ExecuteDeleteAsync(ct);
    }
}
