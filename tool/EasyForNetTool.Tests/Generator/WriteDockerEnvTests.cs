using EasyForNetTool.Generator;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Unit tests for <see cref="CreateProjectGenerator.WriteDockerEnvAsync"/>, run against the template's own
/// <c>.env.docker.example</c> so a renamed or added key fails here instead of shipping empty.
/// </summary>
public class WriteDockerEnvTests
{
    /// <summary>
    /// Tests that every value docker-compose.prod.yml requires is filled in for the project, and that the
    /// example's comments are kept.
    /// </summary>
    [Fact]
    public async Task Should_Fill_Every_Required_Value()
    {
        // Arrange
        var example = CustomizeAppSettingsTests.FindTemplateFile(".env.docker.example");
        var envPath = Path.Combine(Path.GetTempPath(), "efn-env-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Act
            await CreateProjectGenerator.WriteDockerEnvAsync(example, envPath, "demo-shop", DevPorts.Default);

            // Assert
            var lines = await File.ReadAllLinesAsync(envPath, TestContext.Current.CancellationToken);
            var values = Parse(lines);
            Assert.Equal("demo-shop", values["PROD_PROJECT_NAME"]);
            Assert.Equal("localhost", values["DOMAIN"]);
            Assert.Equal("app", values["PLATFORM_SUBDOMAIN"]);
            Assert.Equal("https://app.localhost", values["PUBLIC_URL"]);
            Assert.Equal("https://app.localhost", values["JWT_ISSUER"]);
            Assert.Equal("https://app.localhost", values["JWT_AUDIENCE"]);
            Assert.Equal("https://{tenant}.localhost", values["TENANT_URL_TEMPLATE"]);
            Assert.Equal("demo_shop", values["POSTGRES_DB"]);
            Assert.Equal("demo_shop", values["POSTGRES_USER"]);
            Assert.Equal("demo_shop:", values["REDIS_INSTANCE_NAME"]);
            Assert.Equal(32, values["POSTGRES_PASSWORD"].Length);
            Assert.Equal(32, values["REDIS_PASSWORD"].Length);
            Assert.True(values["JWT_KEY"].Length >= 32);
            Assert.InRange(values["SEED_ADMIN_PASSWORD"].Length, 8, 50);
            Assert.Equal(Parse(await File.ReadAllLinesAsync(example, TestContext.Current.CancellationToken)).Keys.Order(), values.Keys.Order());
            Assert.Equal(File.ReadAllLines(example).Count(line => line.StartsWith('#')), lines.Count(line => line.StartsWith('#')));
        }
        finally
        {
            File.Delete(envPath);
        }
    }

    /// <summary>
    /// Tests that the user-facing template's single-domain example is filled for the site at
    /// https://localhost, with no tenant or platform-subdomain key added, and its comments kept.
    /// </summary>
    [Fact]
    public async Task Should_Fill_The_Single_Domain_Overlay()
    {
        // Arrange
        var example = CustomizeAppSettingsTests.FindTemplateFile("src", "user-facing", ProjectTemplate.OverlayDirectory, ".env.docker.example");
        var envPath = Path.Combine(Path.GetTempPath(), "efn-env-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Act
            await CreateProjectGenerator.WriteDockerEnvAsync(example, envPath, "demo-shop", new DevPorts(5433, 6380));

            // Assert
            var lines = await File.ReadAllLinesAsync(envPath, TestContext.Current.CancellationToken);
            var values = Parse(lines);
            Assert.Equal("demo-shop", values["PROD_PROJECT_NAME"]);
            Assert.Equal("localhost", values["DOMAIN"]);
            Assert.Equal("https://localhost", values["PUBLIC_URL"]);
            Assert.Equal("https://localhost", values["JWT_ISSUER"]);
            Assert.Equal("https://localhost", values["JWT_AUDIENCE"]);
            Assert.False(values.ContainsKey("TENANT_URL_TEMPLATE"));
            Assert.False(values.ContainsKey("PLATFORM_SUBDOMAIN"));
            Assert.Equal("demo_shop", values["POSTGRES_DB"]);
            Assert.Equal("demo_shop", values["POSTGRES_USER"]);
            Assert.Equal("demo_shop:", values["REDIS_INSTANCE_NAME"]);
            Assert.Equal(32, values["POSTGRES_PASSWORD"].Length);
            Assert.Equal(32, values["REDIS_PASSWORD"].Length);
            Assert.True(values["JWT_KEY"].Length >= 32);
            Assert.InRange(values["SEED_ADMIN_PASSWORD"].Length, 8, 50);
            Assert.Equal("5433", values["DEV_POSTGRES_PORT"]);
            Assert.Equal("6380", values["DEV_REDIS_PORT"]);
            Assert.Equal(Parse(await File.ReadAllLinesAsync(example, TestContext.Current.CancellationToken)).Keys.Order(), values.Keys.Order());
            Assert.Equal(File.ReadAllLines(example).Count(line => line.StartsWith('#')), lines.Count(line => line.StartsWith('#')));
        }
        finally
        {
            File.Delete(envPath);
        }
    }

