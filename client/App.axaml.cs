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

            var authService = new ApiAuthService("http://localhost:5193/");
            var viewModel = new MainViewModel(authService);



            
            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel
            };
        }


        base.OnFrameworkInitializationCompleted();
    }
}
