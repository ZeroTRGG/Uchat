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
            var authService = new MockAuthService();
            var settingsService = new MockSettingsService();
            var callService = new MockCallService();
            var chatService = new MockChatService();

            var viewModel = new MainViewModel(chatService, authService, settingsService, callService);

            // The mock service answers synchronously, so the shell is fully populated
            // before the window appears (Alex Chen is selected on launch).
            viewModel.InitializeAsync().GetAwaiter().GetResult();

            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
