using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using EasyForNetTool.Generator;
using EasyForNetTool.Parsing;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Tests for <see cref="ProjectLayout"/> through its one interface: the rules every project laid out from a real
/// template keeps, whichever template and options it came from, and what a layout that cannot finish leaves behind.
/// </summary>
public class ProjectLayoutTests(LaidOutProjects projects) : IClassFixture<LaidOutProjects>
{
    private const string Api = "src/backend/Source";

    private const string Web = "src/frontend/web";

    private const string Resources = $"{Api}/Features/Localization/Core/Resources";

    /// <summary>Every layout of <see cref="LaidOutProjects"/>.</summary>
    public static TheoryData<string> Layouts => LaidOutProjects.LayoutNames;

    /// <summary>
    /// Tests that a project has its application, its settings, its tooling and every agent's setup, and nothing that
    /// is the template repository's own: migrations, skills about something else, its workflows, its records.
    /// </summary>
    [Theory]
    [MemberData(nameof(Layouts))]
    public async Task Should_Hold_A_Whole_Project_And_Nothing_Of_The_Template_Repository(string layout)
    {
        var project = await projects.GetAsync(layout);

        var name = project.Names.Pascal;
        string[] expected =
        [
            $"{name}.slnx", "AGENTS.md", "CLAUDE.md", "README.md", "CODING_STANDARDS.md", "agentic.config.json", "package.json", "global.json",
            ".editorconfig", ".gitattributes", ".gitignore", ".envrc", ".mcp.json", "skills-lock.json",
            ".env", ".env.docker.example", "docker-compose.yml", "docker-compose.prod.yml", "docker-compose.coolify.yml", "docker/Caddyfile",
            ".config/dotnet-tools.json", "scripts/verify.mjs",
            ".agents/skills/implement/SKILL.md", ".agents/skills/backend-endpoint/SKILL.md", ".claude/settings.json",
            ".codex/config.toml", ".codex/hooks.json", ".opencode/plugins/guard.js", "opencode.json",
            "docs/agents/issue-tracker.md", "docs/architecture/backend.md", "docs/architecture/frontend.md", "docs/development.md",
            $"{Api}/{name}.csproj", $"{Api}/Program.cs", $"{Api}/appsettings.json", $"{Api}/appsettings.Development.json", $"{Api}/appsettings.Testing.json",
            $"src/backend/Tests/{name}.Tests.csproj", $"{Web}/package.json", $"{Web}/pnpm-lock.yaml", $"{Web}/.env.development",
        ];
        Assert.Empty(expected.Except(project.Files));
        Assert.Equal(
            [".github/dependabot.yml", ".github/workflows/audit.yml", ".github/workflows/ci.yml"],
            project.Files.Where(file => file.StartsWith(".github/", StringComparison.Ordinal)));
        string[] absent = [ProjectLayout.ClaimFile, "Backend.csproj", "Backend.Tests.csproj", "Migrations", "overlay", "new-project", "template-maintenance", .. project.Template.ExcludedSkills];
        Assert.DoesNotContain(project.Files, file => file.Split('/').Intersect(absent).Any());
        Assert.DoesNotContain(project.Files, file => Regex.IsMatch(file, @"^(docs/lessons|docs/adr|\.scratch|tool)/"));
    }

    /// <summary>
    /// Tests that the project carries its own name wherever it is named: packages, tooling, documents and the brand visitors see.
    /// Reading a name as a string fails when it is written as a JSON boolean, which <c>true</c> once was.
    /// </summary>
    [Theory]
    [MemberData(nameof(Layouts))]
    public async Task Should_Name_The_Project(string layout)
    {
        var project = await projects.GetAsync(layout);
        var name = project.Names.Pascal;

        Assert.Equal(project.Names.Kebab, (string?)Json(project, "package.json")["name"]);
        Assert.Equal(project.Names.Kebab, (string?)Json(project, $"{Web}/package.json")["name"]);
        Assert.Equal(project.Names.Kebab, (string?)Json(project, "agentic.config.json")["project"]!["name"]);
        Assert.Contains($"{name}.slnx", project.Read("AGENTS.md"));
        Assert.Contains($"{name}.csproj", project.Read(".agents/skills/backend-entity/SKILL.md"));
        Assert.Contains($"InternalsVisibleTo(\"{name}.Tests\")", project.Read($"{Api}/Meta.cs"));
        Assert.Contains($"\"{project.Names.Title}\"", project.Read($"{Resources}/en.json"));
    }

