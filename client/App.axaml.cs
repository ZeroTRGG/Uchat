using AeroChat.Services;
using AeroChat.ViewModels;
using AeroChat.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.EntityFrameworkCore;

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

            var serverAddress = desktop.Args is [var ip, var port]
                ? $"http://{ip}:{port}/"
                : "http://localhost:5193/";

            var authService = new ApiAuthService(serverAddress);
            var chatConnection = new ChatConnection(serverAddress);
            var viewModel = new MainViewModel(authService, chatConnection);

            desktop.Exit += (_, _) => chatConnection.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));



            
            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel
            };
        }


        base.OnFrameworkInitializationCompleted();
    }
}
