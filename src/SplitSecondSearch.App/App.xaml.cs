using System.Windows;

namespace SplitSecondSearch;

public partial class App : Application
{
    public static App CurrentApp => (App)Current;

    public AppSettings Settings { get; set; } = new();
    public IndexService Index { get; private set; } = null!;
    public RunHistory Runs { get; } = new();
    public LaunchRequest Launch { get; private set; } = new();
    public MainWindow? ActiveWindow { get; set; }

    void OnStartup(object sender, StartupEventArgs e)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += (_, args) =>
        {
            System.Windows.MessageBox.Show(args.Exception.Message, "SplitSecondSearch", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        PortablePaths.Ensure();
        Settings = SettingsStore.Load(PortablePaths.SettingsPath);
        Settings.StartWithWindows = WindowsStartup.IsEnabled();
        Runs.Load(PortablePaths.RunCountsPath);
        Launch = LaunchRequest.Parse(e.Args);
        if (!string.IsNullOrWhiteSpace(Launch.Instance))
            Settings.InstanceName = Launch.Instance;

        var instance = string.IsNullOrWhiteSpace(Settings.InstanceName) ? "default" : Settings.InstanceName;
        SingleInstance? primary = null;
        if (Settings.SingleInstance)
        {
            if (!SingleInstance.TryBecomePrimary(instance, out primary))
            {
                var message = Launch.Quit
                    ? "QUIT"
                    : string.IsNullOrEmpty(Launch.Search) ? "SHOW" : "SEARCH\n" + Launch.Search;
                SingleInstance.Send(instance, message);
                Shutdown();
                return;
            }
        }

        Index = new IndexService(Settings, Runs, Launch.Roots);
        var window = new MainWindow();
        MainWindow = window;
        ActiveWindow = window;
        window.Show();
        if (Launch.Startup && Settings.RunInBackground)
            window.Hide();
        primary?.Listen(window.OnInstanceMessage);
        Index.Start();
    }

    public void SaveSettings()
    {
        try
        {
            SettingsStore.Save(PortablePaths.SettingsPath, Settings);
            Runs.Save(PortablePaths.RunCountsPath);
        }
        catch
        {
            // The next successful save can still persist settings.
        }
    }
}

public sealed class LaunchRequest
{
    public string Search { get; init; } = "";
    public string Instance { get; init; } = "";
    public bool Startup { get; init; }
    public bool Quit { get; init; }
    public List<string> Roots { get; init; } = [];

    public static LaunchRequest Parse(string[] args)
    {
        var search = "";
        var instance = "";
        var startup = false;
        var quit = false;
        var roots = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (Is(arg, "-search") && i + 1 < args.Length)
                search = args[++i];
            else if (Is(arg, "-instance") && i + 1 < args.Length)
                instance = args[++i];
            else if (Is(arg, "-index-root") && i + 1 < args.Length)
                roots.Add(args[++i]);
            else if (Is(arg, "-startup"))
                startup = true;
            else if (Is(arg, "-quit") || Is(arg, "-exit"))
                quit = true;
        }

        return new LaunchRequest
        {
            Search = search,
            Instance = instance,
            Startup = startup,
            Quit = quit,
            Roots = roots
        };
    }

    static bool Is(string arg, string name) => arg.Equals(name, StringComparison.OrdinalIgnoreCase);
}