    /// <summary>
    /// Tests that the workflows name neither a template, in any form, nor the folder of this tool: no project has them.
    /// </summary>
    [Theory]
    [MemberData(nameof(Layouts))]
    public async Task Should_Have_Workflows_That_Suit_Any_Project(string layout)
    {
        var project = await projects.GetAsync(layout);

        foreach (var workflow in new[] { "ci.yml", "audit.yml" })
        {
            var text = project.Read($".github/workflows/{workflow}");
            Assert.DoesNotContain("tool/", text);
            Assert.All(ProjectTemplate.All, template => Assert.DoesNotContain(template.Name, text));
        }
    }

    /// <summary>
    /// Where the template repository's names may stay in a file's text, and as what: a file, or a folder when it ends in
    /// a slash. Anywhere else, and as anything else, a name left behind would reach every new project.
    /// </summary>
    private static readonly (string Path, string Allowed)[] _nameExceptions =
    [
        // the credit
        ("README.md", @"\[EasyForNet\]\(https://easyfornet\.com\)|\[easyfornet\.com/docs\]\(https://easyfornet\.com/docs\)"),
        (".gitignore", @"/EasyForNet\.ndproj"),
        // string constants, which keep their value whatever the project is called
        ($"{Api}/Features/Settings/Core/SettingValidationScope.cs", @"""Backend\.Features\.Settings\.ValidationScope"""),
        ($"{Api}/Features/Settings/Core/SettingValueService.cs", @"""Backend\.Settings\.Secrets"""),
        ($"{Api}/Middleware/SessionStoreUnavailableMiddleware.cs", @"""Backend\.SessionStoreUnavailable"""),
        ("src/backend/Tests/Features/FileManagement/Core/LocalStorageProviderTests.cs", @"""Backend\.Tests""|easy-for-net-tests-"),
        ("src/backend/Tests/Features/Localization/Core/DiskLocalizationResourceStoreTests.cs", "easy-for-net-tests-"),
        // example domains in the deploy's comments
        ("scripts/deploy-vps.mjs", @"easyfornet\.com|easyfornet-vps"),
        ("scripts/lib/deploy-vps.mjs", @"easyfornet[.-]com"),
        // fixtures
        ("scripts/tests/deploy-vps.test.mjs", @"easyfornet[.-]com|ma496/easy-for-net"),
        ("scripts/tests/project-config.test.mjs", "src/(multi-tenant|user-facing)/(backend|frontend/web)"),
        ("scripts/tests/", @"\bBackend\.(dll|exe|http|csproj|AssemblyInfo)\b"),
    ];

    /// <summary>
    /// Tests that no file names the template, in its path or its text: its display name however it is written, its root namespace, or a folder
    /// only the template repository has.
    /// </summary>
    [Theory]
    [MemberData(nameof(Layouts))]
    public async Task Should_Leave_No_Template_Name(string layout)
    {
        var project = await projects.GetAsync(layout);
        var templateName = new Regex(@"(?i:easy[\s_-]*for[\s_-]*net)|\bBackend\.(?=\w)|src/(multi-tenant|user-facing)\b");

        var left = project.Files
            .Select(file => (File: file, Text: project.Read(file)))
            .Select(file => _nameExceptions
                .Where(exception => exception.Path == file.File || (exception.Path.EndsWith('/') && file.File.StartsWith(exception.Path, StringComparison.Ordinal)))
                .Aggregate(file, (rest, exception) => rest with { Text = Regex.Replace(rest.Text, exception.Allowed, "") }))
            .SelectMany(file => templateName.Matches(file.File).Concat(templateName.Matches(file.Text)).Select(match => $"{file.File}: {match.Value}"));

        Assert.Empty(left);
    }

    /// <summary>
    /// Tests that the marker lines around the component examples are gone from every file.
    /// </summary>
    [Theory]
    [MemberData(nameof(Layouts))]
    public async Task Should_Leave_No_Example_Marker(string layout)
    {
        var project = await projects.GetAsync(layout);

        Assert.DoesNotContain(project.Files, file => project.Read(file).Contains("efn:examples"));
    }

    /// <summary>
    /// Tests that the API ships resources for exactly the locales the web app routes: every one the
    /// template ships, or English alone in a single-language project.
    /// </summary>
    [Theory]
    [MemberData(nameof(Layouts))]
    public async Task Should_Have_The_Same_Locales_In_The_Api_And_The_Web_App(string layout)
    {
        var project = await projects.GetAsync(layout);
        var resources = project.Files
            .Where(file => file.StartsWith($"{Resources}/", StringComparison.Ordinal))
            .Select(file => Path.GetFileNameWithoutExtension(file));
        var routes = Regex.Matches(Regex.Match(project.Read($"{Web}/i18n/config.ts"), @"locales: \[([^\]]*)\]").Groups[1].Value, "'([^']+)'")
            .Select(match => match.Groups[1].Value)
            .ToList();

        Assert.Equal(routes.Order(), resources.Order());
        var shipped = Directory.EnumerateFiles(InTemplate(project, "backend/Source/Features/Localization/Core/Resources"), "*.json").Select(file => Path.GetFileNameWithoutExtension(file));
        Assert.Equal(project.Options.MultiLanguage ? shipped.Order() : ["en"], routes.Order());
    }

    /// <summary>
    /// Tests that the component example pages, the navigation and search entries that lead to them and their
    /// translation keys are there exactly when they were asked for.
    /// </summary>
    [Theory]
    [MemberData(nameof(Layouts))]
    public async Task Should_Have_The_Examples_Only_When_Asked_For(string layout)
    {
        var project = await projects.GetAsync(layout);
        var included = project.Options.IncludeExamples;
        var pages = $"{Web}/{string.Join('/', project.Template.ExamplePagesPath)}/";
        var exampleKey = new Regex(@"\b(navigation|search)\.ui[A-Z]\w*|\bnavigation\.components\b|\bpage\.ui\.");

        var templatePages = InTemplate(project, $"frontend/web/{string.Join('/', project.Template.ExamplePagesPath)}");
        var shippedPages = Directory.EnumerateFiles(templatePages, "*", SearchOption.AllDirectories).Select(file => pages + Path.GetRelativePath(templatePages, file).Replace('\\', '/'));
        Assert.Equal(
            included ? shippedPages.Order(StringComparer.Ordinal) : [],
            project.Files.Where(file => file.StartsWith(pages, StringComparison.Ordinal)));
        var entries = new[] { "nav-items.ts", "searchable-items.ts" }.Select(file => exampleKey.Matches(project.Read($"{Web}/{file}")).Select(match => match.Value).ToList()).ToList();
        Assert.All(entries, keys => Assert.Equal(included, keys.Count > 0));
        Assert.Equal(included, project.Files.Any(file => file.StartsWith($"{Web}/", StringComparison.Ordinal) && exampleKey.IsMatch(project.Read(file))));
        Assert.All(project.Files.Where(file => file.StartsWith($"{Resources}/", StringComparison.Ordinal)), file =>
        {
            var resources = Json(project, file);
            Assert.All(entries.SelectMany(keys => keys), key => Assert.NotNull(resources[key.Split('.')[0]]![key.Split('.')[1]]));
            Assert.Equal(included, resources["page"]!.AsObject().ContainsKey("ui"));
            Assert.Equal(included, resources["navigation"]!.AsObject().ContainsKey("components"));
            foreach (var section in new[] { "navigation", "search" })
                Assert.Equal(included, resources[section]!.AsObject().Any(entry => Regex.IsMatch(entry.Key, "^ui[A-Z]")));
        });
    }

    /// <summary>
    /// Tests that <c>.env</c>, the API's settings, the web app's settings and the documents name the ports the
    /// project was laid out with.
    /// </summary>
    [Theory]
    [MemberData(nameof(Layouts))]
    public async Task Should_Name_The_Same_Ports_Everywhere(string layout)
    {
        var project = await projects.GetAsync(layout);
        var ports = project.Ports;

        var env = project.Read(".env").Split('\n').Select(line => line.TrimEnd('\r').Split('=', 2)).Where(pair => pair.Length == 2 && !pair[0].StartsWith('#'))
            .ToDictionary(pair => pair[0], pair => pair[1]);
        Assert.Equal(
            new DevPorts(int.Parse(env["DEV_POSTGRES_PORT"]), int.Parse(env["DEV_REDIS_PORT"]), int.Parse(env["DEV_PROXY_PORT"]), int.Parse(env["DEV_WEB_PORT"]), int.Parse(env["DEV_API_PORT"])),
            ports);

        foreach (var file in new[] { "appsettings.json", "appsettings.Development.json", "appsettings.Testing.json" })
        {
            var settings = Json(project, $"{Api}/{file}");
            Assert.Contains($"Port={ports.Postgres};", (string?)settings["ConnectionStrings"]!["DefaultConnection"]);
            Assert.Contains($"Port={ports.Postgres};", (string?)settings["Hangfire"]!["Storage"]!["ConnectionString"]);
            Assert.StartsWith($"localhost:{ports.Redis},", (string?)settings["ConnectionStrings"]!["Redis"]);
        }

        // Testing keeps the template's origins, which nothing binds
        foreach (var file in new[] { "appsettings.json", "appsettings.Development.json" })
            Assert.Equal([ports.Proxy], LocalPorts(Json(project, $"{Api}/{file}")["Web"]!.ToJsonString()));
        Assert.Equal([ports.Api], LocalPorts(project.Read($"{Api}/Properties/launchSettings.json")));
        Assert.Equal([ports.Api], LocalPorts(project.Read($"{Web}/.env.development")));

        int[] chosen = [ports.Proxy, ports.Web, ports.Api];
        Assert.Contains(ports.Proxy, NamedPorts("AGENTS.md"));
        Assert.Empty(chosen.Except(NamedPorts("README.md")));
        Assert.Empty(chosen.Except(NamedPorts("docs/development.md")));
        // the documents name other services' ports too, but a default only when it is the one chosen
        var documents = project.Files.Where(file => file is "AGENTS.md" or "README.md" || (file.StartsWith("docs/", StringComparison.Ordinal) && file.EndsWith(".md", StringComparison.Ordinal)));
        Assert.All(documents, file => Assert.Empty(NamedPorts(file).Except(chosen).Intersect([3000, 3001, 5000])));

        static IEnumerable<int> LocalPorts(string text) =>
            Regex.Matches(text, @"localhost:(\d+)").Select(match => int.Parse(match.Groups[1].Value)).Distinct();

        // a document writes an address as localhost:3000, or :3000 alone
        IEnumerable<int> NamedPorts(string file) =>
            Regex.Matches(project.Read(file), @"(?:localhost|[\s(`]):(\d{4,5})\b").Select(match => int.Parse(match.Groups[1].Value)).Distinct();
    }

    /// <summary>
    /// Tests that the solution file names the API and the test project, each in the solution folder of its
    /// directory, and that both exist.
    /// </summary>
    [Theory]
    [MemberData(nameof(Layouts))]
    public async Task Should_Name_Both_Projects_In_The_Solution_File(string layout)
    {
        var project = await projects.GetAsync(layout);

        var name = project.Names.Pascal;
        var solution = XDocument.Parse(project.Read($"{name}.slnx")).Root!;

        var named = solution.Elements("Folder")
            .SelectMany(folder => folder.Elements("Project").Select(entry => ((string?)folder.Attribute("Name"), (string?)entry.Attribute("Path"))))
            .ToList();
        Assert.Equal([("/src/backend/Source/", $"{Api}/{name}.csproj"), ("/src/backend/Tests/", $"src/backend/Tests/{name}.Tests.csproj")], named);
        Assert.Equal(named.Count, solution.Descendants("Project").Count());
        Assert.All(named, entry => Assert.Contains(entry.Item2!, project.Files));
    }

    /// <summary>
    /// Tests that the project passes its own tests of the agents' setup, the guard and the code's conventions, which
    /// its CI runs, once the command's link from <c>.claude/skills</c> is made.
    /// </summary>
    [Theory]
    [MemberData(nameof(Layouts))]
    public async Task Should_Pass_Its_Own_Tests(string layout)
    {
        Assert.SkipUnless(NodeIsAvailable(), "node is not on the PATH, so the project's own tests cannot run here.");
        var project = await projects.GetAsync(layout);

        foreach (var arguments in new[] { new[] { "scripts/link-skills.mjs" }, ["scripts/test.mjs", "agent-setup"], ["scripts/test.mjs", "guard"], ["scripts/test.mjs", "conventions"] })
        {
            var (exitCode, output) = await RunAsync("node", arguments, project.Path);
            Assert.True(exitCode == 0, output);
        }
        Assert.True(File.Exists(project.PathOf(".claude/skills/implement/SKILL.md")));
    }

    /// <summary>
    /// Tests that a layout that fails after it began writing deletes the target and reports what went wrong.
    /// </summary>
    [Fact]
    public async Task Should_Leave_No_Target_When_It_Fails()
    {
        var dir = CreateTempDir();
        try
        {
            // a template with an API and a web app, in a repository without the shared root files
            var repository = Path.Combine(dir, "repository");
            foreach (var (folder, file) in new[] { ("backend/Source", "appsettings.json"), ("frontend/web", ".env.example") })
            {
                var path = Path.Combine(repository, "src", "multi-tenant", folder);
                Directory.CreateDirectory(path);
                await File.WriteAllTextAsync(Path.Combine(path, file), "", TestContext.Current.CancellationToken);
            }
            var target = Path.Combine(dir, "demo-app");

            var exception = await Assert.ThrowsAsync<Exception>(() => ProjectLayout.CreateAsync(repository, target, new() { Name = "demo-app" }, DevPorts.Default));

            Assert.Contains("File '.editorconfig' does not exist", exception.Message);
            Assert.False(Directory.Exists(target));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Tests that a target that exists is refused and keeps what it holds.
    /// </summary>
    [Fact]
    public async Task Should_Refuse_An_Existing_Target_And_Leave_It_Unchanged()
    {
        var target = CreateTempDir();
        try
        {
            var file = Path.Combine(target, "mine.txt");
            await File.WriteAllTextAsync(file, "mine", TestContext.Current.CancellationToken);

            var exception = await Assert.ThrowsAsync<UserFriendlyException>(
                () => ProjectLayout.CreateAsync(WorkingTree.TemplateRepository, target, new() { Name = "demo-app" }, DevPorts.Default));

            Assert.Contains("already exists", exception.Message);
            Assert.Equal([file], Directory.GetFileSystemEntries(target));
            Assert.Equal("mine", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(target, true);
        }
    }

    /// <summary>
    /// Tests that a run that saw no target, but finds that another run has made it since, is refused and leaves that
    /// run's folder as it is, whether the other run is still writing or has finished.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_Leave_The_Target_To_The_Run_That_Claimed_It_First(bool stillWriting)
    {
        var target = CreateTempDir();
        try
        {
            string[] files = stillWriting ? [ProjectLayout.ClaimFile, "theirs.txt"] : ["theirs.txt"];
            foreach (var file in files)
                await File.WriteAllTextAsync(Path.Combine(target, file), "theirs", TestContext.Current.CancellationToken);

            var exception = await Assert.ThrowsAsync<UserFriendlyException>(
                () => ProjectLayout.ClaimAndWriteAsync(WorkingTree.TemplateRepository, target, new() { Name = "demo-app" }, DevPorts.Default));

            Assert.Contains("already exists", exception.Message);
            Assert.Equal(files, Directory.GetFileSystemEntries(target).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.All(files, file => Assert.Equal("theirs", File.ReadAllText(Path.Combine(target, file))));
        }
        finally
        {
            Directory.Delete(target, true);
        }
    }

    /// <summary>
    /// Tests that a template the repository does not have is reported with the repository's folder, which the cache
    /// names after the version, and that no target is made.
    /// </summary>
    [Fact]
    public async Task Should_Name_The_Repository_That_Lacks_The_Template()
    {
        var dir = CreateTempDir();
        try
        {
            var repository = Path.Combine(dir, "1.2.3");
            var target = Path.Combine(dir, "demo-app");

            var exception = await Assert.ThrowsAsync<UserFriendlyException>(
                () => ProjectLayout.CreateAsync(repository, target, new() { Name = "demo-app", Template = "user-facing" }, DevPorts.Default));

            Assert.Contains($"'{repository}'", exception.Message);
            Assert.Contains("'user-facing'", exception.Message);
            Assert.False(Directory.Exists(target));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>The full path of a file or folder of the template a project came from, in this working tree.</summary>
    private static string InTemplate(LaidOutProject project, string path) =>
        Path.Combine(WorkingTree.TemplateRepository, "src", project.Template.Name, path);

    private static JsonNode Json(LaidOutProject project, string file) =>
        JsonNode.Parse(project.Read(file), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip })!;

    private static bool NodeIsAvailable()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("node", "--version") { RedirectStandardOutput = true, RedirectStandardError = true });
            return process?.WaitForExit(10_000) == true && process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string command, string[] arguments, string workingDirectory)
    {
        var info = new ProcessStartInfo(command, arguments) { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await stdout + await stderr);
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "efn-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
