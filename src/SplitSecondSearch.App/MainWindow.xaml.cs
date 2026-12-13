using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SplitSecondSearch;

public partial class MainWindow : Window
{
    static int _opened;

    readonly App _app;
    readonly DispatcherTimer _searchTimer;
    readonly bool _restorePlacement;
    int _generation;
    int _appliedGeneration;
    CancellationTokenSource? _searchCancel;
    bool _ready;
    bool _syncing;
    bool _exit;
    bool _forceSort;
    bool _dragFromItem;
    Point _dragStart;
    string? _shownQuery;
    HwndSource? _source;

    public MainWindow()
    {
        InitializeComponent();
        Icon = AppIcon.Image;
        _restorePlacement = _opened++ == 0;
        _app = App.CurrentApp;
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            RunSearch(recordHistory: false);
        };
        _app.Index.Updated += OnIndexUpdated;
        _app.Index.StatusChanged += () => IndexText.Text = _app.Index.Status;
        IndexText.Text = _app.Index.Status;
        BuildFilters();
        BuildColumns();
        SyncChecks();
        RebuildBookmarkMenu();
        if (_restorePlacement)
            RestorePlacement();
        Topmost = _app.Settings.AlwaysOnTop;
        Results.FontSize = Math.Clamp(_app.Settings.TextSize, 11, 24);
        if (!string.IsNullOrEmpty(_app.Launch.Search) && _restorePlacement)
            SearchBox.Text = _app.Launch.Search;
        UpdateHint();
        Loaded += (_, _) =>
        {
            _ready = true;
            SearchBox.Focus();
            EnsureTray();
            RunSearch(false);
        };
    }

    public void OnInstanceMessage(string message)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (message == "QUIT")
            {
                ExitApp(this, new RoutedEventArgs());
                return;
            }

            if (message.StartsWith("SEARCH\n", StringComparison.Ordinal))
                SearchBox.Text = message["SEARCH\n".Length..];
            RevealWindow();
            RunSearch(true);
        });
    }

    void OnActivated(object sender, EventArgs e) => _app.ActiveWindow = this;

    void OnIndexUpdated()
    {
        if (_ready)
            ScheduleSearch();
    }

    void ScheduleSearch()
    {
        if (!_ready)
            return;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        UpdateHint();
        if (_ready && _app.Settings.SearchAsYouType)
            ScheduleSearch();
    }

    void UpdateHint() => SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    void RunSearch(bool recordHistory)
    {
        if (!_ready)
            return;
        var query = SearchBox.Text;
        var options = _app.Settings.ToSearchOptions();
        var generation = ++_generation;
        var column = _app.Settings.SortColumn;
        var ascending = _app.Settings.SortAscending;
        var force = _forceSort;
        var highlight = _app.Settings.Highlight;
        var matchCase = options.MatchCase;
        var keepPlace = string.Equals(query, _shownQuery, StringComparison.Ordinal);
        var scrollOffset = keepPlace ? ResultScroll()?.VerticalOffset ?? 0 : 0;
        _searchCancel?.Cancel();
        _searchCancel?.Dispose();
        var cancel = new CancellationTokenSource();
        _searchCancel = cancel;
        var token = cancel.Token;
        var catalog = _app.Index.Current;
        _ = Task.Run(() =>
        {
            var snapshot = catalog.View();
            var hit = Searcher.Search(snapshot, query, options, cancel: token);
            var sort = false;
            if (!hit.Cancelled && hit.Error == null && !token.IsCancellationRequested)
            {
                sort = force || hit.Ids.Length <= 100_000;
                if (sort && hit.Ids.Length > 1)
                    Array.Sort(hit.Ids, (a, b) => Searcher.Compare(snapshot, a, b, column, ascending, _app.Runs.Get));
            }

            return (hit, snapshot, sort);
        }).ContinueWith(task =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (generation < _appliedGeneration || token.IsCancellationRequested)
                    return;
                if (task.IsFaulted)
                {
                    ResultText.Text = task.Exception?.GetBaseException().Message ?? "Search failed.";
                    return;
                }

                var (hit, snapshot, sorted) = task.Result;
                if (hit.Cancelled)
                    return;
                _appliedGeneration = generation;
                _shownQuery = query;
                Results.ItemsSource = new ResultList(snapshot, hit.Ids, hit.Highlight, matchCase, highlight, _app.Runs);
                if (!keepPlace)
                {
                    ResultScroll()?.ScrollToVerticalOffset(0);
                    if (Results.Items.Count > 0)
                        Results.SelectedIndex = 0;
                    Dispatcher.BeginInvoke(() => ResultScroll()?.ScrollToVerticalOffset(0), DispatcherPriority.ContextIdle);
                }
                else if (scrollOffset > 0)
                {
                    var restore = scrollOffset;
                    Dispatcher.BeginInvoke(() => ResultScroll()?.ScrollToVerticalOffset(restore), DispatcherPriority.ContextIdle);
                }
                ResultText.Text = hit.Error ?? hit.Count.ToString("N0") + " result" + (hit.Count == 1 ? "" : "s");
                TimeText.Text = hit.ElapsedMilliseconds + " ms" + (sorted ? "" : " · click a column to sort");
                Title = string.IsNullOrWhiteSpace(query) ? "SplitSecondSearch" : query + " — SplitSecondSearch";
                if (recordHistory)
                    Remember(query);
            }, DispatcherPriority.Background);
        });
    }

    void Remember(string query)
    {
        if (!_app.Settings.SearchHistoryEnabled || string.IsNullOrWhiteSpace(query))
            return;
        var cutoff = DateTime.UtcNow.AddDays(-Math.Max(1, _app.Settings.SearchHistoryDays)).Ticks;
        _app.Settings.SearchHistory.RemoveAll(entry =>
            entry.UtcTicks < cutoff || entry.Query.Equals(query, StringComparison.OrdinalIgnoreCase));
        _app.Settings.SearchHistory.Insert(0, new HistoryEntry { Query = query, UtcTicks = DateTime.UtcNow.Ticks });
        if (_app.Settings.SearchHistory.Count > 100)
            _app.Settings.SearchHistory.RemoveRange(100, _app.Settings.SearchHistory.Count - 100);
        _app.SaveSettings();
    }

    void BuildFilters()
    {
        FilterBox.ItemsSource = Searcher.Presets;
        FilterBox.SelectedItem = Searcher.Presets.Contains(_app.Settings.Filter) ? _app.Settings.Filter : "Everything";
        FilterBox.SelectionChanged += (_, _) =>
        {
            if (!_ready || FilterBox.SelectedItem is not string preset)
                return;
            _app.Settings.Filter = preset;
            _app.SaveSettings();
            RunSearch(false);
        };
    }

    void SyncChecks()
    {
        _syncing = true;
        CaseButton.IsChecked = MenuMatchCase.IsChecked = _app.Settings.MatchCase;
        WordButton.IsChecked = MenuWholeWord.IsChecked = _app.Settings.MatchWholeWord;
        PathButton.IsChecked = MenuMatchPath.IsChecked = _app.Settings.MatchPath;
        RegexButton.IsChecked = MenuRegex.IsChecked = _app.Settings.Regex;
        MenuDiacritics.IsChecked = _app.Settings.MatchDiacritics;
        MenuFastAscii.IsChecked = _app.Settings.FastAscii;
        MenuPathSeparator.IsChecked = _app.Settings.MatchPathOnSeparator;
        MenuSearchAsYouType.IsChecked = _app.Settings.SearchAsYouType;
        MenuHideEmpty.IsChecked = _app.Settings.HideResultsWhenEmpty;
        MenuStatus.IsChecked = _app.Settings.StatusBar;
        MenuOnTop.IsChecked = _app.Settings.AlwaysOnTop;
        MenuHighlight.IsChecked = _app.Settings.Highlight;
        MenuHttp.IsChecked = _app.Settings.HttpEnabled;
        Status.Visibility = _app.Settings.StatusBar ? Visibility.Visible : Visibility.Collapsed;
        _syncing = false;
    }

    void OnToggleButton(object sender, RoutedEventArgs e)
    {
        if (_syncing)
            return;
        _app.Settings.MatchCase = CaseButton.IsChecked == true;
        _app.Settings.MatchWholeWord = WordButton.IsChecked == true;
        _app.Settings.MatchPath = PathButton.IsChecked == true;
        _app.Settings.Regex = RegexButton.IsChecked == true;
        SyncChecks();
        _app.SaveSettings();
        RunSearch(false);
    }

    void ToggleSearchOption(object sender, RoutedEventArgs e)
    {
        if (_syncing)
            return;
        _app.Settings.MatchCase = MenuMatchCase.IsChecked;
        _app.Settings.MatchWholeWord = MenuWholeWord.IsChecked;
        _app.Settings.MatchPath = MenuMatchPath.IsChecked;
        _app.Settings.Regex = MenuRegex.IsChecked;
        _app.Settings.MatchDiacritics = MenuDiacritics.IsChecked;
        _app.Settings.FastAscii = MenuFastAscii.IsChecked;
        _app.Settings.MatchPathOnSeparator = MenuPathSeparator.IsChecked;
        _app.Settings.SearchAsYouType = MenuSearchAsYouType.IsChecked;
        _app.Settings.HideResultsWhenEmpty = MenuHideEmpty.IsChecked;
        SyncChecks();
        _app.SaveSettings();
        RunSearch(false);
    }

    void ToggleViewOption(object sender, RoutedEventArgs e)
    {
        if (_syncing)
            return;
        _app.Settings.StatusBar = MenuStatus.IsChecked;
        _app.Settings.AlwaysOnTop = MenuOnTop.IsChecked;
        _app.Settings.Highlight = MenuHighlight.IsChecked;
        Topmost = _app.Settings.AlwaysOnTop;
        SyncChecks();
        _app.SaveSettings();
        RunSearch(false);
    }

    void BuildColumns()
    {
        Grid.Columns.Clear();
        MenuColumns.Items.Clear();
        var template = (DataTemplate)FindResource("NameTemplate");
        foreach (var column in ColumnCatalog)
        {
            var visible = _app.Settings.VisibleColumns.Contains(column.Key);
            var menu = new MenuItem
            {
                Header = column.Header,
                IsCheckable = true,
                IsChecked = visible,
                Tag = column.Key,
                StaysOpenOnClick = true
            };
            menu.Click += (_, _) =>
            {
                if (menu.IsChecked)
                {
                    if (!_app.Settings.VisibleColumns.Contains(column.Key))
                        _app.Settings.VisibleColumns.Add(column.Key);
                }
                else
                {
                    _app.Settings.VisibleColumns.Remove(column.Key);
                }

                if (_app.Settings.VisibleColumns.Count == 0)
                {
                    _app.Settings.VisibleColumns.Add("Name");
                    menu.IsChecked = true;
                }

                BuildColumns();
                _app.SaveSettings();
            };
            MenuColumns.Items.Add(menu);
            if (!menu.IsChecked)
                continue;
            var caption = column.Header;
            if (_app.Settings.SortColumn == column.Key)
                caption += _app.Settings.SortAscending ? " ▲" : " ▼";
            var header = new GridViewColumnHeader { Content = caption, Tag = column.Key };
            var viewColumn = new GridViewColumn { Header = header, Width = column.Width };
            if (column.Key == "Name")
                viewColumn.CellTemplate = template;
            else
                viewColumn.DisplayMemberBinding = new System.Windows.Data.Binding(column.Binding);
            Grid.Columns.Add(viewColumn);
        }
    }

    void OnColumnClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader header || header.Tag is not string key)
            return;
        if (_app.Settings.SortColumn == key)
            _app.Settings.SortAscending = !_app.Settings.SortAscending;
        else
        {
            _app.Settings.SortColumn = key;
            _app.Settings.SortAscending = true;
        }

        _forceSort = true;
        BuildColumns();
        _app.SaveSettings();
        RunSearch(false);
    }

    List<string> SelectedPaths()
    {
        var paths = new List<string>();
        foreach (var item in Results.SelectedItems)
        {
            if (item is ResultRow row)
                paths.Add(row.FullPath);
        }

        return paths;
    }

    void OpenSelected(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindAncestor<GridViewColumnHeader>(source) != null)
            return;
        OpenSelected();
    }

    void OpenSelected()
    {
        foreach (var path in SelectedPaths())
        {
            try
            {
                ShellActions.Open(path);
                _app.Runs.Increment(path);
                if (_app.Settings.CloseOnExecute)
                {
                    Hide();
                    break;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "SplitSecondSearch", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        _app.SaveSettings();
        Results.Items.Refresh();
    }

    void RevealSelected(object sender, RoutedEventArgs e)
    {
        foreach (var path in SelectedPaths())
        {
            try { ShellActions.Reveal(path); }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "SplitSecondSearch");
            }
        }
    }

    void CopyFullName(object sender, RoutedEventArgs e)
    {
        var paths = SelectedPaths();
        if (paths.Count > 0)
            Clipboard.SetText(string.Join(Environment.NewLine, paths));
    }

    void CopyPath(object sender, RoutedEventArgs e)
    {
        var paths = SelectedPaths().Select(Path.GetDirectoryName).Where(path => !string.IsNullOrEmpty(path)).Distinct().ToList();
        if (paths.Count > 0)
            Clipboard.SetText(string.Join(Environment.NewLine, paths));
    }

    void CopyCsv(object sender, RoutedEventArgs e)
    {
        if (Results.ItemsSource is not ResultList list)
            return;
        using var writer = new StringWriter();
        list.WriteCsv(writer);
        Clipboard.SetText(writer.ToString());
    }

    void SelectAll(object sender, RoutedEventArgs e) => Results.SelectAll();

    void InvertSelection(object sender, RoutedEventArgs e)
    {
        if (Results.Items.Count > 50_000)
        {
            ResultText.Text = "Selection is too large to invert.";
            return;
        }

        var selected = new HashSet<string>(
            Results.SelectedItems.OfType<ResultRow>().Select(row => row.FullPath),
            StringComparer.OrdinalIgnoreCase);
        Results.SelectedItems.Clear();
        for (var i = 0; i < Results.Items.Count; i++)
        {
            if (Results.Items[i] is ResultRow row && !selected.Contains(row.FullPath))
                Results.SelectedItems.Add(row);
        }
    }

    void DeleteSelected(object sender, RoutedEventArgs e)
    {
        var paths = SelectedPaths();
        if (paths.Count == 0)
            return;
        if (MessageBox.Show(this, "Move " + paths.Count + " item(s) to the Recycle Bin?", "SplitSecondSearch", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        if (!ShellActions.Recycle(paths))
        {
            MessageBox.Show(this, "Those items could not be moved to the Recycle Bin.", "SplitSecondSearch");
            return;
        }

        foreach (var path in paths)
            _app.Index.Current.MarkDeleted(path);
        RunSearch(false);
    }

    void RenameSelected(object sender, RoutedEventArgs e)
    {
        var paths = SelectedPaths();
        if (paths.Count != 1)
            return;
        var path = paths[0];
        var name = Path.GetFileName(path);
        if (!Dialogs.Prompt(this, "Rename", "New name", name, out var next) || string.IsNullOrWhiteSpace(next) || next == name)
            return;
        var destination = Path.Combine(Path.GetDirectoryName(path) ?? "", next);
        try
        {
            if (Directory.Exists(path))
                Directory.Move(path, destination);
            else
                File.Move(path, destination);
            _app.Index.Current.ApplyRename(path, destination);
            RunSearch(false);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "SplitSecondSearch");
        }
    }

    void PropertiesSelected(object sender, RoutedEventArgs e)
    {
        foreach (var path in SelectedPaths())
            ShellActions.Properties(path);
    }

    void ExportResults(object sender, RoutedEventArgs e)
    {
        if (Results.ItemsSource is not ResultList list)
            return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv",
            FileName = "SplitSecondSearch.csv"
        };
        if (dialog.ShowDialog(this) != true)
            return;
        using var writer = new StreamWriter(dialog.FileName);
        list.WriteCsv(writer);
    }

    void LoadFileList(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Text (*.txt;*.csv)|*.txt;*.csv|All files|*.*"
        };
        if (dialog.ShowDialog(this) != true)
            return;
        if (!_app.Settings.FileLists.Contains(dialog.FileName, StringComparer.OrdinalIgnoreCase))
            _app.Settings.FileLists.Add(dialog.FileName);
        _app.SaveSettings();
        _app.Index.Rebuild();
    }

    void NewWindow(object sender, RoutedEventArgs e)
    {
        var window = new MainWindow();
        window.Show();
    }

    void RefreshIndex(object sender, RoutedEventArgs e) => _app.Index.Rebuild();

    void StopIndex(object sender, RoutedEventArgs e) => _app.Index.StopIndexing();

    void ZoomIn(object sender, RoutedEventArgs e) => SetZoom(1);

    void ZoomOut(object sender, RoutedEventArgs e) => SetZoom(-1);

    void ZoomReset(object sender, RoutedEventArgs e)
    {
        _app.Settings.TextSize = 13;
        Results.FontSize = 13;
        _app.SaveSettings();
    }

    void SetZoom(double delta)
    {
        var size = Math.Clamp(_app.Settings.TextSize + delta, 11, 24);
        _app.Settings.TextSize = size;
        Results.FontSize = size;
        _app.SaveSettings();
    }

    void AddBookmark(object sender, RoutedEventArgs e)
    {
        if (!Dialogs.Prompt(this, "Bookmark", "Name", SearchBox.Text, out var name) || string.IsNullOrWhiteSpace(name))
            return;
        _app.Settings.Bookmarks.Add(new Bookmark
        {
            Name = name.Trim(),
            Query = SearchBox.Text,
            MatchCase = _app.Settings.MatchCase,
            WholeWord = _app.Settings.MatchWholeWord,
            MatchPath = _app.Settings.MatchPath,
            Regex = _app.Settings.Regex,
            MatchDiacritics = _app.Settings.MatchDiacritics
        });
        RebuildBookmarkMenu();
        _app.SaveSettings();
    }

    void OrganizeBookmarks(object sender, RoutedEventArgs e)
    {
        var dialog = new BookmarksWindow(_app.Settings.Bookmarks) { Owner = this };
        dialog.ShowDialog();
        RebuildBookmarkMenu();
        _app.SaveSettings();
    }

    void RebuildBookmarkMenu()
    {
        var menu = BookmarkSeparator.Parent as MenuItem;
        if (menu == null)
            return;
        var index = menu.Items.IndexOf(BookmarkSeparator);
        while (menu.Items.Count > index + 1)
            menu.Items.RemoveAt(index + 1);
        foreach (var bookmark in _app.Settings.Bookmarks)
        {
            var item = new MenuItem { Header = bookmark.Name, Tag = bookmark };
            item.Click += (_, _) => ApplyBookmark(bookmark);
            menu.Items.Add(item);
        }
    }

    void ApplyBookmark(Bookmark bookmark)
    {
        _app.Settings.MatchCase = bookmark.MatchCase;
        _app.Settings.MatchWholeWord = bookmark.WholeWord;
        _app.Settings.MatchPath = bookmark.MatchPath;
        _app.Settings.Regex = bookmark.Regex;
        _app.Settings.MatchDiacritics = bookmark.MatchDiacritics;
        SyncChecks();
        SearchBox.Text = bookmark.Query;
        RunSearch(true);
    }

    void ShowHistory(object sender, RoutedEventArgs e)
    {
        if (_app.Settings.SearchHistory.Count == 0)
            return;
        var menu = new ContextMenu { PlacementTarget = SearchBox };
        foreach (var entry in _app.Settings.SearchHistory.Take(30))
        {
            var item = new MenuItem { Header = entry.Query };
            item.Click += (_, _) =>
            {
                SearchBox.Text = entry.Query;
                RunSearch(false);
            };
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    void OpenOptions(object sender, RoutedEventArgs e)
    {
        var before = IndexSignature(_app.Settings);
        var previousDatabase = PortablePaths.CatalogFile(_app.Settings);
        var dialog = new OptionsWindow(_app.Settings) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;
        var nextDatabase = PortablePaths.CatalogFile(dialog.Draft);
        try
        {
            if (!previousDatabase.Equals(nextDatabase, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(previousDatabase) && !File.Exists(nextDatabase))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(nextDatabase)!);
                File.Move(previousDatabase, nextDatabase);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "SplitSecondSearch");
        }

        _app.Settings = dialog.Draft;
        _app.Index.Settings = dialog.Draft;
        try
        {
            WindowsStartup.Apply(dialog.Draft.StartWithWindows);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "SplitSecondSearch");
        }

        Topmost = dialog.Draft.AlwaysOnTop;
        Results.FontSize = Math.Clamp(dialog.Draft.TextSize, 11, 24);
        SyncChecks();
        BuildColumns();
        EnsureTray();
        _app.Index.ApplyHttp();
        _app.SaveSettings();
        RegisterHotkey();
        if (dialog.ForceRebuild || before != IndexSignature(dialog.Draft))
            _app.Index.Rebuild();
        else if (!previousDatabase.Equals(nextDatabase, StringComparison.OrdinalIgnoreCase))
            _app.Index.Reload();
        else
            RunSearch(false);
    }

    static string IndexSignature(AppSettings settings) =>
        settings.IncludeFixedVolumes + "|" + settings.IncludeRemovableVolumes + "|" + settings.PreferUsn + "|" +
        string.Join(";", settings.FolderIndexes) + "|" + string.Join(";", settings.FileLists) + "|" +
        string.Join(";", settings.ExcludeFolders);

    void ToggleHttp(object sender, RoutedEventArgs e)
    {
        if (_syncing)
            return;
        _app.Settings.HttpEnabled = MenuHttp.IsChecked;
        _app.Index.ApplyHttp();
        _app.SaveSettings();
    }

    void OpenDataFolder(object sender, RoutedEventArgs e)
    {
        var folder = PortablePaths.ResolveDatabaseDirectory(_app.Settings);
        Directory.CreateDirectory(folder);
        ShellActions.Open(folder);
    }

    void ShowLog(object sender, RoutedEventArgs e)
    {
        var box = new TextBox
        {
            Text = _app.Index.Log,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            Margin = new Thickness(8)
        };
        new Window
        {
            Title = "Index log",
            Icon = AppIcon.Image,
            Content = box,
            Width = 640,
            Height = 420,
            Owner = this
        }.Show();
    }

    void ShowSyntax(object sender, RoutedEventArgs e) => new SyntaxWindow { Owner = this }.ShowDialog();

    static string ProductVersion
    {
        get
        {
            var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            return version == null ? "0.0.0" : version.ToString(3);
        }
    }

    void ShowAbout(object sender, RoutedEventArgs e)
    {
        var window = new Window
        {
            Title = "About SplitSecondSearch",
            Icon = AppIcon.Image,
            Width = 560,
            Height = 480,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false
        };
        var close = new Button
        {
            Content = "Close",
            Width = 88,
            Height = 26,
            IsDefault = true,
            IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(16, 12, 16, 16)
        };
        close.Click += (_, _) => window.DialogResult = true;
        var name = new TextBlock
        {
            Text = "SplitSecondSearch",
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(16, 16, 16, 0)
        };
        var versionLine = new TextBlock
        {
            Text = "Version " + ProductVersion,
            FontSize = 14,
            Margin = new Thickness(16, 8, 16, 12)
        };
        var license = new TextBox
        {
            Text = MitLicense.Trim(),
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13,
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(16, 0, 16, 0)
        };
        DockPanel.SetDock(close, Dock.Bottom);
        DockPanel.SetDock(name, Dock.Top);
        DockPanel.SetDock(versionLine, Dock.Top);
        var root = new DockPanel();
        root.Children.Add(close);
        root.Children.Add(name);
        root.Children.Add(versionLine);
        root.Children.Add(license);
        window.Content = root;
        window.ShowDialog();
    }

    const string MitLicense = """
        MIT License

        Copyright (c) 2026 Abdul Hakim Mohd Hisham

        Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

        The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

        THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
        """;

    void ExitApp(object sender, RoutedEventArgs e)
    {
        foreach (var window in Application.Current.Windows.OfType<MainWindow>().ToList())
            window._exit = true;
        foreach (var window in Application.Current.Windows.OfType<MainWindow>().ToList())
            window.Close();
    }

    void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        var inSearch = SearchBox.IsKeyboardFocusWithin;
        if (e.Key == Key.Escape)
        {
            if (SearchBox.Text.Length > 0)
                SearchBox.Clear();
            else if (_app.Settings.ShowTray && _app.Settings.RunInBackground)
                Hide();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && mods == ModifierKeys.Control)
        {
            RevealSelected(this, e);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            if (inSearch && !_app.Settings.SearchAsYouType)
                RunSearch(true);
            else
                OpenSelected();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F5)
        {
            RefreshIndex(this, e);
            e.Handled = true;
        }
        else if (e.Key == Key.F2 && !inSearch)
        {
            RenameSelected(this, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && !inSearch)
        {
            DeleteSelected(this, e);
            e.Handled = true;
        }
        else if (e.Key == Key.F && mods == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.C && mods == ModifierKeys.Control && !inSearch)
        {
            CopyFullName(this, e);
            e.Handled = true;
        }
        else if (e.Key == Key.C && mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            CopyPath(this, e);
            e.Handled = true;
        }
        else if (e.Key == Key.A && mods == ModifierKeys.Control && !inSearch)
        {
            SelectAll(this, e);
            e.Handled = true;
        }
        else if ((e.Key == Key.System && e.SystemKey == Key.Enter) || (e.Key == Key.Enter && mods == ModifierKeys.Alt))
        {
            PropertiesSelected(this, e);
            e.Handled = true;
        }
        else if ((e.Key == Key.OemPlus || e.Key == Key.Add) && mods.HasFlag(ModifierKeys.Control) && !mods.HasFlag(ModifierKeys.Alt))
        {
            ZoomIn(this, e);
            e.Handled = true;
        }
        else if ((e.Key == Key.OemMinus || e.Key == Key.Subtract) && mods == ModifierKeys.Control)
        {
            ZoomOut(this, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Down && mods == ModifierKeys.Control)
        {
            ShowHistory(this, e);
            e.Handled = true;
        }
    }

    void OnResultBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (Keyboard.IsKeyDown(Key.Down) || Keyboard.IsKeyDown(Key.Up) ||
            Keyboard.IsKeyDown(Key.PageDown) || Keyboard.IsKeyDown(Key.PageUp) ||
            Keyboard.IsKeyDown(Key.Home) || Keyboard.IsKeyDown(Key.End))
            return;
        e.Handled = true;
    }

    void OnResultMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(Results);
        _dragFromItem = e.OriginalSource is DependencyObject source && !IsScrollChrome(source) && FindAncestor<ListViewItem>(source) != null;
    }

    void OnResultMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragFromItem || e.LeftButton != MouseButtonState.Pressed)
            return;
        var point = e.GetPosition(Results);
        if (Math.Abs(point.X - _dragStart.X) < 8 && Math.Abs(point.Y - _dragStart.Y) < 8)
            return;
        var paths = SelectedPaths();
        _dragFromItem = false;
        if (paths.Count == 0)
            return;
        DragDrop.DoDragDrop(Results, new DataObject(DataFormats.FileDrop, paths.ToArray()), DragDropEffects.Copy);
    }

    ScrollViewer? ResultScroll() => FindDescendant<ScrollViewer>(Results);

    static bool IsScrollChrome(DependencyObject source) =>
        FindAncestor<ScrollBar>(source) != null || FindAncestor<Thumb>(source) != null;

    static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node != null)
        {
            if (node is T match)
                return match;
            node = ParentOf(node);
        }

        return null;
    }

    static DependencyObject? ParentOf(DependencyObject node)
    {
        if (node is Visual or System.Windows.Media.Media3D.Visual3D)
            return VisualTreeHelper.GetParent(node);
        if (node is FrameworkContentElement content)
            return content.Parent;
        return LogicalTreeHelper.GetParent(node);
    }

    static T? FindDescendant<T>(DependencyObject node) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is T match)
                return match;
            var nested = FindDescendant<T>(child);
            if (nested != null)
                return nested;
        }

        return null;
    }

    void RevealWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        SearchBox.Focus();
    }

    void EnsureTray()
    {
        if (_app.Settings.ShowTray)
        {
            _tray ??= new TrayIcon(RevealWindow, () => _app.Index.Rebuild(), () => ExitApp(this, new RoutedEventArgs()));
            _tray.Visible = true;
        }
        else if (_tray != null)
        {
            _tray.Visible = false;
        }
    }

    TrayIcon? _tray;

    void RestorePlacement()
    {
        if (_app.Settings.WindowWidth < 400 || _app.Settings.WindowHeight < 300)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        Left = _app.Settings.WindowLeft;
        Top = _app.Settings.WindowTop;
        Width = _app.Settings.WindowWidth;
        Height = _app.Settings.WindowHeight;
        if (_app.Settings.WindowMaximized)
            WindowState = WindowState.Maximized;
    }

    void SavePlacement()
    {
        if (!_restorePlacement)
            return;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        _app.Settings.WindowLeft = bounds.Left;
        _app.Settings.WindowTop = bounds.Top;
        _app.Settings.WindowWidth = bounds.Width;
        _app.Settings.WindowHeight = bounds.Height;
        _app.Settings.WindowMaximized = WindowState == WindowState.Maximized;
        _app.SaveSettings();
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SavePlacement();
        var others = Application.Current.Windows.OfType<MainWindow>().Any(window => window != this);
        if (!_exit && !others && _app.Settings.RunInBackground && _app.Settings.ShowTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _app.Index.Updated -= OnIndexUpdated;
        if (!others)
        {
            UnregisterHotkey();
            _tray?.Dispose();
            _app.SaveSettings();
            _app.Index.Dispose();
            Application.Current.Shutdown();
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _source = PresentationSource.FromVisual(this) as HwndSource;
        _source?.AddHook(WndProc);
        RegisterHotkey();
    }

    void RegisterHotkey()
    {
        if (_source == null)
            return;
        UnregisterHotkey();
        if (!HotkeyParser.TryParse(_app.Settings.Hotkey, out var mods, out var key))
            return;
        if (!RegisterHotKey(_source.Handle, 1, mods, key))
            IndexText.Text = "The hotkey " + _app.Settings.Hotkey + " is already in use.";
    }

    void UnregisterHotkey()
    {
        if (_source != null)
            UnregisterHotKey(_source.Handle, 1);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312)
        {
            RevealWindow();
            handled = true;
        }

        return IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    static readonly (string Key, string Header, double Width, string Binding)[] ColumnCatalog =
    [
        ("Name", "Name", 260, "Name"),
        ("Path", "Path", 340, "Directory"),
        ("Size", "Size", 90, "Size"),
        ("Extension", "Extension", 100, "Extension"),
        ("Type", "Type", 120, "Type"),
        ("DateModified", "Date modified", 150, "Modified"),
        ("DateCreated", "Date created", 150, "Created"),
        ("DateAccessed", "Date accessed", 150, "Accessed"),
        ("Attributes", "Attributes", 100, "Attributes"),
        ("RunCount", "Run count", 90, "RunCount")
    ];
}

static class HotkeyParser
{
    public static bool TryParse(string text, out uint modifiers, out uint key)
    {
        modifiers = 0x4000;
        key = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return false;
        var converter = new KeyConverter();
        Key parsed;
        try
        {
            if (converter.ConvertFromString(parts[^1]) is not Key converted || converted == Key.None)
                return false;
            parsed = converted;
        }
        catch (Exception)
        {
            return false;
        }
        key = (uint)KeyInterop.VirtualKeyFromKey(parsed);
        for (var i = 0; i < parts.Length - 1; i++)
        {
            var part = parts[i];
            if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || part.Equals("Control", StringComparison.OrdinalIgnoreCase))
                modifiers |= 2;
            else if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                modifiers |= 1;
            else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                modifiers |= 4;
            else if (part.Equals("Win", StringComparison.OrdinalIgnoreCase))
                modifiers |= 8;
        }

        return key != 0;
    }
}
