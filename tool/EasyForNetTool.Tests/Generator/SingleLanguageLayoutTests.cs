using EasyForNetTool.Generator;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Tests for the locales <see cref="ProjectLayout"/> keeps in a single-language project, over templates changed in
/// ways the real ones are not. They are apart from <see cref="ProjectLayoutTests"/> so that they do not wait for its projects.
/// </summary>
public sealed class SingleLanguageLayoutTests : IDisposable
{
    /// <summary>The API's resource files, in the folder of its projects.</summary>
    private const string Resources = "Source/Features/Localization/Core/Resources";

    /// <summary>The web app's list of locales, in the folder that holds both applications.</summary>
    private const string LocaleConfig = "frontend/web/i18n/config.ts";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "efn-layout-" + Guid.NewGuid().ToString("N"));

    /// <summary>Deletes the repository and the project of a test.</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, true);
    }

    /// <summary>
    /// Tests that a single-language project loses a locale the generator has never heard of, from the API and the web app.
    /// </summary>
    [Fact]
    public async Task Should_Remove_A_Locale_The_Generator_Does_Not_Know()
    {
        var repository = await SmallRepositoryAsync();
        var resources = Path.Combine(repository, "src", "multi-tenant", "backend", Resources);
        File.Copy(Path.Combine(resources, "en.json"), Path.Combine(resources, "tlh.json"));
        var config = Path.Combine(repository, "src", "multi-tenant", LocaleConfig);
        await File.WriteAllTextAsync(config, "export const i18nConfig = { locales: ['en', 'tlh'] } as const", TestContext.Current.CancellationToken);
        var target = Path.Combine(_directory, "demo-app");

        await ProjectLayout.CreateAsync(repository, target, new() { Name = "demo-app" }, DevPorts.Default);

        Assert.Equal(["en.json"], Directory.GetFiles(Path.Combine(target, "src", "backend", Resources)).Select(Path.GetFileName));
        Assert.Equal(
            "export const i18nConfig = { locales: ['en'] } as const",
            await File.ReadAllTextAsync(Path.Combine(target, "src", LocaleConfig), TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Tests that a single-language project is refused, naming the file, when the web app's locale list is not where
    /// the generator looks for it, so the web app never routes languages the API does not have.
    /// </summary>
    [Theory]
    [InlineData("export const i18nConfig = { locales: shippedLocales } as const")]
    [InlineData(null)]
    public async Task Should_Fail_When_The_Web_Locale_List_Is_Missing(string? config)
    {
        var repository = await SmallRepositoryAsync();
        var path = Path.Combine(repository, "src", "multi-tenant", LocaleConfig);
        if (config is null)
            File.Delete(path);
        else
            await File.WriteAllTextAsync(path, config, TestContext.Current.CancellationToken);
        var target = Path.Combine(_directory, "demo-app");

        var exception = await Assert.ThrowsAsync<UserFriendlyException>(
            () => ProjectLayout.CreateAsync(repository, target, new() { Name = "demo-app" }, DevPorts.Default));

        Assert.Contains("src/frontend/web/i18n/config.ts", exception.Message);
        Assert.False(Directory.Exists(target));
    }

    /// <summary>
    /// Copies the working tree to a repository a test may change, without the C# files layout does not ask for by
    /// name: rewriting them is most of a layout's time.
    /// </summary>
    /// <returns>The repository's root.</returns>
    private async Task<string> SmallRepositoryAsync()
    {
        var repository = Path.Combine(_directory, "repository");
        await WorkingTree.CopyAsync(WorkingTree.TemplateRepository, repository);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(repository, "src"), "*.cs", SearchOption.AllDirectories).ToList())
            if (Path.GetFileName(file) is not ("Meta.cs" or "Program.cs" or "FeatureDependencyTests.cs"))
                File.Delete(file);
        return repository;
    }
}
