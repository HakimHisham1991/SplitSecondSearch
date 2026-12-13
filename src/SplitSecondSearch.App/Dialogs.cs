using System.Windows;
using System.Windows.Controls;

namespace SplitSecondSearch;

static class Dialogs
{
    public static bool Prompt(Window owner, string title, string label, string value, out string result)
    {
        var box = new TextBox { Text = value, Margin = new Thickness(12, 8, 12, 0), MinWidth = 320 };
        var ok = new Button { Content = "OK", Width = 88, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", Width = 88, IsCancel = true };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(12)
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(12, 12, 12, 0) });
        panel.Children.Add(box);
        var window = new Window
        {
            Title = title,
            Content = panel,
            Width = 420,
            Height = 160,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            Icon = AppIcon.Image,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false
        };
        var accepted = false;
        ok.Click += (_, _) =>
        {
            accepted = true;
            window.DialogResult = true;
        };
        result = "";
        if (window.ShowDialog() != true || !accepted)
            return false;
        result = box.Text;
        return true;
    }
}

public sealed class SyntaxWindow : Window
{
    public SyntaxWindow()
    {
        Icon = AppIcon.Image;
        Title = "Search syntax";
        Width = 640;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = new TextBox
        {
            Text = Help,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 14,
            Padding = new Thickness(16),
            BorderThickness = new Thickness(0)
        };
    }

    const string Help = """
        Space means AND. A vertical bar means OR, and it binds looser than AND, so foo bar | baz is (foo AND bar) OR baz.
        ! excludes the next term. Parentheses group terms. Quotes search for a phrase.

        Wildcards: * is any text, ? is one character.

        Case, Word, Path, and Regex on the toolbar match the same options as Everything.
        A backslash searches the full path. C:\DOWNLOAD\ finds files and folders inside that folder, and does not match C:\DOWNLOADS. C: finds everything on that drive. Quotes keep the backslashes.
        Fast ASCII compares ASCII text without folding accents. Turn it off, and leave Match diacritics off, to treat café and cafe as the same name.

        ext:pdf
        ext:jpg;png
        size:>10mb
        size:1kb..2mb
        size:empty
        dm:today
        dm:yesterday
        dm:thisweek
        dm:thismonth
        dm:thisyear
        dm:last7days
        dc:>=2024-01-01
        da:<2020-01-01
        attrib:h
        attrib:!s
        file:
        file:readme
        folder:
        path:windows
        nopath:readme
        parent:docs
        startwith:rep
        endwith:.txt
        len:>20
        runcount:>2
        ww:notes
        regex:^rep

        Presets next to the search box limit results to files, folders, audio, video, documents, images, archives, executables, or files modified today.

        Enter opens the selected item. Ctrl+Enter opens its folder. Ctrl+C copies the full name. Ctrl+Shift+C copies the folder. F2 renames. Delete moves the item to the Recycle Bin. F5 rebuilds the index. Esc clears the search.

        The index is SplitSecondSearch.db in the Database folder beside SplitSecondSearch.exe, unless Options points it somewhere else. Copy that exe to move the program. The database stays beside it. It does not need a network connection or a separate runtime install.
        """;
}

public sealed class BookmarksWindow : Window
{
    readonly List<Bookmark> _bookmarks;

    public BookmarksWindow(List<Bookmark> bookmarks)
    {
        _bookmarks = bookmarks;
        Icon = AppIcon.Image;
        Title = "Bookmarks";
        Width = 420;
        Height = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var list = new ListBox { Margin = new Thickness(12), DisplayMemberPath = "Name" };
        foreach (var bookmark in bookmarks)
            list.Items.Add(bookmark);
        var remove = new Button { Content = "Remove", Width = 88, Margin = new Thickness(0, 0, 8, 12), HorizontalAlignment = HorizontalAlignment.Left };
        remove.Click += (_, _) =>
        {
            if (list.SelectedItem is Bookmark bookmark)
            {
                bookmarks.Remove(bookmark);
                list.Items.Remove(bookmark);
            }
        };
        var close = new Button { Content = "Close", Width = 88, IsCancel = true, Margin = new Thickness(0, 0, 12, 12), HorizontalAlignment = HorizontalAlignment.Right };
        var bar = new Grid { Margin = new Thickness(12, 0, 12, 0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(close, 1);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        bar.Children.Add(remove);
        bar.Children.Add(close);
        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        dock.Children.Add(bar);
        dock.Children.Add(list);
        Content = dock;
        close.Click += (_, _) => Close();
    }
}
