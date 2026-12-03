namespace AeroChat.Tests;
using Xunit;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using AeroChat.Services;
using System.Reflection;

public class UnitTest1 : IDisposable
{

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
    public async Task RegisterUnit()
    {
        using var context = new ApplicationDbContext(_contextOptions);
        var controller = new MockAuthService(context);

        var result = await controller.RegisterAsync("test", "test@gmail.com", "123");

        Assert.True(result, "user registred");
    }


    [Fact]
    public async Task RegisterUnitDouble()
    {
        using var context = new ApplicationDbContext(_contextOptions);
        var controller = new MockAuthService(context);

        var result = await controller.RegisterAsync("test", "test@gmail.com", "123");
        var result2 = await controller.RegisterAsync("test", "test@gmail.com", "123");
        Assert.True(result, "user already registred!");

        Assert.False(result2, "user already registred!");
    }

    [Theory]
    [InlineData("", "test@gmail.com", "123")]
    [InlineData("test", "", "123")]
    [InlineData("test", "test@gmail.com", "")]
    [InlineData("test", "test-gmail", "123")]
    [InlineData("test", "test@gmail.com", "23")]
    public async Task RegisterMultidata(string name, string mail,string password)
    {
        using var context = new ApplicationDbContext(_contextOptions);
        var controller = new MockAuthService(context);

        var result = await controller.RegisterAsync(name,mail,password);

        Assert.False(result, "data wrong");
    }

    [Fact]
    public async Task check_hash_true()
    {
        using var context = new ApplicationDbContext(_contextOptions);
        var controller = new MockAuthService(context);

        var result = await controller.RegisterAsync("test", "test@gmail.com", "123");
        var prepare_hash = await context.users.FirstOrDefaultAsync(u => u.Email == "test@gmail.com");
        Assert.NotNull(prepare_hash);
        var hash_check = prepare_hash.PasswordHash;
        var decrypt_check = BCrypt.Net.BCrypt.Verify("123", hash_check.ToString());

        Assert.True(result, "user already registred!");
        Assert.True(decrypt_check, "has is same!");

    }

    [Fact]
    public async Task check_hash_wrong()
    {
        using var context = new ApplicationDbContext(_contextOptions);
        var controller = new MockAuthService(context);

        var result = await controller.RegisterAsync("test", "test@gmail.com", "123");
        var prepare_hash = await context.users.FirstOrDefaultAsync(u => u.Email == "test@gmail.com");
        Assert.NotNull(prepare_hash);
        var hash_check = prepare_hash.PasswordHash;
        var decrypt_check = BCrypt.Net.BCrypt.Verify("234324234", hash_check.ToString());

        Assert.True(result, "user already registred!");
        Assert.False(decrypt_check, "has is same!");

    }
}
