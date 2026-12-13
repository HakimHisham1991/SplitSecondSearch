using Forms = System.Windows.Forms;

namespace SplitSecondSearch;

sealed class TrayIcon : IDisposable
{
    readonly Forms.NotifyIcon _icon;
    readonly System.Drawing.Icon _image;

    public TrayIcon(Action show, Action rebuild, Action exit)
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Show", null, (_, _) => show());
        menu.Items.Add("Rebuild index", null, (_, _) => rebuild());
        menu.Items.Add("Exit", null, (_, _) => exit());
        _image = AppIcon.LoadTrayIcon();
        _icon = new Forms.NotifyIcon
        {
            Icon = _image,
            Text = "SplitSecondSearch",
            Visible = true,
            ContextMenuStrip = menu
        };
        _icon.DoubleClick += (_, _) => show();
    }

    public bool Visible
    {
        get => _icon.Visible;
        set => _icon.Visible = value;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        if (!ReferenceEquals(_image, System.Drawing.SystemIcons.Application))
            _image.Dispose();
    }
}
