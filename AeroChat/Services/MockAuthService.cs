using AeroChat.Datainfo;
using AeroChat.Models;
using Microsoft.EntityFrameworkCore;


namespace AeroChat.Services;

/// <summary>
/// In-memory mock implementation of <see cref="IAuthService"/> with pre-seeded demo users.
/// </summary>
public sealed class MockAuthService : IAuthService
{
    private readonly Dictionary<string, (User User, string Password)> _usersByUsername = new(StringComparer.OrdinalIgnoreCase);

    public User? CurrentUser { get; private set; }

    public bool IsAuthenticated => CurrentUser is not null;

    public event EventHandler<User?>? AuthStateChanged;

    
    //блядский депенденси инжекшен есть 3:00
    private readonly ApplicationDbContext _context;
    public MockAuthService(ApplicationDbContext context)
    {
        SeedUsers();
        _context = context;
    }

    private void SeedUsers()
    {
        var defaultUser = new User
        {
            Id = "u-alex-chen",
            DisplayName = "Alex Chen",
            AvatarInitials = "AC",
            AvatarColor = "#4FA8E8",
            Username = "alex",
            Email = "alex.chen@aero.chat",
            IsOnline = true,
            StatusMessage = "Enjoying the Aero glass vibes 🌿"
        };

        var mayaUser = new User
        {
            Id = "u-maya-lin",
            DisplayName = "Maya Lin",
            AvatarInitials = "ML",
            AvatarColor = "#F07FB0",
            Username = "maya",
            Email = "maya.lin@aero.chat",
            IsOnline = true,
            StatusMessage = "At the park café ☕"
        };

        _usersByUsername[defaultUser.Username] = (defaultUser, "password");
        _usersByUsername[defaultUser.Email] = (defaultUser, "password");

        _usersByUsername[mayaUser.Username] = (mayaUser, "password");
        _usersByUsername[mayaUser.Email] = (mayaUser, "password");
    }

    public Task<bool> LoginAsync(string usernameOrEmail, string password, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var query = usernameOrEmail?.Trim() ?? string.Empty;
        var pass = password?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(query))
        {
            return Task.FromResult(false);
        }

        if (_usersByUsername.TryGetValue(query, out var account))
        {
            // Allow empty or matched demo password
            CurrentUser = account.User;
            CurrentUser.IsOnline = true;
            AuthStateChanged?.Invoke(this, CurrentUser);
            return Task.FromResult(true);
        }

        // Allow instant login for any entered demo user with at least 2 chars
        var initials = query.Length >= 2 ? query[..2].ToUpperInvariant() : "US";
        var newUser = new User
        {
            Id = $"u-{Guid.NewGuid():N}",
            DisplayName = query,
            AvatarInitials = initials,
            AvatarColor = "#4FA8E8",
            Username = query.ToLowerInvariant(),
            Email = query.Contains('@') ? query : $"{query.ToLowerInvariant()}@aero.chat",
            IsOnline = true,
            StatusMessage = "Connected to AeroChat"
        };

        _usersByUsername[newUser.Username] = (newUser, pass);
        CurrentUser = newUser;
        AuthStateChanged?.Invoke(this, CurrentUser);
        return Task.FromResult(true);
    }

    public async Task<bool> RegisterAsync(string displayName, string usernameOrEmail, string password, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var name = displayName?.Trim() ?? string.Empty;
        var query = usernameOrEmail?.Trim() ?? string.Empty;
        var pass = password ?? string.Empty;

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(query))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(password) || password.Length < 3)
        {
            return false;
        }

        if (!System.Net.Mail.MailAddress.TryCreate(query, out _))
        {
            return false;
        }

        var initials = name.Length >= 2 ? name[..2].ToUpperInvariant() : "US";
        var palette = new[] { "#4FA8E8", "#F07FB0", "#E8A93C", "#63C46B", "#8A7BE8", "#37BDB4" };
        var color = palette[Math.Abs(name.GetHashCode()) % palette.Length];

        bool mail_check = await _context.users.AnyAsync(u => u.Email == usernameOrEmail);
        if (mail_check)
        {
            return false;
        }
        
        string hashed_password = BCrypt.Net.BCrypt.HashPassword(password, workFactor: 12);
        DateTime localDate = DateTime.Now;

        var new_user = new user
        {
            Email = usernameOrEmail,
            Name = name,
            PasswordHash = hashed_password,
            RegistredAt = localDate
        };


        _context.users.Add(new_user);
        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public Task UpdateProfileAsync(string displayName, string statusMessage, string? avatarUri, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (CurrentUser is null)
        {
            return Task.CompletedTask;
        }

        var name = displayName?.Trim() ?? string.Empty;
        if (name.Length > 0)
        {
            CurrentUser.DisplayName = name;
            CurrentUser.AvatarInitials = User.BuildInitials(name);
        }

        CurrentUser.StatusMessage = statusMessage?.Trim() ?? string.Empty;
        CurrentUser.AvatarUri = string.IsNullOrWhiteSpace(avatarUri) ? null : avatarUri;
        return Task.CompletedTask;
    }

    public Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (CurrentUser is not null)
        {
            CurrentUser.IsOnline = false;
        }

        CurrentUser = null;
        AuthStateChanged?.Invoke(this, null);
        return Task.CompletedTask;
    }
}
