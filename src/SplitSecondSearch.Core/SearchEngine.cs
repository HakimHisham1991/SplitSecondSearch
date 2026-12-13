using System.Globalization;

namespace SplitSecondSearch;

public sealed class SearchOptions
{
    public bool MatchCase { get; set; }
    public bool WholeWord { get; set; }
    public bool MatchPath { get; set; }
    public bool Regex { get; set; }
    public bool MatchDiacritics { get; set; }
    public bool FastAscii { get; set; } = true;
    public bool MatchPathOnSeparator { get; set; } = true;
    public bool ExcludeHidden { get; set; }
    public bool ExcludeSystem { get; set; }
    public bool HideWhenEmpty { get; set; }
    public string Preset { get; set; } = "Everything";
}

public sealed class SearchHit
{
    public int[] Ids { get; init; } = [];
    public string? Highlight { get; init; }
    public string? Error { get; init; }
    public bool Truncated { get; init; }
    public bool Cancelled { get; init; }
    public long ElapsedMilliseconds { get; init; }
    public int Count => Ids.Length;
}

public static class Searcher
{
    public static readonly string[] Presets =
    [
        "Everything",
        "Files",
        "Folders",
        "Audio",
        "Video",
        "Documents",
        "Images",
        "Archives",
        "Executables",
        "Modified today"
    ];

    public static SearchHit Search(CatalogView view, string? query, SearchOptions options, int limit = int.MaxValue, CancellationToken cancel = default)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        options ??= new SearchOptions();
        query ??= "";
        if (options.HideWhenEmpty && string.IsNullOrWhiteSpace(query))
            return new SearchHit { ElapsedMilliseconds = clock.ElapsedMilliseconds };

        Pred pred;
        string? highlight = null;
        try
        {
            if (options.Regex && !string.IsNullOrWhiteSpace(query))
            {
                pred = new RegexPred(query, options);
            }
            else
            {
                pred = QueryParser.Parse(query, options);
                highlight = QueryParser.HighlightOf(pred);
            }
        }
        catch (Exception ex)
        {
            return new SearchHit { Error = ex.Message, ElapsedMilliseconds = clock.ElapsedMilliseconds };
        }

