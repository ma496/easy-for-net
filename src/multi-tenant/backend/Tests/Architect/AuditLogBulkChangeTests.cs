using System.Text.RegularExpressions;

namespace Backend.Tests.Architect;

/// <summary>
/// Holds the audit log to being append-only where <see cref="AppDbContext"/> cannot see: a bulk statement
/// over <see cref="AppDbContext.AuditLogs"/>. Only retention may run one.
/// </summary>
/// <remarks>
/// It reads the source, one statement at a time, so a query kept in a variable and deleted from later gets
/// past it.
/// </remarks>
public partial class AuditLogBulkChangeTests
{
    /// <summary>The files whose job is to remove old entries.</summary>
    private const string Retention = "Features/Audit/Core/AuditRetention";

    [Fact]
    public void Only_Retention_Changes_Or_Deletes_Entries_In_Bulk()
    {
        var source = SourceDirectory();
        var files = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Select(path => (Path: path, Name: Path.GetRelativePath(source, path).Replace('\\', '/')))
            .Where(file => !file.Name.StartsWith("bin/") && !file.Name.StartsWith("obj/") && !file.Name.StartsWith("Migrations/"))
            .ToList();

        files.Should().Contain(file => file.Name == "ShareData/AppDbContext.cs", "finding none means the lookup is broken");
        files.Where(file => !file.Name.StartsWith(Retention) && ChangesEntriesInBulk(File.ReadAllText(file.Path)))
            .Select(file => file.Name)
            .Should().BeEmpty("the audit log is append-only");
    }

    [Theory]
    [InlineData("await dbContext.AuditLogs\n    .Where(entry => entry.CreatedAt < before)\n    .ExecuteDeleteAsync(ct);", true)]
    [InlineData("await dbContext.Set<AuditLog>().ExecuteUpdateAsync(set => set.SetProperty(e => e.ActorName, (string?)null));", true)]
    [InlineData("""await database.ExecuteSqlAsync($"DELETE FROM audit.\"AuditLogs\"");""", true)]
    [InlineData("await dbContext.AuditLogs.CountAsync(ct); await dbContext.Users.ExecuteDeleteAsync(ct);", false)]
    [InlineData("dbContext.AuditLogs.Add(entry);", false)]
    public void The_Statements_It_Looks_For(string statement, bool found)
        => ChangesEntriesInBulk(statement).Should().Be(found);

    private static bool ChangesEntriesInBulk(string source) => BulkCall().IsMatch(source) || BulkSql().IsMatch(source);

    private static string SourceDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var source = Path.Combine(directory.FullName, "Source");
            if (File.Exists(Path.Combine(source, "Backend.csproj")))
            {
                return source;
            }
        }

        throw new DirectoryNotFoundException("The backend's source is not above the test's output directory.");
    }

    [GeneratedRegex(@"(\bAuditLogs\b|\bSet<AuditLog>)[^;]*\bExecute(Update|Delete)(Async)?\b")]
    private static partial Regex BulkCall();

    [GeneratedRegex("""\b(UPDATE|DELETE\s+FROM|TRUNCATE(\s+TABLE)?)\s+(audit\.)?[\\"]*AuditLogs""", RegexOptions.IgnoreCase)]
    private static partial Regex BulkSql();
}
