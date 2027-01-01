using EasyForNetTool.Extensions;
using EasyForNetTool.Parsing;

namespace EasyForNetTool.Generator;

/// <summary>
/// Creates a project on the developer's machine: <see cref="TemplateCache"/> fetches the template repository,
/// <see cref="ProjectLayout"/> writes the project's files, and everything else - the ports, the skill link, the
/// first commit, the help - is done here.
/// </summary>
public class CreateProjectGenerator : CodeGeneratorBase<CreateProjectArgument>
{
    /// <summary>The address the template repository is cloned from.</summary>
    private const string TemplateRepositoryUrl = "https://github.com/ma496/EasyForNet.git";

    /// <summary>
    /// Creates a new project from the template repository with the specified name and options.
    /// </summary>
    /// <param name="argument">The create-project argument containing name, output path, and the multi-language and examples flags.</param>
    public override async Task Generate(CreateProjectArgument argument)
    {
        var kebabCaseProjectName = argument.Name.ToKebabCase();
        var targetPath = Path.Combine(Directory.GetCurrentDirectory(), argument.Output ?? string.Empty, kebabCaseProjectName);
        DevPorts ports;

        try
        {
            // before the template is fetched, so nobody waits for a download to be refused
            ProjectLayout.RefuseExistingTarget(targetPath);
            // a PostgreSQL or Redis already running on this machine keeps its port; the project's containers take the next free one
            ports = DevPorts.Find(DevPorts.IsFree);
            var version = Helpers.GetVersion();
            var templateRepository = await new TemplateCache(TemplateCache.DefaultDirectory()).GetAsync(version, TemplateRepositoryUrl);
            Console.WriteLine($"Template: {argument.SelectedTemplate.Name}, version {version}");
            await ProjectLayout.CreateAsync(templateRepository, targetPath, argument, ports);
        }
        catch (Exception ex) when (ex is not UserFriendlyException)
        {
            throw new Exception($"Failed to generate project: {ex.Message}", ex);
        }

        // the project is complete from here on: what fails below is a warning, and never costs the developer the project

        // Claude Code reads skills through a link this machine makes
        await LinkSkillsAsync(targetPath);
        // the skills read diffs and commit ticket by ticket, so the project starts as a repository with one commit
        await InitializeGitRepositoryAsync(targetPath);
        PrintHelp(argument, kebabCaseProjectName, ports);
    }

    /// <summary>Says what was created, on which ports, and how to start it.</summary>
    private static void PrintHelp(CreateProjectArgument argument, string kebabCaseProjectName, DevPorts ports)
    {
        Console.WriteLine("Project creation completed successfully!");
        Console.WriteLine();
        Console.WriteLine($"  Seeded accounts: {argument.SelectedTemplate.SeededAccounts}, password {ProjectLayout.LocalAdminPassword} in development");
        Console.WriteLine("  (production seeds them with the random SEED_ADMIN_PASSWORD in .env)");
        Console.WriteLine($"  Development PostgreSQL on localhost:{ports.Postgres}, Redis on localhost:{ports.Redis}");
        Console.WriteLine($"  Development web app on :{ports.Proxy} (next dev on :{ports.Web}), API on :{ports.Api}");
        if (ports != DevPorts.Default)
            Console.WriteLine("  (a default port was already in use; the DEV_*_PORT values in .env name the ports picked, and the settings match them)");
        Console.WriteLine();
        Console.WriteLine("  Next steps:");
        Console.WriteLine($"    cd {kebabCaseProjectName}");
        Console.WriteLine("    dotnet tool restore");
        Console.WriteLine($"    dotnet build {argument.Name.ToPascalCase()}.slnx");
        Console.WriteLine("    dotnet ef migrations add Initial --project src/backend/Source");
        Console.WriteLine("    git add src/backend/Source/Migrations && git commit -m \"Add the initial migration\"");
        Console.WriteLine($"    pnpm dev        # PostgreSQL + Redis (Docker), the API on :{ports.Api} and the web app on :{ports.Proxy}; Ctrl+C stops both");
        Console.WriteLine($"    then open {string.Join(" or ", argument.SelectedTemplate.DevHosts.Select(h => $"http://{h}:{ports.Proxy}"))}");
        Console.WriteLine();
        Console.WriteLine("  README.md has the rest.");
    }

    /// <summary>
    /// Runs the project's <c>scripts/link-skills.mjs</c>, which links <c>.claude/skills</c> to
    /// <c>.agents/skills</c>. The project is complete without it, since <c>pnpm install</c> makes the
    /// same link, so a failure (no Node, say) is reported and generation carries on.
    /// </summary>
    /// <param name="targetPath">The generated project's root.</param>
    private static async Task LinkSkillsAsync(string targetPath)
    {
        try
        {
            await ExternalCommand.RunAsync("node", $"\"{Path.Combine(targetPath, "scripts", "link-skills.mjs")}\"");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Warning: Claude Code's link to the skills was not made: {ex.Message}");
            Console.WriteLine("Make it with: pnpm skills:link");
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
        if (!ExternalCommand.IsGitInstalled())
        {
            Console.WriteLine("Git was not found, so no repository was created. Run `git init` in the project before running the skills that commit.");
            return;
        }

        Console.WriteLine("Creating git repository...");
        try
        {
            await ExternalCommand.RunAsync("git", $"-C \"{targetPath}\" init");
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
            await ExternalCommand.RunAsync("git", $"-C \"{targetPath}\" symbolic-ref HEAD refs/heads/main");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Warning: the first branch could not be named main, so it keeps git's default name: {ex.Message}");
        }

        try
        {
            await ExternalCommand.RunAsync("git", $"-C \"{targetPath}\" add .");
            await ExternalCommand.RunAsync("git", $"-C \"{targetPath}\" commit -m \"Initial project\"");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Warning: the repository was created but the initial commit failed: {ex.Message}");
            Console.WriteLine("Finish it with: git add . && git commit -m \"Initial project\"");
        }
    }
}
