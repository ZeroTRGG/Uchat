using AeroChat.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Xunit.Sdk;

namespace AeroChat.ViewModels;

public record DemoUserProfile(string DisplayName, string Email, string Initials, string ColorHex);

/// <summary>
/// ViewModel driving the Windows XP / Frutiger Aero authentication screen.
/// </summary>
public partial class LoginViewModel : ObservableObject
{
    private readonly IAuthService _authService;

    public LoginViewModel(IAuthService authService)
    {
        _authService = authService;
        _serverHost = _authService.ServerHost;
        _serverPort = _authService.ServerPort.ToString();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormTitle))]
    [NotifyPropertyChangedFor(nameof(SubmitButtonText))]
    [NotifyPropertyChangedFor(nameof(TogglePromptText))]
    [NotifyPropertyChangedFor(nameof(ToggleActionText))]
    private bool _isRegisterMode;

    [ObservableProperty]
    private string _serverHost;

    [ObservableProperty]
    private string _serverPort;

    [ObservableProperty]
    private string _displayName = "Alex Chen";

    [ObservableProperty]
    private string _usernameOrEmail = "alex.chen@aero.chat";

    [ObservableProperty]
    private string _password = "password";

    [ObservableProperty]
    private string _confirmPassword = string.Empty;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _rememberMe = true;

    public string FormTitle => IsRegisterMode ? "Create Aero Account" : "Sign In to AeroChat";
    public string SubmitButtonText => IsRegisterMode ? "Create Account" : "Sign In";
    public string TogglePromptText => IsRegisterMode ? "Already have an Aero account?" : "Don't have an account yet?";
    public string ToggleActionText => IsRegisterMode ? "Sign in here" : "Create new account";

    /// <summary>
    /// Classic Windows XP Welcome screen user tiles for one-click access.
    /// </summary>
    public IReadOnlyList<DemoUserProfile> QuickProfiles { get; } = new[]
    {
        new DemoUserProfile("Alex Chen", "alex.chen@aero.chat", "AC", "#4FA8E8"),
        new DemoUserProfile("Maya Lin", "maya.lin@aero.chat", "ML", "#F07FB0"),
        new DemoUserProfile("Guest Explorer", "guest@aero.chat", "GE", "#63C46B")
    };

    private bool TryApplyServerAddress()
    {
        if (string.IsNullOrWhiteSpace(ServerHost))
        {
            ErrorMessage = "Please enter a server IP or host.";
            return false;
        }

        if (!int.TryParse(ServerPort, out int port) || port is < 2500 or > 65000)
        {
            ErrorMessage = "Port must be a number between 2500 and 65000.";
            return false;
        }

        _authService.SetServer(ServerHost, port);
        return true;
    }

    [RelayCommand]
    private void ToggleMode()
    {
        IsRegisterMode = !IsRegisterMode;
        ErrorMessage = null;
    }

    [RelayCommand]
    private void SelectProfile(DemoUserProfile profile)
    {
        DisplayName = profile.DisplayName;
        UsernameOrEmail = profile.Email;
        Password = "password";
        ErrorMessage = null;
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
        ErrorMessage = null;
        
        if (TryApplyServerAddress() == false)
        {
            return;
        }
        
        if (string.IsNullOrWhiteSpace(UsernameOrEmail))
        {
            ErrorMessage = "Please enter your email address.";
            return;
        }

        IsLoading = true;
        try
        {
            // Give a brief, pleasant moment for the login transition feel
            await Task.Delay(250);

            var success = await _authService.LoginAsync(UsernameOrEmail, Password);
            if (!success)
            {
                ErrorMessage = "Invalid credentials. Please verify your username and password.";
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
        ErrorMessage = null;

        if (!TryApplyServerAddress())
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(DisplayName))
        {
            ErrorMessage = "Please enter your display name.";
            return;
        }

        if (string.IsNullOrWhiteSpace(UsernameOrEmail))
        {
            ErrorMessage = "Please enter a valid email.";
            return;
        }

        if (string.IsNullOrWhiteSpace(Password) || Password.Length < 3)
        {
            ErrorMessage = "Password must be at least 3 characters.";
            return;
        }

        if (!string.IsNullOrEmpty(ConfirmPassword) && Password != ConfirmPassword)
        {
            ErrorMessage = "Passwords do not match.";
            return;
        }

        IsLoading = true;
        try
        {
            await Task.Delay(250);

            var success = await _authService.RegisterAsync(DisplayName, UsernameOrEmail, Password);
            if (!success)
            {
                ErrorMessage = "Could not create account. Please check your inputs.";
                return;
            }
            var loggedIn = await _authService.LoginAsync(UsernameOrEmail, Password);
            if (!loggedIn)
            {
                IsRegisterMode = false;
                ErrorMessage = "Account created! Please sign in.";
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
        // Visual dummy stub
    }

    [RelayCommand]
    private void LoginWithGitHub()
    {
        // Visual dummy stub
    }

    [RelayCommand]
    private void LoginWithLinkedIn()
    {
        // Visual dummy stub
    }
}
