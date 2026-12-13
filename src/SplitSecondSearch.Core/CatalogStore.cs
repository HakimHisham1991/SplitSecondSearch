namespace SplitSecondSearch;

public static class CatalogStore
{
    const int Version = 1;

    public static void Save(string path, LiveCatalog catalog, bool compress)
    {
        var view = catalog.View();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write((byte)'S');
                writer.Write((byte)'S');
                writer.Write((byte)'D');
                writer.Write((byte)'B');
                writer.Write(Version);
                writer.Write(compress ? 1 : 0);
                writer.Write(view.Method ?? "");
                writer.Write(view.IndexedUtc.Ticks);
                writer.Flush();
            }

            if (compress)
            {
                using var deflate = new DeflateStream(stream, CompressionLevel.Fastest, leaveOpen: true);
                WritePayload(deflate, view);
            }
            else
            {
                WritePayload(stream, view);
            }
        }

        File.Move(tmp, path, overwrite: true);
    }

    public static LiveCatalog? TryLoad(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadByte() != (byte)'S' || reader.ReadByte() != (byte)'S' ||
                reader.ReadByte() != (byte)'D' || reader.ReadByte() != (byte)'B')
                return null;
            var version = reader.ReadInt32();
            if (version != Version)
                return null;
            var flags = reader.ReadInt32();
            var method = reader.ReadString();
            var indexed = reader.ReadInt64();

            Stream payload = stream;
            DeflateStream? deflate = null;
            if ((flags & 1) != 0)
            {
                deflate = new DeflateStream(stream, CompressionMode.Decompress, leaveOpen: true);
                payload = deflate;
            }

            using var payloadReader = new BinaryReader(payload, Encoding.UTF8, leaveOpen: true);

            var catalog = new LiveCatalog
            {
                Method = method,
                IndexedUtc = new DateTime(indexed, DateTimeKind.Utc)
            };
            var dirCount = payloadReader.ReadInt32();
            if (dirCount < 0 || dirCount > 50_000_000)
                return null;
            for (var i = 0; i < dirCount; i++)
                catalog.AddDirectoryRaw(payloadReader.ReadString());

            var itemCount = payloadReader.ReadInt32();
            if (itemCount < 0 || itemCount > 100_000_000)
                return null;
            for (var i = 0; i < itemCount; i++)
            {
                var dirId = payloadReader.ReadInt32();
                var name = payloadReader.ReadString();
                var item = new FileItem
                {
                    DirectoryId = dirId,
                    Name = name,
                    Size = payloadReader.ReadInt64(),
                    ModifiedUtcTicks = payloadReader.ReadInt64(),
                    CreatedUtcTicks = payloadReader.ReadInt64(),
                    AccessedUtcTicks = payloadReader.ReadInt64(),
                    Attributes = (FileAttributes)payloadReader.ReadUInt32(),
                    RunCount = payloadReader.ReadInt32()
                };
                var dir = (uint)dirId < (uint)catalog.Directories.Count ? catalog.Directories[dirId] : "";
                catalog.Add(item, LiveCatalog.Combine(dir, name));
            }

            deflate?.Dispose();
            return catalog;
        }
        catch
        {
            return null;
        }
    }

    static void WritePayload(Stream payload, CatalogView view)
    {
        using var payloadWriter = new BinaryWriter(payload, Encoding.UTF8, leaveOpen: true);
        var used = new Dictionary<int, int>();
        var dirs = new List<string>();
        var items = new List<FileItem>();
        foreach (var item in view.Items)
        {
            if (item.IsDeleted)
                continue;
            if (!used.TryGetValue(item.DirectoryId, out var mapped))
            {
                mapped = dirs.Count;
                used[item.DirectoryId] = mapped;
                var dir = (uint)item.DirectoryId < (uint)view.Directories.Length
                    ? view.Directories[item.DirectoryId]
                    : "";
                dirs.Add(dir);
            }

            items.Add(item);
        }

        payloadWriter.Write(dirs.Count);
        foreach (var dir in dirs)
            WriteString(payloadWriter, dir);

        payloadWriter.Write(items.Count);
        foreach (var item in items)
        {
            payloadWriter.Write(used[item.DirectoryId]);
            WriteString(payloadWriter, item.Name);
            payloadWriter.Write(item.Size);
            payloadWriter.Write(item.ModifiedUtcTicks);
            payloadWriter.Write(item.CreatedUtcTicks);
            payloadWriter.Write(item.AccessedUtcTicks);
            payloadWriter.Write((uint)item.Attributes);
            payloadWriter.Write(item.RunCount);
        }
    }

    static void WriteString(BinaryWriter writer, string value) => writer.Write(value ?? "");
}