        var collected = Collect(view, pred, options, limit, cancel, out var truncated);
        clock.Stop();
        if (cancel.IsCancellationRequested)
            return new SearchHit { Cancelled = true, ElapsedMilliseconds = clock.ElapsedMilliseconds };
        return new SearchHit
        {
            Ids = collected,
            Highlight = highlight,
            Truncated = truncated,
            ElapsedMilliseconds = clock.ElapsedMilliseconds
        };
    }

    static int[] Collect(CatalogView view, Pred pred, SearchOptions options, int limit, CancellationToken cancel, out bool truncated)
    {
        truncated = false;
        if (pred is TermPred term && term.TrySimple(options, out var needle, out var usePath, out var ignoreCase))
            return FastCollect(view, needle, usePath, ignoreCase, options, limit, cancel, out truncated);
        var items = view.Items;
        if (limit != int.MaxValue || items.Length < 32768)
        {
            var single = new List<int>();
            truncated = CollectRange(view, pred, options, 0, items.Length, limit, cancel, single);
            return single.ToArray();
        }

        var workers = Math.Max(1, Environment.ProcessorCount - 1);
        var chunk = (items.Length + workers - 1) / workers;
        var parts = new List<int>[workers];
        Parallel.For(0, workers, worker =>
        {
            var start = worker * chunk;
            if (start >= items.Length || cancel.IsCancellationRequested)
                return;
            var end = Math.Min(items.Length, start + chunk);
            var local = new List<int>();
            CollectRange(view, pred, options, start, end, int.MaxValue, cancel, local);
            parts[worker] = local;
        });
        if (cancel.IsCancellationRequested)
            return [];
        var count = 0;
        foreach (var part in parts)
        {
            if (part != null)
                count += part.Count;
        }

        var ids = new int[count];
        var cursor = 0;
        foreach (var part in parts)
        {
            if (part == null)
                continue;
            part.CopyTo(ids, cursor);
            cursor += part.Count;
        }

        return ids;
    }

    static bool CollectRange(CatalogView view, Pred pred, SearchOptions options, int start, int end, int limit, CancellationToken cancel, List<int> ids)
    {
        var preset = options.Preset ?? "Everything";
        var hideHidden = options.ExcludeHidden;
        var hideSystem = options.ExcludeSystem;
        var items = view.Items;
        if (pred is TruePred && preset == "Everything" && !hideHidden && !hideSystem)
        {
            for (var i = start; i < end; i++)
            {
                if ((i & 8191) == 0 && cancel.IsCancellationRequested)
                    return false;
                if (!items[i].IsDeleted && ids.Count < limit)
                    ids.Add(i);
                else if (ids.Count >= limit)
                    return true;
            }

            return false;
        }

        var scan = new Scan(view, options);
        for (var i = start; i < end; i++)
        {
            if ((i & 2047) == 0 && cancel.IsCancellationRequested)
                return false;
            var item = items[i];
            if (item.IsDeleted)
                continue;
            if (hideHidden && (item.Attributes & FileAttributes.Hidden) != 0)
                continue;
            if (hideSystem && (item.Attributes & FileAttributes.System) != 0)
                continue;
            if (!PresetAllows(item, preset))
                continue;
            scan.Set(item);
            if (!pred.Match(scan))
                continue;
            if (ids.Count >= limit)
                return true;
            ids.Add(i);
        }

        return false;
    }

    public static int Compare(CatalogView view, int leftId, int rightId, string column, bool ascending, Func<string, int>? runCount)
    {
        var left = view.Items[leftId];
        var right = view.Items[rightId];
        var result = CompareItems(view, left, right, column, runCount);
        return ascending ? result : -result;
    }

    static int CompareItems(CatalogView view, FileItem left, FileItem right, string column, Func<string, int>? runCount)
    {
        switch (column)
        {
            case "Path":
                var path = string.Compare(view.DirectoryOf(left), view.DirectoryOf(right), StringComparison.OrdinalIgnoreCase);
                return path != 0 ? path : string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
            case "Size":
                return SizeKey(left).CompareTo(SizeKey(right));
            case "Extension":
                return string.Compare(ExtensionOf(left.Name), ExtensionOf(right.Name), StringComparison.OrdinalIgnoreCase);
            case "Type":
                return string.Compare(TypeOf(left), TypeOf(right), StringComparison.OrdinalIgnoreCase);
            case "DateModified":
                return left.ModifiedUtcTicks.CompareTo(right.ModifiedUtcTicks);
            case "DateCreated":
                return left.CreatedUtcTicks.CompareTo(right.CreatedUtcTicks);
            case "DateAccessed":
                return left.AccessedUtcTicks.CompareTo(right.AccessedUtcTicks);
            case "Attributes":
                return string.Compare(FormatAttributes(left.Attributes), FormatAttributes(right.Attributes), StringComparison.Ordinal);
            case "RunCount":
                return RunOf(view, left, runCount).CompareTo(RunOf(view, right, runCount));
            default:
                var name = string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
                return name != 0 ? name : string.Compare(view.DirectoryOf(left), view.DirectoryOf(right), StringComparison.OrdinalIgnoreCase);
        }
    }

    public static string ExtensionOf(string name)
    {
        var dot = name.LastIndexOf('.');
        if (dot <= 0 || dot == name.Length - 1)
            return "";
        return name[(dot + 1)..];
    }

    public static string TypeOf(FileItem item)
    {
        if (item.IsDirectory)
            return "Folder";
        var ext = ExtensionOf(item.Name).ToLowerInvariant();
        return ext switch
        {
            "txt" or "log" or "md" or "rtf" => "Text",
            "pdf" => "PDF",
            "doc" or "docx" or "odt" => "Document",
            "xls" or "xlsx" or "csv" => "Spreadsheet",
            "ppt" or "pptx" => "Presentation",
            "jpg" or "jpeg" or "png" or "gif" or "bmp" or "webp" or "tif" or "tiff" or "svg" or "ico" => "Image",
            "mp3" or "wav" or "flac" or "aac" or "ogg" or "m4a" or "wma" => "Audio",
            "mp4" or "mkv" or "avi" or "mov" or "wmv" or "webm" => "Video",
            "zip" or "7z" or "rar" or "tar" or "gz" => "Archive",
            "exe" or "msi" or "bat" or "cmd" => "Application",
            "dll" => "Library",
            "" => "File",
            _ => ext.ToUpperInvariant() + " File"
        };
    }

    public static string FormatSize(long size, bool directory)
    {
        if (directory || size < 0)
            return "";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = size;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var text = unit == 0 ? size.ToString(CultureInfo.InvariantCulture) : value >= 100 ? value.ToString("0", CultureInfo.InvariantCulture) : value.ToString("0.0", CultureInfo.InvariantCulture);
        return text + " " + units[unit];
    }

    public static string FormatWhen(long utcTicks)
    {
        if (utcTicks <= 0)
            return "";
        try
        {
            return new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
        catch
        {
            return "";
        }
    }

    public static string FormatAttributes(FileAttributes attributes)
    {
        Span<char> chars = stackalloc char[8];
        var n = 0;
        if ((attributes & FileAttributes.ReadOnly) != 0) chars[n++] = 'R';
        if ((attributes & FileAttributes.Hidden) != 0) chars[n++] = 'H';
        if ((attributes & FileAttributes.System) != 0) chars[n++] = 'S';
        if ((attributes & FileAttributes.Directory) != 0) chars[n++] = 'D';
        if ((attributes & FileAttributes.Archive) != 0) chars[n++] = 'A';
        if ((attributes & FileAttributes.Compressed) != 0) chars[n++] = 'C';
        if ((attributes & FileAttributes.Encrypted) != 0) chars[n++] = 'E';
        if ((attributes & FileAttributes.ReparsePoint) != 0) chars[n++] = 'L';
        return new string(chars[..n]);
    }

    static int RunOf(CatalogView view, FileItem item, Func<string, int>? runCount)
    {
        if (runCount == null)
            return item.RunCount;
        return Math.Max(item.RunCount, runCount(view.FullPath(item)));
    }

    static long SizeKey(FileItem item) => item.IsDirectory || item.Size < 0 ? -1 : item.Size;

    static bool PresetAllows(FileItem item, string preset)
    {
        var ext = ExtensionOf(item.Name);
        switch (preset)
        {
            case "Files":
                return !item.IsDirectory;
            case "Folders":
                return item.IsDirectory;
            case "Audio":
                return !item.IsDirectory && In(ext, Audio);
            case "Video":
                return !item.IsDirectory && In(ext, Video);
            case "Documents":
                return !item.IsDirectory && In(ext, Documents);
            case "Images":
                return !item.IsDirectory && In(ext, Images);
            case "Archives":
                return !item.IsDirectory && In(ext, Archives);
            case "Executables":
                return !item.IsDirectory && In(ext, Executables);
            case "Modified today":
                if (item.ModifiedUtcTicks <= 0)
                    return false;
                try
                {
                    return new DateTime(item.ModifiedUtcTicks, DateTimeKind.Utc).ToLocalTime().Date == DateTime.Today;
                }
                catch
                {
                    return false;
                }
            default:
                return true;
        }
    }

    static bool In(string extension, HashSet<string> set) =>
        extension.Length > 0 && set.Contains(extension);

    static readonly HashSet<string> Audio = new(StringComparer.OrdinalIgnoreCase) { "mp3", "wav", "flac", "aac", "ogg", "m4a", "wma" };
    static readonly HashSet<string> Video = new(StringComparer.OrdinalIgnoreCase) { "mp4", "mkv", "avi", "mov", "wmv", "webm" };
    static readonly HashSet<string> Documents = new(StringComparer.OrdinalIgnoreCase) { "pdf", "doc", "docx", "txt", "rtf", "xls", "xlsx", "ppt", "pptx", "odt", "csv", "md" };
    static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase) { "jpg", "jpeg", "png", "gif", "bmp", "webp", "tif", "tiff", "svg", "ico" };
    static readonly HashSet<string> Archives = new(StringComparer.OrdinalIgnoreCase) { "zip", "7z", "rar", "tar", "gz" };
    static readonly HashSet<string> Executables = new(StringComparer.OrdinalIgnoreCase) { "exe", "com", "bat", "cmd", "msi" };

    static int[] FastCollect(CatalogView view, string needle, bool usePath, bool ignoreCase, SearchOptions options, int limit, CancellationToken cancel, out bool truncated)
    {
        truncated = false;
        var packed = view.Packed();
        var items = view.Items;
        var preset = options.Preset ?? "Everything";
        var plain = preset == "Everything" && !options.ExcludeHidden && !options.ExcludeSystem;
        var dirHit = usePath ? packed.DirectoryHits(needle, ignoreCase) : null;
        if (limit != int.MaxValue || items.Length < 32768)
        {
            var single = new List<int>();
            truncated = FastRange(packed, items, needle, usePath, ignoreCase, plain, preset, options, dirHit, 0, items.Length, limit, cancel, single);
            return single.ToArray();
        }

        var workers = Math.Max(1, Environment.ProcessorCount - 1);
        var chunk = (items.Length + workers - 1) / workers;
        var parts = new List<int>[workers];
        Parallel.For(0, workers, worker =>
        {
            var start = worker * chunk;
            if (start >= items.Length || cancel.IsCancellationRequested)
                return;
            var end = Math.Min(items.Length, start + chunk);
            var local = new List<int>();
            FastRange(packed, items, needle, usePath, ignoreCase, plain, preset, options, dirHit, start, end, int.MaxValue, cancel, local);
            parts[worker] = local;
        });
        if (cancel.IsCancellationRequested)
            return [];
        var count = 0;
        foreach (var part in parts)
        {
            if (part != null)
                count += part.Count;
        }

        var ids = new int[count];
        var cursor = 0;
        foreach (var part in parts)
        {
            if (part == null)
                continue;
            part.CopyTo(ids, cursor);
            cursor += part.Count;
        }

        return ids;
    }

    static bool FastRange(PackedText packed, FileItem[] items, string needle, bool usePath, bool ignoreCase, bool plain, string preset, SearchOptions options, bool[]? dirHit, int start, int end, int limit, CancellationToken cancel, List<int> ids)
    {
        var drive = needle.Length == 2 && needle[1] == ':' && char.IsLetter(needle[0]);
        for (var i = start; i < end; i++)
        {
            if ((i & 8191) == 0 && cancel.IsCancellationRequested)
                return false;
            if (items[i].IsDeleted)
                continue;
            if (!plain)
            {
                if (options.ExcludeHidden && (items[i].Attributes & FileAttributes.Hidden) != 0)
                    continue;
                if (options.ExcludeSystem && (items[i].Attributes & FileAttributes.System) != 0)
                    continue;
                if (!PresetAllows(items[i], preset))
                    continue;
            }

            var match = drive
                ? packed.OnDrive(i, needle[0], ignoreCase)
                : usePath
                    ? packed.PathHas(i, needle, ignoreCase, dirHit)
                    : packed.NameHas(i, needle, ignoreCase);
            if (!match)
                continue;
            if (ids.Count >= limit)
                return true;
            ids.Add(i);
        }

        return false;
    }
}

