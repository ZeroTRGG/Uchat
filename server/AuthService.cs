using server.Datainfo;
using static AuthOptions;
using System.Text;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.Identity;

public sealed class AuthService
{
    private const int MinPasswordLength = 3;
    private const int BcryptWorkFactor = 12;
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(15);

    private readonly ApplicationDbContext _context;

    public AuthService(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<string?> LoginAsync(string mail, string password, CancellationToken cancellationToken = default)
    {
        var query = mail?.Trim().ToLower() ?? string.Empty;
        var pass = password ?? string.Empty;

        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        var account = await _context.users
            .FirstOrDefaultAsync(u => u.Email == query, cancellationToken);

        if (account is null || !BCrypt.Net.BCrypt.Verify(pass, account.PasswordHash))
        {
            return null;
        }

        account.LastSeenAt = DateTime.Now;

        await _context.SaveChangesAsync(cancellationToken);

        var claims = new[] {new Claim("sub", account.Id.ToString()) };
            var jwt = new JwtSecurityToken(
            issuer: AuthOptions.ISSUER,
            audience: AuthOptions.AUDIENCE,
            claims: claims,
            expires: DateTime.UtcNow.Add(TokenLifetime),
            signingCredentials: new SigningCredentials(AuthOptions.GetSymmetricSecurityKey(), SecurityAlgorithms.HmacSha256));
            
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    public async Task<bool> RegisterAsync(string displayName, string mail, string password, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var name = displayName?.Trim() ?? string.Empty;
        var query = mail?.Trim().ToLower() ?? string.Empty;
        var pass = password ?? string.Empty;

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(query))
        {
            return false;
        }
        if (pass.Length < MinPasswordLength)
        {
            return false;
        }
        var checkEmailCorrect = new EmailAddressAttribute();

        if (!checkEmailCorrect.IsValid(query))
        {
            return false;
        }

        bool nicknameCheck = await _context.users.AnyAsync(u => u.Username == name);
        if (nicknameCheck)
        {
            return false;
        }


        bool mailCheck = await _context.users.AnyAsync(u => u.Email == query);
        if (mailCheck)
        {
            return false;
        }

        string hashed_password = BCrypt.Net.BCrypt.HashPassword(password, workFactor: BcryptWorkFactor);
        DateTime localDate = DateTime.Now;

        var new_user = new user
        {
            Email = query,
            Username = name,
            PasswordHash = hashed_password,
            RegistredAt = localDate
        };


        _context.users.Add(new_user);
        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }
}


public class AuthOptions
{
    public const string ISSUER = "UchatAuth"; // издатель токена
    public const string AUDIENCE = "UchatApi"; // потребитель токена
    const string KEY = "mysupersecret_secretsecretsecretkey!123";   // ключ для шифрации
    public static SymmetricSecurityKey GetSymmetricSecurityKey() => 
        new SymmetricSecurityKey(Encoding.UTF8.GetBytes(KEY));
}
