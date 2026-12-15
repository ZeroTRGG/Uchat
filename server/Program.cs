using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using AeroChat.Shared;
using server.Avatars;
using server.Chats;
using server.path;


/* This is the important CAMEL, he is important and that's it
 _______\\__
(_. _ ._  _/
 '-' \__. /
      /  /
     /  /    .--.  .--.
    (  (    / '' \/ '' \   "
     \  \_.'            \   )
     ||               _  './
      |\   \     ___.'\  /
        '-./   .'    \ |/
           \| /       )|\
            |/       // \\
            |\    __//   \\__
           //\\  /__/  mrf\__|
       .--_/  \_--.
      /__/      \__\
*/

int port = ArgsParse();

CheckDaemon();

var builder = WebApplication.CreateBuilder(args.Where(a => a != "--daemon").ToArray());
ServerPaths.Initialize();
builder.Logging.ClearProviders();


builder.WebHost.ConfigureKestrel(options => options.ListenAnyIP(port));

builder.Services.AddAuthorization();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,

            ValidIssuer = AuthOptions.ISSUER,

            ValidateAudience = true,

            ValidAudience = AuthOptions.AUDIENCE,

            ValidateLifetime = true,

            IssuerSigningKey = AuthOptions.GetSymmetricSecurityKey(),

            ValidateIssuerSigningKey = true,
         };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var token = context.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(token) && context.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                {
                    context.Token = token;
                }
                return Task.CompletedTask;
            }
        };
});


builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options => //ХУЙНЯ С JWT METANIT.COM
{
    const string scheme = JwtBearerDefaults.AuthenticationScheme;

    options.AddSecurityDefinition(scheme, new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT"
    });

    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference(scheme, document)] = []
    });
});

builder.Services.AddDbContext<ApplicationDbContext>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<ChatService>();
builder.Services.AddScoped<AvatarService>();
builder.Services.AddSignalR();


var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.Migrate();
}


if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}



app.MapGet("/hello", () =>
{
    return Results.Ok(new { message = "test!" });
}).RequireAuthorization();




app.MapPost("/auth/register",async( Reginfo request, AuthService authService, CancellationToken cancellationToken) =>
{
    var success = await authService.RegisterAsync(request.Name, request.Mail, request.Password,  cancellationToken);

    if (!success)
        return Results.BadRequest(new { message = "Registration failed." });

    return Results.Ok(new { message = "account created" });

});

app.MapPost("/auth/Login",async(logininfo request, AuthService authService, CancellationToken cancellationToken) =>
{
    var success = await authService.LoginAsync(request.Mail, request.Password,  cancellationToken);

    if (success is null)
        return Results.Unauthorized();


    return Results.Ok(new { success });
});

app.MapChatEndpoints();
app.MapAvatarEndpoints();

try
{
    app.Run();
}
catch (IOException ex)

{
    Console.Error.WriteLine($"Error: Failed to bind port {port}: {ex.Message}");
    Environment.Exit(1); 
}

bool IsPortAvailable(int importantPort)
{
    try
    {
        var ip = Socket.OSSupportsIPv6 ? IPAddress.IPv6Any : IPAddress.Any;
        using var listener = new TcpListener(ip, importantPort);
        if (Socket.OSSupportsIPv6)
        {
            listener.Server.DualMode = true;
        }

        listener.Start();
        listener.Stop();
        return true;
    }
    catch (SocketException)
    {
        return false;
    }
}

void CheckDaemon()
{
    bool isDaemon = args.Contains("--daemon");
    if (isDaemon == false)
    {
        string exePath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Usage: Cannot determine executable path.");

        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = Environment.CurrentDirectory,
            UseShellExecute = false
        };
        if (Path.GetFileNameWithoutExtension(exePath)
            .Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        }

        startInfo.ArgumentList.Add(port.ToString());
        startInfo.ArgumentList.Add("--daemon");

        if (!IsPortAvailable(port))
        {
            Console.Error.WriteLine($"Error: Port {port} is already in use.");
            Environment.Exit(1);
        }

        var process = Process.Start(startInfo);
        if (process is null)
        {
            Console.Error.WriteLine("Usage: Failed to start daemon process.");
            Environment.Exit(1);
        }

        Console.WriteLine($"Daemon started. PID: {process.Id}");
        Environment.Exit(0);
    }
}

int ArgsParse()
{
    var cliArgs = args.Where(a => a != "--daemon").ToArray();

    if (cliArgs.Length != 1)
    {
        Console.Error.WriteLine("Usage: uchat_server <port>");
        Environment.Exit(1);
    }

    if (!int.TryParse(cliArgs[0], out int parsedPort))
    {
        Console.Error.WriteLine("Error: Port must be a number.");
        Console.Error.WriteLine("Usage: uchat_server <port>");
        Environment.Exit(1);
    }

    if (!NetworkDefaults.IsValidPort(parsedPort))
    {
        Console.Error.WriteLine($"Error: Port must be between {NetworkDefaults.MinPort} and {NetworkDefaults.MaxPort}.");
        Console.Error.WriteLine("Usage: uchat_server <port>");
        Environment.Exit(1);
    }

    return parsedPort;
}

class Reginfo //пока тут будет потом перенесем
{
    public string? Name { get; set; }
    public string Mail { get; set; }
    public string? Password { get; set; }
}

class logininfo //пока тут будет потом перенесем
{
    public string Mail { get; set; }
    public string? Password { get; set; }
}

