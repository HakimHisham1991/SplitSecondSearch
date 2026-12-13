namespace SplitSecondSearch;

public sealed class FileItem
{
    public int DirectoryId;
    public string Name = "";
    public long Size = -1;
    public long ModifiedUtcTicks;
    public long CreatedUtcTicks;
    public long AccessedUtcTicks;
    public FileAttributes Attributes;
    public int RunCount;
    public bool IsDeleted;

    public bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;
}

public sealed class CatalogView
{
    public CatalogView(string[] directories, FileItem[] items, string method, DateTime indexedUtc)
    {
        Directories = directories;
        Items = items;
        Method = method;
        IndexedUtc = indexedUtc;
    }

    public string[] Directories { get; }
    public FileItem[] Items { get; }
    public string Method { get; }
    public DateTime IndexedUtc { get; }
    PackedText? _packed;

    internal PackedText Packed() => _packed ??= PackedText.Build(this);

    public string DirectoryOf(FileItem item)
    {
        if ((uint)item.DirectoryId >= (uint)Directories.Length)
            return "";
        return Directories[item.DirectoryId];
    }

    public string FullPath(FileItem item) => LiveCatalog.Combine(DirectoryOf(item), item.Name);
}

/// <summary>
/// In-memory file index. Directory slots are append-only except for renames,
/// which replace a path string in place so children keep a valid directory id.
/// </summary>
public sealed class LiveCatalog
{
    readonly Dictionary<string, int> _dirIds = new(StringComparer.OrdinalIgnoreCase);
    readonly object _gate = new();
    CatalogView? _cachedView;

    public List<string> Directories { get; } = [];
    public List<FileItem> Items { get; } = [];
    public Dictionary<string, int> PathIndex { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int LiveCount { get; private set; }
    public string Method { get; set; } = "";
    public DateTime IndexedUtc { get; set; } = DateTime.UtcNow;

    public CatalogView View()
    {
        lock (_gate)
        {
            if (_cachedView != null)
                return _cachedView;
            _cachedView = new CatalogView(Directories.ToArray(), Items.ToArray(), Method, IndexedUtc);
            return _cachedView;
        }
    }

    void Touch() => _cachedView = null;

    public int GetOrAddDirectory(string path) => AddDirectory(NormalizeDir(path));

    public int AddDirectoryRaw(string path) => AddDirectory(path ?? "");

    int AddDirectory(string path)
    {
        if (_dirIds.TryGetValue(path, out var id))
            return id;
        id = Directories.Count;
        Directories.Add(path);
        _dirIds[path] = id;
        Touch();
        return id;
    }

    public void Add(FileItem item, string fullPath)
    {
        lock (_gate)
            AddUnlocked(item, fullPath);
    }

    void AddUnlocked(FileItem item, string fullPath)
    {
        fullPath = NormalizeFile(fullPath);
        if (PathIndex.TryGetValue(fullPath, out var existing))
        {
            var prior = Items[existing];
            prior.IsDeleted = false;
            prior.Size = item.Size;
            prior.Attributes = item.Attributes;
            prior.ModifiedUtcTicks = item.ModifiedUtcTicks;
            prior.CreatedUtcTicks = item.CreatedUtcTicks;
            prior.AccessedUtcTicks = item.AccessedUtcTicks;
            prior.Name = item.Name;
            prior.DirectoryId = item.DirectoryId;
            if (item.RunCount > prior.RunCount)
                prior.RunCount = item.RunCount;
            Touch();
            return;
        }

        var index = Items.Count;
        Items.Add(item);
        PathIndex[fullPath] = index;
        LiveCount++;
        Touch();
    }

    public void MarkDeleted(string fullPath)
    {
        lock (_gate)
        {
            fullPath = NormalizeFile(fullPath);
            if (!PathIndex.Remove(fullPath, out var index))
                return;
            if (!Items[index].IsDeleted)
            {
                Items[index].IsDeleted = true;
                LiveCount = Math.Max(0, LiveCount - 1);
            }
        }
    }

    public void UpdateMetadata(string fullPath, long size, long modifiedUtc, long createdUtc, long accessedUtc, FileAttributes attributes)
    {
        lock (_gate)
        {
            fullPath = NormalizeFile(fullPath);
            if (!PathIndex.TryGetValue(fullPath, out var index))
                return;
            var item = Items[index];
            item.Size = size;
            item.ModifiedUtcTicks = modifiedUtc;
            item.CreatedUtcTicks = createdUtc;
            item.AccessedUtcTicks = accessedUtc;
            item.Attributes = attributes;
        }
    }

    public void ApplyRename(string oldPath, string newPath)
    {
        lock (_gate)
        {
            oldPath = NormalizeFile(oldPath);
            newPath = NormalizeFile(newPath);
            if (PathIndex.TryGetValue(oldPath, out var index))
            {
                var item = Items[index];
                var parent = Path.GetDirectoryName(newPath);
                item.Name = Path.GetFileName(newPath);
                item.DirectoryId = GetOrAddDirectory(parent ?? "");
            }

            RetargetDirectories(oldPath, newPath);
            RebuildPathIndex();
            Touch();
        }
    }

    public void AddUnderLock(FileItem item, string fullPath)
    {
        lock (_gate)
            Add(item, fullPath);
    }

    void RetargetDirectories(string oldPrefix, string newPrefix)
    {
        oldPrefix = NormalizeDir(oldPrefix);
        newPrefix = NormalizeDir(newPrefix);
        if (oldPrefix.Length == 0 || oldPrefix.Equals(newPrefix, StringComparison.OrdinalIgnoreCase))
            return;

        for (var i = 0; i < Directories.Count; i++)
        {
            var dir = Directories[i];
            if (dir.Equals(oldPrefix, StringComparison.OrdinalIgnoreCase))
                Directories[i] = newPrefix;
            else if (dir.StartsWith(oldPrefix + "\\", StringComparison.OrdinalIgnoreCase))
                Directories[i] = newPrefix + dir[oldPrefix.Length..];
        }

        _dirIds.Clear();
        for (var i = 0; i < Directories.Count; i++)
            _dirIds[Directories[i]] = i;
    }

    void RebuildPathIndex()
    {
        PathIndex.Clear();
        LiveCount = 0;
        var dirs = Directories;
        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            if (item.IsDeleted)
                continue;
            var dir = (uint)item.DirectoryId < (uint)dirs.Count ? dirs[item.DirectoryId] : "";
            PathIndex[Combine(dir, item.Name)] = i;
            LiveCount++;
        }
    }

    public static string NormalizeDir(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        path = Path.GetFullPath(path);
        if (path.Length == 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/'))
            return path[..2];
        return path.TrimEnd('\\', '/');
    }

    public static string NormalizeFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        path = Path.GetFullPath(path);
        if (path.Length > 3)
            path = path.TrimEnd('\\', '/');
        return path;
    }

    public static string Combine(string directory, string name)
    {
        if (string.IsNullOrEmpty(directory))
            return name;
        if (string.IsNullOrEmpty(name))
            return directory;
        return directory + "\\" + name;
    }
}
