using Microsoft.Extensions.Configuration;

namespace Backend.Tests;

/// <summary>
/// Refuses to run the suite when nothing names a database for it.
/// </summary>
/// <remarks>
/// <c>appsettings.Testing.json</c> is git-ignored, so a new clone or worktree has none, and the host would
/// fall back to the connection string in <c>appsettings.json</c>: the development database, which a run
/// drops.
/// </remarks>
internal static class TestDatabaseGuard
{
    /// <summary>Checks the settings beside the test binaries and the environment variables.</summary>
    public static void EnsureConfigured()
    {
        EnsureConfigured(new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.Testing.json", optional: true)
            .AddEnvironmentVariables()
            .Build());
    }

    /// <summary>Throws when <paramref name="testing"/> names no database.</summary>
    /// <param name="testing">The configuration without <c>appsettings.json</c>.</param>
    internal static void EnsureConfigured(IConfiguration testing)
    {
        if (string.IsNullOrWhiteSpace(testing.GetConnectionString("DefaultConnection")))
        {
            throw new InvalidOperationException(
                "No test database is configured, and the suite drops the database it runs on. In a git worktree run "
                + "`pnpm worktree:setup`; elsewhere set ConnectionStrings:DefaultConnection in appsettings.Testing.json "
                + "or in the environment.");
        }
    }
}
