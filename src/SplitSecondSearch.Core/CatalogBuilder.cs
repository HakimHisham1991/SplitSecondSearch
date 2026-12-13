namespace SplitSecondSearch;

public sealed class IndexRequest
{
    public bool IncludeFixedVolumes { get; init; }
    public bool IncludeRemovableVolumes { get; init; }
    public bool PreferUsn { get; init; } = true;
    public List<string> FolderIndexes { get; init; } = [];
    public List<string> FileLists { get; init; } = [];
    public List<string> Exclude { get; init; } = [];
    public List<string>? SessionRoots { get; init; }
    public Dictionary<string, int>? RunCounts { get; init; }
}

public readonly record struct IndexProgress(string Detail, int Count, bool Done);

public static class CatalogBuilder
{
    public static LiveCatalog Build(IndexRequest request, IProgress<IndexProgress>? progress, CancellationToken cancellation)
    {
        var catalog = new LiveCatalog();
        var exclude = request.Exclude ?? [];
        var roots = ResolveRoots(request);
        var usedUsn = false;
        var usedWalk = false;

        foreach (var root in roots)
        {
            cancellation.ThrowIfCancellationRequested();
            if (CatalogFilters.IsExcluded(root, exclude))
                continue;

            var indexed = false;
            if (request.PreferUsn && IsVolumeRoot(root) && IsNtfs(root))
            {
                progress?.Report(new IndexProgress("Reading the USN journal on " + root, catalog.LiveCount, false));
                indexed = NtfsJournal.TryEnumerate(root, catalog, exclude, request.RunCounts, progress, cancellation, out var error);
                if (indexed)
                    usedUsn = true;
                else if (!string.IsNullOrEmpty(error))
                    progress?.Report(new IndexProgress(error, catalog.LiveCount, false));
            }

            if (!indexed)
            {
                progress?.Report(new IndexProgress("Walking " + root, catalog.LiveCount, false));
                DirectoryScanner.Walk(root, catalog, exclude, request.RunCounts, progress, cancellation);
                usedWalk = true;
            }
        }

        foreach (var list in request.FileLists)
        {
            cancellation.ThrowIfCancellationRequested();
            AddFileList(list, catalog, exclude, request.RunCounts, cancellation);
        }

        catalog.Method = usedUsn && usedWalk
            ? "USN journal and directory walk"
            : usedUsn
                ? "USN journal"
                : usedWalk
                    ? "Directory walk"
                    : request.FileLists.Count > 0 ? "File list" : "Empty";
        catalog.IndexedUtc = DateTime.UtcNow;
        progress?.Report(new IndexProgress(
            $"Index ready ({catalog.Method})",
            catalog.LiveCount,
            true));
        return catalog;
    }

    public static List<string> ResolveRoots(IndexRequest request)
    {
        if (request.SessionRoots is { Count: > 0 })
        {
            return request.SessionRoots
                .Where(static path => !string.IsNullOrWhiteSpace(path))
                .Select(static path => Path.GetFullPath(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var roots = new List<string>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady)
                    continue;
                if (drive.DriveType == DriveType.Fixed && request.IncludeFixedVolumes)
                    roots.Add(drive.RootDirectory.FullName);
                else if (drive.DriveType == DriveType.Removable && request.IncludeRemovableVolumes)
                    roots.Add(drive.RootDirectory.FullName);
            }
            catch
            {
                // A drive can disappear while it is being listed.
            }
        }

        foreach (var folder in request.FolderIndexes)
        {
            if (string.IsNullOrWhiteSpace(folder))
                continue;
            try
            {
                var full = Path.GetFullPath(folder);
                if (Directory.Exists(full))
                    roots.Add(full);
            }
            catch
            {
                // Ignore a folder the user can no longer reach.
            }
        }

        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool IsVolumeRoot(string path)
    {
        var full = Path.GetFullPath(path);
        return full.Length == 3 && full[1] == ':' && (full[2] == '\\' || full[2] == '/');
    }

    public static bool IsNtfs(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root))
                return false;
            return new DriveInfo(root).DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    static void AddFileList(string listPath, LiveCatalog catalog, IReadOnlyList<string> exclude, Dictionary<string, int>? runCounts, CancellationToken cancellation)
    {
        if (!File.Exists(listPath))
            return;
        foreach (var raw in File.ReadLines(listPath))
        {
            cancellation.ThrowIfCancellationRequested();
            var line = raw.Trim().Trim('"');
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            try
            {
                var full = Path.GetFullPath(line);
                if (CatalogFilters.IsExcluded(full, exclude))
                    continue;
                if (Directory.Exists(full))
                    DirectoryScanner.AddEntry(catalog, new DirectoryInfo(full), runCounts);
                else if (File.Exists(full))
                    DirectoryScanner.AddEntry(catalog, new FileInfo(full), runCounts);
            }
            catch
            {
                // Skip a bad line and keep the rest of the list.
            }
        }
    }
}

