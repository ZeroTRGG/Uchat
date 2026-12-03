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



            //не моки
            var connectionString = "Filename=uchat.db";
            var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();
            var options = optionsBuilder
                .UseSqlite(connectionString)
                .Options;

            var context = new ApplicationDbContext(options);
            context.Database.Migrate();


                        //моки уже нахуй не нужны
            var authService = new MockAuthService(context);
            var settingsService = new MockSettingsService();
            var callService = new MockCallService();
            var chatService = new MockChatService();
                        var viewModel = new MainViewModel(chatService, authService, settingsService, callService);


            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel
            };
        }
        

        base.OnFrameworkInitializationCompleted();
    }
}
