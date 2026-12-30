using Microsoft.Extensions.Configuration;

namespace Backend.Tests;

public sealed class TestDatabaseGuardTests
{
    [Fact]
    public void Refuses_When_Nothing_Names_A_Test_Database()
    {
        var act = () => TestDatabaseGuard.EnsureConfigured(new ConfigurationBuilder().Build());

        act.Should().Throw<InvalidOperationException>().WithMessage("*pnpm worktree:setup*");
    }

    [Fact]
    public void Accepts_A_Configured_Test_Database()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new("ConnectionStrings:DefaultConnection", "Host=localhost;Database=app_test")])
            .Build();

        var act = () => TestDatabaseGuard.EnsureConfigured(configuration);

        act.Should().NotThrow();
    }
}
