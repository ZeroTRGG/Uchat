using AeroChat.Services;
using AeroChat.ViewModels;
using AeroChat.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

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

            var serverAddress = new UriBuilder(Uri.UriSchemeHttps, Program.ServerHost, Program.ServerPort).Uri;

            var authService = new ApiAuthService(Program.ServerHost, Program.ServerPort);

            var chatConnection = new ChatConnection(serverAddress, authService);
            var sipCallService = new SipCallService(0);
            sipCallService.Start();
            var soundService = new SoundService();
            var viewModel = new MainViewModel(authService, chatConnection, sipCallService, soundService);

            desktop.Exit += (_, _) =>
            {
                viewModel.SettingsViewModel.FlushPendingSave();
                soundService.Dispose();
                chatConnection.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
            };

            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
