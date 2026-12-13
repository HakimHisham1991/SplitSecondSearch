using System.IO;
using System.Windows.Threading;

namespace SplitSecondSearch;

public sealed class IndexService : IDisposable
{
    readonly RunHistory _runs;
    readonly List<string> _sessionRoots;
    readonly List<FileSystemWatcher> _watchers = [];
    CancellationTokenSource? _build;
    int _generation;
    int _refreshPending;

    public IndexService(AppSettings settings, RunHistory runs, List<string> sessionRoots)
    {
        Settings = settings;
        _runs = runs;
        _sessionRoots = sessionRoots;
    }

    public AppSettings Settings { get; set; }
    public LiveCatalog Current { get; private set; } = new();
    public bool IsIndexing { get; private set; }
    public string Status { get; private set; } = "Starting";
    public string Log { get; private set; } = "";
    public event Action? Updated;
    public event Action? StatusChanged;

    public void Start()
    {
        LoadSaved();
        ApplyHttp();
        if (_sessionRoots.Count > 0)
            Rebuild();
        else
            StartWatchers(CatalogBuilder.ResolveRoots(CreateRequest()));
    }

    public void Reload()
    {
        LoadSaved();
        StopWatchers();
        if (_sessionRoots.Count == 0)
            StartWatchers(CatalogBuilder.ResolveRoots(CreateRequest()));
    }

    void LoadSaved()
    {
        var loaded = CatalogStore.TryLoad(PortablePaths.CatalogFile(Settings));
        if (loaded != null)
        {
            Current = loaded;
            Status = "Loaded " + loaded.LiveCount.ToString("N0") + " names from the saved index";
        }
        else if (Settings.FolderIndexes.Count == 0 && _sessionRoots.Count == 0)
        {
            Current = new LiveCatalog();
            Status = "Add folders to index. Startup does not scan the disks.";
        }
        else
        {
            Current = new LiveCatalog();
            Status = "No saved index yet. Rebuild to scan the folders you added.";
        }

        Note(Status);
        Updated?.Invoke();
    }

    public void Rebuild()
    {
        _build?.Cancel();
        _build = new CancellationTokenSource();
        var token = _build.Token;
        var generation = Interlocked.Increment(ref _generation);
        IsIndexing = true;
        SetStatus("Indexing…");
        var request = CreateRequest();
        var progress = new Progress<IndexProgress>(p =>
        {
            if (generation != _generation)
                return;
            SetStatus(p.Detail + " — " + p.Count.ToString("N0"));
        });

        _ = Task.Run(() =>
        {
            try
            {
                var catalog = CatalogBuilder.Build(request, progress, token);
                token.ThrowIfCancellationRequested();
                _runs.Stamp(catalog);
                try
                {
                    CatalogStore.Save(PortablePaths.CatalogFile(Settings), catalog, Settings.CompressDatabase);
                }
                catch (Exception ex)
                {
                    Note("Could not save the index: " + ex.Message);
                }

                Dispatch(() =>
                {
                    if (generation != _generation)
                        return;
                    StopWatchers();
                    Current = catalog;
                    IsIndexing = false;
                    SetStatus(catalog.LiveCount.ToString("N0") + " items · " + catalog.Method);
                    StartWatchers(CatalogBuilder.ResolveRoots(request));
                    Updated?.Invoke();
                });
            }
            catch (OperationCanceledException)
            {
                Dispatch(() =>
                {
                    if (generation == _generation)
                        IsIndexing = false;
                });
            }
            catch (Exception ex)
            {
                Dispatch(() =>
                {
                    if (generation != _generation)
                        return;
                    IsIndexing = false;
                    SetStatus(ex.Message);
                });
            }
        }, token);
    }

    public void StopIndexing() => _build?.Cancel();

    public IndexRequest CreateRequest() => new()
    {
        IncludeFixedVolumes = false,
        IncludeRemovableVolumes = false,
        PreferUsn = Settings.PreferUsn,
        FolderIndexes = Settings.FolderIndexes.ToList(),
        FileLists = Settings.FileLists.ToList(),
        Exclude = ExcludeList(),
        SessionRoots = _sessionRoots.Count == 0 ? null : _sessionRoots,
        RunCounts = _runs.Snapshot()
    };

    List<string> ExcludeList()
    {
        var rules = new List<string>(Settings.ExcludeFolders);
        AddExclude(rules, PortablePaths.DefaultDatabaseDirectory);
        AddExclude(rules, PortablePaths.ResolveDatabaseDirectory(Settings));
        return rules;
    }

