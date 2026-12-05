namespace AeroChat.Tests;
using Xunit;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Reflection;
using Microsoft.IdentityModel.JsonWebTokens;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.IdentityModel.Tokens;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Net.Http.Headers;
using System.Net;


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
        var controller = new AuthService(context);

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
        Assert.NotNull(login);
        Assert.True(lastseen_after > time, "user online");
    }

    [Fact]
    public async Task Login_WrongPassword_ReturnsFalse()
    {
        CancellationToken cancellationToken = default;
        using var context = new ApplicationDbContext(_contextOptions);
        var controller = new AuthService(context);

        var reg = await controller.RegisterAsync("test", "test@gmail.com", "123");
        var login = await controller.LoginAsync("test@gmail.com", "121232133", cancellationToken);

        Assert.True(reg, "user registred");
        Assert.Null(login);

        /// <summary>
        /// /
    }


    [Fact]
    public async Task Login_UnknownEmail_ReturnsFalse()
    {
        CancellationToken cancellationToken = default;
        using var context = new ApplicationDbContext(_contextOptions);
        var controller = new AuthService(context);

        var reg = await controller.RegisterAsync("test", "test@gmail.com", "123");

        var login = await controller.LoginAsync("test@gm234324324ail.com", "123", cancellationToken);

        Assert.True(reg, "user registred");
        Assert.Null(login);

    }


    [Fact]
    public async Task jwt_success()
    {
        CancellationToken cancellationToken = default;
        using var context = new ApplicationDbContext(_contextOptions);
        var controller = new AuthService(context);

        var reg = await controller.RegisterAsync("test", "test@gmail.com", "123");
        
        Assert.True(reg);


        var login = await controller.LoginAsync("test@gmail.com", "123", cancellationToken);
        var user = await context.users.SingleAsync(u => u.Email == "test@gmail.com");

        var stream = login;

        var handler = new JsonWebTokenHandler();
        JsonWebToken jwt = handler.ReadJsonWebToken(login);


        Assert.NotNull(login);
        Assert.Equal(user.Id.ToString(), jwt.Subject);

        using var client = new HttpClient
        {
            BaseAddress = new Uri("http://localhost:5193/") //поменять
        };

        using var request = new HttpRequestMessage(HttpMethod.Get, "hello");

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", login);

        using var response = await client.SendAsync(request, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    }


    [Fact]
    public async Task jwt_wrong()
    {
        CancellationToken cancellationToken = default;
        using var context = new ApplicationDbContext(_contextOptions);
        var controller = new AuthService(context);

        var reg = await controller.RegisterAsync("test", "test@gmail.com", "123");
        
        Assert.True(reg);


        var login = await controller.LoginAsync("te234234st@gmail.com", "123", cancellationToken);
        var user = await context.users.SingleAsync(u => u.Email == "test@gmail.com");

        Assert.Null(login);
                using var client = new HttpClient
        {
            BaseAddress = new Uri("http://localhost:5193/") //поменять
        };

        using var response = await client.GetAsync("hello");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);


    }



    [Fact]
    public async Task jwt_expired()
    {
        CancellationToken cancellationToken = default;
        using var context = new ApplicationDbContext(_contextOptions);
        var controller = new AuthService(context);

        var reg = await controller.RegisterAsync("test", "test@gmail.com", "123");
        
        Assert.True(reg);


        var jwt = new JwtSecurityToken(
            issuer: AuthOptions.ISSUER,
            audience: AuthOptions.AUDIENCE,
            expires: DateTime.UtcNow.AddHours(-1),
            signingCredentials: new SigningCredentials(AuthOptions.GetSymmetricSecurityKey(), SecurityAlgorithms.HmacSha256));
            
        var handler = new JsonWebTokenHandler();

        using var client = new HttpClient
        {
            BaseAddress = new Uri("http://localhost:5193/") //поменять
        };

        using var request = new HttpRequestMessage(HttpMethod.Get, "hello");
        
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt.ToString());

        using var response = await client.SendAsync(request, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

    }

}
