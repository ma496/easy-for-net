using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EasyForNetTool.Extensions;
using EasyForNetTool.Parsing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Formatting;

namespace EasyForNetTool.Generator;

/// <summary>
/// Lays out a generated project: turns one template of a template repository on disk into every file of the
/// project, its solution file included. It starts no process, uses no network and probes no port, so what it
/// writes depends only on what it is given, the files embedded in the tool, and the random passwords and keys.
/// </summary>
static class ProjectLayout
{
    /// <summary>
    /// The PostgreSQL password the Development and Testing connection strings are written with - the
    /// default the project's own <c>docker-compose.yml</c> starts PostgreSQL with.
    /// </summary>
    internal const string DevelopmentDatabasePassword = "postgres";

    /// <summary>
    /// The Redis password the connection strings are written with - the default the project's own
    /// <c>docker-compose.yml</c> starts Redis with.
    /// </summary>
    internal const string DevelopmentRedisPassword = "redis";

    /// <summary>
    /// The seeded administrators' password in Development and Testing - fixed, and named in the
    /// generated <c>AGENTS.md</c> and <c>README.md</c>, so an agent testing in a browser can sign in.
    /// The API refuses it outside Development and Testing (<c>SeedSetting.LocalPassword</c>).
    /// </summary>
    internal const string LocalAdminPassword = "Admin#123";

    /// <summary>
    /// Rewrites the copied <c>appsettings.json</c>, <c>appsettings.Development.json</c> and
    /// <c>appsettings.Testing.json</c> for a new project: its databases and the PostgreSQL and Redis
    /// ports its development containers are published on, fresh JWT keys for
    /// Development and Testing, its own Redis key prefix so several applications can share one
    /// Redis server (<c>&lt;name&gt;:</c>, and <c>&lt;name&gt;_test:</c> for Testing), and the fixed
    /// <see cref="LocalAdminPassword"/> for the seeded administrators in all three files.
    /// </summary>
    /// <remarks>
    /// Development and Testing connect with the <c>docker-compose.yml</c> default password, so the
    /// project runs against <c>docker compose up -d</c> as generated; the tracked
    /// <c>appsettings.json</c> keeps its <c>{password}</c> placeholder. The administrators' password is
    /// the same in every project so the generated <c>AGENTS.md</c> can name it for browser testing; the
    /// API refuses to start on it outside Development and Testing, and the production stacks seed with
    /// the random <c>SEED_ADMIN_PASSWORD</c> from the root <c>.env</c> instead.
    /// </remarks>
    /// <param name="backendProjectTargetPath">The generated backend project directory holding the appsettings files.</param>
    /// <param name="snakeCaseProjectName">The snake_case project name - lowercase, so the database never needs quoting in SQL.</param>
    /// <param name="ports">The host ports the root <c>.env</c> publishes the development containers on.</param>
    internal static async Task CustomizeAppSettingsAsync(string backendProjectTargetPath, string snakeCaseProjectName, DevPorts ports)
    {
        var appSettings = Path.Combine(backendProjectTargetPath, "appsettings.json");
        var developmentSettings = Path.Combine(backendProjectTargetPath, "appsettings.Development.json");
        var testingSettings = Path.Combine(backendProjectTargetPath, "appsettings.Testing.json");
        var connectionString = $"Host=localhost;Port={ports.Postgres};Database={snakeCaseProjectName};Username=postgres;Password={{password}}";
        var developmentConnectionString = $"Host=localhost;Port={ports.Postgres};Database={snakeCaseProjectName};Username=postgres;Password={DevelopmentDatabasePassword}";
        var testConnectionString = $"Host=localhost;Port={ports.Postgres};Database={snakeCaseProjectName}_test;Username=postgres;Password={DevelopmentDatabasePassword}";
        var redisConnectionString = $"localhost:{ports.Redis},password={DevelopmentRedisPassword}";

        await JsonPropertyUpdater.UpdateJsonPropertyAsync(appSettings, "ConnectionStrings.DefaultConnection", connectionString);
        await JsonPropertyUpdater.UpdateJsonPropertyAsync(appSettings, "Hangfire.Storage.ConnectionString", connectionString);
        await JsonPropertyUpdater.UpdateJsonPropertyAsync(appSettings, "Redis.InstanceName", $"{snakeCaseProjectName}:");

        await JsonPropertyUpdater.UpdateJsonPropertyAsync(developmentSettings, "Auth.Jwt.Key", Guid.NewGuid().ToString());
        await JsonPropertyUpdater.UpdateJsonPropertyAsync(developmentSettings, "ConnectionStrings.DefaultConnection", developmentConnectionString);
        await JsonPropertyUpdater.UpdateJsonPropertyAsync(developmentSettings, "Hangfire.Storage.ConnectionString", developmentConnectionString);
        await JsonPropertyUpdater.UpdateJsonPropertyAsync(developmentSettings, "Redis.InstanceName", $"{snakeCaseProjectName}:");

        await JsonPropertyUpdater.UpdateJsonPropertyAsync(testingSettings, "Auth.Jwt.Key", Guid.NewGuid().ToString());
        await JsonPropertyUpdater.UpdateJsonPropertyAsync(testingSettings, "ConnectionStrings.DefaultConnection", testConnectionString);
        await JsonPropertyUpdater.UpdateJsonPropertyAsync(testingSettings, "Hangfire.Storage.ConnectionString", testConnectionString);
        await JsonPropertyUpdater.UpdateJsonPropertyAsync(testingSettings, "Redis.InstanceName", $"{snakeCaseProjectName}_test:");

        foreach (var settings in new[] { appSettings, developmentSettings, testingSettings })
        {
            await JsonPropertyUpdater.UpdateJsonPropertyAsync(settings, "ConnectionStrings.Redis", redisConnectionString);
            await JsonPropertyUpdater.UpdateJsonPropertyAsync(settings, "Seed.PlatformAdminPassword", LocalAdminPassword);
            await JsonPropertyUpdater.UpdateJsonPropertyAsync(settings, "Seed.TenantAdminPassword", LocalAdminPassword);
        }

        // the browser opens the dev proxy, so the origins the API trusts and builds links from name its port;
        // Testing keeps the template's, which nothing binds
        foreach (var settings in new[] { appSettings, developmentSettings })
            await JsonPropertyUpdater.TransformStringsAsync(settings, "Web", origin => WithLocalOriginPort(origin, ports.Proxy));
    }

