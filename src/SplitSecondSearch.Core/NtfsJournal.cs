using System.Runtime.InteropServices;

namespace SplitSecondSearch;

/// <summary>
/// Reads an NTFS volume through the USN change journal, the same mechanism
/// Everything uses to build a full file index without walking every directory.
/// Creating or deleting a journal is explicit and never part of a normal index.
/// </summary>
public static class NtfsJournal
{
    const uint GenericRead = 0x80000000;
    const uint FileShareRead = 0x1;
    const uint FileShareWrite = 0x2;
    const uint OpenExisting = 3;
    const uint FileFlagBackupSemantics = 0x02000000;
    const uint FsctlEnumUsnData = 0x000900B3;
    const uint FsctlQueryUsnJournal = 0x000900F4;
    const uint FsctlCreateUsnJournal = 0x000900E7;
    const uint FsctlDeleteUsnJournal = 0x000900F8;
    const int ErrorHandleEof = 38;

    public static bool TryEnumerate(
        string volumeRoot,
        LiveCatalog catalog,
        IReadOnlyList<string> exclude,
        Dictionary<string, int>? runCounts,
        IProgress<IndexProgress>? progress,
        CancellationToken cancellation,
        out string error)
    {
        error = "";
        var letter = Path.GetPathRoot(volumeRoot);
        if (string.IsNullOrEmpty(letter) || letter.Length < 2)
        {
            error = "Not a drive root.";
            return false;
        }

        var drive = char.ToUpperInvariant(letter[0]) + ":";
        using var handle = CreateFile(
            @"\\.\" + drive,
            GenericRead,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileFlagBackupSemantics,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            error = "USN journal on " + drive + " needs permission to open the volume. Indexing by directory walk instead.";
            return false;
        }

        long highUsn = long.MaxValue;
        if (DeviceIoControl(handle, FsctlQueryUsnJournal, IntPtr.Zero, 0, out UsnJournalData journal, (uint)Marshal.SizeOf<UsnJournalData>(), out _, IntPtr.Zero))
            highUsn = journal.NextUsn;

        var nodes = new Dictionary<ulong, FrnNode>(1024);
        var input = new MftEnumData { StartFileReferenceNumber = 0, LowUsn = 0, HighUsn = highUsn };
        var buffer = new byte[64 * 1024];
        var reported = 0;

        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var ok = DeviceIoControl(
                handle,
                FsctlEnumUsnData,
                ref input,
                (uint)Marshal.SizeOf<MftEnumData>(),
                buffer,
                (uint)buffer.Length,
                out var returned,
                IntPtr.Zero);
            if (!ok)
            {
                var code = Marshal.GetLastWin32Error();
                if (code == ErrorHandleEof)
                    break;
                if (nodes.Count == 0)
                {
                    error = "USN journal on " + drive + " is not readable (" + code + "). Indexing by directory walk instead.";
                    return false;
                }

                break;
            }

            if (returned < 8)
                break;
            var next = BitConverter.ToUInt64(buffer, 0);
            var offset = 8;
            while (offset + 8 <= returned)
            {
                var length = BitConverter.ToInt32(buffer, offset);
                if (length < 8 || offset + length > returned)
                    break;
                if (TryReadRecord(buffer, offset, length, out var node))
                    nodes[node.Frn] = node;
                offset += length;
            }

            if (next <= input.StartFileReferenceNumber)
                break;
            input.StartFileReferenceNumber = next;
            if (nodes.Count - reported >= 5000)
            {
                reported = nodes.Count;
                progress?.Report(new IndexProgress("Reading the USN journal on " + drive, nodes.Count, false));
            }
        }

        if (nodes.Count == 0)
        {
            error = "USN journal on " + drive + " returned no records. Indexing by directory walk instead.";
            return false;
        }

        var paths = new Dictionary<ulong, string>();
        var added = 0;
        foreach (var node in nodes.Values)
        {
            cancellation.ThrowIfCancellationRequested();
            if (node.Name.Length == 0 || node.Name == "." || node.Name == "..")
                continue;
            if (!TryResolve(node.Frn, nodes, paths, drive, out var full))
                continue;
            if (CatalogFilters.IsExcluded(full, exclude))
                continue;

            var name = node.Name;
            var parent = Path.GetDirectoryName(full);
            var item = new FileItem
            {
                DirectoryId = catalog.GetOrAddDirectory(parent ?? ""),
                Name = name,
                Attributes = (FileAttributes)node.Attributes,
                Size = -1
            };
            if (node.TimeStamp > 0)
            {
                try
                {
                    item.ModifiedUtcTicks = DateTime.FromFileTimeUtc(node.TimeStamp).Ticks;
                }
                catch
                {
                    item.ModifiedUtcTicks = 0;
                }
            }

            if (runCounts != null && runCounts.TryGetValue(LiveCatalog.NormalizeFile(full), out var runs))
                item.RunCount = runs;
            catalog.Add(item, full);
            added++;
            if (added % 4000 == 0)
                progress?.Report(new IndexProgress("Building paths on " + drive, added, false));
        }