static class QueryParser
{
    static readonly HashSet<string> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        "ext", "size", "dm", "dc", "da", "datemodified", "datecreated", "dateaccessed",
        "attrib", "attribute", "file", "folder", "path", "nopath", "parent", "pathpart",
        "namepart", "startwith", "endwith", "ww", "wholeword", "case", "nocase", "regex",
        "len", "empty", "runcount", "count"
    };

    public static Pred Parse(string query, SearchOptions options)
    {
        var tokens = Tokenize(query);
        if (tokens.Count == 0)
            return new TruePred();
        var parser = new Parser(tokens, options);
        var pred = parser.ParseOr();
        if (parser.Index != tokens.Count)
            throw new FormatException("The search could not be read near \"" + tokens[parser.Index].Text + "\".");
        return pred;
    }

    public static string? HighlightOf(Pred pred)
    {
        while (pred is AndPred and && and.Parts.Count == 1)
            pred = and.Parts[0];
        return pred is TermPred term && !term.IsGlob ? term.Text : null;
    }

    static List<Token> Tokenize(string query)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < query.Length)
        {
            var c = query[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c == '|')
            {
                tokens.Add(new Token(TokenKind.Pipe, "|"));
                i++;
                continue;
            }

            if (c == '(' || c == ')')
            {
                tokens.Add(new Token(c == '(' ? TokenKind.LParen : TokenKind.RParen, c.ToString()));
                i++;
                continue;
            }

            if (c == '!')
            {
                tokens.Add(new Token(TokenKind.Not, "!"));
                i++;
                continue;
            }

            if (c == '"')
            {
                i++;
                var sb = new StringBuilder();
                while (i < query.Length && query[i] != '"')
                {
                    sb.Append(query[i]);
                    i++;
                }

                if (i < query.Length && query[i] == '"')
                    i++;
                tokens.Add(new Token(TokenKind.Word, sb.ToString(), Quoted: true));
                continue;
            }

            var start = i;
            while (i < query.Length && !char.IsWhiteSpace(query[i]) && query[i] is not '|' and not '(' and not ')')
                i++;
            tokens.Add(new Token(TokenKind.Word, query[start..i]));
        }

        return tokens;
    }

    sealed class Parser
    {
        readonly List<Token> _tokens;
        readonly SearchOptions _options;
        public int Index;

        public Parser(List<Token> tokens, SearchOptions options)
        {
            _tokens = tokens;
            _options = options;
        }

        public Pred ParseOr()
        {
            var left = ParseAnd();
            if (Index >= _tokens.Count || _tokens[Index].Kind != TokenKind.Pipe)
                return left;
            var parts = new List<Pred> { left };
            while (Index < _tokens.Count && _tokens[Index].Kind == TokenKind.Pipe)
            {
                Index++;
                parts.Add(ParseAnd());
            }

            return new OrPred(parts);
        }

        Pred ParseAnd()
        {
            var parts = new List<Pred>();
            while (Index < _tokens.Count && _tokens[Index].Kind is not TokenKind.Pipe and not TokenKind.RParen)
                parts.Add(ParseUnary());
            if (parts.Count == 0)
                throw new FormatException("A search term is missing.");
            return parts.Count == 1 ? parts[0] : new AndPred(parts);
        }

        Pred ParseUnary()
        {
            if (Index < _tokens.Count && _tokens[Index].Kind == TokenKind.Not)
            {
                Index++;
                return new NotPred(ParseUnary());
            }

            return ParsePrimary();
        }

        Pred ParsePrimary()
        {
            if (Index >= _tokens.Count)
                throw new FormatException("A search term is missing.");
            var token = _tokens[Index];
            if (token.Kind == TokenKind.LParen)
            {
                Index++;
                var inner = ParseOr();
                if (Index >= _tokens.Count || _tokens[Index].Kind != TokenKind.RParen)
                    throw new FormatException("A closing parenthesis is missing.");
                Index++;
                return inner;
            }

            if (token.Kind != TokenKind.Word)
                throw new FormatException("Unexpected \"" + token.Text + "\" in the search.");
            Index++;
            return CompileWord(token.Text, token.Quoted, _options);
        }
    }

    static Pred CompileWord(string text, bool quoted, SearchOptions options)
    {
        if (!quoted)
        {
            var colon = text.IndexOf(':');
            if (colon > 0)
            {
                var name = text[..colon];
                if (Functions.Contains(name))
                    return CompileFunction(name, text[(colon + 1)..], options);
            }
        }

        return new TermPred(text, quoted, options);
    }

    static Pred CompileFunction(string name, string arg, SearchOptions options)
    {
        switch (name.ToLowerInvariant())
        {
            case "ext":
                return new ExtPred(arg);
            case "size":
                return new SizePred(arg);
            case "dm":
            case "datemodified":
                return new DatePred(arg, DateField.Modified);
            case "dc":
            case "datecreated":
                return new DatePred(arg, DateField.Created);
            case "da":
            case "dateaccessed":
                return new DatePred(arg, DateField.Accessed);
            case "attrib":
            case "attribute":
                return new AttribPred(arg);
            case "file":
                return new KindPred(directory: false, arg, options);
            case "folder":
                return new KindPred(directory: true, arg, options);
            case "path":
                return new TermPred(arg, quoted: false, options) { ForcePath = true };
            case "nopath":
            case "namepart":
                return new TermPred(arg, quoted: false, options) { ForceName = true };
            case "parent":
            case "pathpart":
                return new ParentPred(arg, options);
            case "startwith":
                return new EdgePred(arg, options, atStart: true);
            case "endwith":
                return new EdgePred(arg, options, atStart: false);
            case "ww":
            case "wholeword":
                return new TermPred(arg, quoted: false, options) { WholeOverride = true };
            case "case":
                return new TermPred(arg, quoted: false, options) { CaseOverride = true };
            case "nocase":
                return new TermPred(arg, quoted: false, options) { CaseOverride = false };
            case "regex":
                return new RegexPred(arg, options) { ForceName = true };
            case "len":
                return new LengthPred(arg);
            case "empty":
                return new SizePred("0");
            case "runcount":
            case "count":
                return new RunCountPred(arg);
            default:
                return new TermPred(name + ":" + arg, quoted: false, options);
        }
    }
}

