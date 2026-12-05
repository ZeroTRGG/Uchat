using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using System.Diagnostics;

int Port = args_parse();

Check_Daemon();

var builder = WebApplication.CreateBuilder(args.Where(a => a != "--daemon").ToArray());
builder.Logging.ClearProviders();

builder.WebHost.ConfigureKestrel(options => options.ListenAnyIP(Port));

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


var app = builder.Build();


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
        return Results.BadRequest(new { message = "unsuccesfull 500" });

    return Results.Ok(new { message = "account created" });

});

app.MapPost("/auth/Login",async(logininfo request, AuthService authService, CancellationToken cancellationToken) =>
{
    var success = await authService.LoginAsync(request.Mail, request.Password,  cancellationToken);

    if (success is null)
        return Results.BadRequest(new { message = "unsuccesfull 401" });


    return Results.Ok(new { success });
});



app.Run();

void Check_Daemon()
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

        startInfo.ArgumentList.Add(Port.ToString());
        startInfo.ArgumentList.Add("--daemon");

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

int args_parse()
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Usage: No required port mentioned, the server cannot be aired");
        Environment.Exit(1);
    }
    if (!int.TryParse(args[0], out int port))
    {
        Console.Error.WriteLine("Usage: Port Parameter is not a number");
        Environment.Exit(1);
    }
    if (!(2500 <= port && port <= 65000))
    {
        Console.Error.WriteLine("Usage: Port is out of range");
        Environment.Exit(1);
    }
    return port;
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

