using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using AeroChat.Shared;
using server.Auth.SigningKeys;
using server.Auth;
using Microsoft.EntityFrameworkCore;
using server.Chats;
using AeroChat.Shared.Auth;
using server.path;
using server.Avatars;
using server.attachments;
using server.Crypto;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using AeroChat.Shared.Crypto;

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

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 500_000_000;

    if (Environment.GetEnvironmentVariable("UCHAT_BIND_IP") is { } address)
        options.Listen(IPAddress.Parse(address), port, endpoint => endpoint.UseHttps());
    else
        options.ListenAnyIP(port, endpoint => endpoint.UseHttps());
});

builder.Services.AddAuthorization();
builder.Services.AddOptions<JwtOptions>()
    .Bind(builder.Configuration
    .GetSection(JwtOptions.SectionName))
    .Validate(options => !string.IsNullOrWhiteSpace(options.Issuer), "JWT issuer is required.")
    .Validate(options => !string.IsNullOrWhiteSpace(options.Audience), "JWT audience is required.")
    .Validate(options => options.AccessTokenLifetime > TimeSpan.Zero, "Access token lifetime must be positive.")
    .Validate(options => options.ClockSkew >= TimeSpan.Zero, "Clock skew cannot be negative.")
    .Validate(options => options.KeyRotationInterval > TimeSpan.Zero, "Key rotation interval must be positive.")
    .ValidateOnStart();


builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer();

builder.Services
    .AddOptions<JwtBearerOptions>(
        JwtBearerDefaults.AuthenticationScheme)
    .Configure<SigningKeyProvider, IOptions<JwtOptions>>(
        (bearerOptions, keyProvider, jwtOptions) =>
        {
            var jwt = jwtOptions.Value;
            bearerOptions.MapInboundClaims = true;

            bearerOptions.TokenValidationParameters =
               new TokenValidationParameters
               {
                   ValidateIssuer = true,
                   ValidIssuer = jwt.Issuer,

                   ValidateAudience = true,
                   ValidAudience = jwt.Audience,

                   ValidateLifetime = true,
                   RequireExpirationTime = true,
                   ClockSkew = jwt.ClockSkew,

                   RequireSignedTokens = true,
                   ValidateIssuerSigningKey = true,

                   ValidAlgorithms = [SecurityAlgorithms.HmacSha256],

                   TryAllIssuerSigningKeys = false,

                   IssuerSigningKeyResolver = (_, _, keyId, _) =>
                   {
                       var key = keyProvider.ResolveKey(keyId);

                       return key is null ? [] : [key];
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
builder.Services.AddScoped<RefreshTokenService>();
builder.Services.AddScoped<ChatService>();
builder.Services.AddScoped<CallService>();
builder.Services.AddSingleton<SipEndpointRegistry>();
builder.Services.AddScoped<AvatarService>();
builder.Services.AddScoped<AttachmentService>();

// MLS Swag
builder.Services.AddScoped<MlsKeyPackageService>();
builder.Services.AddScoped<MlsDeviceService>();
builder.Services.AddSingleton<MlsDeviceChallenges>();
builder.Services.AddScoped<MlsGroupService>();

builder.Services.AddSignalR()
    .AddHubOptions<ChatHub>(options =>
    {
        options.MaximumReceiveMessageSize =
            MlsMessageDefaults.MaxHubMessageSize;
    });

builder.Services.AddDataProtection();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<LocalSigningKeyStore>();
builder.Services.AddSingleton<SigningKeyProvider>();
builder.Services.AddSingleton<JwtTokenService>();

builder.Services.AddHostedService<KeyRotationService>();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy("MlsDeviceRegistration", context =>
    {
        var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);

        return RateLimitPartition.GetFixedWindowLimiter(partitionKey: userId ?? "anonymous", factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 20,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
});

var app = builder.Build();

var cancellationToken = app.Lifetime.ApplicationStopping;

var keyProvider = app.Services
    .GetRequiredService<SigningKeyProvider>();

await keyProvider.InitializeAsync(cancellationToken);
await keyProvider.RotateAsync(cancellationToken);
await keyProvider.CleanupAsync(cancellationToken);

await using (var scope = app.Services.CreateAsyncScope())
{
    var context = scope.ServiceProvider
        .GetRequiredService<ApplicationDbContext>();

    await context.Database.MigrateAsync(cancellationToken);
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapGet("/fishing", server.Fishing.StreamAsync).AllowAnonymous();

app.MapGet("/hello", () =>
{
    return Results.Ok(new { message = "test!" });
}).RequireAuthorization();


app.MapPost("/auth/register", async (RegisterRequest request, AuthService authService, CancellationToken cancellationToken) =>
{
    var success = await authService.RegisterAsync(
        request,
        cancellationToken
    );

    if (!success)
        return Results.BadRequest(new { message = "Registration failed." });

    return Results.Ok(new { message = "account created" });
});

app.MapPost("/auth/login", async (
    LoginRequest request,
    AuthService authService,
    HttpContext httpContext,
    CancellationToken cancellationToken) =>
{
    if (request.DeviceId == Guid.Empty)
    {
        return Results.BadRequest();
    }

    var tokens = await authService.LoginAsync(request, cancellationToken);

    if (tokens is null)
    {
        return Results.Unauthorized();
    }

    httpContext.Response.Headers.CacheControl = "no-store";

    return Results.Ok(tokens);
});

app.MapPost("/auth/refresh", async (
    RefreshTokenRequest request,
    RefreshTokenService refreshTokenService,
    HttpContext httpContext,
    CancellationToken cancellationToken) =>
{
    var tokens = await refreshTokenService.RotateAsync(request.RefreshToken, cancellationToken);

    if (tokens is null)
    {
        return Results.Unauthorized();
    }

    httpContext.Response.Headers.CacheControl = "no-store";

    return Results.Ok(tokens);
});

app.MapPost("/auth/logout", async (
    RefreshTokenRequest request,
    RefreshTokenService refreshTokenService,
    CancellationToken cancellationToken) =>
{
    await refreshTokenService.LogoutAsync(
        request.RefreshToken,
        cancellationToken);

    return Results.NoContent();
});


app.MapChatEndpoints();
app.MapAvatarEndpoints();
app.MapMlsEndpoints();
app.MapAttachmentEndpoints();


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
