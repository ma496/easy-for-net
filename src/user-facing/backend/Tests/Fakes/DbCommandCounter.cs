using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Backend.Tests.Fakes;

/// <summary>
/// Counts every command <c>AppDbContext</c> sends to the database, so a test can show that a request
/// path does no database work. Registered only on <see cref="RateLimitedApp"/>, whose tests run one at a
/// time with nothing else running (its collection disables parallelization), so a difference between
/// two readings is that test's alone.
/// </summary>
public sealed class DbCommandCounter : DbCommandInterceptor
{
    private volatile ConcurrentQueue<string>? _commands;
    private long _count;

    /// <summary>The number of commands sent since the host started.</summary>
    public long Count => Interlocked.Read(ref _count);

    /// <summary>The text of every command sent while <paramref name="action"/> runs, in order. No other text is kept.</summary>
    public async Task<List<string>> CommandsOfAsync(Func<Task> action)
    {
        var commands = new ConcurrentQueue<string>();
        _commands = commands;
        try
        {
            await action();
        }
        finally
        {
            _commands = null;
        }

        return [.. commands];
    }

    /// <inheritdoc />
    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Record(command);
        return result;
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Record(command);
        return ValueTask.FromResult(result);
    }

    /// <inheritdoc />
    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Record(command);
        return result;
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Record(command);
        return ValueTask.FromResult(result);
    }

    /// <inheritdoc />
    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Record(command);
        return result;
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Record(command);
        return ValueTask.FromResult(result);
    }

    private void Record(DbCommand command)
    {
        Interlocked.Increment(ref _count);
        _commands?.Enqueue(command.CommandText);
    }
}
