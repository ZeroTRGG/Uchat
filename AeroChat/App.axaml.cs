using AeroChat.Services;
using AeroChat.ViewModels;
using AeroChat.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.EntityFrameworkCore;

using AeroChat.Datainfo;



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
            //моки уже нахуй не нужны
            var authService = new MockAuthService();
            var settingsService = new MockSettingsService();
            var callService = new MockCallService();
            var chatService = new MockChatService();


            //не моки

            var viewModel = new MainViewModel(chatService, authService, settingsService, callService);
            var connectionString = "Filename=uchat.db";
            var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();
            var options = optionsBuilder
                .UseSqlite(connectionString)
                .Options;

            using var context = new ApplicationDbContext(options);
            context.Database.Migrate();

            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel
            };
        }
        

        base.OnFrameworkInitializationCompleted();
    }
}
