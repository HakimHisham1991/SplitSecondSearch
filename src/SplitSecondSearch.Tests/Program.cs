namespace SplitSecondSearch.Tests;

static class Program
{
    static int Main()
    {
        var failed = 0;
        foreach (var test in Tests())
        {
            try
            {
                test.Run();
                Console.WriteLine("ok  " + test.Name);
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine("FAIL " + test.Name);
                Console.WriteLine(ex.Message);
            }
        }

        Console.WriteLine(failed == 0 ? "All tests passed." : failed + " test(s) failed.");
        return failed == 0 ? 0 : 1;
    }

    static IEnumerable<(string Name, Action Run)> Tests()
    {
        yield return ("and or not", AndOrNot);
        yield return ("quotes and wildcards", QuotesAndWildcards);
        yield return ("functions", Functions);
        yield return ("regex and whole word", RegexAndWholeWord);
        yield return ("diacritics", Diacritics);
        yield return ("presets and hidden", PresetsAndHidden);
        yield return ("catalog roundtrip", CatalogRoundtrip);
        yield return ("rename keeps children", RenameKeepsChildren);
        yield return ("exclude rules", ExcludeRules);
        yield return ("directory walk", DirectoryWalk);
        yield return ("no automatic volumes", NoAutomaticVolumes);
        yield return ("background and tray off", BackgroundAndTrayOff);
        yield return ("path search", PathSearch);
    }

    static void AndOrNot()
    {
        var view = Sample();
        var names = Names(view, "project notes");
        Expect(names, "project notes.md");
        names = Names(view, "notes | photo");
        Expect(names, "notes.txt", "project notes.md", "photo.jpg");
        names = Names(view, "notes !project");
        Expect(names, "notes.txt");
        names = Names(view, "(notes | photo) !jpg");
        Expect(names, "notes.txt", "project notes.md");
    }

    static void QuotesAndWildcards()
    {
        var view = Sample();
        Expect(Names(view, "\"project notes\""), "project notes.md");
        Expect(Names(view, "rep*"), "report.docx");
        Expect(Names(view, "*notes*"), "notes.txt", "project notes.md");
        Expect(Names(view, "photo.???"), "photo.jpg");
    }

    static void Functions()
    {
        var view = Sample();
        Expect(Names(view, "ext:txt;md"), "notes.txt", "project notes.md", "cafe.txt", "café.txt", "read me.txt");
        Expect(Names(view, "size:>1kb"), "report.docx");
        Expect(Names(view, "parent:docs"), "notes.txt", "report.docx", "project notes.md");
        Expect(Names(view, "path:archive"), "archive", "old.zip");
        Expect(Names(view, "nopath:notes"), "notes.txt", "project notes.md");
        Expect(Names(view, "folder:"), "docs", "archive");
        Expect(Names(view, "file:photo"), "photo.jpg");
        Expect(Names(view, "startwith:rep"), "report.docx");
        Expect(Names(view, "endwith:.zip"), "old.zip");
        Expect(Names(view, "len:>12"), "project notes.md");
        Expect(Names(view, "runcount:>1"), "notes.txt");
        Expect(Names(view, "attrib:h"), "secret.sys");
        Expect(Names(view, "dm:today"));
    }

    static void RegexAndWholeWord()
    {
        var view = Sample();
        var options = new SearchOptions { Regex = true };
        Expect(HitNames(view, "^rep", options), "report.docx");
        options = new SearchOptions { WholeWord = true };
        Expect(HitNames(view, "read", options), "read me.txt");
        Expect(HitNames(view, "notes", options), "notes.txt", "project notes.md");
    }

    static void Diacritics()
    {
        var view = Sample();
        Expect(Names(view, "cafe"), "cafe.txt");
        var folded = new SearchOptions { FastAscii = false, MatchDiacritics = false };
        Expect(HitNames(view, "cafe", folded), "cafe.txt", "café.txt");
        var exact = new SearchOptions { FastAscii = false, MatchDiacritics = true };
        Expect(HitNames(view, "café", exact), "café.txt");
    }

    static void PresetsAndHidden()
    {
        var view = Sample();
        Expect(HitNames(view, "", new SearchOptions { Preset = "Images" }), "photo.jpg");
        Expect(HitNames(view, "", new SearchOptions { Preset = "Folders" }), "docs", "archive");
        Expect(HitNames(view, "", new SearchOptions { ExcludeHidden = true }).Contains("secret.sys"), false);
        Expect(HitNames(view, "", new SearchOptions { HideWhenEmpty = true }));
    }