    /// <summary>
    /// Matches the scheme and host of a <c>localhost</c> origin - <c>localhost</c> itself or any
    /// <c>*.localhost</c> name, <c>{tenant}.localhost</c> included - with the port it names, if any.
    /// </summary>
    private static readonly Regex _localOrigin = new(@"^(https?://(?:[^/@:]+\.)?localhost)(?::\d+)?(?=/|$)", RegexOptions.IgnoreCase);

    /// <summary>
    /// <paramref name="origin"/> with its port set to <paramref name="port"/> when it is a <c>localhost</c>
    /// origin; any other origin unchanged. The same rule <c>scripts/lib/dev-ports.mjs</c> applies when
    /// <c>pnpm dev</c> runs on another <c>DEV_PROXY_PORT</c> than the settings name.
    /// </summary>
    internal static string WithLocalOriginPort(string origin, int port) =>
        _localOrigin.Replace(origin, m => $"{m.Groups[1].Value}:{port}");

    /// <summary>
    /// Matches a default development port where the template's files and documents name one: after
    /// <c>localhost:</c> (any <c>*.localhost</c> host too), or written alone as <c>:3000</c> after a space,
    /// a bracket or a backtick.
    /// </summary>
    private static readonly Regex _defaultDevPort = new(@"(?<=localhost:|[\s(`]:)(3000|3001|5000)(?!\d)");

    /// <summary>
    /// <paramref name="text"/> with the default proxy, web and API ports (3000, 3001, 5000) replaced by
    /// <paramref name="ports"/>, in one pass so a port moved onto another default is not moved twice.
    /// </summary>
    internal static string WithDevPorts(string text, DevPorts ports) =>
        _defaultDevPort.Replace(text, m => m.Value switch
        {
            "3000" => ports.Proxy.ToString(),
            "3001" => ports.Web.ToString(),
            _ => ports.Api.ToString(),
        });

    /// <summary>Rewrites a generated file's default development ports to <paramref name="ports"/>; a missing file is skipped.</summary>
    private static async Task WriteDevPortsAsync(string filePath, DevPorts ports)
    {
        if (!File.Exists(filePath))
            return;
        var text = await File.ReadAllTextAsync(filePath);
        var rewritten = WithDevPorts(text, ports);
        if (rewritten != text)
            await File.WriteAllTextAsync(filePath, rewritten);
    }

    /// <summary>
    /// Writes the project's root <c>.env</c> - the values <c>docker-compose.prod.yml</c> reads - from
    /// the template's <c>.env.docker.example</c>, keeping its comments: the project's own Compose
    /// project, database and Redis key prefix, fresh random database, Redis and administrator
    /// passwords and JWT signing key, the public URL as the JWT issuer and audience, <c>localhost</c> as the domain - the platform at
    /// <c>https://app.localhost</c> and each tenant at <c>https://{tenant}.localhost</c>, or, for a
    /// single-domain example (one with no <c>TENANT_URL_TEMPLATE=</c> line), the site at
    /// <c>https://localhost</c> - so the stack starts as generated, and the host ports the development
    /// <c>docker-compose.yml</c> publishes PostgreSQL and Redis on and the ports <c>pnpm dev</c> runs the
    /// proxy, the web app and the API on. Only the keys the example has are
    /// written. Values the example leaves for the developer (SMTP) are copied as they are.
    /// </summary>
    /// <param name="examplePath">The template's <c>.env.docker.example</c>: its overlay's when it has one, else the shared one.</param>
    /// <param name="envPath">The <c>.env</c> file to create.</param>
    /// <param name="kebabCaseProjectName">The kebab-case project name.</param>
    /// <param name="ports">The host ports for the development containers, the same the appsettings files connect to.</param>
    internal static async Task WriteDockerEnvAsync(string examplePath, string envPath, string kebabCaseProjectName, DevPorts ports)
    {
        var content = await File.ReadAllTextAsync(examplePath);
        var singleDomain = !Regex.IsMatch(content, @"(?m)^TENANT_URL_TEMPLATE=");
        var snakeCaseProjectName = kebabCaseProjectName.Replace('-', '_');
        var publicUrl = singleDomain ? "https://localhost" : "https://app.localhost";
        var values = new Dictionary<string, string>
        {
            ["PROD_PROJECT_NAME"] = kebabCaseProjectName,
            ["DOMAIN"] = "localhost",
            ["PLATFORM_SUBDOMAIN"] = "app",
            ["PUBLIC_URL"] = publicUrl,
            ["TENANT_URL_TEMPLATE"] = "https://{tenant}.localhost",
            ["POSTGRES_DB"] = snakeCaseProjectName,
            ["POSTGRES_USER"] = snakeCaseProjectName,
            ["POSTGRES_PASSWORD"] = Secrets.Alphanumeric(32),
            ["REDIS_PASSWORD"] = Secrets.Alphanumeric(32),
            ["REDIS_INSTANCE_NAME"] = $"{snakeCaseProjectName}:",
            ["JWT_KEY"] = Secrets.Base64(48),
            // the tokens' issuer and audience: the public URL, never appsettings.json's placeholders
            ["JWT_ISSUER"] = publicUrl,
            ["JWT_AUDIENCE"] = publicUrl,
            // letters and digits only: a "#" could be read as the start of a comment by an env-file parser
            ["SEED_ADMIN_PASSWORD"] = Secrets.Alphanumeric(20),
            ["DEV_POSTGRES_PORT"] = ports.Postgres.ToString(),
            ["DEV_REDIS_PORT"] = ports.Redis.ToString(),
            ["DEV_PROXY_PORT"] = ports.Proxy.ToString(),
            ["DEV_WEB_PORT"] = ports.Web.ToString(),
            ["DEV_API_PORT"] = ports.Api.ToString(),
        };

        foreach (var (key, value) in values)
            content = Regex.Replace(content, $@"(?m)^{Regex.Escape(key)}=[^\r\n]*", $"{key}={value.Replace("$", "$$")}");

        await File.WriteAllTextAsync(envPath, content);
    }

