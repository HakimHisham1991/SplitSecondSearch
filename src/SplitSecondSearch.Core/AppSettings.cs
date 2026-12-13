namespace SplitSecondSearch;

public sealed class Bookmark
{
    public string Name { get; set; } = "";
    public string Query { get; set; } = "";
    public bool MatchCase { get; set; }
    public bool WholeWord { get; set; }
    public bool MatchPath { get; set; }
    public bool Regex { get; set; }
    public bool MatchDiacritics { get; set; }
}

public sealed class HistoryEntry
{
    public string Query { get; set; } = "";
    public long UtcTicks { get; set; }
}

public sealed class AppSettings
{
    public bool MatchCase { get; set; }
    public bool MatchWholeWord { get; set; }
    public bool MatchPath { get; set; }
    public bool MatchDiacritics { get; set; }
    public bool Regex { get; set; }
    public bool FastAscii { get; set; } = true;
    public bool MatchPathOnSeparator { get; set; } = true;
    public bool SearchAsYouType { get; set; } = true;
    public bool Highlight { get; set; } = true;
    public bool HideResultsWhenEmpty { get; set; }
    public bool ExcludeHidden { get; set; }
    public bool ExcludeSystem { get; set; }
    public bool IncludeFixedVolumes { get; set; }
    public bool IncludeRemovableVolumes { get; set; }
    public string DatabaseFolder { get; set; } = "";
    public bool PreferUsn { get; set; } = true;
    public List<string> ExcludeFolders { get; set; } =
    [
        "System Volume Information",
        "$Recycle.Bin"
    ];
    public List<string> FolderIndexes { get; set; } = [];
    public List<string> FileLists { get; set; } = [];
    public bool RunInBackground { get; set; }
    public bool ShowTray { get; set; }
    public bool SingleInstance { get; set; } = true;
    public bool CloseOnExecute { get; set; }
    public bool AlwaysOnTop { get; set; }
    public bool StartWithWindows { get; set; }
    public string Hotkey { get; set; } = "Ctrl+Shift+F";
    public string InstanceName { get; set; } = "";
    public double TextSize { get; set; } = 13;
    public bool StatusBar { get; set; } = true;
    public bool CompressDatabase { get; set; } = true;
    public bool HttpEnabled { get; set; }
    public int HttpPort { get; set; } = 8080;
    public bool SearchHistoryEnabled { get; set; } = true;
    public int SearchHistoryDays { get; set; } = 90;
    public bool RunHistoryEnabled { get; set; } = true;
    public string Filter { get; set; } = "Everything";
    public string SortColumn { get; set; } = "Name";
    public bool SortAscending { get; set; } = true;
    public List<string> VisibleColumns { get; set; } =
    [
        "Name", "Path", "Size", "DateModified"
    ];
    public double WindowLeft { get; set; }
    public double WindowTop { get; set; }
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    public List<Bookmark> Bookmarks { get; set; } = [];
    public List<HistoryEntry> SearchHistory { get; set; } = [];

    public SearchOptions ToSearchOptions() => new()
    {
        MatchCase = MatchCase,
        WholeWord = MatchWholeWord,
        MatchPath = MatchPath,
        Regex = Regex,
        MatchDiacritics = MatchDiacritics,
        FastAscii = FastAscii,
        MatchPathOnSeparator = MatchPathOnSeparator,
        ExcludeHidden = ExcludeHidden,
        ExcludeSystem = ExcludeSystem,
        HideWhenEmpty = HideResultsWhenEmpty,
        Preset = string.IsNullOrWhiteSpace(Filter) ? "Everything" : Filter
    };
}

public static class PortablePaths
{
    public static string AppRoot
    {
        get
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
                return AppContext.BaseDirectory;
            return Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory;
        }
    }
    public static string DefaultDatabaseDirectory => Path.Combine(AppRoot, "Database");
    public static string SettingsPath => Path.Combine(DefaultDatabaseDirectory, "settings.json");
    public static string RunCountsPath => Path.Combine(DefaultDatabaseDirectory, "run-counts.json");

    public static string ResolveDatabaseDirectory(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.DatabaseFolder))
            return DefaultDatabaseDirectory;
        return Path.GetFullPath(settings.DatabaseFolder);
    }

    public static string CatalogFile(AppSettings settings) =>
        Path.Combine(ResolveDatabaseDirectory(settings), "SplitSecondSearch.db");

    public static void Ensure() => Directory.CreateDirectory(DefaultDatabaseDirectory);
}

public static class SettingsStore
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static AppSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path))
                return new AppSettings();
            var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json);
            return loaded ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static void Save(string path, AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Json));
        File.Move(tmp, path, overwrite: true);
    }
}

public sealed class RunHistory
{
    readonly Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);
    readonly object _gate = new();

    public int Get(string path)
    {
        lock (_gate)
            return _counts.TryGetValue(path, out var count) ? count : 0;
    }

    public int Increment(string path)
    {
        lock (_gate)
        {
            _counts.TryGetValue(path, out var count);
            count++;
            _counts[path] = count;
            return count;
        }
    }

    public void Stamp(LiveCatalog catalog)
    {
        lock (_gate)
        {
            if (_counts.Count == 0)
                return;
            foreach (var item in catalog.Items)
            {
                var full = LiveCatalog.Combine(
                    (uint)item.DirectoryId < (uint)catalog.Directories.Count
                        ? catalog.Directories[item.DirectoryId]
                        : "",
                    item.Name);
                if (_counts.TryGetValue(full, out var count))
                    item.RunCount = count;
            }
        }
    }

    public Dictionary<string, int> Snapshot()
    {
        lock (_gate)
            return new Dictionary<string, int>(_counts, StringComparer.OrdinalIgnoreCase);
    }

    public void Load(string path)
    {
        try
        {
            if (!File.Exists(path))
                return;
            var map = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(path));
            if (map == null)
                return;
            lock (_gate)
            {
                _counts.Clear();
                foreach (var pair in map)
                    _counts[pair.Key] = pair.Value;
            }
        }
        catch
        {
            // A damaged run-count file should not block search.
        }
    }

    public void Save(string path)
    {
        Dictionary<string, int> copy;
        lock (_gate)
            copy = new Dictionary<string, int>(_counts, StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(copy));
        File.Move(tmp, path, overwrite: true);
    }
}
