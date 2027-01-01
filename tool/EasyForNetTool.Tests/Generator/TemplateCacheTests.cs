using System.Net;
using System.Net.Sockets;
using EasyForNetTool.Generator;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Unit tests for <see cref="TemplateCache"/>.
/// </summary>
public class TemplateCacheTests : IDisposable
{
    private const string Version = "1.2.3";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "efn-cache-" + Guid.NewGuid().ToString("N"));

    private string CacheDirectory => Path.Combine(_root, "cache");

    private string RepositoryPath => Path.Combine(_root, "repository");

    /// <summary>Deletes the test's folder.</summary>
    public void Dispose() => TestFolder.Delete(_root);

    /// <summary>
    /// Tests that a version is checked out at its tag, not at the tip of the repository, with nothing else left in the cache.
    /// </summary>
    [Fact]
    public async Task Should_Fetch_The_Files_Of_The_Version()
    {
        await CreateRepositoryAsync();

        var path = await new TemplateCache(CacheDirectory).GetAsync(Version, RepositoryPath);

        Assert.Equal("released", await ReadTemplateAsync(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(CacheDirectory));
    }

    /// <summary>
    /// Tests that a version cloned straight into its folder, as CI seeds the cache, is used as it is without fetching.
    /// </summary>
    [Fact]
    public async Task Should_Reuse_A_Seeded_Version_Without_Fetching()
    {
        await CreateRepositoryAsync();
        var seeded = Path.Combine(CacheDirectory, Version);
        await ExternalCommand.RunAsync("git", $"clone \"{RepositoryPath}\" \"{seeded}\"");

        var path = await new TemplateCache(CacheDirectory).GetAsync(Version, Path.Combine(_root, "missing"));

        Assert.Equal(seeded, path);
        Assert.Equal("unreleased", await ReadTemplateAsync(path));
    }

    /// <summary>
    /// Tests that a failed clone leaves nothing behind, so the next run fetches the version.
    /// </summary>
    [Fact]
    public async Task Should_Leave_Nothing_When_The_Clone_Fails()
    {
        await CreateRepositoryAsync();
        var cache = new TemplateCache(CacheDirectory);

        var exception = await Assert.ThrowsAsync<Exception>(() => cache.GetAsync(Version, Path.Combine(_root, "missing")));

        Assert.Contains("Failed to clone template repository", exception.Message);
        Assert.Empty(Directory.GetFileSystemEntries(CacheDirectory));
        Assert.Equal("released", await ReadTemplateAsync(await cache.GetAsync(Version, RepositoryPath)));
    }

    /// <summary>
    /// Tests that a version the repository has no tag for leaves nothing behind.
    /// </summary>
    [Fact]
    public async Task Should_Leave_Nothing_When_The_Version_Does_Not_Exist()
    {
        await CreateRepositoryAsync();

        var exception = await Assert.ThrowsAsync<Exception>(() => new TemplateCache(CacheDirectory).GetAsync("9.9.9", RepositoryPath));

        Assert.Contains("Failed to checkout version 9.9.9", exception.Message);
        Assert.Empty(Directory.GetFileSystemEntries(CacheDirectory));
    }

    /// <summary>
    /// Tests that what an unfinished run has written is neither trusted nor in the way of the next run. The
    /// unfinished run clones from a local port that never answers, so it stays as a killed one leaves it.
    /// </summary>
    [Fact]
    public async Task Should_Fetch_The_Version_When_An_Earlier_Run_Did_Not_Finish()
    {
        await CreateRepositoryAsync();
        var cache = new TemplateCache(CacheDirectory);
        using var silentServer = new TcpListener(IPAddress.Loopback, 0);
        silentServer.Start();
        var port = ((IPEndPoint)silentServer.LocalEndpoint).Port;
        var unfinished = cache.GetAsync(Version, $"git://127.0.0.1:{port}/repository");
        using var connection = await silentServer.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
        Assert.NotEmpty(Directory.GetFileSystemEntries(CacheDirectory));

        try
        {
            var path = await cache.GetAsync(Version, RepositoryPath);

            Assert.Equal("released", await ReadTemplateAsync(path));
        }
        finally
        {
            connection.Close();
            await Assert.ThrowsAsync<Exception>(() => unfinished);
        }

        // the run that failed late took nothing from the one that finished
        Assert.Equal([Path.Combine(CacheDirectory, Version)], Directory.GetFileSystemEntries(CacheDirectory));
    }

    /// <summary>
    /// Tests that of two runs fetching one version at once, the later to finish uses the folder of the first.
    /// </summary>
    [Fact]
    public async Task Should_Use_The_Folder_Of_The_Run_That_Finishes_First()
    {
        await CreateRepositoryAsync();
        var cache = new TemplateCache(CacheDirectory);

        // both look for the version before either clone can have finished
        var paths = await Task.WhenAll(cache.GetAsync(Version, RepositoryPath), cache.GetAsync(Version, RepositoryPath));

        var expected = Path.Combine(CacheDirectory, Version);
        Assert.Equal([expected, expected], paths);
        Assert.Equal("released", await ReadTemplateAsync(expected));
        Assert.Equal([expected], Directory.GetFileSystemEntries(CacheDirectory));
    }

    /// <summary>
    /// Tests that a complete download survives a rename that fails for a moment, as when a virus scanner holds its files.
    /// </summary>
    [Fact]
    public async Task Should_Keep_The_Download_When_The_Rename_Fails_At_First()
    {
        await CreateRepositoryAsync();
        var attempts = 0;
        var cache = new TemplateCache(CacheDirectory, (from, to) =>
        {
            attempts++;
            if (attempts == 1)
                throw new IOException("in use");
            if (attempts == 2)
                throw new UnauthorizedAccessException("denied");
            Directory.Move(from, to);
        });

        var path = await cache.GetAsync(Version, RepositoryPath);

        Assert.Equal(3, attempts);
        Assert.Equal("released", await ReadTemplateAsync(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(CacheDirectory));
    }

    /// <summary>
    /// Tests that a rename that never succeeds is reported as it failed, and leaves nothing behind.
    /// </summary>
    [Fact]
    public async Task Should_Give_Up_When_The_Rename_Keeps_Failing()
    {
        await CreateRepositoryAsync();
        var cache = new TemplateCache(CacheDirectory, (_, _) => throw new IOException("in use"));

        var exception = await Assert.ThrowsAsync<IOException>(() => cache.GetAsync(Version, RepositoryPath));

        Assert.Equal("in use", exception.Message);
        Assert.Empty(Directory.GetFileSystemEntries(CacheDirectory));
    }

    /// <summary>
    /// Tests that a rename that fails because another run has just finished the version is not tried again.
    /// </summary>
    [Fact]
    public async Task Should_Use_Another_Runs_Folder_At_Once_When_The_Rename_Fails()
    {
        await CreateRepositoryAsync();
        var attempts = 0;
        var cache = new TemplateCache(CacheDirectory, (_, to) =>
        {
            attempts++;
            Directory.CreateDirectory(to);
            File.WriteAllText(Path.Combine(to, "template.txt"), "another run's");
            throw new UnauthorizedAccessException("denied");
        });

        var path = await cache.GetAsync(Version, RepositoryPath);

        Assert.Equal(1, attempts);
        Assert.Equal("another run's", await ReadTemplateAsync(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(CacheDirectory));
    }

    /// <summary>
    /// Tests that the cache lands in the user's data folder even when that folder does not exist yet, as on a
    /// fresh Linux account, and not in the folder the tool runs in.
    /// </summary>
    [Fact]
    public void Should_Use_The_Data_Folder_When_It_Does_Not_Exist_Yet()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "only Linux takes the data folder from XDG_DATA_HOME, which this test points elsewhere.");

        // Arrange
        var root = Path.Combine(Path.GetTempPath(), "efn-cache-" + Guid.NewGuid().ToString("N"));
        var dataFolder = Path.Combine(root, "share");
        var previous = Environment.GetEnvironmentVariable("XDG_DATA_HOME");

        try
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", dataFolder);

            // Act
            var directory = TemplateCache.DefaultDirectory();

            // Assert
            Assert.Equal(Path.Combine(dataFolder, "EasyForNet", "Templates"), directory);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", previous);
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    /// <summary>
    /// Tests that the cache folder is a full path on every system, never one relative to the current folder.
    /// </summary>
    [Fact]
    public void Should_Be_A_Full_Path()
    {
        Assert.True(Path.IsPathFullyQualified(TemplateCache.DefaultDirectory()));
    }

    /// <summary>
    /// Makes a repository whose <c>template.txt</c> reads <c>released</c> at the tag of <see cref="Version"/>
    /// and <c>unreleased</c> in the commit after it.
    /// </summary>
    private async Task CreateRepositoryAsync()
    {
        await ExternalCommand.RunAsync("git", $"init \"{RepositoryPath}\"");
        await CommitAsync("released");
        await ExternalCommand.RunAsync("git", $"-C \"{RepositoryPath}\" -c tag.gpgSign=false tag v{Version}");
        await CommitAsync("unreleased");
    }

    private async Task CommitAsync(string text)
    {
        await File.WriteAllTextAsync(Path.Combine(RepositoryPath, "template.txt"), text);
        await ExternalCommand.RunAsync("git", $"-C \"{RepositoryPath}\" add template.txt");
        await ExternalCommand.RunAsync("git", $"-C \"{RepositoryPath}\" -c user.name=Test -c user.email=test@example.com -c commit.gpgSign=false commit -m {text}");
    }

    private static Task<string> ReadTemplateAsync(string path) => File.ReadAllTextAsync(Path.Combine(path, "template.txt"));
}
