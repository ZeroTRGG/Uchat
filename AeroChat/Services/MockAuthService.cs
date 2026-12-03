using AeroChat.Datainfo;
using AeroChat.Models;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;


namespace AeroChat.Services;

/// <summary>
/// In-memory mock implementation of <see cref="IAuthService"/> with pre-seeded demo users.
/// </summary>
public sealed class MockAuthService : IAuthService
{

    public user? CurrentUser { get; private set; }

    public bool IsAuthenticated => CurrentUser is not null;

    public event EventHandler<user?>? AuthStateChanged;

    
    //блядский депенденси инжекшен есть 3:00
    private readonly ApplicationDbContext _context;
    public MockAuthService(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<bool> LoginAsync(string mail, string password, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var query = mail?.Trim().ToLower() ?? string.Empty;
        var pass = password ?? string.Empty;

        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }

        bool mail_check = await _context.users.AnyAsync(u => u.Email == query, cancellationToken);
        if (!mail_check)
        {
            return false;
        }


        var account = await _context.users
            .FirstOrDefaultAsync(u => u.Email == query, cancellationToken);

        if (!BCrypt.Net.BCrypt.Verify(password, account.PasswordHash))
        {
            return false;
        }

        var initials = query.Length >= 2 ? query[..2].ToUpperInvariant() : "US";
        var localdata = account.LastSeenAt = DateTime.Now;
        account.LastSeenAt = localdata;

        await _context.SaveChangesAsync(cancellationToken);

        AuthStateChanged?.Invoke(this, account);
        return true;
        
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

        var initials = name.Length >= 2 ? name[..2].ToUpperInvariant() : "US";
        var palette = new[] { "#4FA8E8", "#F07FB0", "#E8A93C", "#63C46B", "#8A7BE8", "#37BDB4" };
        var color = palette[Math.Abs(name.GetHashCode()) % palette.Length];

        bool mail_check = await _context.users.AnyAsync(u => u.Email == mail);
        if (mail_check)
        {
            return false;
        }
        
        string hashed_password = BCrypt.Net.BCrypt.HashPassword(password, workFactor: 12);
        DateTime localDate = DateTime.Now;

        var new_user = new user
        {
            Email = mail,
            Name = name,
            PasswordHash = hashed_password,
            RegistredAt = localDate
        };


        _context.users.Add(new_user);
        await _context.SaveChangesAsync(cancellationToken);
        return await LoginAsync(query, password, cancellationToken);
    }

    public Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        CurrentUser = null;
        AuthStateChanged?.Invoke(this, null);
        return Task.CompletedTask;
    }
}
