using System.Collections.Concurrent;
using System.Diagnostics;
using Backend.Features.Localization.Core;
using Microsoft.Extensions.Logging;

namespace Backend.Tests.Features.Localization.Core;

/// <summary>
/// Tests for <see cref="DiskLocalizationResourceStore"/>, the development store that reads the locale
/// files from a folder and reloads them when one is saved. Each test builds the store on a temporary
/// directory of its own, so nothing here touches the database or the real source folder.
/// </summary>
public class DiskLocalizationResourceStoreTests : IDisposable
{
    /// <summary>A debounce the tests never wait out, so only an explicit <c>Reload()</c> reloads.</summary>
    private static readonly TimeSpan NeverDebounce = TimeSpan.FromHours(1);

    private static readonly TimeSpan WatcherTimeout = TimeSpan.FromSeconds(15);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"easy-for-net-tests-{Guid.NewGuid():N}");
    private readonly CapturingLogger _logger = new();
    private readonly List<DiskLocalizationResourceStore> _stores = [];

    public DiskLocalizationResourceStoreTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void Edit_Is_Served_After_Reload()
    {
        WriteLocale("en", """{ "common": { "save": "Save" } }""");
        WriteLocale("fr", """{ "common": { "save": "Enregistrer" } }""");
        var store = CreateStore(NeverDebounce);

        WriteLocale("en", """{ "common": { "save": "Save now" } }""");

        store.Reload().Should().BeTrue();
        store.EnglishResources["common.save"].Should().Be("Save now");
        store.GetResources("en")!["common.save"].Should().Be("Save now");
        store.GetResources("fr")!["common.save"].Should().Be("Enregistrer");
    }

    [Fact]
    public async Task Edit_Is_Served_After_The_Watcher_Reloads()
    {
        WriteLocale("en", """{ "common": { "save": "Save" } }""");
        var store = CreateStore(TimeSpan.FromMilliseconds(50));

        WriteLocale("en", """{ "common": { "save": "Saved by the watcher" } }""");

        var stopwatch = Stopwatch.StartNew();
        while (store.EnglishResources["common.save"] != "Saved by the watcher" && stopwatch.Elapsed < WatcherTimeout)
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        store.EnglishResources["common.save"].Should().Be("Saved by the watcher",
            "the watcher should have reloaded the edited file within {0}", WatcherTimeout);
    }

    [Fact]
    public void Broken_Json_Keeps_The_Last_Good_Set()
    {
        WriteLocale("en", """{ "common": { "save": "Save" } }""");
        WriteLocale("fr", """{ "common": { "save": "Enregistrer" } }""");
        var store = CreateStore(NeverDebounce);

        WriteLocale("fr", """{ "common": { "save": "Enregistrer" """);

        store.Reload().Should().BeFalse();
        store.GetResources("fr")!["common.save"].Should().Be("Enregistrer");
        store.EnglishResources["common.save"].Should().Be("Save");
        _logger.Warnings.Should().Contain(message => message.Contains("fr.json"));
    }

    [Fact]
    public void Missing_English_Keeps_The_Last_Good_Set()
    {
        WriteLocale("en", """{ "common": { "save": "Save" } }""");
        var store = CreateStore(NeverDebounce);

        File.Delete(Path.Combine(_directory, "en.json"));

        store.Reload().Should().BeFalse();
        store.EnglishResources["common.save"].Should().Be("Save");
        _logger.Warnings.Should().Contain(message => message.Contains("en.json"));
    }

    [Fact]
    public void New_Culture_File_Is_Ignored_Until_Restart()
    {
        WriteLocale("en", """{ "common": { "save": "Save" } }""");
        var store = CreateStore(NeverDebounce);

        WriteLocale("de", """{ "common": { "save": "Speichern" } }""");

        store.Reload().Should().BeTrue();
        store.ShippedCultures.Should().BeEquivalentTo(["en"]);
        store.GetResources("de").Should().BeNull();
        store.TryCanonicalize("de").Should().BeNull();
        _logger.Informations.Should().Contain(message => message.Contains("de.json"));
    }

    [Fact]
    public void Disposed_Store_Does_Not_Reload()
    {
        WriteLocale("en", """{ "common": { "save": "Save" } }""");
        var store = CreateStore(NeverDebounce);

        store.Dispose();
        WriteLocale("en", """{ "common": { "save": "Changed" } }""");

        store.Reload().Should().BeFalse();
        store.EnglishResources["common.save"].Should().Be("Save");
    }

    [Fact]
    public void Shipped_Files_Read_From_Disk_Match_The_Embedded_Store()
    {
        foreach (var file in Directory.EnumerateFiles(ShippedResourcesDirectory(), "*.json"))
        {
            File.Copy(file, Path.Combine(_directory, Path.GetFileName(file)));
        }

        var store = CreateStore(NeverDebounce);
        var embedded = new LocalizationResourceStore();

        store.ShippedCultures.Should().BeEquivalentTo(embedded.ShippedCultures);
        store.EnglishResources.Should().Equal(embedded.EnglishResources);
        foreach (var culture in embedded.ShippedCultures)
        {
            store.GetResources(culture).Should().Equal(embedded.GetResources(culture), $"'{culture}' should read the same from disk as embedded");
            store.TryCanonicalize(culture.ToUpperInvariant()).Should().Be(embedded.TryCanonicalize(culture.ToUpperInvariant()));
        }
    }

    public void Dispose()
    {
        foreach (var store in _stores)
        {
            store.Dispose();
        }

        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private DiskLocalizationResourceStore CreateStore(TimeSpan debounce)
    {
        var store = new DiskLocalizationResourceStore(_directory, _logger, debounce);
        _stores.Add(store);
        return store;
    }

    private void WriteLocale(string culture, string json) => File.WriteAllText(Path.Combine(_directory, $"{culture}.json"), json);

    /// <summary>
    /// The real shipped locale folder, found by walking up from the test assembly's output directory to
    /// the backend folder that holds both <c>Tests</c> and <c>Source</c>.
    /// </summary>
    private static string ShippedResourcesDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "Source", "Features", "Localization", "Core", "Resources");
            if (File.Exists(Path.Combine(candidate, "en.json")))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"No shipped locale folder was found above '{AppContext.BaseDirectory}'.");
    }

    /// <summary>Records the messages logged at Information and Warning, so a test can see which file a log names.</summary>
    private sealed class CapturingLogger : ILogger
    {
        private readonly ConcurrentQueue<(LogLevel Level, string Message)> _entries = new();

        public IEnumerable<string> Warnings => _entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message);

        public IEnumerable<string> Informations => _entries.Where(entry => entry.Level == LogLevel.Information).Select(entry => entry.Message);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => _entries.Enqueue((logLevel, formatter(state, exception)));
    }
}