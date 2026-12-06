using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using server.Chats;


var builder = WebApplication.CreateBuilder(args);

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

app.Run();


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