    /// <summary>
    /// Matches a line that opens or closes a component-example region in the web app: a
    /// <c>// efn:examples:start</c> / <c>// efn:examples:end</c> comment in TypeScript, or the same
    /// marker as a <c>/* ... */</c> comment in CSS, alone on its line.
    /// </summary>
    private static readonly Regex _exampleMarkerLine = new(
        @"^[ \t]*(?://[ \t]*efn:examples:(?<kind>start|end)|/\*[ \t]*efn:examples:(?<kind>start|end)[ \t]*\*/)[ \t]*$");

    /// <summary>
    /// Matches a <c>navigation</c> or <c>search</c> key that belongs to a component example page
    /// (<c>uiButtons</c>, <c>uiDatePicker</c>, ...).
    /// </summary>
    private static readonly Regex _exampleResourceKey = new(@"^ui[A-Z]");

    /// <summary>
    /// Removes the web app's component-example regions - the lines between an
    /// <c>efn:examples:start</c> and an <c>efn:examples:end</c> marker, markers included - or, when
    /// <paramref name="keepExamples"/> is true, only the marker lines, so no marker reaches a
    /// generated project either way. Only files holding a marker are rewritten.
    /// </summary>
    /// <param name="webTargetPath">The generated web app's directory.</param>
    /// <param name="keepExamples">Whether the example code stays.</param>
    /// <exception cref="InvalidOperationException">A file holds an unbalanced or nested marker.</exception>
    internal static async Task StripExampleRegionsAsync(string webTargetPath, bool keepExamples)
    {
        var extensions = new[] { ".ts", ".tsx", ".css" };
        var skipped = new[] { "node_modules", ".next" };
        var files = Directory
            .EnumerateFiles(webTargetPath, "*.*", SearchOption.AllDirectories)
            .Where(f => extensions.Contains(Path.GetExtension(f)))
            .Where(f => !Path.GetRelativePath(webTargetPath, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(skipped.Contains));

        foreach (var file in files)
        {
            var text = await File.ReadAllTextAsync(file);
            if (!text.Contains("efn:examples:"))
                continue;

            // keep the file's own line endings: split on \n and leave any \r on its line
            var lines = text.Split('\n');
            var kept = new List<string>(lines.Length);
            var inRegion = false;
            foreach (var line in lines)
            {
                var marker = _exampleMarkerLine.Match(line.TrimEnd('\r'));
                if (marker.Success)
                {
                    var opens = marker.Groups["kind"].Value == "start";
                    if (opens == inRegion)
                        throw new InvalidOperationException($"Unbalanced efn:examples marker in '{file}'.");
                    inRegion = opens;
                    continue;
                }
                if (!inRegion || keepExamples)
                    kept.Add(line);
            }
            if (inRegion)
                throw new InvalidOperationException($"Unclosed efn:examples region in '{file}'.");

            await File.WriteAllTextAsync(file, string.Join('\n', kept));
        }
    }

    /// <summary>
    /// Removes the translation keys only the component example pages use from every shipped resource
    /// file: the <c>page.ui</c> subtree, <c>navigation.components</c>, and every <c>navigation</c> and
    /// <c>search</c> key named <c>ui&lt;Name&gt;</c>. Every culture loses the same keys, so they keep
    /// one key set.
    /// </summary>
    /// <param name="resourcesPath">The API's <c>Features/Localization/Core/Resources</c> directory.</param>
    internal static async Task RemoveExampleResourceKeysAsync(string resourcesPath)
    {
        if (!Directory.Exists(resourcesPath))
            return;

        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        foreach (var file in Directory.EnumerateFiles(resourcesPath, "*.json"))
        {
            var resources = JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject();

            (resources["page"] as JsonObject)?.Remove("ui");
            (resources["navigation"] as JsonObject)?.Remove("components");
            foreach (var section in new[] { "navigation", "search" })
            {
                if (resources[section] is not JsonObject keys)
                    continue;
                foreach (var key in keys.Select(entry => entry.Key).Where(key => _exampleResourceKey.IsMatch(key)).ToList())
                    keys.Remove(key);
            }

            await File.WriteAllTextAsync(file, resources.ToJsonString(options) + "\n");
        }
    }

    /// <summary>
    /// Creates <paramref name="targetPath"/> and writes every file of the generated project in it. When that
    /// fails, the target is deleted again and the error that stopped it is thrown.
    /// </summary>
    /// <param name="templateRepository">The root of a complete template repository; only read.</param>
    /// <param name="targetPath">The project's root, which must not exist yet.</param>
    /// <param name="options">The project's name, its template, and whether it keeps every language and the component examples.</param>
    /// <param name="ports">The host ports the project develops on.</param>
    /// <exception cref="UserFriendlyException">The target exists, and is left as it is, or the repository has no such template.</exception>
    internal static async Task CreateAsync(string templateRepository, string targetPath, CreateProjectArgument options, DevPorts ports)
    {
        RefuseExistingTarget(targetPath);
        await ClaimAndWriteAsync(templateRepository, targetPath, options, ports);
    }

    /// <summary>
    /// The rest of <see cref="CreateAsync"/> once the target was seen not to exist. Another run may have made it
    /// since, so nothing is written, and nothing deleted, before this run has claimed the target.
    /// </summary>
    internal static async Task ClaimAndWriteAsync(string templateRepository, string targetPath, CreateProjectArgument options, DevPorts ports)
    {
        var template = options.SelectedTemplate;
        var templateSourcePath = Path.Combine(templateRepository, "src", template.Name);
        if (!Directory.Exists(templateSourcePath))
            throw new UserFriendlyException($"The template repository in '{templateRepository}' does not have the template '{template.Name}': it has no folder 'src/{template.Name}'.");

        ClaimTarget(targetPath);
        try
        {
            await WriteProjectAsync(templateRepository, templateSourcePath, targetPath, options, ports);
            File.Delete(Path.Combine(targetPath, ClaimFile));
        }
        catch
        {
            // what stopped the layout is the error to report
            if (Helpers.TryDeleteDirectory(targetPath) is { } error)
                Console.WriteLine($"Warning: the unfinished project in '{targetPath}' could not be deleted: {error.Message}");
            throw;
        }
    }

    /// <summary>The file that marks a target as the one run's that is writing it. It is gone once the project is complete.</summary>
    internal const string ClaimFile = ".efn-layout";

    /// <summary>Creates the target and makes it this run's alone, so that no other run writes in it or deletes it.</summary>
    /// <param name="targetPath">The project's root.</param>
    /// <exception cref="UserFriendlyException">Another run made the target first; it is left as it is.</exception>
    private static void ClaimTarget(string targetPath)
    {
        Directory.CreateDirectory(targetPath);
        var claim = Path.Combine(targetPath, ClaimFile);
        try
        {
            File.Open(claim, FileMode.CreateNew).Dispose();
        }
        catch (IOException) when (File.Exists(claim))
        {
            throw TargetExists(targetPath);
        }

        // a run that has finished has removed its claim, but not its project
        if (Directory.EnumerateFileSystemEntries(targetPath).Any(entry => Path.GetFileName(entry) != ClaimFile))
        {
            File.Delete(claim);
            throw TargetExists(targetPath);
        }
    }

    /// <summary>Throws when something already has the name of the project's folder.</summary>
    /// <param name="targetPath">The project's root.</param>
    /// <exception cref="UserFriendlyException">The target exists.</exception>
    internal static void RefuseExistingTarget(string targetPath)
    {
        if (Path.Exists(targetPath))
            throw TargetExists(targetPath);
    }

    private static UserFriendlyException TargetExists(string targetPath) =>
        new($"'{targetPath}' already exists. Please choose a different project name or location.");

    /// <summary>
    /// Copies the template and everything shared, then rewrites the copy for the project. The order matters:
    /// the rewrites work on what the copies, the overlay and the earlier rewrites left.
    /// </summary>
    private static async Task WriteProjectAsync(string templateRepository, string templateSourcePath, string targetPath, CreateProjectArgument options, DevPorts ports)
    {
        // each template lives under src/<template>; a generated project gets the plain
        // src/backend + src/frontend/web layout whichever one it came from
        var template = options.SelectedTemplate;
        var backendProjectPath = Path.Combine(templateSourcePath, "backend");
        var webProjectPath = Path.Combine(templateSourcePath, "frontend", "web");
        var pascalCaseProjectName = options.Name.ToPascalCase();
        var kebabCaseProjectName = options.Name.ToKebabCase();
        var backendTargetPath = Path.Combine(targetPath, "src", "backend");
        var backendProjectTargetPath = Path.Combine(backendTargetPath, "Source");
        var backendTestProjectTargetPath = Path.Combine(backendTargetPath, "Tests");
        var webTargetPath = Path.Combine(targetPath, "src", "frontend", "web");

        Console.WriteLine("Copying project files...");
        CopyDirectory(backendProjectPath, backendTargetPath, true, ["Migrations"]);
        CopyFrom($"{backendProjectPath}/Source", $"{backendTargetPath}/Source", "appsettings.json", "appsettings.Development.json");
        CopyFrom($"{backendProjectPath}/Source", $"{backendTargetPath}/Source", "appsettings.json", "appsettings.Testing.json");
        CopyDirectory(webProjectPath, webTargetPath, true);
        // .env.development is git-ignored in the template, so seed it from the tracked example file
        CopyFrom(webProjectPath, webTargetPath, ".env.example", ".env.development");
        CopyFiles(templateRepository, targetPath, ".editorconfig", ".gitignore", ".gitattributes", "global.json", "package.json", "agentic.config.json",
            "docker-compose.yml", "docker-compose.prod.yml", "docker-compose.coolify.yml", ".env.docker.example", ".mcp.json", ".envrc",
            "CODING_STANDARDS.md", "skills-lock.json");
        // .env is git-ignored in the template, so it is written from the tracked example with this project's values
        // a template whose overlay replaces .env.docker.example (a single-domain deployment) is written from that one
        var overlayEnvExample = Path.Combine(templateSourcePath, ProjectTemplate.OverlayDirectory, ".env.docker.example");
        var envExample = File.Exists(overlayEnvExample) ? overlayEnvExample : Path.Combine(templateRepository, ".env.docker.example");
        await WriteDockerEnvAsync(envExample, Path.Combine(targetPath, ".env"), kebabCaseProjectName, ports);
        CopyDirectory($"{templateRepository}/docker", $"{targetPath}/docker", true);
        CopyDirectory($"{templateRepository}/.config", $"{targetPath}/.config", true);
        CopyDirectory($"{templateRepository}/.vscode", $"{targetPath}/.vscode", true);
        CopyWorkflows(templateRepository, targetPath);
        WriteEmbeddedFile(ProjectTemplate.DependabotResource, Path.Combine(targetPath, ".github", "dependabot.yml"));
        // the skills every agent reads, each agent's small settings, and the documents the skills use
        CopyAgentLayer(templateRepository, targetPath, template);
        WriteEmbeddedFile(template.AgentsResource, Path.Combine(targetPath, "AGENTS.md"));
        WriteEmbeddedFile(ProjectTemplate.ClaudeResource, Path.Combine(targetPath, "CLAUDE.md"));
        WriteEmbeddedFile(template.ReadmeResource, Path.Combine(targetPath, "README.md"));
        // the tooling ships whole
        CopyDirectory($"{templateRepository}/scripts", $"{targetPath}/scripts", true);
        // what the template does differently from the shared root files (its deployment, its
        // architecture documents, the skills that describe it) replaces them
        ApplyOverlay(templateSourcePath, targetPath);
        await WriteAppsAsync(Path.Combine(targetPath, "agentic.config.json"), template);
        // the documents, the web app's server-side API address and the launch profile name the ports this project runs on
        foreach (var file in new[]
                 {
                     Path.Combine(targetPath, "AGENTS.md"), Path.Combine(targetPath, "README.md"),
                     Path.Combine(webTargetPath, ".env.development"),
                     Path.Combine(backendTargetPath, "Source", "Properties", "launchSettings.json"),
                 }.Concat(Directory.EnumerateFiles(Path.Combine(targetPath, "docs"), "*.md", SearchOption.AllDirectories)))
            await WriteDevPortsAsync(file, ports);

        Console.WriteLine("Customizing project files...");
        var (backendProjectName, backendProjectRootNamespace) = Helpers.GetProjectInfo(backendProjectTargetPath);
        if (string.IsNullOrEmpty(backendProjectName) || string.IsNullOrEmpty(backendProjectRootNamespace))
        {
            throw new UserFriendlyException($"Failed to get root namespace from project '{backendProjectTargetPath}'. csproj file is not found.");
        }
        var (backendTestProjectName, backendTestProjectRootNamespace) = Helpers.GetProjectInfo(backendTestProjectTargetPath);
        if (string.IsNullOrEmpty(backendTestProjectName) || string.IsNullOrEmpty(backendTestProjectRootNamespace))
        {
            throw new UserFriendlyException($"Failed to get root namespace from project '{backendTestProjectTargetPath}'. csproj file is not found.");
        }
        // update connection strings, the JWT keys, the Redis key prefixes and the seeded administrators' password
        await CustomizeAppSettingsAsync(backendProjectTargetPath, kebabCaseProjectName.Replace('-', '_'), ports);
        // update Meta.cs
        await ReplaceInFile(Path.Combine(backendProjectTargetPath, "Meta.cs"), $@"InternalsVisibleTo\s*\(\s*""{Regex.Escape(backendTestProjectName)}""\s*\)", $@"InternalsVisibleTo(""{pascalCaseProjectName}.Tests"")");
        // update Program.cs
        await ReplaceInFile(Path.Combine(backendProjectTargetPath, "Program.cs"), $@"c\.Binding\.ReflectionCache\.AddFrom{Regex.Escape(backendProjectName)}", $@"c.Binding.ReflectionCache.AddFrom{pascalCaseProjectName}");
        // update project name
        RenameFile(backendProjectTargetPath, $"{backendProjectName}.csproj", $"{pascalCaseProjectName}.csproj");
        await AdjustNamespaceAsync(backendProjectTargetPath, backendProjectRootNamespace, pascalCaseProjectName);
        // update FeatureDependencyTests.cs
        await ReplaceInFile(Path.Combine(backendTestProjectTargetPath, "Architect", "FeatureDependencyTests.cs"), $@"{Regex.Escape(backendProjectRootNamespace)}", $@"{pascalCaseProjectName}");
        // update test project name
        await ReplaceInFile(Path.Combine(backendTestProjectTargetPath, $"{backendTestProjectName}.csproj"), @$"{Regex.Escape("Backend")}\.csproj", $@"{pascalCaseProjectName}.csproj");
        RenameFile(backendTestProjectTargetPath, $"{backendTestProjectName}.csproj", $"{pascalCaseProjectName}.Tests.csproj");
        await AdjustNamespaceAsync(backendTestProjectTargetPath, backendProjectRootNamespace, pascalCaseProjectName);
        await AdjustNamespaceAsync(backendTestProjectTargetPath, backendTestProjectRootNamespace, $"{pascalCaseProjectName}.Tests");
        await ReplaceDisplayNameAsync(targetPath, options.Name.ToTitleCase());
        // update package.json (pnpm-lock.yaml names no package, so it needs no rewrite)
        await JsonPropertyUpdater.UpdateJsonPropertyAsync(Path.Combine(webTargetPath, "package.json"), "name", kebabCaseProjectName);
        // the workspace scripts name the project
        await JsonPropertyUpdater.UpdateJsonPropertyAsync(Path.Combine(targetPath, "package.json"), "name", kebabCaseProjectName);
        await JsonPropertyUpdater.UpdateJsonPropertyAsync(Path.Combine(targetPath, "agentic.config.json"), "project.name", kebabCaseProjectName);
        // update README.md, then every document and skill, which reference the template's namespaces and solution file
        await ReplaceInFile(Path.Combine(targetPath, "README.md"), @"\{\{Name\}\}", pascalCaseProjectName);
        await ReplaceInFile(Path.Combine(targetPath, "README.md"), @"\{\{name\}\}", kebabCaseProjectName);
        await RewriteAgentDocsAsync(targetPath, backendProjectRootNamespace, pascalCaseProjectName);

        var resourcesPath = Path.Combine(backendProjectTargetPath, "Features", "Localization", "Core", "Resources");

        // The component example pages (ProjectTemplate.ExamplePagesPath) ship only on request; the code that exists for
        // them elsewhere - their nav and search entries, their platform route prefix - sits between
        // efn:examples markers, and their translation keys follow a naming convention.
        await StripExampleRegionsAsync(webTargetPath, options.IncludeExamples);
        if (!options.IncludeExamples)
        {
            Console.WriteLine("Removing component example pages...");
            var examplePagesPath = Path.Combine([webTargetPath, .. template.ExamplePagesPath]);
            if (Directory.Exists(examplePagesPath))
                Directory.Delete(examplePagesPath, true);
            await RemoveExampleResourceKeysAsync(resourcesPath);
        }

        if (!options.MultiLanguage)
        {
            Console.WriteLine("Cleaning up localization files...");
            await KeepOnlyEnglishAsync(targetPath, resourcesPath);
        }

        Console.WriteLine("Creating solution file...");
        await WriteSolutionAsync(targetPath, pascalCaseProjectName);
    }

    /// <summary>Matches the locales the web app routes, in <c>i18n/config.ts</c>.</summary>
    private static readonly Regex _webLocales = new(@"locales: \[[^\]]+\]");

    /// <summary>
    /// Makes the project single-language: deletes every shipped resource file but English, whatever the others are,
    /// and has the web app route English alone. The API's resource files decide which languages exist, so the
    /// two must name the same ones.
    /// </summary>
    /// <param name="targetPath">The generated project's root.</param>
    /// <param name="resourcesPath">The API's <c>Features/Localization/Core/Resources</c> directory.</param>
    /// <exception cref="UserFriendlyException">The web app's list of locales cannot be found.</exception>
    private static async Task KeepOnlyEnglishAsync(string targetPath, string resourcesPath)
    {
        foreach (var file in Directory.EnumerateFiles(resourcesPath, "*.json").Where(file => Path.GetFileName(file) != "en.json").ToList())
            File.Delete(file);

        const string config = "src/frontend/web/i18n/config.ts";
        var configPath = Path.Combine(targetPath, config);
        var content = File.Exists(configPath) ? await File.ReadAllTextAsync(configPath) : "";
        if (!_webLocales.IsMatch(content))
            throw new UserFriendlyException($"The list of locales, 'locales: [...]', was not found in '{config}', so the project cannot be made single-language.");
        await File.WriteAllTextAsync(configPath, _webLocales.Replace(content, "locales: ['en']"));
    }

    /// <summary>
    /// Writes the project's <c>.slnx</c>: every project under <c>src/backend</c>, each in the solution folder of
    /// its directory, as <c>dotnet sln add</c> files it.
    /// </summary>
    /// <param name="targetPath">The generated project's root.</param>
    /// <param name="solutionName">The solution file's name, without its extension.</param>
    private static async Task WriteSolutionAsync(string targetPath, string solutionName)
    {
        var projects = Directory.EnumerateFiles(Path.Combine(targetPath, "src", "backend"), "*.csproj", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(targetPath, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToLookup(FolderOf);
        // every folder above a project is listed, whether or not it holds one itself
        var folders = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var project in projects)
            for (var folder = project.Key; folder != ""; folder = FolderOf(folder))
                folders.Add(folder);

        var lines = new List<string> { "<Solution>" };
        foreach (var folder in folders)
        {
            if (!projects.Contains(folder))
            {
                lines.Add($"  <Folder Name=\"/{folder}/\" />");
                continue;
            }
            lines.Add($"  <Folder Name=\"/{folder}/\">");
            lines.AddRange(projects[folder].Select(project => $"    <Project Path=\"{project}\" />"));
            lines.Add("  </Folder>");
        }
        lines.Add("</Solution>");
        await File.WriteAllTextAsync(Path.Combine(targetPath, $"{solutionName}.slnx"), string.Join('\n', lines) + "\n");

        static string FolderOf(string path) => path[..Math.Max(path.LastIndexOf('/'), 0)];
    }

    /// <summary>
    /// Recursively copies a directory from source to target, optionally ignoring certain subdirectory names.
    /// A linked directory is skipped: <c>.claude/skills</c> is one, and each machine makes its own.
    /// </summary>
    private static void CopyDirectory(string sourceDir, string targetDir, bool recursive, string[]? ignoreDirectories = null, bool overwrite = false)
    {
        var dir = new DirectoryInfo(sourceDir);
        var dirs = dir.GetDirectories()
            .Where(d => d.LinkTarget is null && (ignoreDirectories is null || !ignoreDirectories.Contains(d.Name)))
            .ToArray();

        Directory.CreateDirectory(targetDir);

        // A .gitkeep only holds an empty directory open in the template's history; a new project never gets one.
        foreach (var file in dir.GetFiles().Where(f => f.Name != ".gitkeep"))
        {
            var targetFilePath = Path.Combine(targetDir, file.Name);
            file.CopyTo(targetFilePath, overwrite);
        }

        if (recursive)
        {
            foreach (var subDir in dirs)
            {
                var newTargetDir = Path.Combine(targetDir, subDir.Name);
                CopyDirectory(subDir.FullName, newTargetDir, true, ignoreDirectories, overwrite);
            }
        }
    }

    /// <summary>
    /// The folders the coding agents read: the skills in <c>.agents</c>, one copy for every agent, and
    /// the settings of Claude Code, Codex and OpenCode.
    /// </summary>
    private static readonly string[] _agentLayerDirectories = [".agents", ".claude", ".codex", ".opencode"];

    /// <summary>
    /// The skills a generated project does not get: <c>new-project</c> and <c>template-maintenance</c>
    /// describe working on the template repository itself, and the template's excluded skills describe
    /// something it does not have (tenancy, plans).
    /// </summary>
    private static string[] AgentLayerExclusions(ProjectTemplate template) =>
        ["new-project", "template-maintenance", .. template.ExcludedSkills];

    /// <summary>
    /// Copies what the coding agents read: <see cref="_agentLayerDirectories"/> without
    /// <see cref="AgentLayerExclusions"/>, OpenCode's <c>opencode.json</c>, and <c>docs/agents</c>,
    /// where the workflow skills find the issue tracker, the triage labels and the domain documents.
    /// </summary>
    /// <param name="templateRepository">The template repository's root.</param>
    /// <param name="targetPath">The generated project's root.</param>
    /// <param name="template">The template the project is generated from.</param>
    private static void CopyAgentLayer(string templateRepository, string targetPath, ProjectTemplate template)
    {
        var excluded = AgentLayerExclusions(template);
        foreach (var dir in _agentLayerDirectories)
            CopyDirectory(Path.Combine(templateRepository, dir), Path.Combine(targetPath, dir), true, excluded);
        CopyFiles(templateRepository, targetPath, "opencode.json");
        CopyDirectory(Path.Combine(templateRepository, "docs", "agents"), Path.Combine(targetPath, "docs", "agents"), true);
    }

    /// <summary>
    /// Rewrites the template's root namespace (<c>Backend.</c>, project file names included) and
    /// solution file name (<c>EasyForNet.slnx</c>) to the project's in the markdown an agent reads:
    /// <c>AGENTS.md</c>, <c>CODING_STANDARDS.md</c>, <c>docs</c> and the skills.
    /// </summary>
    /// <param name="targetPath">The generated project's root.</param>
    /// <param name="oldRootNamespace">The template's root namespace.</param>
    /// <param name="pascalCaseProjectName">The project's name, its new root namespace.</param>
    private static async Task RewriteAgentDocsAsync(string targetPath, string oldRootNamespace, string pascalCaseProjectName)
    {
        var files = new[] { "AGENTS.md", "CODING_STANDARDS.md" }.Select(f => Path.Combine(targetPath, f))
            .Concat(new[] { "docs", ".agents" }.Select(d => Path.Combine(targetPath, d)).Where(Directory.Exists)
                .SelectMany(d => Directory.EnumerateFiles(d, "*.md", SearchOption.AllDirectories)))
            .Where(File.Exists)
            .ToList();
        foreach (var file in files)
        {
            await ReplaceInFile(file, $@"\b{Regex.Escape(oldRootNamespace)}\.(?=\w)", $"{pascalCaseProjectName}.");
            await ReplaceInFile(file, @"EasyForNet\.slnx", $"{pascalCaseProjectName}.slnx");
        }
    }

    /// <summary>
    /// Copies the template's <c>overlay</c> directory, when it has one, over the generated project's
    /// root: each file in it replaces the shared file at the same relative path, or is added.
    /// </summary>
    /// <param name="templateSourcePath">The template's directory, <c>src/&lt;template&gt;</c> in the template repository.</param>
    /// <param name="targetPath">The generated project's root.</param>
    internal static void ApplyOverlay(string templateSourcePath, string targetPath)
    {
        var overlay = Path.Combine(templateSourcePath, ProjectTemplate.OverlayDirectory);
        if (Directory.Exists(overlay))
            CopyDirectory(overlay, targetPath, true, overwrite: true);
    }

    /// <summary>
    /// Rewrites <c>apps</c> in the generated project's <c>agentic.config.json</c> to the one application
    /// it has, at the generated layout. The template repository lists one entry per template, under
    /// <c>src/&lt;template&gt;</c>; the stack scripts read their paths from this list. The advisories the
    /// template repository accepts for its own dependency audit (<c>audit.accepted</c>) are emptied: a
    /// project accepts its own.
    /// </summary>
    /// <param name="configPath">The generated project's <c>agentic.config.json</c>.</param>
    /// <param name="template">The template the project was generated from.</param>
    internal static async Task WriteAppsAsync(string configPath, ProjectTemplate template)
    {
        if (!File.Exists(configPath))
            return;
        var text = await File.ReadAllTextAsync(configPath);
        var json = JsonNode.Parse(text)!.AsObject();
        var hosts = new JsonArray();
        foreach (var host in template.DevHosts)
            hosts.Add(host);
        json["apps"] = new JsonArray(new JsonObject
        {
            ["name"] = "app",
            ["backend"] = "src/backend",
            ["web"] = "src/frontend/web",
            ["devHosts"] = hosts,
        });
        if (json["audit"] is JsonObject audit)
            audit["accepted"] = new JsonArray();
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            NewLine = "\n",
        };
        await File.WriteAllTextAsync(configPath, json.ToJsonString(options) + "\n");
    }

    /// <summary>
    /// Renames a file within the specified directory.
    /// </summary>
    private static void RenameFile(string directory, string oldName, string newName)
    {
        var filePath = Path.Combine(directory, oldName);
        var newFilePath = Path.Combine(directory, newName);
        if (filePath != newFilePath)
            File.Move(filePath, newFilePath);
    }

    /// <summary>
    /// Replaces the template's display name, Easy For Net, with the project's wherever a person can read
    /// it: the web app, with the English defaults its translator calls carry; the API's shipped locale
    /// resources, whose brand name <c>GET /localization/resources</c> serves; its C# defaults, such as the
    /// user-facing template's site name and title template, with the tests that expect them; and
    /// <c>docs</c>, whose translator example carries the brand name's default.
    /// </summary>
    /// <param name="targetPath">The generated project.</param>
    /// <param name="displayName">The project's name in title case.</param>
    private static async Task ReplaceDisplayNameAsync(string targetPath, string displayName)
    {
        const string templateName = @"Easy\s+For\s+Net";
        var backendTargetPath = Path.Combine(targetPath, "src", "backend");
        await ReplaceInFiles(Path.Combine(targetPath, "docs"), templateName, displayName, ".md");
        await ReplaceInFiles(Path.Combine(targetPath, "src", "frontend", "web"), templateName, displayName, ".json", ".ts", ".tsx");
        await ReplaceInFiles(Path.Combine(backendTargetPath, "Source", "Features", "Localization", "Core", "Resources"), templateName, displayName, ".json");
        await ReplaceInFiles(backendTargetPath, templateName, displayName, ".cs");
    }

    /// <summary>
    /// Replaces text matching a regular expression in a file with the specified replacement.
    /// </summary>
    private static async Task ReplaceInFile(string filePath, string regularExpression, string replacement)
    {
        var text = await File.ReadAllTextAsync(filePath);
        if (Regex.IsMatch(text, regularExpression))
        {
            text = Regex.Replace(text, regularExpression, replacement);
            await File.WriteAllTextAsync(filePath, text);
        }
    }

    /// <summary>
    /// Replaces text matching a regular expression in all files with the given extensions within a directory.
    /// </summary>
    private static async Task ReplaceInFiles(string directory, string regularExpression, string replacement, params string[] extensions)
    {
        foreach (var file in Directory
            .EnumerateFiles(directory, $"*.*", SearchOption.AllDirectories)
            .Where(f => extensions.Contains(Path.GetExtension(f))))
        {
            await ReplaceInFile(file, regularExpression, replacement);
        }

    }

    /// <summary>
    /// Adjusts all C# namespaces in a directory from an old root namespace to a new one using Roslyn syntax rewriting.
    /// </summary>
    private static async Task AdjustNamespaceAsync(string directory, string oldRoot, string newRoot)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
        {
            var text = await File.ReadAllTextAsync(file);

            var tree = CSharpSyntaxTree.ParseText(text);
            var root = await tree.GetRootAsync();

            var rewriter = new NamespaceRewriter(oldRoot, newRoot);
            var newRootNode = rewriter.Visit(root);

            // Create a workspace to format the document
            using var workspace = new AdhocWorkspace();
            var formattedNode = Formatter.Format(newRootNode, workspace);

            await File.WriteAllTextAsync(file, formattedNode.ToFullString());
        }
    }

