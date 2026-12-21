namespace FolderWall.Core.Services;

public sealed class FolderMonitor : IDisposable
{
    private readonly object _gate = new();
    private readonly TimeSpan _debounceDelay;
    private FileSystemWatcher? _watcher;
    private Timer? _debounce;
    private string? _pendingReason;
    private bool _disposed;

    public event Action<string>? ChangeDetected;
    public event Action<Exception>? WatcherError;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _watcher is not null;
            }
        }
    }

    public string? FolderPath { get; private set; }

    public FolderMonitor(TimeSpan? debounceDelay = null)
    {
        _debounceDelay = debounceDelay ?? TimeSpan.FromMilliseconds(1500);
    }

    public void Start(string folderPath)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(FolderMonitor));
            }

            StopCore();

            if (!Directory.Exists(folderPath))
            {
                throw new DirectoryNotFoundException($"Cartella da monitorare non trovata: {folderPath}");
            }

            _debounce = new Timer(OnDebounceElapsed, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _watcher = new FileSystemWatcher(folderPath)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                               NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                InternalBufferSize = 64 * 1024,
                Filter = "*"
            };
            _watcher.Created += OnCreated;
            _watcher.Changed += OnChanged;
            _watcher.Deleted += OnDeleted;
            _watcher.Renamed += OnRenamed;
            _watcher.Error += OnWatcherError;
            FolderPath = folderPath;
            _watcher.EnableRaisingEvents = true;
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            StopCore();
        }
    }

    private void StopCore()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Created -= OnCreated;
            _watcher.Changed -= OnChanged;
            _watcher.Deleted -= OnDeleted;
            _watcher.Renamed -= OnRenamed;
            _watcher.Error -= OnWatcherError;
            _watcher.Dispose();
            _watcher = null;
        }

        _debounce?.Dispose();
        _debounce = null;
        _pendingReason = null;
        FolderPath = null;
    }

    private void OnCreated(object sender, FileSystemEventArgs e) => Schedule($"Creato: {e.FullPath}");
    private void OnChanged(object sender, FileSystemEventArgs e) => Schedule($"Modificato: {e.FullPath}");
    private void OnDeleted(object sender, FileSystemEventArgs e) => Schedule($"Eliminato: {e.FullPath}");
    private void OnRenamed(object sender, RenamedEventArgs e) => Schedule($"Rinominato: {e.OldFullPath} -> {e.FullPath}");

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        Schedule("Errore del monitoraggio: eseguita scansione completa di controllo.");
        try
        {
            WatcherError?.Invoke(e.GetException());
        }
        catch
        {
            // Ignora.
        }
    }

    private void Schedule(string reason)
    {
        lock (_gate)
        {
            if (_disposed || _debounce is null)
            {
                return;
            }

            _pendingReason = reason;
            try
            {
                _debounce.Change(_debounceDelay, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                // Il monitor e stato fermato nel frattempo.
            }
        }
    }

    private void OnDebounceElapsed(object? state)
    {
        string? reason;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            reason = _pendingReason;
            _pendingReason = null;
        }

        if (reason is not null)
        {
            try
            {
                ChangeDetected?.Invoke(reason);
            }
            catch
            {
                // Un errore del gestore non deve terminare il thread del timer.
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            StopCore();
        }
    }
}
