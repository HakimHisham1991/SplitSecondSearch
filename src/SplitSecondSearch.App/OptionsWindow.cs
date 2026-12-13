using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace SplitSecondSearch;

public sealed class OptionsWindow : Window
{
    readonly AppSettings _draft;
    readonly CheckBox _background = new() { Content = "Run in the background" };
    readonly CheckBox _tray = new() { Content = "Show the tray icon" };
    readonly CheckBox _single = new() { Content = "Allow only one window for this instance" };
    readonly CheckBox _close = new() { Content = "Close the window after opening a file" };
    readonly CheckBox _top = new() { Content = "Keep the window on top" };
    readonly CheckBox _startup = new() { Content = "Start with Windows" };
    readonly TextBox _hotkey = new() { Width = 180 };
    readonly TextBox _instance = new() { Width = 180 };
    readonly CheckBox _usn = new() { Content = "Prefer the USN journal on NTFS volumes" };
    readonly CheckBox _hidden = new() { Content = "Exclude hidden files and folders from search" };
    readonly CheckBox _system = new() { Content = "Exclude system files and folders from search" };
    readonly TextBox _database = new() { MinWidth = 340, VerticalContentAlignment = VerticalAlignment.Center };
    readonly TextBox _folders = new()
    {
        AcceptsReturn = true,
        Height = 110,
        TextWrapping = TextWrapping.NoWrap,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        FontFamily = new System.Windows.Media.FontFamily("Consolas")
    };
    readonly TextBox _lists = new() { AcceptsReturn = true, Height = 50, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly TextBox _exclude = new() { AcceptsReturn = true, Height = 70, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly TextBox _journalDrive = new() { Width = 60, Text = "C:" };
    readonly CheckBox _history = new() { Content = "Remember searches" };
    readonly TextBox _historyDays = new() { Width = 60 };
    readonly CheckBox _runs = new() { Content = "Remember how often a file is opened" };
    readonly CheckBox _compress = new() { Content = "Compress the saved index" };
    readonly Slider _text = new() { Minimum = 11, Maximum = 24, Width = 180, IsSnapToTickEnabled = true, TickFrequency = 1 };
    readonly CheckBox _http = new() { Content = "Enable the local search page" };
    readonly TextBox _port = new() { Width = 80 };

    public OptionsWindow(AppSettings current)
    {
        _draft = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(current)) ?? new AppSettings();
        Icon = AppIcon.Image;
        Title = "Options";
        Width = 720;
        Height = 640;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        LoadDraft();

        var tabs = new TabControl { Margin = new Thickness(12, 12, 12, 0) };
        tabs.Items.Add(Page("General", GeneralPage()));
        tabs.Items.Add(Page("Indexes", IndexPage()));
        tabs.Items.Add(Page("Search", SearchPage()));
        tabs.Items.Add(Page("HTTP", HttpPage()));

        var ok = new Button { Content = "OK", Width = 88, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", Width = 88, IsCancel = true };
        ok.Click += (_, _) =>
        {
            if (!SaveDraft())
                return;
            DialogResult = true;
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(12)
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var dock = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        dock.Children.Add(buttons);
        dock.Children.Add(tabs);
        Content = dock;
    }

    public AppSettings Draft => _draft;
    public bool ForceRebuild { get; private set; }

    void LoadDraft()
    {
        _background.IsChecked = _draft.RunInBackground;
        _tray.IsChecked = _draft.ShowTray;
        _single.IsChecked = _draft.SingleInstance;
        _close.IsChecked = _draft.CloseOnExecute;
        _top.IsChecked = _draft.AlwaysOnTop;
        _startup.IsChecked = _draft.StartWithWindows;
        _hotkey.Text = _draft.Hotkey;
        _instance.Text = _draft.InstanceName;
        _database.Text = PortablePaths.ResolveDatabaseDirectory(_draft);
        _usn.IsChecked = _draft.PreferUsn;
        _hidden.IsChecked = _draft.ExcludeHidden;
        _system.IsChecked = _draft.ExcludeSystem;
        _folders.Text = string.Join(Environment.NewLine, _draft.FolderIndexes);
        _lists.Text = string.Join(Environment.NewLine, _draft.FileLists);
        _exclude.Text = string.Join(Environment.NewLine, _draft.ExcludeFolders);
        _history.IsChecked = _draft.SearchHistoryEnabled;
        _historyDays.Text = _draft.SearchHistoryDays.ToString();
        _runs.IsChecked = _draft.RunHistoryEnabled;
        _compress.IsChecked = _draft.CompressDatabase;
        _text.Value = _draft.TextSize;
        _http.IsChecked = _draft.HttpEnabled;
        _port.Text = _draft.HttpPort.ToString();
    }

    bool SaveDraft()
    {
        if (!int.TryParse(_port.Text.Trim(), out var port) || port < 1 || port > 65535)
        {
            MessageBox.Show(this, "The HTTP port must be between 1 and 65535.", "SplitSecondSearch");
            return false;
        }

        if (!int.TryParse(_historyDays.Text.Trim(), out var days) || days < 1)
            days = 90;
        _draft.RunInBackground = _background.IsChecked == true;
        _draft.ShowTray = _tray.IsChecked == true;
        _draft.SingleInstance = _single.IsChecked == true;
        _draft.CloseOnExecute = _close.IsChecked == true;
        _draft.AlwaysOnTop = _top.IsChecked == true;
        _draft.StartWithWindows = _startup.IsChecked == true;
        _draft.Hotkey = string.IsNullOrWhiteSpace(_hotkey.Text) ? "Ctrl+Shift+F" : _hotkey.Text.Trim();
        _draft.InstanceName = _instance.Text.Trim();
        _draft.IncludeFixedVolumes = false;
        _draft.IncludeRemovableVolumes = false;
        _draft.DatabaseFolder = NormalizeDatabaseFolder(_database.Text);
        _draft.PreferUsn = _usn.IsChecked == true;
        _draft.ExcludeHidden = _hidden.IsChecked == true;
        _draft.ExcludeSystem = _system.IsChecked == true;
        _draft.FolderIndexes = Lines(_folders.Text);
        _draft.FileLists = Lines(_lists.Text);
        _draft.ExcludeFolders = Lines(_exclude.Text);
        _draft.SearchHistoryEnabled = _history.IsChecked == true;
        _draft.SearchHistoryDays = days;
        _draft.RunHistoryEnabled = _runs.IsChecked == true;
        _draft.CompressDatabase = _compress.IsChecked == true;
        _draft.TextSize = _text.Value;
        _draft.HttpEnabled = _http.IsChecked == true;
        _draft.HttpPort = port;
        return true;
    }

    UIElement GeneralPage()
    {
        var panel = Stack();
        panel.Children.Add(_background);
        panel.Children.Add(_tray);
        panel.Children.Add(_single);
        panel.Children.Add(_close);
        panel.Children.Add(_top);
        panel.Children.Add(_startup);
        panel.Children.Add(Labeled("Show window hotkey", _hotkey));
        panel.Children.Add(Labeled("Instance name", _instance));
        panel.Children.Add(new TextBlock
        {
            Text = "The hotkey uses names such as Ctrl+Shift+F. The instance name keeps a second copy of the program separate.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 0),
            Foreground = System.Windows.Media.Brushes.DimGray
        });
        return panel;
    }

    UIElement IndexPage()
    {
        var panel = Stack();
        panel.Children.Add(Caption("Save database to"));
        var browse = new Button { Content = "Browse…", Width = 88, Margin = new Thickness(8, 0, 0, 0) };
        browse.Click += (_, _) => BrowseDatabase();
        var location = new Grid();
        location.ColumnDefinitions.Add(new ColumnDefinition());
        location.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        location.Children.Add(_database);
        Grid.SetColumn(browse, 1);
        location.Children.Add(browse);
        panel.Children.Add(location);
        panel.Children.Add(new TextBlock
        {
            Text = "Default is the Database folder next to SplitSecondSearch.exe. The file is SplitSecondSearch.db.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
            Foreground = System.Windows.Media.Brushes.DimGray
        });
        panel.Children.Add(_compress);
        var rebuild = new Button { Content = "Force rebuild", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        rebuild.Click += (_, _) =>
        {
            ForceRebuild = true;
            rebuild.Content = "Rebuild when you click OK";
        };
        panel.Children.Add(rebuild);
        panel.Children.Add(Caption("Folders to index (one path per line, for example C:\\ and D:\\)"));
        panel.Children.Add(_folders);
        var addFolder = new Button { Content = "Add folder…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        addFolder.Click += (_, _) => AddFolder();
        panel.Children.Add(addFolder);
        panel.Children.Add(new TextBlock
        {
            Text = "Opening the app does not scan the disks. It loads the saved database. A scan starts after you add folders and click OK, or when you rebuild.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
            Foreground = System.Windows.Media.Brushes.DimGray
        });
        panel.Children.Add(_usn);
        panel.Children.Add(_hidden);
        panel.Children.Add(_system);
        panel.Children.Add(Caption("File lists (one path per line)"));
        panel.Children.Add(_lists);
        panel.Children.Add(Caption("Exclude (a name matches a path segment, a path matches that folder)"));
        panel.Children.Add(_exclude);
        var create = new Button { Content = "Create journal", Margin = new Thickness(8, 0, 0, 0) };
        var delete = new Button { Content = "Delete journal", Margin = new Thickness(8, 0, 0, 0) };
        create.Click += (_, _) => Journal(createJournal: true);
        delete.Click += (_, _) => Journal(createJournal: false);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        row.Children.Add(new TextBlock { Text = "USN journal", VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(_journalDrive);
        _journalDrive.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(create);
        row.Children.Add(delete);
        panel.Children.Add(row);
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    void BrowseDatabase()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Save database to",
            InitialDirectory = Directory.Exists(_database.Text) ? _database.Text : PortablePaths.DefaultDatabaseDirectory
        };
        if (dialog.ShowDialog(this) == true)
            _database.Text = dialog.FolderName;
    }

    void AddFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Folder to index" };
        if (dialog.ShowDialog(this) != true)
            return;
        var folder = dialog.FolderName.Trim();
        if (folder.Length == 0)
            return;
        if (_folders.Text.Length > 0 && !_folders.Text.EndsWith('\n'))
            _folders.AppendText(Environment.NewLine);
        _folders.AppendText(folder);
    }

    static string NormalizeDatabaseFolder(string text)
    {
        text = text.Trim().Trim('"');
        if (text.Length == 0)
            return "";
        try
        {
            var full = Path.GetFullPath(text);
            var standard = Path.GetFullPath(PortablePaths.DefaultDatabaseDirectory);
            if (full.Equals(standard, StringComparison.OrdinalIgnoreCase))
                return "";
            return full;
        }
        catch (Exception)
        {
            return text;
        }
    }

    void Journal(bool createJournal)
    {
        var drive = _journalDrive.Text.Trim();
        if (drive.Length < 2 || drive[1] != ':')
        {
            MessageBox.Show(this, "Enter a drive such as C:", "SplitSecondSearch");
            return;
        }

        var verb = createJournal ? "Create" : "Delete";
        if (MessageBox.Show(this, verb + " the NTFS change journal on " + drive + "?", "SplitSecondSearch", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        var message = createJournal ? NtfsJournal.CreateJournal(drive) : NtfsJournal.DeleteJournal(drive);
        MessageBox.Show(this, message, "SplitSecondSearch");
    }

    UIElement SearchPage()
    {
        var panel = Stack();
        panel.Children.Add(_history);
        panel.Children.Add(Labeled("Keep search history (days)", _historyDays));
        panel.Children.Add(_runs);
        panel.Children.Add(Labeled("Result text size", _text));
        return panel;
    }

    UIElement HttpPage()
    {
        var panel = Stack();
        panel.Children.Add(_http);
        panel.Children.Add(Labeled("Port", _port));
        panel.Children.Add(new TextBlock
        {
            Text = "The page listens only on 127.0.0.1. It shows search results and does not download files.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 0)
        });
        return panel;
    }

    static TabItem Page(string title, UIElement content) => new() { Header = title, Content = content };

    static StackPanel Stack() => new() { Margin = new Thickness(12) };

    static TextBlock Caption(string text) => new() { Text = text, Margin = new Thickness(0, 10, 0, 4) };

    static UIElement Labeled(string label, UIElement input)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        row.Children.Add(new TextBlock { Text = label, Width = 220, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(input);
        return row;
    }

    static List<string> Lines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.Length > 0)
            .ToList();
}
