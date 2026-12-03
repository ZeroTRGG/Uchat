namespace AeroChat.Tests;
using Xunit;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using AeroChat.Services;
using System.Reflection;

public class UnitTest1 : IDisposable
{

    //потом доделать как появяться JWT

    private readonly DbConnection _connection;
    private readonly DbContextOptions<ApplicationDbContext> _contextOptions;

    public UnitTest1()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();


        _contextOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(_connection)
            .Options;

        using var context = new ApplicationDbContext(_contextOptions);

        context.Database.EnsureCreated();

    }

    public void Dispose() => _connection.Dispose(); //для закрытия соединения


    [Fact]
    public async Task regandlogin()
    {
        CancellationToken cancellationToken = default;
        using var context = new ApplicationDbContext(_contextOptions);
        var controller = new MockAuthService(context);

        var reg = await controller.RegisterAsync("test", "test@gmail.com", "123");

        var prepare_lastseen = await context.users.FirstOrDefaultAsync(u => u.Email == "test@gmail.com");
        var time = prepare_lastseen.LastSeenAt = DateTime.Now.AddHours(-1);
        Console.Write(time);

        var login = await controller.LoginAsync("test@gmail.com", "123", cancellationToken);
                   Console.Write("----------------------------------------");
 

        var prepare_lastseen_after = await context.users.FirstOrDefaultAsync(u => u.Email == "test@gmail.com");
        var lastseen_after = prepare_lastseen.LastSeenAt;
        Console.Write(lastseen_after);
        

        Assert.True(reg, "user registred");
        Assert.True(login, "user authorized");
        Assert.True(lastseen_after > time, "user online");
    }

    [Fact]
    public async Task Login_WrongPassword_ReturnsFalse()
    {
        CancellationToken cancellationToken = default;
        using var context = new ApplicationDbContext(_contextOptions);
        var controller = new MockAuthService(context);

        var reg = await controller.RegisterAsync("test", "test@gmail.com", "123");
        var login = await controller.LoginAsync("test@gmail.com", "121232133", cancellationToken);

        Assert.True(reg, "user registred");
        Assert.False(login, "user authorized");

        /// <summary>
        /// /
    }


    [Fact]
    public async Task Login_UnknownEmail_ReturnsFalse()
    {
        CancellationToken cancellationToken = default;
        using var context = new ApplicationDbContext(_contextOptions);
        var controller = new MockAuthService(context);

        

        var reg = await controller.RegisterAsync("test", "test@gmail.com", "123");


        var login = await controller.LoginAsync("test@gm234324324ail.com", "123", cancellationToken);


        Assert.True(reg, "user registred");
        Assert.False(login, "user authorized");

    }

}
