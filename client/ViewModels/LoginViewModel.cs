using System.Net.Mail;
using AeroChat.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AeroChat.ViewModels;

public record DemoUserProfile(string DisplayName, string Email, string Initials, string ColorHex);

/// <summary>
/// ViewModel driving the Windows XP / Frutiger Aero authentication screen.
/// </summary>
public partial class LoginViewModel : ObservableObject
{
    private const int MinPasswordLength = 3;
    private const int MinDisplayNameLength = 2;
    private const int MaxDisplayNameLength = 32;

    private readonly IAuthService _authService;

    public LoginViewModel(IAuthService authService)
    {
        _authService = authService;
        QuickProfiles = DevMockData.IsEnabled
            ? DevMockData.CreateQuickProfiles()
            : Array.Empty<DemoUserProfile>();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormTitle))]
    [NotifyPropertyChangedFor(nameof(FormSubtitle))]
    [NotifyPropertyChangedFor(nameof(SubmitButtonText))]
    [NotifyPropertyChangedFor(nameof(TogglePromptText))]
    [NotifyPropertyChangedFor(nameof(ToggleActionText))]
    private bool _isRegisterMode;

    [ObservableProperty]
    private string _displayName = string.Empty;

    [ObservableProperty]
    private string _usernameOrEmail = string.Empty;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private string _confirmPassword = string.Empty;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDisplayNameError))]
    private string? _displayNameError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEmailError))]
    private string? _emailError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPasswordError))]
    private string? _passwordError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConfirmPasswordError))]
    private string? _confirmPasswordError;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _rememberMe = true;

    public bool HasDisplayNameError => !string.IsNullOrEmpty(DisplayNameError);
    public bool HasEmailError => !string.IsNullOrEmpty(EmailError);
    public bool HasPasswordError => !string.IsNullOrEmpty(PasswordError);
    public bool HasConfirmPasswordError => !string.IsNullOrEmpty(ConfirmPasswordError);

    public string FormTitle => IsRegisterMode ? "Create Aero Account" : "Sign In to AeroChat";
    public string FormSubtitle => IsRegisterMode
        ? "Fill in your profile details to register"
        : "Enter your Aero account credentials";
    public string SubmitButtonText => IsRegisterMode ? "Create Account" : "Sign In";
    public string TogglePromptText => IsRegisterMode ? "Already have an Aero account?" : "Don't have an account yet?";
    public string ToggleActionText => IsRegisterMode ? "Sign in here" : "Create new account";

    /// <summary>
    /// Optional XP Welcome screen user tiles populated from DevMockData when mocks are enabled.
    /// </summary>
    public IReadOnlyList<DemoUserProfile> QuickProfiles { get; }

    public bool HasQuickProfiles => QuickProfiles.Count > 0;

    partial void OnDisplayNameChanged(string value)
    {
        if (HasDisplayNameError)
        {
            DisplayNameError = ValidateDisplayName(value);
        }
    }

    partial void OnUsernameOrEmailChanged(string value)
    {
        if (HasEmailError)
        {
            EmailError = ValidateEmail(value);
        }
    }

    partial void OnPasswordChanged(string value)
    {
        if (HasPasswordError)
        {
            PasswordError = ValidatePassword(value);
        }

        if (IsRegisterMode && HasConfirmPasswordError)
        {
            ConfirmPasswordError = ValidateConfirmPassword(value, ConfirmPassword);
        }
    }

    partial void OnConfirmPasswordChanged(string value)
    {
        if (HasConfirmPasswordError)
        {
            ConfirmPasswordError = ValidateConfirmPassword(Password, value);
        }
    }

    [RelayCommand]
    private void ToggleMode()
    {
        IsRegisterMode = !IsRegisterMode;
        ConfirmPassword = string.Empty;
        ClearErrors();
    }

    [RelayCommand]
    private void SelectProfile(DemoUserProfile profile)
    {
        DisplayName = profile.DisplayName;
        UsernameOrEmail = profile.Email;
        Password = "password";
        ConfirmPassword = string.Empty;
        ClearErrors();

        if (IsRegisterMode)
        {
            IsRegisterMode = false;
        }
    }

    [RelayCommand]
    private async Task QuickLoginAsync(DemoUserProfile profile)
    {
        SelectProfile(profile);
        await SubmitAsync();
    }

    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (IsLoading)
        {
            return;
        }

        if (IsRegisterMode)
        {
            await RegisterAsync();
        }
        else
        {
            await LoginAsync();
        }
    }

    [RelayCommand]
    private async Task LoginAsync()
    {
        ClearErrors();

        EmailError = ValidateEmail(UsernameOrEmail);
        PasswordError = string.IsNullOrEmpty(Password) ? "Please enter your password." : null;

        if (HasEmailError || HasPasswordError)
        {
            ErrorMessage = "Please fix the highlighted fields.";
            return;
        }

        IsLoading = true;
        try
        {
            await Task.Delay(200);

            var result = await _authService.LoginWithResultAsync(UsernameOrEmail, Password);
            if (!result.IsSuccess)
            {
                ErrorMessage = result.ErrorMessage ?? "Invalid credentials. Please verify your email and password.";
            }
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task RegisterAsync()
    {
        ClearErrors();

        DisplayNameError = ValidateDisplayName(DisplayName);
        EmailError = ValidateEmail(UsernameOrEmail);
        PasswordError = ValidatePassword(Password);
        ConfirmPasswordError = ValidateConfirmPassword(Password, ConfirmPassword);

        if (HasDisplayNameError || HasEmailError || HasPasswordError || HasConfirmPasswordError)
        {
            ErrorMessage = "Please fix the highlighted registration fields.";
            return;
        }

        IsLoading = true;
        try
        {
            await Task.Delay(200);

            var registerResult = await _authService.RegisterWithResultAsync(DisplayName, UsernameOrEmail, Password);
            if (!registerResult.IsSuccess)
            {
                ErrorMessage = registerResult.ErrorMessage ?? "Could not create account. Please check your inputs.";
                return;
            }

            var loginResult = await _authService.LoginWithResultAsync(UsernameOrEmail, Password);
            if (!loginResult.IsSuccess)
            {
                IsRegisterMode = false;
                ErrorMessage = "Account created! Please sign in.";
            }
            else if (_authService.CurrentUser is not null)
            {
                _authService.CurrentUser.DisplayName = DisplayName.Trim();
            }
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void LoginWithGoogle()
    {
        ErrorMessage = "Google sign-in is not connected in this build.";
    }

    [RelayCommand]
    private void LoginWithGitHub()
    {
        ErrorMessage = "GitHub sign-in is not connected in this build.";
    }

    [RelayCommand]
    private void LoginWithLinkedIn()
    {
        ErrorMessage = "LinkedIn sign-in is not connected in this build.";
    }

    private void ClearErrors()
    {
        ErrorMessage = null;
        DisplayNameError = null;
        EmailError = null;
        PasswordError = null;
        ConfirmPasswordError = null;
    }

    private static string? ValidateDisplayName(string? value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            return "Display name is required.";
        }

        if (trimmed.Length < MinDisplayNameLength)
        {
            return $"Display name must be at least {MinDisplayNameLength} characters.";
        }

        if (trimmed.Length > MaxDisplayNameLength)
        {
            return $"Display name must be {MaxDisplayNameLength} characters or fewer.";
        }

        return null;
    }

    private static string? ValidateEmail(string? value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            return "Email address is required.";
        }

        if (trimmed.Any(char.IsWhiteSpace))
        {
            return "Email address must not contain spaces.";
        }

        if (!MailAddress.TryCreate(trimmed, out var parsed) ||
            !string.Equals(parsed.Address, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return "Enter a valid email address (e.g. alex@aero.chat).";
        }

        var host = parsed.Host;
        var dotIndex = host.LastIndexOf('.');
        if (dotIndex <= 0 || dotIndex >= host.Length - 1)
        {
            return "Email domain must include a valid zone (e.g. .chat or .com).";
        }

        return null;
    }

    private static string? ValidatePassword(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "Password is required.";
        }

        if (value.Length < MinPasswordLength)
        {
            return $"Password must be at least {MinPasswordLength} characters.";
        }

        return null;
    }

    private static string? ValidateConfirmPassword(string? password, string? confirmPassword)
    {
        if (string.IsNullOrEmpty(confirmPassword))
        {
            return "Please confirm your password.";
        }

        if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
        {
            return "Passwords do not match.";
        }

        return null;
    }
}