    /// <summary>
    /// Copies specific files by name from a source directory to a target directory.
    /// </summary>
    private static void CopyFiles(string sourceDirectory, string targetDirectory, params string[] fileNames)
    {
        foreach (var fileName in fileNames)
        {
            var sourceFilePath = Path.Combine(sourceDirectory, fileName);
            var targetFilePath = Path.Combine(targetDirectory, fileName);

            if (File.Exists(sourceFilePath))
            {
                File.Copy(sourceFilePath, targetFilePath, overwrite: true);
            }
            else
            {
                throw new Exception($"File '{fileName}' does not exist in the source directory '{sourceDirectory}'.");
            }
        }
    }

    /// <summary>
    /// Writes a file that is embedded in the tool assembly to the specified target path.
    /// </summary>
    /// <param name="resourceFileName">The name of the embedded file, as declared by its logical name.</param>
    /// <param name="targetFilePath">The full path of the file to create.</param>
    private static void WriteEmbeddedFile(string resourceFileName, string targetFilePath)
    {
        var assembly = typeof(ProjectLayout).Assembly;
        var resourceName = $"{assembly.GetName().Name}.{resourceFileName}";

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new Exception($"Embedded file '{resourceName}' was not found in the tool package.");
        using var fileStream = File.Create(targetFilePath);
        stream.CopyTo(fileStream);
    }