    static void AddExclude(List<string> rules, string path)
    {
        if (!rules.Contains(path, StringComparer.OrdinalIgnoreCase))
            rules.Add(path);
    }

    public void AddPath(string fullPath)
    {
        try
        {
            if (CatalogFilters.IsExcluded(fullPath, ExcludeList()))
                return;
            if (Directory.Exists(fullPath))
                DirectoryScanner.AddEntry(Current, new DirectoryInfo(fullPath), null);
            else if (File.Exists(fullPath))
                DirectoryScanner.AddEntry(Current, new FileInfo(fullPath), null);
        }
        catch
        {
            // The file can vanish between the notification and the stat.
        }
    }

    void StartWatchers(IEnumerable<string> roots)
    {
        foreach (var root in roots)
        {
            try
            {
                if (!Directory.Exists(root))
                    continue;
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size |
                                   NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.Attributes,
                    InternalBufferSize = 64 * 1024,
                    EnableRaisingEvents = true
                };
                watcher.Created += (_, e) => OnCreated(e.FullPath);
                watcher.Deleted += (_, e) => OnDeleted(e.FullPath);
                watcher.Changed += (_, e) => OnChanged(e.FullPath);
                watcher.Renamed += (_, e) => OnRenamed(e.OldFullPath, e.FullPath);
                watcher.Error += (_, _) => SetStatus("Some file changes were missed. Rebuild the index to catch up.");
                _watchers.Add(watcher);
            }
            catch
            {
                // A root can refuse change notifications and still stay searchable.
            }
        }
    }

    void OnCreated(string fullPath)
    {
        AddPath(fullPath);
        QueueRefresh();
    }

    void OnDeleted(string fullPath)
    {
        Current.MarkDeleted(fullPath);
        QueueRefresh();
    }

    void OnChanged(string fullPath)
    {
        try
        {
            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
                return;
            var info = Directory.Exists(fullPath)
                ? (FileSystemInfo)new DirectoryInfo(fullPath)
                : new FileInfo(fullPath);
            var size = info is FileInfo file ? file.Length : -1;
            Current.UpdateMetadata(
                fullPath,
                size,
                info.LastWriteTimeUtc.Ticks,
                info.CreationTimeUtc.Ticks,
                info.LastAccessTimeUtc.Ticks,
                info.Attributes);
            QueueRefresh();
        }
        catch
        {
            // Ignore a change for a file that is already gone.
        }
    }

    void OnRenamed(string oldPath, string newPath)
    {
        Current.ApplyRename(oldPath, newPath);
        QueueRefresh();
    }

    void QueueRefresh()
    {
        if (Interlocked.Exchange(ref _refreshPending, 1) == 1)
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350);
            }
            catch
            {
                return;
            }

            Interlocked.Exchange(ref _refreshPending, 0);
            Dispatch(() => Updated?.Invoke());
        });
    }

    void StopWatchers()
    {
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }

        _watchers.Clear();
    }

    void SetStatus(string text)
    {
        Status = text;
        Note(text);
        Dispatch(() => StatusChanged?.Invoke());
    }

    void Note(string text)
    {
        var line = DateTime.Now.ToString("HH:mm:ss ") + text;
        Log = Log.Length == 0 ? line : Log + Environment.NewLine + line;
        var extra = Log.Length - 12000;
        if (extra > 0)
            Log = Log[extra..];
    }

    static void Dispatch(Action action)
    {
        var app = System.Windows.Application.Current;
        if (app == null)
            return;
        if (app.Dispatcher.CheckAccess())
            action();
        else
            app.Dispatcher.BeginInvoke(action, DispatcherPriority.Background);
    }

    public void ApplyHttp()
    {
        _http?.Stop();
        if (!Settings.HttpEnabled)
            return;

        try
        {
            _http ??= new LocalSearchServer();
            _http.Start(Settings.HttpPort, query =>
            {
                var view = Current.View();
                var hit = Searcher.Search(view, query, Settings.ToSearchOptions(), 500);
                _httpView = view;
                return hit;
            }, _ => _httpView);
            Note("HTTP search is at http://127.0.0.1:" + Settings.HttpPort + "/");
        }
        catch (Exception ex)
        {
            SetStatus("HTTP search did not start: " + ex.Message);
        }
    }

    LocalSearchServer? _http;
    CatalogView? _httpView;

    public void Dispose()
    {
        _build?.Cancel();
        StopWatchers();
        _http?.Dispose();
    }
}
