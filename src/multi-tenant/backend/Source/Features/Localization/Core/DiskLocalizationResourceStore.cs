namespace Backend.Features.Localization.Core;

/// <summary>
/// Development <see cref="ILocalizationResourceStore"/> that reads the locale JSON files straight from
/// the source folder and reloads them when one is saved, so a translation edit is served without a
/// rebuild or restart. The cultures found at startup are fixed for the process's lifetime: a reload
/// re-reads only their files, and a culture file added later waits for a restart. A reload that fails
/// - broken JSON, a startup culture's file gone - keeps serving the last good snapshot.
/// </summary>
/// <remarks>
/// Every read is answered from one immutable <see cref="LocalizationSnapshot"/> held in a volatile
/// field and replaced whole, so a reader never sees half of a reload. Saves arrive as bursts of
/// watcher events (an editor's temporary file, a rename, several writes), so a reload waits until no
/// event has arrived for the debounce interval. Each snapshot's content hash is its
/// <see cref="Version"/>; a reload that leaves it unchanged - a save of identical content - publishes
/// nothing and wakes no <see cref="WaitForChangeAsync"/> waiter.
/// </remarks>
[NoDirectUse]
public sealed class DiskLocalizationResourceStore : ILocalizationResourceStore, ILocalizationResourceChanges, IDisposable
{
    private const string FileExtension = ".json";

    private static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(300);

    private readonly string _directory;
    private readonly ILogger _logger;
    private readonly TimeSpan _debounce;
    private readonly IReadOnlyCollection<string> _cultures;
    private readonly HashSet<string> _reportedNewCultures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();
    private readonly Timer _debounceTimer;
    private readonly FileSystemWatcher? _watcher;
    private volatile LocalizationSnapshot _snapshot;
    private volatile string _version;
    private TaskCompletionSource<string> _changed = NewChangeSignal();
    private bool _disposed;

    /// <summary>
    /// Loads every <c>*.json</c> file in <paramref name="directory"/> and starts watching it. A file that
    /// does not parse, or a directory without <c>en.json</c>, stops startup exactly as a broken embedded
    /// resource would; a watcher the operating system refuses only turns reloading off.
    /// </summary>
    public DiskLocalizationResourceStore(string directory, ILogger logger, TimeSpan? debounce = null)
    {
        _directory = Path.GetFullPath(directory);
        _logger = logger;
        _debounce = debounce ?? DefaultDebounce;

        _snapshot = LocalizationResourceParser.Parse(CultureFilesOnDisk().Select(SourceFor), _directory);
        _cultures = _snapshot.Cultures;
        _version = _snapshot.ComputeVersion();

        _debounceTimer = new Timer(_ => Reload(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _watcher = StartWatcher();
    }

    /// <inheritdoc />
    public IReadOnlyCollection<string> ShippedCultures => _cultures;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string>? GetResources(string culture) => _snapshot.Get(culture);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> EnglishResources => _snapshot.English;

    /// <inheritdoc />
    public string? TryCanonicalize(string culture) => _snapshot.Canonicalize(culture);

    /// <inheritdoc />
    public string Version => _version;

    /// <inheritdoc />
    public Task<string> WaitForChangeAsync(string knownVersion, CancellationToken cancellationToken)
    {
        Task<string> changed;
        lock (_gate)
        {
            if (_disposed)
            {
                return Task.FromCanceled<string>(new CancellationToken(canceled: true));
            }

            if (!string.Equals(_version, knownVersion, StringComparison.Ordinal))
            {
                return Task.FromResult(_version);
            }

            changed = _changed.Task;
        }

        return changed.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Re-reads the startup cultures' files and, when every one parses, serves the new snapshot.
    /// Returns <see langword="false"/> - keeping the last good snapshot and logging a warning naming
    /// the file - when a file is missing or broken, and after the store is disposed. The watcher calls
    /// this once its events settle; tests call it directly.
    /// </summary>
    internal bool Reload()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }

            try
            {
                var missing = _cultures.Select(PathFor).FirstOrDefault(path => !File.Exists(path));
                if (missing is not null)
                {
                    _logger.LogWarning("The locale file {Path} is missing; still serving the translations loaded before it went.", missing);
                    return false;
                }

                Publish(LocalizationResourceParser.Parse(_cultures.Select(SourceFor), _directory));
                ReportNewCultures();
                return true;
            }
            catch (LocalizationResourceException exception)
            {
                _logger.LogWarning(exception, "The locale file {Path} could not be loaded; still serving the last translations that did.",
                    exception.ResourceSource);
                return false;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(exception, "The locale folder {Directory} could not be read; still serving the last translations loaded from it.",
                    _directory);
                return false;
            }
        }
    }

