namespace Backend.ShareData;

/// <summary>
/// Makes a change that is stored whole or not at all.
/// </summary>
public static class TransactionExtensions
{
    /// <summary>
    /// Makes a change in a transaction of its own, committed only when the change says so. When it does not, or
    /// when it throws, the transaction is rolled back and the context tracks nothing, so that no later save
    /// stores what was given up.
    /// </summary>
    /// <param name="dbContext">The context the change is made through.</param>
    /// <param name="change">Makes the change and saves it, and answers whether it stands.</param>
    /// <param name="cancellationToken">Token used to cancel the transaction.</param>
    /// <returns><see langword="true"/> when the change was committed.</returns>
    public static async Task<bool> TryInTransactionAsync(this AppDbContext dbContext, Func<Task<bool>> change, CancellationToken cancellationToken = default)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var committed = false;
        try
        {
            if (await change())
            {
                await transaction.CommitAsync(cancellationToken);
                committed = true;
            }
        }
        finally
        {
            if (!committed)
            {
                // The transaction itself is rolled back as it is disposed.
                dbContext.ChangeTracker.Clear();
            }
        }

        return committed;
    }
}
