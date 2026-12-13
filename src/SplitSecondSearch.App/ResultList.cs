using System.Collections;
using System.IO;
using System.Windows.Media;

namespace SplitSecondSearch;

public sealed class ResultRow
{
    public required string Name { get; init; }
    public required string Directory { get; init; }
    public required string FullPath { get; init; }
    public required string Extension { get; init; }
    public required string Size { get; init; }
    public required string Modified { get; init; }
    public required string Created { get; init; }
    public required string Accessed { get; init; }
    public required string Type { get; init; }
    public required string Attributes { get; init; }
    public required string RunCount { get; init; }
    public required string Glyph { get; init; }
    public required Brush IconBrush { get; init; }
    public required Brush NameBrush { get; init; }
    public int MatchStart { get; init; } = -1;
    public int MatchLength { get; init; }
    public int Index { get; init; }
    public bool IsDirectory { get; init; }
}

public sealed class ResultList : IList
{
    static readonly Brush FolderIcon = Freeze("#E8B931");
    static readonly Brush FileIcon = Freeze("#6B7280");
    static readonly Brush FolderName = Freeze("#0B57D0");
    static readonly Brush FileName = Freeze("#1A1A1A");

    readonly CatalogView _view;
    readonly int[] _ids;
    readonly string? _highlight;
    readonly bool _matchCase;
    readonly bool _highlightOn;
    readonly RunHistory _runs;
    readonly ResultRow?[] _rows;

    public ResultList(CatalogView view, int[] ids, string? highlight, bool matchCase, bool highlightOn, RunHistory runs)
    {
        _view = view;
        _ids = ids;
        _highlight = highlight;
        _matchCase = matchCase;
        _highlightOn = highlightOn;
        _runs = runs;
        _rows = new ResultRow?[ids.Length];
    }

    public int Count => _ids.Length;
    public bool IsFixedSize => true;
    public bool IsReadOnly => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;

    public object? this[int index]
    {
        get => _rows[index] ??= Row(_ids[index], index);
        set => throw new NotSupportedException();
    }

    public int[] Ids => _ids;

    public void WriteCsv(TextWriter writer)
    {
        writer.WriteLine("Name,Path,Size,Modified,Extension,Type,Attributes,Run count");
        for (var i = 0; i < _ids.Length; i++)
        {
            var row = Row(_ids[i], i);
            writer.WriteLine(string.Join(",",
                Csv(row.Name), Csv(row.FullPath), Csv(row.Size), Csv(row.Modified),
                Csv(row.Extension), Csv(row.Type), Csv(row.Attributes), Csv(row.RunCount)));
        }
    }

    static string Csv(string text)
    {
        if (text.Contains('"') || text.Contains(',') || text.Contains('\n'))
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        return text;
    }

    ResultRow Row(int id, int index)
    {
        var item = _view.Items[id];
        var name = item.Name;
        var directory = _view.DirectoryOf(item);
        var full = LiveCatalog.Combine(directory, name);
        var start = -1;
        var length = 0;
        if (_highlightOn && !string.IsNullOrEmpty(_highlight))
        {
            var found = name.IndexOf(_highlight, _matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
            if (found >= 0)
            {
                start = found;
                length = _highlight.Length;
            }
        }

        var runs = Math.Max(item.RunCount, _runs.Get(full));
        return new ResultRow
        {
            Name = name,
            Directory = directory,
            FullPath = full,
            Extension = Searcher.ExtensionOf(name),
            Size = Searcher.FormatSize(item.Size, item.IsDirectory),
            Modified = Searcher.FormatWhen(item.ModifiedUtcTicks),
            Created = Searcher.FormatWhen(item.CreatedUtcTicks),
            Accessed = Searcher.FormatWhen(item.AccessedUtcTicks),
            Type = Searcher.TypeOf(item),
            Attributes = Searcher.FormatAttributes(item.Attributes),
            RunCount = runs == 0 ? "" : runs.ToString(),
            Glyph = item.IsDirectory ? "\uE8B7" : "\uE8A5",
            IconBrush = item.IsDirectory ? FolderIcon : FileIcon,
            NameBrush = item.IsDirectory ? FolderName : FileName,
            MatchStart = start,
            MatchLength = length,
            Index = index,
            IsDirectory = item.IsDirectory
        };
    }

    static SolidColorBrush Freeze(string hex)
    {
        var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public IEnumerator GetEnumerator()
    {
        for (var i = 0; i < Count; i++)
            yield return this[i]!;
    }

    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public bool Contains(object? value) => IndexOf(value) >= 0;

    public void CopyTo(Array array, int index)
    {
        for (var i = 0; i < Count; i++)
            array.SetValue(this[i], index + i);
    }

    public int IndexOf(object? value)
    {
        if (value is not ResultRow row)
            return -1;
        var index = row.Index;
        if ((uint)index >= (uint)_rows.Length || !ReferenceEquals(_rows[index], row))
            return -1;
        return index;
    }
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
}
