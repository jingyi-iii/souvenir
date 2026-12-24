using Microsoft.UI.Xaml;

namespace Souvenir;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var window = new MainWindow();

        var commandLine = Environment.GetCommandLineArgs();
        if (commandLine.Length > 1)
        {
            string candidate = commandLine[1];
            if (Directory.Exists(candidate) || File.Exists(candidate))
            {
                window.InitialPath = candidate;
            }
        }

        _window = window;
        window.Activate();
    }
}
