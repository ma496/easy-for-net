using Microsoft.Extensions.Configuration;

namespace Backend.Tests;

/// <summary>
/// Tests for what a <see cref="TestDatabaseTemplate"/> is keyed on: a key that misses a file lets a run
/// clone a database that file has moved past.
/// </summary>
public sealed class TestDatabaseTemplateTests : IDisposable
{
    private readonly string _source = Directory.CreateTempSubdirectory("template-key-").FullName;
    private readonly IConfiguration _configuration = new ConfigurationBuilder().Build();

    [Fact]
    public void The_Api_Project_Is_Found()
    {
        var source = TestDatabaseTemplate.FindSource();

        source.Should().NotBeNull();
        File.Exists(Path.Combine(source!, "ShareData", "AppDbContext.cs")).Should().BeTrue();
    }

    [Theory]
    [InlineData("Migrations/1_Initial.cs")]
    [InlineData("ShareData/DataSeeder.cs")]
    [InlineData("ShareData/Entities/User.cs")]
    [InlineData("Program.cs")]
    public void A_File_That_Decides_The_Database_Changes_The_Key(string file)
    {
        foreach (var name in new[] { "Migrations/1_Initial.cs", "ShareData/DataSeeder.cs", "ShareData/Entities/User.cs", "Program.cs" })
        {
            Write(name, "before");
        }

        var before = TestDatabaseTemplate.Key(_source, _configuration);
        TestDatabaseTemplate.Key(_source, _configuration).Should().Be(before);

        Write(file, "after");

        TestDatabaseTemplate.Key(_source, _configuration).Should().NotBe(before);
    }

    public void Dispose() => Directory.Delete(_source, recursive: true);

    private void Write(string file, string text)
    {
        var path = Path.Combine(_source, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
