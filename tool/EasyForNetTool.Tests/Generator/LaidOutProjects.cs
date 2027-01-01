using EasyForNetTool.Generator;
using EasyForNetTool.Parsing;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// A project laid out from a real template, for tests that only read it.
/// </summary>
/// <param name="Path">The project's root.</param>
/// <param name="Options">The options it was laid out with.</param>
/// <param name="Ports">The ports it was laid out with.</param>
/// <param name="Files">
/// Every file layout produced, relative to the root with forward slashes, listed before any test could add one.
/// </param>
sealed record LaidOutProject(string Path, CreateProjectArgument Options, DevPorts Ports, IReadOnlyList<string> Files)
{
    /// <summary>The template the project was laid out from.</summary>
    internal ProjectTemplate Template => Options.SelectedTemplate;

    /// <summary>The full path of a file of the project, named with forward slashes.</summary>
    internal string PathOf(string file) => System.IO.Path.Combine(Path, file);

    /// <summary>Reads a file of the project, named with forward slashes.</summary>
    internal string Read(string file) => File.ReadAllText(PathOf(file));
}

/// <summary>
/// Lays out the template repository's working tree once for each entry of <see cref="Layouts"/>, and shares the
/// projects between the tests of a class. They are laid out at the same time, since most of the work is
/// rewriting C#, and a layout that fails fails only its own tests.
/// </summary>
public sealed class LaidOutProjects : IAsyncDisposable
{
    /// <summary>
    /// What is laid out: the options and ports of each project, by the name its tests show. Add an entry to run
    /// every test over another combination.
    /// </summary>
    private static readonly Dictionary<string, (CreateProjectArgument Options, DevPorts Ports)> Layouts = new()
    {
        ["multi-tenant"] = (new() { Name = "demo-app", Template = "multi-tenant" }, DevPorts.Default),
        ["user-facing"] = (new() { Name = "demo-app", Template = "user-facing" }, DevPorts.Default),
    };

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "efn-layout-" + Guid.NewGuid().ToString("N"));

    private readonly Dictionary<string, Task<LaidOutProject>> _projects;

    /// <summary>Starts every layout; a test waits only for the one it asks for.</summary>
    public LaidOutProjects()
    {
        var repository = Path.Combine(_directory, "repository");
        var copied = Task.Run(() => WorkingTree.CopyAsync(WorkingTree.TemplateRepository, repository));
        _projects = Layouts.ToDictionary(layout => layout.Key, layout => Task.Run(async () =>
        {
            await copied;
            var (options, ports) = layout.Value;
            var target = Path.Combine(_directory, layout.Key);
            await ProjectLayout.CreateAsync(repository, target, options, ports);
            var files = Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(target, file).Replace('\\', '/'))
                .Order(StringComparer.Ordinal);
            return new LaidOutProject(target, options, ports, [.. files]);
        }));
    }

    /// <summary>The name of every layout, for a test to run over.</summary>
    public static TheoryData<string> Names => [.. Layouts.Keys];

    /// <summary>The project laid out as the entry of <see cref="Layouts"/> with this name.</summary>
    internal Task<LaidOutProject> GetAsync(string name) => _projects[name];

    /// <summary>Deletes every project once no layout is still writing.</summary>
    public async ValueTask DisposeAsync()
    {
        await Task.WhenAll(_projects.Values).ContinueWith(_ => { }, TaskScheduler.Default);
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, true);
    }
}