enum TokenKind { Word, Pipe, Not, LParen, RParen }

readonly record struct Token(TokenKind Kind, string Text, bool Quoted = false);

enum DateField { Modified, Created, Accessed }

sealed class Scan
{
    readonly CatalogView _view;
    public SearchOptions Options { get; }
    public FileItem Item = null!;
    string? _name;
    string? _directory;
    string? _path;
    string? _foldedName;
    string? _foldedPath;
    string? _foldedDirectory;

    public Scan(CatalogView view, SearchOptions options)
    {
        _view = view;
        Options = options;
    }

    public void Set(FileItem item)
    {
        Item = item;
        _name = null;
        _directory = null;
        _path = null;
        _foldedName = null;
        _foldedPath = null;
        _foldedDirectory = null;
    }

    public string Name => _name ??= Item.Name;
    public string Directory => _directory ??= _view.DirectoryOf(Item);
    public string Path => _path ??= LiveCatalog.Combine(Directory, Name);
    public string FoldedName => _foldedName ??= TextMatch.Fold(Name);
    public string FoldedPath => _foldedPath ??= TextMatch.Fold(Path);
    public string FoldedDirectory => _foldedDirectory ??= TextMatch.Fold(Directory);

    public long Ticks(DateField field) => field switch
    {
        DateField.Created => Item.CreatedUtcTicks,
        DateField.Accessed => Item.AccessedUtcTicks,
        _ => Item.ModifiedUtcTicks
    };
}