        EnrichMetadata(catalog, drive, cancellation, progress);
        return added > 0;
    }

    public static string CreateJournal(string volumeRoot)
    {
        return JournalControl(volumeRoot, create: true);
    }

    public static string DeleteJournal(string volumeRoot)
    {
        return JournalControl(volumeRoot, create: false);
    }

    static string JournalControl(string volumeRoot, bool create)
    {
        var letter = Path.GetPathRoot(volumeRoot);
        if (string.IsNullOrEmpty(letter) || letter.Length < 2)
            return "Choose a drive letter.";
        var drive = char.ToUpperInvariant(letter[0]) + ":";
        using var handle = CreateFile(
            @"\\.\" + drive,
            GenericRead,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileFlagBackupSemantics,
            IntPtr.Zero);
        if (handle.IsInvalid)
            return "Could not open " + drive + ". Administrator permission is required (" + Marshal.GetLastWin32Error() + ").";

        bool ok;
        if (create)
        {
            var data = new CreateUsnJournalData { MaximumSize = 32L * 1024 * 1024, AllocationDelta = 8L * 1024 * 1024 };
            ok = DeviceIoControl(handle, FsctlCreateUsnJournal, ref data, (uint)Marshal.SizeOf<CreateUsnJournalData>(), IntPtr.Zero, 0, out _, IntPtr.Zero);
        }
        else
        {
            if (!DeviceIoControl(handle, FsctlQueryUsnJournal, IntPtr.Zero, 0, out UsnJournalData journal, (uint)Marshal.SizeOf<UsnJournalData>(), out _, IntPtr.Zero))
                return "No USN journal was found on " + drive + " (" + Marshal.GetLastWin32Error() + ").";
            var data = new DeleteUsnJournalData { UsnJournalId = journal.UsnJournalId, DeleteFlags = 1 };
            ok = DeviceIoControl(handle, FsctlDeleteUsnJournal, ref data, (uint)Marshal.SizeOf<DeleteUsnJournalData>(), IntPtr.Zero, 0, out _, IntPtr.Zero);
        }

        return ok
            ? (create ? "Created" : "Deleted") + " the USN journal on " + drive + ". Rebuild the index to use it."
            : "The journal request failed (" + Marshal.GetLastWin32Error() + ").";
    }

    static void EnrichMetadata(LiveCatalog catalog, string drive, CancellationToken cancellation, IProgress<IndexProgress>? progress)
    {
        var groups = new Dictionary<int, List<FileItem>>();
        foreach (var item in catalog.Items)
        {
            if (item.IsDeleted || item.Size >= 0)
                continue;
            var dir = (uint)item.DirectoryId < (uint)catalog.Directories.Count
                ? catalog.Directories[item.DirectoryId]
                : "";
            if (!dir.StartsWith(drive, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!groups.TryGetValue(item.DirectoryId, out var list))
            {
                list = [];
                groups[item.DirectoryId] = list;
            }

            list.Add(item);
        }

        var touched = 0;
        foreach (var pair in groups)
        {
            cancellation.ThrowIfCancellationRequested();
            var dir = catalog.Directories[pair.Key];
            var path = dir.Length == 2 && dir[1] == ':' ? dir + "\\" : dir;
            Dictionary<string, FileItem> byName;
            try
            {
                byName = pair.Value.GroupBy(static item => item.Name, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(static group => group.Key, static group => group.First(), StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                continue;
            }

            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(path).EnumerateFileSystemInfos("*", new EnumerationOptions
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
                if (!byName.TryGetValue(entry.Name, out var item))
                    continue;
                item.Attributes = entry.Attributes;
                item.Size = entry is FileInfo file ? file.Length : -1;
                try
                {
                    item.ModifiedUtcTicks = entry.LastWriteTimeUtc.Ticks;
                    item.CreatedUtcTicks = entry.CreationTimeUtc.Ticks;
                    item.AccessedUtcTicks = entry.LastAccessTimeUtc.Ticks;
                }
                catch
                {
                    // Leave the USN timestamp if the file disappears mid-read.
                }

                touched++;
            }

            if (touched % 4000 == 0)
                progress?.Report(new IndexProgress("Reading file details on " + drive, catalog.LiveCount, false));
        }
    }

    static bool TryResolve(ulong frn, Dictionary<ulong, FrnNode> nodes, Dictionary<ulong, string> cache, string drive, out string full)
    {
        if (cache.TryGetValue(frn, out full!))
            return full.Length > 0;
        var parts = new List<string>();
        var guard = 0;
        var current = frn;
        while (nodes.TryGetValue(current, out var node) && guard++ < 512)
        {
            if (node.Name.Length == 0 || node.Name == "." || node.Parent == current || node.Parent == 0)
                break;
            parts.Add(node.Name);
            if (!nodes.ContainsKey(node.Parent))
                break;
            current = node.Parent;
        }

        if (parts.Count == 0)
        {
            cache[frn] = "";
            full = "";
            return false;
        }

        parts.Reverse();
        full = drive + "\\" + string.Join("\\", parts);
        cache[frn] = full;
        return true;
    }

    static bool TryReadRecord(byte[] buffer, int offset, int length, out FrnNode node)
    {
        node = new FrnNode();
        var major = BitConverter.ToUInt16(buffer, offset + 4);
        int nameLength;
        int nameOffset;
        if (major == 2 && length >= 60)
        {
            node.Frn = BitConverter.ToUInt64(buffer, offset + 8);
            node.Parent = BitConverter.ToUInt64(buffer, offset + 16);
            node.TimeStamp = BitConverter.ToInt64(buffer, offset + 32);
            node.Attributes = BitConverter.ToUInt32(buffer, offset + 52);
            nameLength = BitConverter.ToUInt16(buffer, offset + 56);
            nameOffset = BitConverter.ToUInt16(buffer, offset + 58);
        }
        else if (major == 3 && length >= 76)
        {
            node.Frn = BitConverter.ToUInt64(buffer, offset + 8);
            node.Parent = BitConverter.ToUInt64(buffer, offset + 24);
            node.TimeStamp = BitConverter.ToInt64(buffer, offset + 48);
            node.Attributes = BitConverter.ToUInt32(buffer, offset + 68);
            nameLength = BitConverter.ToUInt16(buffer, offset + 72);
            nameOffset = BitConverter.ToUInt16(buffer, offset + 74);
        }
        else
        {
            return false;
        }

        if (nameLength <= 0 || nameOffset < 0 || offset + nameOffset + nameLength > offset + length)
            return false;
        node.Name = Encoding.Unicode.GetString(buffer, offset + nameOffset, nameLength);
        return node.Name.Length > 0;
    }

    sealed class FrnNode
    {
        public ulong Frn;
        public ulong Parent;
        public string Name = "";
        public uint Attributes;
        public long TimeStamp;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MftEnumData
    {
        public ulong StartFileReferenceNumber;
        public long LowUsn;
        public long HighUsn;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct UsnJournalData
    {
        public ulong UsnJournalId;
        public long FirstUsn;
        public long NextUsn;
        public long LowestValidUsn;
        public long MaxUsn;
        public ulong MaximumSize;
        public ulong AllocationDelta;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CreateUsnJournalData
    {
        public ulong MaximumSize;
        public ulong AllocationDelta;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DeleteUsnJournalData
    {
        public ulong UsnJournalId;
        public uint DeleteFlags;
        public uint Reserved;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFile(
        string name,
        uint access,
        uint share,
        IntPtr security,
        uint disposition,
        uint flags,
        IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(
        SafeFileHandle handle,
        uint code,
        ref MftEnumData input,
        uint inputSize,
        byte[] output,
        uint outputSize,
        out uint returned,
        IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(
        SafeFileHandle handle,
        uint code,
        IntPtr input,
        uint inputSize,
        out UsnJournalData output,
        uint outputSize,
        out uint returned,
        IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(
        SafeFileHandle handle,
        uint code,
        ref CreateUsnJournalData input,
        uint inputSize,
        IntPtr output,
        uint outputSize,
        out uint returned,
        IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(
        SafeFileHandle handle,
        uint code,
        ref DeleteUsnJournalData input,
        uint inputSize,
        IntPtr output,
        uint outputSize,
        out uint returned,
        IntPtr overlapped);
}