    /// <summary>
    /// Tests that the ports picked for the development containers are the ones docker-compose.yml reads.
    /// </summary>
    [Fact]
    public async Task Should_Write_Dev_Ports()
    {
        // Arrange
        var example = CustomizeAppSettingsTests.FindTemplateFile(".env.docker.example");
        var envPath = Path.Combine(Path.GetTempPath(), "efn-env-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Act
            await CreateProjectGenerator.WriteDockerEnvAsync(example, envPath, "demo", new DevPorts(5433, 6380, 3002, 3003, 5001));

            // Assert
            var values = Parse(await File.ReadAllLinesAsync(envPath, TestContext.Current.CancellationToken));
            Assert.Equal("5433", values["DEV_POSTGRES_PORT"]);
            Assert.Equal("6380", values["DEV_REDIS_PORT"]);
            Assert.Equal("3002", values["DEV_PROXY_PORT"]);
            Assert.Equal("3003", values["DEV_WEB_PORT"]);
            Assert.Equal("5001", values["DEV_API_PORT"]);
        }
        finally
        {
            File.Delete(envPath);
        }
    }

    /// <summary>
    /// Tests that two projects never share a secret.
    /// </summary>
    [Fact]
    public async Task Should_Generate_Different_Secrets_Each_Time()
    {
        // Arrange
        var example = CustomizeAppSettingsTests.FindTemplateFile(".env.docker.example");
        var first = Path.Combine(Path.GetTempPath(), "efn-env-" + Guid.NewGuid().ToString("N"));
        var second = Path.Combine(Path.GetTempPath(), "efn-env-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Act
            await CreateProjectGenerator.WriteDockerEnvAsync(example, first, "demo", DevPorts.Default);
            await CreateProjectGenerator.WriteDockerEnvAsync(example, second, "demo", DevPorts.Default);

            // Assert
            var a = Parse(await File.ReadAllLinesAsync(first, TestContext.Current.CancellationToken));
            var b = Parse(await File.ReadAllLinesAsync(second, TestContext.Current.CancellationToken));
            foreach (var key in new[] { "POSTGRES_PASSWORD", "REDIS_PASSWORD", "JWT_KEY", "SEED_ADMIN_PASSWORD" })
                Assert.NotEqual(a[key], b[key]);
        }
        finally
        {
            File.Delete(first);
            File.Delete(second);
        }
    }

    private static Dictionary<string, string> Parse(IEnumerable<string> lines)
        => lines
            .Where(line => line.Length > 0 && !line.StartsWith('#') && line.Contains('='))
            .Select(line => line.Split('=', 2))
            .ToDictionary(parts => parts[0], parts => parts[1]);
}