abstract class Pred
{
    public abstract bool Match(Scan scan);
}

sealed class TruePred : Pred
{
    public override bool Match(Scan scan) => true;
}

sealed class NotPred(Pred inner) : Pred
{
    public override bool Match(Scan scan) => !inner.Match(scan);
}

sealed class AndPred(List<Pred> parts) : Pred
{
    public List<Pred> Parts { get; } = parts;
    public override bool Match(Scan scan)
    {
        foreach (var part in Parts)
        {
            if (!part.Match(scan))
                return false;
        }

        return true;
    }
}

sealed class OrPred(List<Pred> parts) : Pred
{
    public override bool Match(Scan scan)
    {
        foreach (var part in parts)
        {
            if (part.Match(scan))
                return true;
        }

        return false;
    }
}

sealed class TermPred : Pred
{
    readonly string _text;
    readonly string _folded;
    readonly bool _quoted;
    readonly bool _glob;
    public bool ForcePath { get; init; }
    public bool ForceName { get; init; }
    public bool? WholeOverride { get; init; }
    public bool? CaseOverride { get; init; }
    public string Text => _text;
    public bool IsGlob => _glob;

    public TermPred(string text, bool quoted, SearchOptions options)
    {
        _text = text ?? "";
        _quoted = quoted;
        _ = options;
        _glob = !quoted && (_text.Contains('*') || _text.Contains('?'));
        _folded = TextMatch.Fold(_text);
    }

    public override bool Match(Scan scan)
    {
        var ignoreCase = !(CaseOverride ?? scan.Options.MatchCase);
        if (IsDriveRoot(_text))
            return DriveMatches(scan.Directory, _text[0], ignoreCase);
        var whole = WholeOverride ?? scan.Options.WholeWord;
        var usePath = ForcePath || (!ForceName && (scan.Options.MatchPath ||
            (scan.Options.MatchPathOnSeparator && (_text.Contains('\\') || _text.Contains('/')))));
        var needle = usePath ? _text.Replace('/', '\\') : _text;
        var ascii = TextMatch.IsAscii(needle);
        var fold = !scan.Options.MatchDiacritics && !(scan.Options.FastAscii && ascii);
        var hay = fold
            ? usePath ? scan.FoldedPath : scan.FoldedName
            : usePath ? scan.Path : scan.Name;
        if (fold)
            needle = usePath ? _folded.Replace('/', '\\') : _folded;
        if (usePath && !_glob && !(whole && !_quoted))
        {
            var dir = fold ? scan.FoldedDirectory : scan.Directory;
            var name = fold ? scan.FoldedName : scan.Name;
            return TextMatch.PathContains(dir, name, needle, ignoreCase);
        }

        if (_glob)
            return TextMatch.Glob(hay, needle, ignoreCase);
        return TextMatch.Contains(hay, needle, ignoreCase, whole && !_quoted);
    }

    public bool TrySimple(SearchOptions options, out string needle, out bool usePath, out bool ignoreCase)
    {
        needle = "";
        usePath = false;
        ignoreCase = true;
        if (_glob || options.MatchDiacritics || !options.FastAscii)
            return false;
        var whole = WholeOverride ?? options.WholeWord;
        if (whole && !_quoted)
            return false;
        ignoreCase = !(CaseOverride ?? options.MatchCase);
        usePath = ForcePath || (!ForceName && (options.MatchPath ||
            (options.MatchPathOnSeparator && (_text.Contains('\\') || _text.Contains('/')))));
        needle = usePath ? _text.Replace('/', '\\') : _text;
        return TextMatch.IsAscii(needle);
    }

    static bool IsDriveRoot(string text) =>
        text.Length == 2 && text[1] == ':' && char.IsLetter(text[0]);

    static bool DriveMatches(string path, char drive, bool ignoreCase)
    {
        if (path.Length < 2 || path[1] != ':')
            return false;
        return ignoreCase
            ? char.ToUpperInvariant(path[0]) == char.ToUpperInvariant(drive)
            : path[0] == drive;
    }
}

