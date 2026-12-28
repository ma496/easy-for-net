using System.Diagnostics;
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
/// Generates a complete EasyForNet project by cloning the template repository,
/// copying files, and customizing namespaces, settings, and project names.
/// </summary>
public class CreateProjectGenerator : CodeGeneratorBase<CreateProjectArgument>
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
    internal static async Task WriteDevPortsAsync(string filePath, DevPorts ports)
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
    /// Matches a line that opens or closes a harness region in an embedded document: an HTML comment
    /// <c>&lt;!-- efn:harness:&lt;name&gt;:start --&gt;</c> or <c>...:end --&gt;</c>, alone on its line.
    /// </summary>
    private static readonly Regex _harnessMarkerLine = new(
        @"^[ \t]*<!--[ \t]*efn:harness:(?<name>[a-z]+):(?<kind>start|end)[ \t]*-->[ \t]*$");

    /// <summary>
    /// The harness region names and whether a selection keeps each: <c>codex</c> and <c>opencode</c>
    /// with that harness, <c>any</c> with either, <c>none</c> (a Claude-only alternative) with neither.
    /// </summary>
    private static readonly Dictionary<string, Func<HarnessSelection, bool>> _harnessRegions = new()
    {
        [HarnessSelection.CodexName] = h => h.Codex,
        [HarnessSelection.OpenCodeName] = h => h.OpenCode,
        ["any"] = h => h.Codex || h.OpenCode,
        ["none"] = h => !h.Codex && !h.OpenCode,
    };

    /// <summary>
    /// Removes the harness regions <paramref name="harnesses"/> does not keep from a document - the
    /// lines between an <c>efn:harness:&lt;name&gt;:start</c> and its <c>:end</c> marker, markers
    /// included - and only the marker lines of the regions it keeps, so no marker reaches a generated
    /// project. Regions do not nest.
    /// </summary>
    /// <param name="text">The document.</param>
    /// <param name="harnesses">The harnesses the project is generated for.</param>
    /// <param name="source">The document's name, for the error message.</param>
    /// <returns>The document for that selection.</returns>
    /// <exception cref="InvalidOperationException">A marker is malformed, names an unknown region, is unbalanced or nested.</exception>
    internal static string ApplyHarnessRegions(string text, HarnessSelection harnesses, string source)
    {
        if (!text.Contains("efn:harness"))
            return text;

        // keep the document's own line endings: split on \n and leave any \r on its line
        var lines = text.Split('\n');
        var kept = new List<string>(lines.Length);
        string? open = null;
        var keep = true;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var marker = _harnessMarkerLine.Match(line.TrimEnd('\r'));
            if (!marker.Success)
            {
                if (line.Contains("efn:harness"))
                    throw new InvalidOperationException($"Malformed efn:harness marker in '{source}' at line {i + 1}: it must be '<!-- efn:harness:<name>:start -->' or ':end -->' alone on its line.");
                if (keep)
                    kept.Add(line);
                continue;
            }

            var name = marker.Groups["name"].Value;
            if (!_harnessRegions.TryGetValue(name, out var isKept))
                throw new InvalidOperationException($"Unknown efn:harness region '{name}' in '{source}' at line {i + 1}; known: {string.Join(", ", _harnessRegions.Keys)}.");
            if (marker.Groups["kind"].Value == "start")
            {
                if (open is not null)
                    throw new InvalidOperationException($"efn:harness:{name}:start in '{source}' at line {i + 1} opens inside the {open} region; regions do not nest.");
                open = name;
                keep = isKept(harnesses);
            }
            else
            {
                if (open != name)
                    throw new InvalidOperationException($"Unbalanced efn:harness:{name}:end in '{source}' at line {i + 1}: {(open is null ? "no region is open" : $"the open region is {open}")}.");
                open = null;
                keep = true;
            }
        }
        if (open is not null)
            throw new InvalidOperationException($"Unclosed efn:harness:{open} region in '{source}'.");

        return string.Join('\n', kept);
    }

    /// <summary>
    /// Reads an embedded document and keeps the harness regions <paramref name="harnesses"/> asks for
    /// (see <see cref="ApplyHarnessRegions"/>).
    /// </summary>
    /// <param name="resourceFileName">The name of the embedded file, as declared by its logical name.</param>
    /// <param name="harnesses">The harnesses the project is generated for.</param>
    /// <returns>The document as the generated project gets it.</returns>
    internal static string RenderEmbeddedDocument(string resourceFileName, HarnessSelection harnesses)
    {
        var assembly = typeof(CreateProjectGenerator).Assembly;
        var resourceName = $"{assembly.GetName().Name}.{resourceFileName}";

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new Exception($"Embedded file '{resourceName}' was not found in the tool package.");
        using var reader = new StreamReader(stream);
        return ApplyHarnessRegions(reader.ReadToEnd(), harnesses, resourceFileName);
    }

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
    /// The folder the template repository is cached in, one subfolder per tool version. The user's data folder
    /// is created when it is missing (a fresh Linux account or a container): without that option .NET answers
    /// an empty path for it, which would put the cache in whatever folder the tool runs in.
    /// </summary>
    internal static string TemplateCacheDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "EasyForNet",
        "Templates");

    /// <summary>
    /// Generates a new project from the template repository with the specified name and options.
    /// </summary>
    /// <param name="argument">The create-project argument containing name, output path, and the multi-language and examples flags.</param>
    public override async Task Generate(CreateProjectArgument argument)
    {
        var version = Helpers.GetVersion();
        var templateBaseDir = TemplateCacheDirectory();
        var versionedTemplateDir = Path.Combine(templateBaseDir, version);
        var gitUrl = "https://github.com/ma496/EasyForNet.git";
        var createdTemplateCache = false;

        try
        {
            if (!Directory.Exists(versionedTemplateDir))
            {
                createdTemplateCache = true;
                Console.WriteLine("Creating template directory...");
                Directory.CreateDirectory(versionedTemplateDir);

                Console.WriteLine("Cloning template repository...");
                try
                {
                    await ExecuteCommand("git", $"clone {gitUrl} \"{versionedTemplateDir}\"");
                }
                catch (Exception ex)
                {
                    throw new Exception($"Failed to clone template repository. Please ensure Git is installed and accessible. Error: {ex.Message}", ex);
                }

                Console.WriteLine($"Checking out version {version}...");
                try
                {
                    await ExecuteCommand("git", $"-C \"{versionedTemplateDir}\" checkout tags/v{version}");
                }
                catch (Exception ex)
                {
                    throw new Exception($"Failed to checkout version {version}. The version might not exist. Error: {ex.Message}", ex);
                }
            }

            Console.WriteLine("Copying template files...");
            // each template lives under src/<template>; a generated project gets the plain
            // src/backend + src/frontend/web layout whichever one it came from
            var template = argument.SelectedTemplate;
            Console.WriteLine($"Template: {template.Name}");
            var templateSourcePath = Path.Combine(versionedTemplateDir, "src", template.Name);
            if (!Directory.Exists(templateSourcePath))
                throw new UserFriendlyException($"The template '{template.Name}' is not in version {version} of the template repository.");
            var backendProjectPath = Path.Combine(templateSourcePath, "backend");
            var webProjectPath = Path.Combine(templateSourcePath, "frontend", "web");
            var pascalCaseProjectName = argument.Name.ToPascalCase();
            var kebabCaseProjectName = argument.Name.ToKebabCase();
            var targetPath = Path.Combine(Directory.GetCurrentDirectory(), argument.Output ?? string.Empty, kebabCaseProjectName);
            var srcTargetPath = Path.Combine(targetPath, "src");
            var backendTargetPath = Path.Combine(srcTargetPath, "backend");
            var backendProjectTargetPath = Path.Combine(backendTargetPath, "Source");
            var backendTestProjectTargetPath = Path.Combine(backendTargetPath, "Tests");
            var webTargetPath = Path.Combine(srcTargetPath, "frontend", "web");

            if (Directory.Exists(targetPath))
            {
                throw new UserFriendlyException($"Directory '{targetPath}' already exists. Please choose a different project name or location.");
            }

            Directory.CreateDirectory(targetPath);
            if (!Directory.Exists(backendTargetPath))
                Directory.CreateDirectory(backendTargetPath);
            if (!Directory.Exists(webTargetPath))
                Directory.CreateDirectory(webTargetPath);

            Console.WriteLine("Copying project files...");
            CopyDirectory(backendProjectPath, backendTargetPath, true, ["Migrations"]);
            CopyFrom($"{backendProjectPath}/Source", $"{backendTargetPath}/Source", "appsettings.json", "appsettings.Development.json");
            CopyFrom($"{backendProjectPath}/Source", $"{backendTargetPath}/Source", "appsettings.json", "appsettings.Testing.json");
            CopyDirectory(webProjectPath, webTargetPath, true);
            // .env.development is git-ignored in the template, so seed it from the tracked example file
            CopyFrom(webProjectPath, webTargetPath, ".env.example", ".env.development");
            CopyFiles(versionedTemplateDir, targetPath, ".editorconfig", ".gitignore", ".gitattributes", "global.json", "package.json", "agentic.config.json",
                "docker-compose.yml", "docker-compose.prod.yml", "docker-compose.coolify.yml", ".env.docker.example", ".mcp.json", ".envrc");
            // a PostgreSQL or Redis already running on this machine keeps its port; the project's containers take the next free one
            var devPorts = DevPorts.Find(DevPorts.IsFree);
            // .env is git-ignored in the template, so it is written from the tracked example with this project's values
            // a template whose overlay replaces .env.docker.example (a single-domain deployment) is written from that one
            var overlayEnvExample = Path.Combine(templateSourcePath, ProjectTemplate.OverlayDirectory, ".env.docker.example");
            var envExample = File.Exists(overlayEnvExample) ? overlayEnvExample : Path.Combine(versionedTemplateDir, ".env.docker.example");
            await WriteDockerEnvAsync(envExample, Path.Combine(targetPath, ".env"), kebabCaseProjectName, devPorts);
            CopyDirectory($"{versionedTemplateDir}/docker", $"{targetPath}/docker", true);
            CopyDirectory($"{versionedTemplateDir}/.config", $"{targetPath}/.config", true);
            CopyDirectory($"{versionedTemplateDir}/.vscode", $"{targetPath}/.vscode", true);
            CopyWorkflows(versionedTemplateDir, targetPath);
            WriteEmbeddedFile(ProjectTemplate.DependabotResource, Path.Combine(targetPath, ".github", "dependabot.yml"));
            // the agentic layer for Claude Code (.claude) and the Codex and OpenCode copies of the harnesses asked for
            var harnesses = argument.SelectedHarnesses;
            Console.WriteLine($"Agent harnesses: {harnesses}");
            CopyAgentLayer(versionedTemplateDir, targetPath, template, harnesses);
            // AGENTS.md and README.md keep the Codex and OpenCode passages of the harnesses asked for only
            await File.WriteAllTextAsync(Path.Combine(targetPath, "AGENTS.md"), RenderEmbeddedDocument(template.AgentsResource, harnesses));
            WriteEmbeddedFile(ProjectTemplate.ClaudeResource, Path.Combine(targetPath, "CLAUDE.md"));
            await File.WriteAllTextAsync(Path.Combine(targetPath, "README.md"), RenderEmbeddedDocument(template.ReadmeResource, harnesses));
            // the documents, the web app's server-side API address and the launch profile name the ports this project runs on
            foreach (var file in new[]
                     {
                         Path.Combine(targetPath, "AGENTS.md"), Path.Combine(targetPath, "CLAUDE.md"), Path.Combine(targetPath, "README.md"),
                         Path.Combine(webTargetPath, ".env.development"),
                         Path.Combine(backendTargetPath, "Source", "Properties", "launchSettings.json"),
                     })
                await WriteDevPortsAsync(file, devPorts);
            // the tooling ships whole, and specs/ ships with its guides only, so a new project
            // starts with no specs, build records or lessons
            CopyDirectory($"{versionedTemplateDir}/scripts", $"{targetPath}/scripts", true);
            CopySpecsSkeleton(versionedTemplateDir, targetPath);
            // what the template does differently from the shared root files (its deployment, the
            // skills that describe it) replaces them, before the markdown under .claude is rewritten
            ApplyOverlay(templateSourcePath, targetPath, harnesses);
            await WriteAppsAsync(Path.Combine(targetPath, "agentic.config.json"), template);
            await WriteHarnessesAsync(Path.Combine(targetPath, "agentic.config.json"), harnesses);
            await PruneSyncManifestAsync(targetPath, AgentLayerExclusions(template), harnesses);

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
            await CustomizeAppSettingsAsync(backendProjectTargetPath, kebabCaseProjectName.Replace('-', '_'), devPorts);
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
            await ReplaceDisplayNameAsync(targetPath, argument.Name.ToTitleCase());
            // update package.json (pnpm-lock.yaml names no package, so it needs no rewrite)
            await JsonPropertyUpdater.UpdateJsonPropertyAsync(Path.Combine(webTargetPath, "package.json"), "name", kebabCaseProjectName);
            // the workspace scripts name the project in the session banner and the status line
            await JsonPropertyUpdater.UpdateJsonPropertyAsync(Path.Combine(targetPath, "package.json"), "name", kebabCaseProjectName);
            await JsonPropertyUpdater.UpdateJsonPropertyAsync(Path.Combine(targetPath, "agentic.config.json"), "project.name", kebabCaseProjectName);
            // update AGENTS.md, CLAUDE.md and README.md
            await ReplaceInFile(Path.Combine(targetPath, "AGENTS.md"), @"EasyForNet\.slnx", $@"{pascalCaseProjectName}.slnx");
            await ReplaceInFile(Path.Combine(targetPath, "CLAUDE.md"), @"EasyForNet\.slnx", $@"{pascalCaseProjectName}.slnx");
            await ReplaceInFile(Path.Combine(targetPath, "README.md"), @"\{\{Name\}\}", pascalCaseProjectName);
            await ReplaceInFile(Path.Combine(targetPath, "README.md"), @"\{\{name\}\}", kebabCaseProjectName);
            // update the skill guides and their copies, which reference the template's namespaces and solution file
            await RewriteAgentDocsAsync(targetPath, backendProjectRootNamespace, pascalCaseProjectName);

            // The component example pages (ProjectTemplate.ExamplePagesPath) ship only on request; the code that exists for
            // them elsewhere - their nav and search entries, their platform route prefix - sits between
            // efn:examples markers, and their translation keys follow a naming convention.
            await StripExampleRegionsAsync(webTargetPath, argument.IncludeExamples);
            if (!argument.IncludeExamples)
            {
                Console.WriteLine("Removing component example pages...");
                var examplePagesPath = Path.Combine([webTargetPath, .. template.ExamplePagesPath]);
                if (Directory.Exists(examplePagesPath))
                    Directory.Delete(examplePagesPath, true);
                await RemoveExampleResourceKeysAsync(Path.Combine(backendProjectTargetPath, "Features", "Localization", "Core", "Resources"));
            }

            // Cleanup localization files when multiLanguage is false: the API's shipped resource files
            // decide which cultures exist, and the web's routing locale set must name the same ones.
            if (!argument.MultiLanguage)
            {
                Console.WriteLine("Cleaning up localization files...");

                // 1. Delete non-English shipped locale resources, so the single-language project embeds
                // only what it routes for.
                var localesPath = Path.Combine(backendProjectTargetPath, "Features", "Localization", "Core", "Resources");
                foreach (var locale in new[] { "ur", "zh", "ar", "hi", "es", "fr", "ru" })
                {
                    var filePath = Path.Combine(localesPath, $"{locale}.json");
                    if (File.Exists(filePath))
                        File.Delete(filePath);
                }

                // 2. Update config.ts - set locales to only ['en']
                var configTsPath = Path.Combine(webTargetPath, "i18n", "config.ts");
                if (File.Exists(configTsPath))
                {
                    var content = await File.ReadAllTextAsync(configTsPath);
                    content = Regex.Replace(content, @"locales: \[[^\]]+\]", "locales: ['en']");
                    await File.WriteAllTextAsync(configTsPath, content);
                }
            }

            // create solution file
            Console.WriteLine("Creating solution file...");
            var solutionPath = Path.Combine(targetPath, $"{pascalCaseProjectName}.slnx");
            await ExecuteCommand("dotnet", $"new sln -n {pascalCaseProjectName} -o \"{Path.GetDirectoryName(solutionPath)}\" -f slnx");

            // Add projects to solution, each one alone: the SDK otherwise also adds the projects a test
            // project references (--include-references defaults to true), under another solution
            // folder, and then refuses the API project it already holds
            var projectFiles = Directory.GetFiles(backendTargetPath, "*.csproj", SearchOption.AllDirectories);
            foreach (var projectFile in projectFiles)
            {
                Console.WriteLine($"Adding project: {Path.GetFileName(projectFile)}");
                await ExecuteCommand("dotnet", $"sln \"{solutionPath}\" add --include-references false \"{projectFile}\"");
            }

            // the spec commands read diffs and commit task by task, so the project starts as a repository with one commit
            await InitializeGitRepositoryAsync(targetPath);

            Console.WriteLine("Project creation completed successfully!");
            Console.WriteLine();
            Console.WriteLine($"  Seeded accounts: {template.SeededAccounts}, password {LocalAdminPassword} in development");
            Console.WriteLine("  (production seeds them with the random SEED_ADMIN_PASSWORD in .env)");
            Console.WriteLine($"  Development PostgreSQL on localhost:{devPorts.Postgres}, Redis on localhost:{devPorts.Redis}");
            Console.WriteLine($"  Development web app on :{devPorts.Proxy} (next dev on :{devPorts.Web}), API on :{devPorts.Api}");
            if (devPorts != DevPorts.Default)
                Console.WriteLine("  (a default port was already in use; the DEV_*_PORT values in .env name the ports picked, and the settings match them)");
            Console.WriteLine();
            Console.WriteLine("  Next steps:");
            Console.WriteLine($"    cd {kebabCaseProjectName}");
            Console.WriteLine("    dotnet tool restore");
            Console.WriteLine($"    dotnet build {pascalCaseProjectName}.slnx");
            Console.WriteLine("    dotnet ef migrations add Initial --project src/backend/Source");
            Console.WriteLine("    git add src/backend/Source/Migrations && git commit -m \"Add the initial migration\"");
            Console.WriteLine($"    pnpm dev        # PostgreSQL + Redis (Docker), the API on :{devPorts.Api} and the web app on :{devPorts.Proxy}; Ctrl+C stops both");
            Console.WriteLine($"    then open {string.Join(" or ", template.DevHosts.Select(h => $"http://{h}:{devPorts.Proxy}"))}");
            Console.WriteLine();
            Console.WriteLine("  README.md has the rest.");
        }
        catch (UserFriendlyException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (createdTemplateCache && Directory.Exists(versionedTemplateDir))
            {
                try
                {
                    Directory.Delete(versionedTemplateDir, true);
                }
                catch
                {
                    // Ignore cleanup errors
                }
            }
            throw new Exception($"Failed to generate project: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Executes an external command and waits for completion, throwing on failure or timeout.
    /// </summary>
    /// <param name="command">The command name (e.g., "git", "dotnet").</param>
    /// <param name="arguments">The command arguments.</param>
    private static async Task ExecuteCommand(string command, string arguments)
    {
        try
        {
            var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = command,
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            if (command == "git" && !IsGitInstalled())
            {
                throw new Exception("Git is not installed or not accessible in the system PATH.");
            }

            process.Start();

            // Both pipes are drained at once, and the timeout covers the reading too: read one to its end
            // before the other and a command that fills the second (git add's per-file line-ending
            // warnings on stderr) blocks writing it, never closes the first, and waits for ever.
            var timeoutTask = Task.Delay(TimeSpan.FromMinutes(5));
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            var processTask = Task.WhenAll(process.WaitForExitAsync(), outputTask, errorTask);

            var completedTask = await Task.WhenAny(processTask, timeoutTask);
            if (completedTask == timeoutTask)
            {
                process.Kill(entireProcessTree: true);
                throw new Exception($"Command timed out after 5 minutes: {command} {arguments}");
            }

            var output = await outputTask;
            var error = await errorTask;

            if (process.ExitCode != 0)
                throw new Exception($"Command failed with exit code {process.ExitCode}:\nCommand: {command} {arguments}\nError: {error}\nOutput: {output}");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new Exception($"Failed to execute command: {command} {arguments}\nError: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Makes the generated project a git repository holding everything generated in one commit. The
    /// project is complete either way, so a failure here is reported and generation carries on: with
    /// no git, nothing is done; when the commit is refused (no <c>user.name</c> configured, say), the
    /// repository is left initialized with the command to finish it.
    /// </summary>
    /// <param name="targetPath">The generated project's root directory.</param>
    private static async Task InitializeGitRepositoryAsync(string targetPath)
    {
        if (!IsGitInstalled())
        {
            Console.WriteLine("Git was not found, so no repository was created. Run `git init` in the project before running the spec commands.");
            return;
        }

        Console.WriteLine("Creating git repository...");
        try
        {
            await ExecuteCommand("git", $"-C \"{targetPath}\" init");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Warning: could not create a git repository: {ex.Message}");
            return;
        }

        try
        {
            // The first branch is main whatever init.defaultBranch says: the tooling finds the
            // base branch by name until a remote exists, and a team workflow refuses to build on it.
            // symbolic-ref rather than `init -b`, which git before 2.28 does not know.
            await ExecuteCommand("git", $"-C \"{targetPath}\" symbolic-ref HEAD refs/heads/main");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Warning: the first branch could not be named main, so it keeps git's default name: {ex.Message}");
        }

        try
        {
            await ExecuteCommand("git", $"-C \"{targetPath}\" add .");
            await ExecuteCommand("git", $"-C \"{targetPath}\" commit -m \"Initial project\"");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Warning: the repository was created but the initial commit failed: {ex.Message}");
            Console.WriteLine("Finish it with: git add . && git commit -m \"Initial project\"");
        }
    }

    /// <summary>
    /// Checks whether Git is installed and accessible in the system PATH.
    /// </summary>
    private static bool IsGitInstalled()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "git",
                Arguments = "--version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            return process?.WaitForExit(5000) == true && process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Recursively copies a directory from source to target, optionally ignoring certain subdirectory names.
    /// </summary>
    private static void CopyDirectory(string sourceDir, string targetDir, bool recursive, string[]? ignoreDirectories = null, bool overwrite = false)
    {
        var dir = new DirectoryInfo(sourceDir);
        var dirs = dir.GetDirectories()
            .Where(d => ignoreDirectories is null || !ignoreDirectories.Contains(d.Name))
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
    /// The folders of the agentic layer: <c>.claude</c>, the source, and the Codex and OpenCode copies
    /// <c>pnpm agents:sync</c> writes from it.
    /// </summary>
    internal static readonly string[] AgentLayerDirectories = [".claude", ".agents", ".codex", ".opencode"];

    /// <summary>
    /// The directory names left out of every folder of the agentic layer, at any depth: the
    /// <c>new-project</c> and <c>template-maintenance</c> skills describe working on the template
    /// repository itself, the <c>lessons</c> recorded here are about it too, and the template's
    /// excluded skills describe something it does not have (tenancy, plans). The same names drop a
    /// skill's Codex copy under <c>.agents/skills</c>.
    /// </summary>
    internal static string[] AgentLayerExclusions(ProjectTemplate template) =>
        ["new-project", "template-maintenance", "lessons", .. template.ExcludedSkills];

    /// <summary>
    /// Copies the agentic layer - <c>.claude</c> and the sync manifest <c>.agents-sync.json</c>
    /// always, Codex's committed copies (<c>.agents</c>, <c>.codex</c>) when Codex is on and
    /// OpenCode's (<c>.opencode</c>, <c>opencode.json</c>) when OpenCode is - with
    /// <see cref="AgentLayerExclusions"/> left out of each. No Node runs here: the copies are the
    /// committed ones, and a template's overlay carries the copies of the files it replaces.
    /// </summary>
    /// <param name="templateDir">The template repository's root.</param>
    /// <param name="targetPath">The generated project's root.</param>
    /// <param name="template">The template the project is generated from.</param>
    /// <param name="harnesses">The harnesses the project is set up for.</param>
    internal static void CopyAgentLayer(string templateDir, string targetPath, ProjectTemplate template, HarnessSelection harnesses)
    {
        var excluded = AgentLayerExclusions(template);
        foreach (var dir in AgentLayerDirectories.Where(d => !harnesses.IsDisabledPath(d)))
            CopyDirectory(Path.Combine(templateDir, dir), Path.Combine(targetPath, dir), true, excluded);
        CopyFiles(templateDir, targetPath, SyncManifest);
        if (harnesses.OpenCode)
            CopyFiles(templateDir, targetPath, "opencode.json");
    }

    /// <summary>The sync manifest <c>pnpm agents:sync</c> writes at the repository root.</summary>
    internal const string SyncManifest = ".agents-sync.json";

    /// <summary>
    /// Drops from the sync manifest (<c>.agents-sync.json</c>) every file it lists under a
    /// directory <paramref name="excludedNames"/> names, and every file of a harness that is off
    /// (under <c>.agents</c>, <c>.codex</c> or <c>.opencode</c>, and <c>opencode.json</c>) - what
    /// <see cref="CopyAgentLayer"/> left out - so the project's own <c>pnpm agents:sync --check</c>
    /// finds the manifest it would write for its <c>harnesses.enabled</c>. The manifest's other keys
    /// do not depend on the harnesses. It is written back as <c>JSON.stringify(manifest, null, 2)</c>
    /// writes it.
    /// </summary>
    /// <param name="targetPath">The generated project's root.</param>
    /// <param name="excludedNames">The directory names left out of the agentic layer.</param>
    /// <param name="harnesses">The harnesses the project is set up for.</param>
    internal static async Task PruneSyncManifestAsync(string targetPath, IReadOnlyCollection<string> excludedNames, HarnessSelection harnesses)
    {
        var manifestPath = Path.Combine(targetPath, SyncManifest);
        if (!File.Exists(manifestPath))
            return;
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(manifestPath))!.AsObject();
        if (manifest["files"] is not JsonArray files)
            return;
        foreach (var entry in files.ToList())
        {
            var path = entry?.GetValue<string>();
            if (path is not null && (path.Split('/').SkipLast(1).Any(excludedNames.Contains) || harnesses.IsDisabledPath(path)))
                files.Remove(entry);
        }
        await File.WriteAllTextAsync(manifestPath, ToNodeJson(manifest));
    }

    /// <summary>
    /// <paramref name="node"/> as Node's <c>JSON.stringify(node, null, 2)</c> writes it, with a final
    /// newline: two-space indentation, <c>"key": value</c>, an empty object or array as <c>{}</c> or
    /// <c>[]</c>, and nothing but what JSON requires escaped.
    /// </summary>
    internal static string ToNodeJson(JsonNode node)
    {
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = "\n" };
        return node.ToJsonString(options) + "\n";
    }

    /// <summary>
    /// Rewrites the template's root namespace (<c>Backend.</c>) and solution file name
    /// (<c>EasyForNet.slnx</c>) to the project's in the agentic layer's documents: markdown under
    /// <c>.claude</c>, and markdown and TOML under its copies, so each copy still reads as the sync
    /// would write it from the rewritten source.
    /// </summary>
    /// <param name="targetPath">The generated project's root.</param>
    /// <param name="oldRootNamespace">The template's root namespace.</param>
    /// <param name="pascalCaseProjectName">The project's name, its new root namespace.</param>
    internal static async Task RewriteAgentDocsAsync(string targetPath, string oldRootNamespace, string pascalCaseProjectName)
    {
        foreach (var dir in AgentLayerDirectories)
        {
            var path = Path.Combine(targetPath, dir);
            if (!Directory.Exists(path))
                continue;
            await ReplaceInFiles(path, $@"{Regex.Escape(oldRootNamespace)}\.", $@"{pascalCaseProjectName}.", ".md", ".toml");
            await ReplaceInFiles(path, @"EasyForNet\.slnx", $@"{pascalCaseProjectName}.slnx", ".md", ".toml");
        }
    }

    /// <summary>
    /// Copies the template's <c>overlay</c> directory, when it has one, over the generated project's
    /// root: each file in it replaces the shared file at the same relative path, or is added. The
    /// overlay's copies for a harness that is off (its <c>.agents</c>, <c>.codex</c> and
    /// <c>.opencode</c> folders, and an <c>opencode.json</c>) are left out, as the root's are.
    /// </summary>
    /// <param name="templateSourcePath">The template's directory, <c>src/&lt;template&gt;</c> in the template repository.</param>
    /// <param name="targetPath">The generated project's root.</param>
    /// <param name="harnesses">The harnesses the project is set up for.</param>
    internal static void ApplyOverlay(string templateSourcePath, string targetPath, HarnessSelection harnesses)
    {
        var overlay = new DirectoryInfo(Path.Combine(templateSourcePath, ProjectTemplate.OverlayDirectory));
        if (!overlay.Exists)
            return;
        foreach (var file in overlay.GetFiles().Where(f => f.Name != ".gitkeep" && !harnesses.IsDisabledPath(f.Name)))
            file.CopyTo(Path.Combine(targetPath, file.Name), overwrite: true);
        foreach (var dir in overlay.GetDirectories().Where(d => !harnesses.IsDisabledPath(d.Name)))
            CopyDirectory(dir.FullName, Path.Combine(targetPath, dir.Name), true, overwrite: true);
    }

    /// <summary>
    /// Writes <c>harnesses.enabled</c> in the generated project's <c>agentic.config.json</c>: the
    /// harnesses besides Claude Code it is set up for, Codex before OpenCode, which its own
    /// <c>pnpm agents:sync</c> writes the copies of. The rest of <c>harnesses</c> is kept, and the file
    /// is written as <see cref="WriteAppsAsync"/> writes it.
    /// </summary>
    /// <param name="configPath">The generated project's <c>agentic.config.json</c>.</param>
    /// <param name="harnesses">The harnesses the project is set up for.</param>
    internal static async Task WriteHarnessesAsync(string configPath, HarnessSelection harnesses)
    {
        if (!File.Exists(configPath))
            return;
        var json = JsonNode.Parse(await File.ReadAllTextAsync(configPath))!.AsObject();
        if (json["harnesses"] is not JsonObject block)
        {
            block = [];
            json["harnesses"] = block;
        }
        var enabled = new JsonArray();
        foreach (var name in harnesses.Enabled)
            enabled.Add(name);
        block["enabled"] = enabled;
        await File.WriteAllTextAsync(configPath, ToNodeJson(json));
    }

    /// <summary>
    /// Rewrites <c>apps</c> in the generated project's <c>agentic.config.json</c> to the one application
    /// it has, at the generated layout. The template repository lists one entry per template, under
    /// <c>src/&lt;template&gt;</c>; the stack scripts read their paths from this list. The entries of
    /// <c>skills</c> naming a skill the template leaves out are dropped too, so the project's briefs never
    /// point at a procedure it does not have, and the advisories the template repository accepts for its
    /// own dependency audit (<c>audit.accepted</c>) are emptied: a project accepts its own. The git
    /// commands this repository opens to agents (<c>hooks.allowLocalMerge</c> and
    /// <c>hooks.allowBranchForceDelete</c>) are closed again: a project opens them itself.
    /// </summary>
    /// <param name="configPath">The generated project's <c>agentic.config.json</c>.</param>
    /// <param name="template">The template the project was generated from.</param>
    internal static async Task WriteAppsAsync(string configPath, ProjectTemplate template)
    {
        if (!File.Exists(configPath))
            return;
        var text = await File.ReadAllTextAsync(configPath);
        var json = System.Text.Json.Nodes.JsonNode.Parse(text)!.AsObject();
        var hosts = new System.Text.Json.Nodes.JsonArray();
        foreach (var host in template.DevHosts)
            hosts.Add(host);
        json["apps"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
        {
            ["name"] = "app",
            ["backend"] = "src/backend",
            ["web"] = "src/frontend/web",
            ["devHosts"] = hosts,
        });
        if (json["skills"] is System.Text.Json.Nodes.JsonArray skills)
        {
            foreach (var entry in skills.ToList())
            {
                var name = entry?["skill"]?.GetValue<string>();
                if (name is not null && template.ExcludedSkills.Contains(name))
                    skills.Remove(entry);
            }
        }
        if (json["audit"] is System.Text.Json.Nodes.JsonObject audit)
            audit["accepted"] = new System.Text.Json.Nodes.JsonArray();
        if (json["hooks"] is System.Text.Json.Nodes.JsonObject hooks)
        {
            hooks["allowLocalMerge"] = false;
            hooks["allowBranchForceDelete"] = false;
        }
        var options = new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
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
    /// <c>AGENTS.md</c>, whose translator example carries the brand name's default.
    /// </summary>
    /// <param name="targetPath">The generated project.</param>
    /// <param name="displayName">The project's name in title case.</param>
    internal static async Task ReplaceDisplayNameAsync(string targetPath, string displayName)
    {
        const string templateName = @"Easy\s+For\s+Net";
        var backendTargetPath = Path.Combine(targetPath, "src", "backend");
        await ReplaceInFile(Path.Combine(targetPath, "AGENTS.md"), templateName, displayName);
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
    public static async Task AdjustNamespaceAsync(string directory, string oldRoot, string newRoot)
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
        var assembly = typeof(CreateProjectGenerator).Assembly;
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
    internal static void CopyWorkflows(string templateDir, string targetPath)
    {
        var workflows = Path.Combine(targetPath, ".github", "workflows");
        Directory.CreateDirectory(workflows);
        CopyFiles(Path.Combine(templateDir, ".github", "workflows"), workflows, "audit.yml", "ci.yml");
    }

    /// <summary>
    /// Lays out <c>specs/</c> with its guide and worked example but none of the template repository's own
    /// specs. The git-ignored <c>.tasks/</c> appears when <c>/spec-plan</c> first writes to it, and
    /// <c>.claude/memory/lessons/</c> with the first lesson.
    /// </summary>
    internal static void CopySpecsSkeleton(string templateDir, string targetPath)
    {
        Directory.CreateDirectory(Path.Combine(targetPath, "specs"));
        CopyFiles(Path.Combine(templateDir, "specs"), Path.Combine(targetPath, "specs"), "README.md", "TEMPLATE.md");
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
