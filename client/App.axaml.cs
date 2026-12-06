using AeroChat.Services;
using AeroChat.ViewModels;
using AeroChat.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.EntityFrameworkCore;
using AeroChat.Shared;

namespace AeroChat;


public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }


    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {

            var (host, port) = ParseServerArgs(desktop.Args);

            var authService = new ApiAuthService(host, port);
            var viewModel = new MainViewModel(authService);
            
            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel
            };
        }
        base.OnFrameworkInitializationCompleted();
    }


    private static (string Host, int Port) ParseServerArgs(string[]? args)
    {
        string host = NetworkDefaults.DefaultHost;
        int port = NetworkDefaults.DefaultPort;

        if (args is null || args.Length == 0)
        {
            return (host, port);
        }

        if (args.Length >= 2)
        {
            if (!string.IsNullOrWhiteSpace(args[0]))
            {
                host = args[0].Trim();
            }

            if (int.TryParse(args[1], out int parsedPort) && NetworkDefaults.IsValidPort(parsedPort))
            {
                port = parsedPort;
            }

            return (host, port);
        }

        if (int.TryParse(args[0], out int singlePort) && NetworkDefaults.IsValidPort(singlePort))
        {
            port = singlePort;
        }
        else if (!string.IsNullOrWhiteSpace(args[0]))
        {
            host = args[0].Trim();
        }

        return (host, port);
    }
}
