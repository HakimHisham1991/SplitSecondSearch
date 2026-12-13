using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SplitSecondSearch;

static class AppIcon
{
    public static ImageSource Image { get; } = BitmapFrame.Create(
        new Uri("pack://application:,,,/SplitSecondSearch.ico", UriKind.Absolute));

    public static System.Drawing.Icon LoadTrayIcon()
    {
        var info = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/SplitSecondSearch.ico", UriKind.Absolute));
        if (info == null)
            return System.Drawing.SystemIcons.Application;
        using (info.Stream)
            return new System.Drawing.Icon(info.Stream);
    }
}
