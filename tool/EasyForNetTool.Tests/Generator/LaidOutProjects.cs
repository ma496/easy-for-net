using EasyForNetTool.Generator;
using EasyForNetTool.Parsing;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// How a project's name is written, spelled out for each project rather than worked out as layout does.
/// </summary>
/// <param name="Pascal">In namespaces and file names.</param>
/// <param name="Kebab">In packages and the tooling.</param>
/// <param name="Title">In what a person reads.</param>
sealed record ProjectNames(string Pascal, string Kebab, string Title);

/// <summary>
/// A project laid out from a real template, for tests that only read it.
/// </summary>
/// <param name="Path">The project's root.</param>
/// <param name="Names">How its name is written in it.</param>
/// <param name="Options">The options it was laid out with.</param>
/// <param name="Ports">The ports it was laid out with.</param>
/// <param name="Files">
/// Every file layout produced, relative to the root with forward slashes, listed before any test could add one.
/// </param>
sealed record LaidOutProject(string Path, ProjectNames Names, CreateProjectArgument Options, DevPorts Ports, IReadOnlyList<string> Files)
{
    /// <summary>The template the project was laid out from.</summary>
    internal ProjectTemplate Template => Options.SelectedTemplate;

    /// <summary>The full path of a file of the project, named with forward slashes.</summary>
    internal string PathOf(string file) => System.IO.Path.Combine(Path, file);

    /// <summary>Reads a file of the project, named with forward slashes.</summary>
    internal string Read(string file) => File.ReadAllText(PathOf(file));
}

/// <summary>
/// Lays out the template repository's working tree once for each entry of <see cref="_layouts"/>, and shares the
/// projects between the tests of a class. They are laid out at the same time, since most of the work is
/// rewriting C#, and a layout that fails fails only its own tests.
/// </summary>
public sealed class LaidOutProjects : IAsyncDisposable
{
    private static readonly ProjectNames _demoApp = new("DemoApp", "demo-app", "Demo App");

    /// <summary>Ports that are all different from the defaults, so that a default left behind is seen.</summary>
    private static readonly DevPorts _otherPorts = new(5439, 6389, 3010, 3021, 5030);

    /// <summary>
    /// What is laid out: the options and ports of each project, by the name its tests show. Add an entry to run
    /// every test over another combination. Each costs seconds, so one covers as much as it can: the project
    /// named <c>true</c>, a name JSON could take for a boolean, is also the one with every option on.
    /// </summary>
    private static readonly Dictionary<string, (CreateProjectArgument Options, ProjectNames Names, DevPorts Ports)> _layouts = new()
    {
        ["multi-tenant"] = (new() { Name = "demo-app", Template = "multi-tenant" }, _demoApp, DevPorts.Default),
        ["user-facing"] = (new() { Name = "demo-app", Template = "user-facing" }, _demoApp, DevPorts.Default),
        ["multi-tenant, every option"] = (new() { Name = "demo-app", Template = "multi-tenant", MultiLanguage = true, IncludeExamples = true }, _demoApp, _otherPorts),
        ["user-facing, every option, named true"] = (new() { Name = "true", Template = "user-facing", MultiLanguage = true, IncludeExamples = true }, new("True", "true", "True"), _otherPorts),
    };

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "efn-layout-" + Guid.NewGuid().ToString("N"));

    private readonly Dictionary<string, Task<LaidOutProject>> _projects;

    /// <summary>Starts every layout; a test waits only for the one it asks for.</summary>
    public LaidOutProjects()
    {
        var repository = Path.Combine(_directory, "repository");
        var copied = Task.Run(() => WorkingTree.CopyAsync(WorkingTree.TemplateRepository, repository));
        _projects = _layouts.ToDictionary(layout => layout.Key, layout => Task.Run(async () =>
        {
            await copied;
            var (options, names, ports) = layout.Value;
            var target = Path.Combine(_directory, layout.Key);
            await ProjectLayout.CreateAsync(repository, target, options, ports);
            var files = Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(target, file).Replace('\\', '/'))
                .Order(StringComparer.Ordinal);
            return new LaidOutProject(target, names, options, ports, [.. files]);
        }));
    }

    /// <summary>The name of every layout, for a test to run over.</summary>
    public static TheoryData<string> LayoutNames => [.. _layouts.Keys];

    /// <summary>The project laid out as the entry of <see cref="_layouts"/> with this name.</summary>
    internal Task<LaidOutProject> GetAsync(string name) => _projects[name];

    /// <summary>Deletes every project once no layout is still writing.</summary>
    public async ValueTask DisposeAsync()
    {
        await Task.WhenAll(_projects.Values).ContinueWith(_ => { }, TaskScheduler.Default);
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, true);
    }
}