    static void CatalogRoundtrip()
    {
        var catalog = SampleCatalog();
        var dir = Path.Combine(Path.GetTempPath(), "sss-roundtrip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var compress in new[] { true, false })
            {
                var path = Path.Combine(dir, compress ? "c.bin" : "p.bin");
                CatalogStore.Save(path, catalog, compress);
                var loaded = CatalogStore.TryLoad(path) ?? throw new Exception("catalog did not load");
                var view = loaded.View();
                if (view.Items.Length != catalog.View().Items.Length)
                    throw new Exception("item count changed");
                Expect(Names(view, "notes"), "notes.txt", "project notes.md");
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    static void RenameKeepsChildren()
    {
        var catalog = new LiveCatalog();
        Add(catalog, @"C:\a", true);
        Add(catalog, @"C:\a\child.txt", false);
        Add(catalog, @"C:\a\sub\x.txt", false);
        catalog.ApplyRename(@"C:\a", @"C:\b");
        var view = catalog.View();
        var paths = view.Items.Select(view.FullPath).OrderBy(path => path).ToArray();
        ExpectEqual(paths, [@"C:\b", @"C:\b\child.txt", @"C:\b\sub\x.txt"]);
    }

    static void ExcludeRules()
    {
        if (!CatalogFilters.IsExcluded(@"C:\work\bin\app.exe", ["bin"]))
            throw new Exception("segment exclude missed bin");
        if (CatalogFilters.IsExcluded(@"C:\work\binding.txt", ["bin"]))
            throw new Exception("segment exclude matched inside a name");
        if (!CatalogFilters.IsExcluded(@"C:\work\temp\a.txt", [@"C:\work\temp"]))
            throw new Exception("prefix exclude missed");
        if (CatalogFilters.IsExcluded(@"C:\work\temperature\a.txt", [@"C:\work\temp"]))
            throw new Exception("prefix exclude matched a longer folder");
    }

    static void DirectoryWalk()
    {
        var root = Path.Combine(Path.GetTempPath(), "sss-walk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "keep"));
        Directory.CreateDirectory(Path.Combine(root, "skip"));
        File.WriteAllText(Path.Combine(root, "keep", "a.txt"), "a");
        File.WriteAllText(Path.Combine(root, "skip", "b.txt"), "b");
        try
        {
            var catalog = CatalogBuilder.Build(new IndexRequest
            {
                IncludeFixedVolumes = false,
                PreferUsn = false,
                SessionRoots = [root],
                Exclude = ["skip"]
            }, null, CancellationToken.None);
            var names = catalog.View().Items.Select(item => item.Name).ToArray();
            if (!names.Contains("a.txt") || names.Contains("b.txt") || names.Contains("skip"))
                throw new Exception("walk produced " + string.Join(", ", names));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static void PathSearch()
    {
        var catalog = new LiveCatalog();
        Add(catalog, @"C:\DOWNLOAD", true);
        Add(catalog, @"C:\DOWNLOAD\a.txt", false, 10);
        Add(catalog, @"C:\DOWNLOAD\sub\b.txt", false, 10);
        Add(catalog, @"C:\DOWNLOADS\c.txt", false, 10);
        Add(catalog, @"D:\DOWNLOAD\d.txt", false, 10);
        Add(catalog, @"C:\photo.jpg", false, 10);
        var view = catalog.View();
        Expect(Names(view, @"C:\DOWNLOAD\"), "a.txt", "b.txt");
        Expect(Names(view, "\"C:\\DOWNLOAD\\\""), "a.txt", "b.txt");
        Expect(Names(view, @"C:\DOWNLOAD"), "DOWNLOAD", "a.txt", "b.txt", "c.txt");
        Expect(Names(view, "C:"), "DOWNLOAD", "a.txt", "b.txt", "c.txt", "photo.jpg");
        Expect(Names(view, "D:"), "d.txt");
        Expect(Names(view, "!C:"), "d.txt");
    }

    static void BackgroundAndTrayOff()
    {
        var settings = new AppSettings();
        if (settings.RunInBackground || settings.ShowTray)
            throw new Exception("background or tray is on by default");
    }

    static void NoAutomaticVolumes()
    {
        var settings = new AppSettings();
        if (settings.IncludeFixedVolumes || settings.IncludeRemovableVolumes)
            throw new Exception("fixed or removable volumes are on by default");
        var file = PortablePaths.CatalogFile(settings);
        var expected = Path.Combine(PortablePaths.DefaultDatabaseDirectory, "SplitSecondSearch.db");
        if (!file.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new Exception(file);
        var custom = PortablePaths.CatalogFile(new AppSettings { DatabaseFolder = @"D:\indexes" });
        if (!custom.Equals(@"D:\indexes\SplitSecondSearch.db", StringComparison.OrdinalIgnoreCase))
            throw new Exception(custom);

        var roots = CatalogBuilder.ResolveRoots(new IndexRequest());
        if (roots.Count != 0)
            throw new Exception("empty folder list resolved " + string.Join(", ", roots));

        var folder = Path.Combine(Path.GetTempPath(), "sss-roots-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            roots = CatalogBuilder.ResolveRoots(new IndexRequest { FolderIndexes = [folder] });
            if (roots.Count != 1 || !roots[0].Equals(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase))
                throw new Exception(string.Join(", ", roots));
        }
        finally
        {
            Directory.Delete(folder);
        }
    }

    static CatalogView Sample() => SampleCatalog().View();

    static LiveCatalog SampleCatalog()
    {
        var catalog = new LiveCatalog();
        var today = DateTime.UtcNow.Date.AddYears(-2);
        Add(catalog, @"C:\docs", true, modified: today);
        Add(catalog, @"C:\docs\notes.txt", false, 100, modified: today, runs: 3);
        Add(catalog, @"C:\docs\report.docx", false, 5000, modified: today);
        Add(catalog, @"C:\docs\project notes.md", false, 20, modified: today);
        Add(catalog, @"C:\archive", true, modified: today);
        Add(catalog, @"C:\archive\old.zip", false, 80, modified: today);
        Add(catalog, @"C:\photo.jpg", false, 200, modified: today);
        Add(catalog, @"C:\cafe.txt", false, 4, modified: today);
        Add(catalog, @"C:\café.txt", false, 4, modified: today);
        Add(catalog, @"C:\read me.txt", false, 4, modified: today);
        Add(catalog, @"C:\secret.sys", false, 4, modified: today, attributes: FileAttributes.Hidden);
        return catalog;
    }

    static void Add(LiveCatalog catalog, string path, bool directory, long size = 0, DateTime? modified = null, int runs = 0, FileAttributes attributes = FileAttributes.Archive)
    {
        var parent = Path.GetDirectoryName(path) ?? "";
        if (directory)
            attributes |= FileAttributes.Directory;
        catalog.Add(new FileItem
        {
            DirectoryId = catalog.GetOrAddDirectory(parent),
            Name = Path.GetFileName(path),
            Size = directory ? -1 : size,
            ModifiedUtcTicks = (modified ?? DateTime.UtcNow).Ticks,
            Attributes = attributes,
            RunCount = runs
        }, path);
    }

    static string[] Names(CatalogView view, string query) =>
        HitNames(view, query, new SearchOptions());

    static string[] HitNames(CatalogView view, string query, SearchOptions options)
    {
        var hit = Searcher.Search(view, query, options);
        if (hit.Error != null)
            throw new Exception(hit.Error);
        return hit.Ids.Select(id => view.Items[id].Name).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    static void Expect(IEnumerable<string> actual, params string[] expected)
    {
        var got = actual.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        var want = expected.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        if (!got.SequenceEqual(want, StringComparer.OrdinalIgnoreCase))
            throw new Exception("expected [" + string.Join(", ", want) + "] got [" + string.Join(", ", got) + "]");
    }

    static void Expect(bool actual, bool expected)
    {
        if (actual != expected)
            throw new Exception("expected " + expected + " got " + actual);
    }

    static void ExpectEqual(string[] actual, string[] expected)
    {
        var got = actual.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        var want = expected.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        if (!got.SequenceEqual(want, StringComparer.OrdinalIgnoreCase))
            throw new Exception("expected [" + string.Join(", ", want) + "] got [" + string.Join(", ", got) + "]");
    }
}