    /// <summary>
    /// Stops watching and cancels every pending <see cref="WaitForChangeAsync"/>; nothing reloads after
    /// this returns.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _changed.TrySetCanceled();
        }

        _watcher?.Dispose();
        _debounceTimer.Dispose();
    }

    /// <summary>
    /// Makes <paramref name="snapshot"/> the one every read is answered from and wakes every
    /// <see cref="WaitForChangeAsync"/> waiter with its version - unless its content is what is served
    /// already, when nothing changes. The single point a new snapshot enters the store, called under
    /// <see cref="_gate"/>.
    /// </summary>
    private void Publish(LocalizationSnapshot snapshot)
    {
        var version = snapshot.ComputeVersion();
        if (string.Equals(version, _version, StringComparison.Ordinal))
        {
            _logger.LogDebug("The locale files in {Directory} were saved unchanged.", _directory);
            return;
        }

        _snapshot = snapshot;
        _version = version;

        // Swapped before it is completed, so a waiter woken by it that asks again waits for the next
        // change rather than being handed this one twice. Its continuations run asynchronously, never
        // inline under the gate.
        var changed = _changed;
        _changed = NewChangeSignal();
        changed.TrySetResult(version);

        _logger.LogInformation("Reloaded the locale files in {Directory}.", _directory);
    }

    private static TaskCompletionSource<string> NewChangeSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Logs, once per culture, a locale file added since startup - serving it needs a restart.</summary>
    private void ReportNewCultures()
    {
        foreach (var culture in CultureFilesOnDisk())
        {
            if (!_cultures.Contains(culture, StringComparer.OrdinalIgnoreCase) && _reportedNewCultures.Add(culture))
            {
                _logger.LogInformation("The locale file {Path} was added after startup; restart the API to serve it.", PathFor(culture));
            }
        }
    }

    /// <summary>The culture codes of the <c>*.json</c> files in the directory now, in ordinal order.</summary>
    private IEnumerable<string> CultureFilesOnDisk()
        => Directory.EnumerateFiles(_directory, $"*{FileExtension}", SearchOption.TopDirectoryOnly)
            .Where(path => string.Equals(Path.GetExtension(path), FileExtension, StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Order(StringComparer.Ordinal);

    private string PathFor(string culture) => Path.Combine(_directory, culture + FileExtension);

    /// <summary>
    /// The parser input for one culture's file, opened so an editor still holding it for writing or
    /// replacing it does not make the read fail.
    /// </summary>
    private LocalizationResourceSource SourceFor(string culture)
    {
        var path = PathFor(culture);
        return new LocalizationResourceSource(
            culture,
            () => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete),
            path);
    }

    /// <summary>
    /// Watches the directory for any change to a <c>*.json</c> file, or answers <see langword="null"/>
    /// - with reloading off and a warning logged - when the operating system refuses a watcher (an
    /// exhausted inotify limit, a file system that does not support it).
    /// </summary>
    private FileSystemWatcher? StartWatcher()
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(_directory, $"*{FileExtension}")
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
            };
            watcher.Changed += OnFileChanged;
            watcher.Created += OnFileChanged;
            watcher.Deleted += OnFileChanged;
            watcher.Renamed += OnFileChanged;
            watcher.Error += OnWatcherError;
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException
                                              or ArgumentException or InvalidOperationException)
        {
            watcher?.Dispose();
            _logger.LogWarning(exception,
                "The locale folder {Directory} cannot be watched; translation edits will be served only after a restart.", _directory);
            return null;
        }
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e) => ScheduleReload();

    /// <summary>A watcher error (an overflowed event buffer, say) may have dropped a change, so it reloads too.</summary>
    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        _logger.LogWarning(e.GetException(), "Watching the locale folder {Directory} reported an error; reloading it.", _directory);
        ScheduleReload();
    }

    /// <summary>Starts, or restarts, the debounce interval a reload waits out.</summary>
    private void ScheduleReload()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _debounceTimer.Change(_debounce, Timeout.InfiniteTimeSpan);
            }
        }
    }
}