sealed class ExtPred(string arg) : Pred
{
    readonly string[] _extensions = arg.Split([';', ',', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public override bool Match(Scan scan)
    {
        if (scan.Item.IsDirectory)
            return false;
        var ext = Searcher.ExtensionOf(scan.Name);
        if (_extensions.Length == 0)
            return ext.Length > 0;
        foreach (var candidate in _extensions)
        {
            var text = candidate.TrimStart('.');
            if (ext.Equals(text, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}

sealed class SizePred : Pred
{
    readonly long _min;
    readonly long _max;

    public SizePred(string arg)
    {
        (_min, _max) = TextMatch.ParseRange(arg, static text => TextMatch.ParseSize(text));
    }

    public override bool Match(Scan scan)
    {
        if (scan.Item.Size < 0)
            return false;
        return scan.Item.Size >= _min && scan.Item.Size <= _max;
    }
}

sealed class LengthPred : Pred
{
    readonly long _min;
    readonly long _max;

    public LengthPred(string arg)
    {
        (_min, _max) = TextMatch.ParseRange(arg, static text => long.Parse(text, CultureInfo.InvariantCulture));
    }

    public override bool Match(Scan scan)
    {
        var length = scan.Name.Length;
        return length >= _min && length <= _max;
    }
}

sealed class RunCountPred : Pred
{
    readonly long _min;
    readonly long _max;

    public RunCountPred(string arg)
    {
        (_min, _max) = TextMatch.ParseRange(arg, static text => long.Parse(text, CultureInfo.InvariantCulture));
    }

    public override bool Match(Scan scan) => scan.Item.RunCount >= _min && scan.Item.RunCount <= _max;
}

sealed class DatePred : Pred
{
    readonly DateField _field;
    readonly DateTime _start;
    readonly DateTime _end;

    public DatePred(string arg, DateField field)
    {
        _field = field;
        (_start, _end) = TextMatch.ParseDateRange(arg);
    }

    public override bool Match(Scan scan)
    {
        var ticks = scan.Ticks(_field);
        if (ticks <= 0)
            return false;
        DateTime local;
        try
        {
            local = new DateTime(ticks, DateTimeKind.Utc).ToLocalTime();
        }
        catch
        {
            return false;
        }

        return local >= _start && local < _end;
    }
}

sealed class AttribPred(string arg) : Pred
{
    public override bool Match(Scan scan)
    {
        var text = arg.Trim();
        var index = 0;
        if (text.Length == 0)
            return false;
        while (index < text.Length)
        {
            var negate = false;
            if (text[index] is '!' or '-')
            {
                negate = true;
                index++;
                if (index >= text.Length)
                    break;
            }

            var flag = text[index] switch
            {
                'r' or 'R' => FileAttributes.ReadOnly,
                'h' or 'H' => FileAttributes.Hidden,
                's' or 'S' => FileAttributes.System,
                'd' or 'D' => FileAttributes.Directory,
                'a' or 'A' => FileAttributes.Archive,
                'c' or 'C' => FileAttributes.Compressed,
                'e' or 'E' => FileAttributes.Encrypted,
                'l' or 'L' => FileAttributes.ReparsePoint,
                _ => (FileAttributes)0
            };
            index++;
            if (flag == 0)
                continue;
            var has = (scan.Item.Attributes & flag) != 0;
            if (has == negate)
                return false;
        }

        return true;
    }
}

sealed class KindPred : Pred
{
    readonly bool _directory;
    readonly TermPred? _term;

    public KindPred(bool directory, string arg, SearchOptions options)
    {
        _directory = directory;
        if (!string.IsNullOrEmpty(arg))
            _term = new TermPred(arg, quoted: false, options);
    }

    public override bool Match(Scan scan)
    {
        if (scan.Item.IsDirectory != _directory)
            return false;
        return _term == null || _term.Match(scan);
    }
}

sealed class ParentPred : Pred
{
    readonly string _text;
    readonly string _folded;
    readonly SearchOptions _options;

    public ParentPred(string arg, SearchOptions options)
    {
        _text = arg;
        _folded = TextMatch.Fold(arg);
        _options = options;
    }

    public override bool Match(Scan scan)
    {
        var dir = scan.Directory;
        var slash = dir.LastIndexOf('\\');
        var parent = slash >= 0 ? dir[(slash + 1)..] : dir;
        var ascii = TextMatch.IsAscii(_text);
        var fold = !_options.MatchDiacritics && !(_options.FastAscii && ascii);
        return TextMatch.Contains(fold ? TextMatch.Fold(parent) : parent, fold ? _folded : _text, !_options.MatchCase, false);
    }
}

sealed class EdgePred : Pred
{
    readonly string _text;
    readonly bool _atStart;
    readonly SearchOptions _options;

    public EdgePred(string arg, SearchOptions options, bool atStart)
    {
        _text = arg;
        _atStart = atStart;
        _options = options;
    }

    public override bool Match(Scan scan)
    {
        var comparison = _options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return _atStart
            ? scan.Name.StartsWith(_text, comparison)
            : scan.Name.EndsWith(_text, comparison);
    }
}

sealed class RegexPred : Pred
{
    readonly Regex _regex;
    public bool ForceName { get; init; }

    public RegexPred(string pattern, SearchOptions options)
    {
        var flags = options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase;
        try
        {
            _regex = new Regex(pattern, flags | RegexOptions.NonBacktracking);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            _regex = new Regex(pattern, flags, TimeSpan.FromMilliseconds(100));
        }
    }

    public override bool Match(Scan scan)
    {
        var usePath = !ForceName && (scan.Options.MatchPath ||
            (scan.Options.MatchPathOnSeparator && _regex.ToString().Contains('\\')));
        try
        {
            return _regex.IsMatch(usePath ? scan.Path : scan.Name);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}

sealed class PackedText
{
    readonly char[] _names;
    readonly int[] _nameAt;
    readonly char[] _dirs;
    readonly int[] _dirAt;
    readonly int[] _dirOf;

    PackedText(char[] names, int[] nameAt, char[] dirs, int[] dirAt, int[] dirOf)
    {
        _names = names;
        _nameAt = nameAt;
        _dirs = dirs;
        _dirAt = dirAt;
        _dirOf = dirOf;
    }

    public static PackedText Build(CatalogView view)
    {
        var items = view.Items;
        var directories = view.Directories;
        var nameAt = new int[items.Length + 1];
        var nameChars = 0;
        for (var i = 0; i < items.Length; i++)
            nameChars += items[i].Name.Length;
        var names = new char[nameChars];
        var cursor = 0;
        var dirOf = new int[items.Length];
        for (var i = 0; i < items.Length; i++)
        {
            nameAt[i] = cursor;
            var name = items[i].Name;
            name.CopyTo(0, names, cursor, name.Length);
            cursor += name.Length;
            dirOf[i] = items[i].DirectoryId;
        }

        nameAt[items.Length] = cursor;
        var dirAt = new int[directories.Length + 1];
        var dirChars = 0;
        for (var i = 0; i < directories.Length; i++)
            dirChars += directories[i].Length;
        var dirs = new char[dirChars];
        cursor = 0;
        for (var i = 0; i < directories.Length; i++)
        {
            dirAt[i] = cursor;
            var dir = directories[i];
            dir.CopyTo(0, dirs, cursor, dir.Length);
            cursor += dir.Length;
        }

        dirAt[directories.Length] = cursor;
        return new PackedText(names, nameAt, dirs, dirAt, dirOf);
    }

    public bool[] DirectoryHits(string needle, bool ignoreCase)
    {
        var count = _dirAt.Length - 1;
        var hit = new bool[count];
        var folder = needle.Length > 1 && needle[^1] == '\\' ? needle.AsSpan(0, needle.Length - 1) : ReadOnlySpan<char>.Empty;
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (var i = 0; i < count; i++)
        {
            var at = _dirAt[i];
            var len = _dirAt[i + 1] - at;
            var span = _dirs.AsSpan(at, len);
            if (span.Contains(needle, comparison) || (folder.Length > 0 && span.Equals(folder, comparison)))
                hit[i] = true;
        }

        return hit;
    }

    public bool NameHas(int item, string needle, bool ignoreCase)
    {
        var at = _nameAt[item];
        return Has(_names, at, _nameAt[item + 1] - at, needle, ignoreCase);
    }

    public bool OnDrive(int item, char drive, bool ignoreCase)
    {
        if (!Slice(item, out _, out _, out var dirAt, out var dirLen) || dirLen < 2)
            return false;
        if (_dirs[dirAt + 1] != ':')
            return false;
        return ignoreCase
            ? char.ToUpperInvariant(_dirs[dirAt]) == char.ToUpperInvariant(drive)
            : _dirs[dirAt] == drive;
    }

    public bool PathHas(int item, string needle, bool ignoreCase, bool[]? dirHit)
    {
        if (!Slice(item, out var nameAt, out var nameLen, out var dirAt, out var dirLen))
            dirLen = 0;
        var dir = _dirOf[item];
        if (dirHit != null && (uint)dir < (uint)dirHit.Length && dirHit[dir])
            return true;
        if (needle.IndexOf('\\') < 0)
            return Has(_names, nameAt, nameLen, needle, ignoreCase);
        var slash = needle.LastIndexOf('\\');
        if (slash < 0 || slash == needle.Length - 1)
            return false;
        return Starts(_names, nameAt, nameLen, needle, slash + 1, ignoreCase) &&
               Ends(_dirs, dirAt, dirLen, needle, 0, slash, ignoreCase);
    }

    bool Slice(int item, out int nameAt, out int nameLen, out int dirAt, out int dirLen)
    {
        nameAt = _nameAt[item];
        nameLen = _nameAt[item + 1] - nameAt;
        var dir = _dirOf[item];
        if ((uint)dir >= (uint)(_dirAt.Length - 1))
        {
            dirAt = 0;
            dirLen = 0;
            return false;
        }

        dirAt = _dirAt[dir];
        dirLen = _dirAt[dir + 1] - dirAt;
        return true;
    }

    static bool Has(char[] text, int at, int len, string needle, bool ignoreCase)
    {
        if (needle.Length == 0)
            return true;
        if (len < needle.Length)
            return false;
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return text.AsSpan(at, len).Contains(needle, comparison);
    }

    static bool Ends(char[] text, int at, int len, string needle, int needleAt, int needleLen, bool ignoreCase)
    {
        if (needleLen > len)
            return false;
        for (var i = 0; i < needleLen; i++)
        {
            if (!Same(text[at + len - needleLen + i], needle[needleAt + i], ignoreCase))
                return false;
        }

        return true;
    }

    static bool Starts(char[] text, int at, int len, string needle, int needleAt, bool ignoreCase)
    {
        var needleLen = needle.Length - needleAt;
        if (needleLen > len)
            return false;
        for (var i = 0; i < needleLen; i++)
        {
            if (!Same(text[at + i], needle[needleAt + i], ignoreCase))
                return false;
        }

        return true;
    }

    static bool Same(char left, char right, bool ignoreCase)
    {
        if (left == right)
            return true;
        if (!ignoreCase)
            return false;
        if ((uint)(left - 'A') <= 25)
            left = (char)(left + 32);
        if ((uint)(right - 'A') <= 25)
            right = (char)(right + 32);
        return left == right;
    }
}

static class TextMatch
{
    public static bool IsAscii(string text)
    {
        foreach (var c in text)
        {
            if (c > 127)
                return false;
        }

        return true;
    }

    public static string Fold(string text)
    {
        if (IsAscii(text))
            return text;
        var form = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(form.Length);
        foreach (var c in form)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        }

        return sb.ToString();
    }

    public static bool PathContains(string directory, string name, string needle, bool ignoreCase)
    {
        if (needle.Length == 0)
            return true;
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (directory.Length > 0 && directory.Contains(needle, comparison))
            return true;
        if (name.Length > 0 && name.Contains(needle, comparison))
            return true;
        var start = 0;
        while (start < needle.Length)
        {
            var slash = needle.IndexOf('\\', start);
            if (slash < 0)
                break;
            if (directory.EndsWith(needle.AsSpan(0, slash), comparison) &&
                name.StartsWith(needle.AsSpan(slash + 1), comparison))
                return true;
            start = slash + 1;
        }

        return false;
    }

    public static bool Contains(string hay, string needle, bool ignoreCase, bool wholeWord)
    {
        if (needle.Length == 0)
            return true;
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var from = 0;
        while (true)
        {
            var index = hay.IndexOf(needle, from, comparison);
            if (index < 0)
                return false;
            if (!wholeWord || IsBoundary(hay, index, index + needle.Length))
                return true;
            from = index + 1;
        }
    }

    public static bool Glob(string text, string pattern, bool ignoreCase)
    {
        var t = 0;
        var p = 0;
        var starT = -1;
        var starP = -1;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || CharsEqual(pattern[p], text[t], ignoreCase)))
            {
                t++;
                p++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                starP = p;
                starT = t;
                p++;
            }
            else if (starP >= 0)
            {
                p = starP + 1;
                t = ++starT;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
            p++;
        return p == pattern.Length;
    }

    static bool CharsEqual(char left, char right, bool ignoreCase) =>
        ignoreCase
            ? char.ToUpperInvariant(left) == char.ToUpperInvariant(right)
            : left == right;

    static bool IsBoundary(string text, int start, int end)
    {
        if (start > 0 && IsWord(text[start - 1]))
            return false;
        if (end < text.Length && IsWord(text[end]))
            return false;
        return true;
    }

    static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    public static long ParseSize(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || text.Equals("empty", StringComparison.OrdinalIgnoreCase))
            return 0;
        var index = 0;
        while (index < text.Length && (char.IsDigit(text[index]) || text[index] == '.'))
            index++;
        if (index == 0 || !double.TryParse(text[..index], NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            throw new FormatException("Size \"" + text + "\" is not a number.");
        var unit = text[index..].Trim().ToLowerInvariant();
        var factor = unit switch
        {
            "" or "b" => 1d,
            "k" or "kb" or "kib" => 1024d,
            "m" or "mb" or "mib" => 1024d * 1024,
            "g" or "gb" or "gib" => 1024d * 1024 * 1024,
            "t" or "tb" or "tib" => 1024d * 1024 * 1024 * 1024,
            _ => throw new FormatException("Unknown size unit \"" + unit + "\".")
        };
        return (long)(number * factor);
    }

    public static (long Min, long Max) ParseRange(string arg, Func<string, long> parse)
    {
        arg = arg.Trim();
        string? left = null;
        string? right = null;
        var op = "";
        if (arg.StartsWith(">="))
        {
            op = ">=";
            left = arg[2..];
        }
        else if (arg.StartsWith("<="))
        {
            op = "<=";
            left = arg[2..];
        }
        else if (arg.StartsWith('>'))
        {
            op = ">";
            left = arg[1..];
        }
        else if (arg.StartsWith('<'))
        {
            op = "<";
            left = arg[1..];
        }
        else if (arg.StartsWith('='))
        {
            left = arg[1..];
        }
        else
        {
            var dots = arg.IndexOf("..", StringComparison.Ordinal);
            var dash = arg.IndexOf('-', 1);
            if (dots > 0)
            {
                left = arg[..dots];
                right = arg[(dots + 2)..];
            }
            else if (dash > 0)
            {
                left = arg[..dash];
                right = arg[(dash + 1)..];
            }
            else
            {
                left = arg;
            }
        }

        if (right != null)
            return (parse(left!), parse(right));
        var value = parse(left!);
        return op switch
        {
            ">" => (value + 1, long.MaxValue),
            ">=" => (value, long.MaxValue),
            "<" => (long.MinValue, value - 1),
            "<=" => (long.MinValue, value),
            _ => (value, value)
        };
    }

    public static (DateTime Start, DateTime End) ParseDateRange(string arg)
    {
        var today = DateTime.Today;
        var token = arg.Trim().ToLowerInvariant();
        switch (token)
        {
            case "":
            case "today":
                return (today, today.AddDays(1));
            case "yesterday":
                return (today.AddDays(-1), today);
            case "thisweek":
                var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
                return (monday, monday.AddDays(7));
            case "thismonth":
                var month = new DateTime(today.Year, today.Month, 1);
                return (month, month.AddMonths(1));
            case "thisyear":
                var year = new DateTime(today.Year, 1, 1);
                return (year, year.AddYears(1));
            case "last7days" or "last7d":
                return (today.AddDays(-6), today.AddDays(1));
            case "last30days" or "last30d":
                return (today.AddDays(-29), today.AddDays(1));
        }

        if (token.StartsWith(">="))
            return (ParseDate(token[2..]), DateTime.MaxValue);
        if (token.StartsWith('>'))
            return (ParseDate(token[1..]).AddDays(1), DateTime.MaxValue);
        if (token.StartsWith("<="))
            return (DateTime.MinValue, ParseDate(token[2..]).AddDays(1));
        if (token.StartsWith('<'))
            return (DateTime.MinValue, ParseDate(token[1..]));
        var dots = token.IndexOf("..", StringComparison.Ordinal);
        if (dots > 0)
            return (ParseDate(token[..dots]), ParseDate(token[(dots + 2)..]).AddDays(1));
        if (token.StartsWith('='))
            token = token[1..];
        var day = ParseDate(token);
        return (day, day.AddDays(1));
    }

    static DateTime ParseDate(string text)
    {
        text = text.Trim();
        if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var value) &&
            !DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out value))
            throw new FormatException("Date \"" + text + "\" was not understood. Use yyyy-MM-dd, today, yesterday, thisweek, thismonth, thisyear, last7days, or last30days.");
        return value.Date;
    }
}