    /// <summary>
    /// Copies the GitHub Actions workflows a project runs, which read their paths from
    /// <c>agentic.config.json</c> and so suit any layout. They are named one by one: a workflow about the
    /// template repository itself (<c>template.yml</c>, which generates projects, and <c>publish.yml</c>,
    /// which publishes this tool) stays behind, as does the rest of <c>.github</c>; a project's <c>dependabot.yml</c> is <see cref="ProjectTemplate.DependabotResource"/>.
    /// </summary>
    private static void CopyWorkflows(string templateRepository, string targetPath)
    {
        var workflows = Path.Combine(targetPath, ".github", "workflows");
        Directory.CreateDirectory(workflows);
        CopyFiles(Path.Combine(templateRepository, ".github", "workflows"), workflows, "audit.yml", "ci.yml");
    }

    /// <summary>
    /// Copies a single file from a source directory to a target directory with a different name.
    /// </summary>
    private static void CopyFrom(string sourceDirectory, string targetDirectory, string from, string to)
    {
        var sourceFilePath = Path.Combine(sourceDirectory, from);
        var targetFilePath = Path.Combine(targetDirectory, to);

        if (File.Exists(sourceFilePath))
        {
            File.Copy(sourceFilePath, targetFilePath, overwrite: true);
        }
        else
        {
            throw new Exception($"File '{from}' does not exist in the source directory '{sourceDirectory}'.");
        }
    }
}
