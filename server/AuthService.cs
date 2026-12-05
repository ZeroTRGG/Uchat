using server.Datainfo;
using static AuthOptions;
using System.Text;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.IdentityModel.Tokens;

public sealed class AuthService
{

    //блядский депенденси инжекшен есть 3:00
    private readonly ApplicationDbContext _context;
    public AuthService(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<string?> LoginAsync(string mail, string password, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var query = mail?.Trim().ToLower() ?? string.Empty;
        var pass = password ?? string.Empty;

        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        bool mail_check = await _context.users.AnyAsync(u => u.Email == query, cancellationToken);
        if (!mail_check)
        {
            return null;
        }


        var account = await _context.users
            .FirstOrDefaultAsync(u => u.Email == query, cancellationToken);

        if (!BCrypt.Net.BCrypt.Verify(password, account.PasswordHash))
        {
            return null;
        }

        var initials = query.Length >= 2 ? query[..2].ToUpperInvariant() : "US";
        var localdata = account.LastSeenAt = DateTime.Now;
        account.LastSeenAt = localdata;

        await _context.SaveChangesAsync(cancellationToken);

        var claims = new[] {new Claim("sub", account.Id.ToString()) };
            var jwt = new JwtSecurityToken(
            issuer: AuthOptions.ISSUER,
            audience: AuthOptions.AUDIENCE,
            claims: claims,
            expires: DateTime.UtcNow.Add(TimeSpan.FromMinutes(15)),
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
        if (pass.Length < 3)
        {
            return false;
        }
        var check_email_correct = new EmailAddressAttribute();

        if (!check_email_correct.IsValid(mail))
        {
            return false;
        }

        bool mail_check = await _context.users.AnyAsync(u => u.Email == mail);
        if (mail_check)
        {
            return false;
        }

        string hashed_password = BCrypt.Net.BCrypt.HashPassword(password, workFactor: 12);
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