namespace AeroChat.Tests;
using Xunit;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Diagnostics;
using System;
using AeroChat.Shared;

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
        var controller = new AuthService(context);

        var result = await controller.RegisterAsync("test", "test@gmail.com", "123");

        Assert.True(result, "user registred");
    }


    [Fact]
    public async Task RegisterUnitDouble()
    {
        using var context = new ApplicationDbContext(_contextOptions);
        var controller = new AuthService(context);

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
        var controller = new AuthService(context);

        var result = await controller.RegisterAsync(name,mail,password);

        Assert.False(result, "data wrong");
    }

    [Fact]
    public async Task check_hash_true()
    {
        using var context = new ApplicationDbContext(_contextOptions);
        var controller = new AuthService(context);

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
        var controller = new AuthService(context);

        var result = await controller.RegisterAsync("test", "test@gmail.com", "123");
        var prepare_hash = await context.users.FirstOrDefaultAsync(u => u.Email == "test@gmail.com");
        Assert.NotNull(prepare_hash);
        var hash_check = prepare_hash.PasswordHash;
        var decrypt_check = BCrypt.Net.BCrypt.Verify("234324234", hash_check.ToString());

        Assert.True(result, "user already registred!");
        Assert.False(decrypt_check, "has is same!");
    }

    [Fact]
    public async Task DaemonWithoutPortExitsWithError()
    {
        int testedPort = 5051;
        int waitSeconds = 10000;

        string serverPath = Path.GetFullPath("../../../../../../server/server.csproj",AppContext.BaseDirectory); //nested folder thing to find server 
        
        var startInfo = new ProcessStartInfo("dotnet");
        startInfo.ArgumentList.Add("run");
        startInfo.ArgumentList.Add("--no-build");
        startInfo.ArgumentList.Add("--project");
        startInfo.ArgumentList.Add(serverPath);
        startInfo.ArgumentList.Add("--");
        startInfo.ArgumentList.Add(testedPort.ToString());
        startInfo.ArgumentList.Add("--daemon");
        using var server = Process.Start(startInfo);

        Assert.NotNull(server);

        try
        {
            await Task.Delay(waitSeconds);

            using var client = new HttpClient();
            using var response = await client.GetAsync(
                $"http://127.0.0.1:{testedPort}/hello"
            );
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        finally
        {
            if (!server.HasExited)
            {
                server.Kill(entireProcessTree: true);
                server.WaitForExit();
            }
        }
    }

    [Fact]
    public async Task correct_port()
    {
        int testedPort = 5051;
        int waitSeconds = 10000;

        string serverPath = Path.GetFullPath("../../../../../../server/server.csproj",AppContext.BaseDirectory); //nested folder thing to find server 
        
        var startInfo = new ProcessStartInfo("dotnet");
        startInfo.ArgumentList.Add("run");
        startInfo.ArgumentList.Add("--no-build");
        startInfo.ArgumentList.Add("--project");
        startInfo.ArgumentList.Add(serverPath);
        startInfo.ArgumentList.Add("--");
        startInfo.ArgumentList.Add(testedPort.ToString());
        startInfo.ArgumentList.Add("--daemon");
        using var server = Process.Start(startInfo);

        Assert.NotNull(server);

        try
        {
            await Task.Delay(waitSeconds);

            var startInfo2 = new ProcessStartInfo("dotnet");
            startInfo2.ArgumentList.Add("run");
            startInfo2.ArgumentList.Add("--no-build");
            startInfo2.ArgumentList.Add("--project");
            startInfo2.ArgumentList.Add(serverPath);
            startInfo2.ArgumentList.Add("--");
            startInfo2.ArgumentList.Add(testedPort.ToString());
            startInfo2.ArgumentList.Add("--daemon");
            using var server2 = Process.Start(startInfo2);

            Assert.NotNull(server2);
            try
            {
                bool exited = server2.WaitForExit(waitSeconds);

                Assert.True(exited, "second server timeerror");
                Assert.Equal(1, server2.ExitCode);
            }
            finally
            {
                if (!server2.HasExited)
                {
                    server2.Kill(entireProcessTree: true);
                    server2.WaitForExit();
                }
            }
        }
        finally
        {
            if (!server.HasExited)
            {
                server.Kill(entireProcessTree: true);
                server.WaitForExit();
            }
        }
    }

    [Theory]
    [InlineData(443)]
    [InlineData(int.MaxValue)]
    [InlineData(228)]
    [InlineData(0)]
    [InlineData(-1)]
    public void PortRangeValid(int port)
    {
        Assert.Equal(false, AeroChat.Shared.NetworkDefaults.IsValidPort(port));
    }

    [Theory]
    [InlineData(2501)]
    [InlineData(2500)]
    [InlineData(65000)]
    [InlineData(64999)]
    public void PortRangeWrong(int port)
    {
        Assert.Equal(true, AeroChat.Shared.NetworkDefaults.IsValidPort(port));
    }

    [Fact]
    public async Task UncorrectPort()
    {
        int testedPort = 5051;
        int waitSeconds = 3000;

        string serverPath = Path.GetFullPath("../../../../../../server/server.csproj",AppContext.BaseDirectory); //nested folder thing to find server 
        
        var startInfo = new ProcessStartInfo("dotnet");
        startInfo.ArgumentList.Add("run");
        startInfo.ArgumentList.Add("--project");
        startInfo.ArgumentList.Add(serverPath);
        startInfo.ArgumentList.Add("--");
        startInfo.ArgumentList.Add("--daemon");
        using var server = Process.Start(startInfo);

        await Task.Delay(waitSeconds);

        Assert.NotNull(server);

        bool exited = server.WaitForExit(10000);

        Assert.True(exited, "server didn't started");
        Assert.Equal(1, server.ExitCode);
    }
}