public static class CatalogFilters
{
    public static bool IsExcluded(string fullPath, IReadOnlyList<string> rules)
    {
        if (rules.Count == 0 || string.IsNullOrEmpty(fullPath))
            return false;
        var path = fullPath.Replace('/', '\\');
        foreach (var raw in rules)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var rule = raw.Trim().Replace('/', '\\').TrimEnd('\\');
            if (rule.Length == 0)
                continue;
            if (rule.Contains('\\'))
            {
                if (path.Equals(rule, StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith(rule + "\\", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            else
            {
                var index = 0;
                while ((index = path.IndexOf(rule, index, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    var startOk = index == 0 || path[index - 1] == '\\';
                    var end = index + rule.Length;
                    var endOk = end == path.Length || path[end] == '\\';
                    if (startOk && endOk)
                        return true;
                    index = Math.Max(end, index + 1);
                }
            }
        }

        return false;
    }
}

public static class DirectoryScanner
{
    public static void Walk(
        string root,
        LiveCatalog catalog,
        IReadOnlyList<string> exclude,
        Dictionary<string, int>? runCounts,
        IProgress<IndexProgress>? progress,
        CancellationToken cancellation)
    {
        var fullRoot = Path.GetFullPath(root);
        if (!Directory.Exists(fullRoot) || CatalogFilters.IsExcluded(fullRoot, exclude))
            return;

        var pending = new Stack<string>();
        pending.Push(fullRoot);
        var reported = 0;
        while (pending.Count > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            if (CatalogFilters.IsExcluded(dir, exclude))
                continue;

            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = false,
                    AttributesToSkip = 0,
                    ReturnSpecialDirectories = false
                });
            }
            catch
            {
                continue;
            }

            foreach (var entry in entries)
            {
                cancellation.ThrowIfCancellationRequested();
                if (CatalogFilters.IsExcluded(entry.FullName, exclude))
                    continue;
                try
                {
                    AddEntry(catalog, entry, runCounts);
                    if ((entry.Attributes & FileAttributes.ReparsePoint) == 0 &&
                        (entry.Attributes & FileAttributes.Directory) != 0)
                        pending.Push(entry.FullName);
                }
                catch
                {
                    // One unreadable entry should not stop the walk.
                }

                if (catalog.LiveCount - reported >= 2000)
                {
                    reported = catalog.LiveCount;
                    progress?.Report(new IndexProgress("Walking " + dir, reported, false));
                }
            }
        }
    }

    public static void AddEntry(LiveCatalog catalog, FileSystemInfo info, Dictionary<string, int>? runCounts)
    {
        var parent = Path.GetDirectoryName(info.FullName) ?? "";
        var item = new FileItem
        {
            DirectoryId = catalog.GetOrAddDirectory(parent),
            Name = info.Name,
            Attributes = info.Attributes,
            Size = info is FileInfo file ? file.Length : -1,
            ModifiedUtcTicks = ToUtcTicks(info.LastWriteTimeUtc),
            CreatedUtcTicks = ToUtcTicks(info.CreationTimeUtc),
            AccessedUtcTicks = ToUtcTicks(info.LastAccessTimeUtc)
        };
        var full = LiveCatalog.NormalizeFile(info.FullName);
        if (runCounts != null && runCounts.TryGetValue(full, out var runs))
            item.RunCount = runs;
        catalog.Add(item, full);
    }

    static long ToUtcTicks(DateTime value)
    {
        if (value.Year < 1601)
            return 0;
        return DateTime.SpecifyKind(value, DateTimeKind.Utc).Ticks;
    }
}
