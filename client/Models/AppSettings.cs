using CommunityToolkit.Mvvm.ComponentModel;

namespace AeroChat.Models;

/// <summary>
/// User application preferences and Aero appearance options.
/// </summary>
public partial class AppSettings : ObservableObject
{
    [ObservableProperty]
    private double _soundVolume = 80;

    [ObservableProperty]
    private bool _playSoundOnMessage = true;

    [ObservableProperty]
    private bool _showDesktopNotifications = true;

    [ObservableProperty]
    private bool _enableAeroGlass = true;

    [ObservableProperty]
    private string _themeName = "Aero Royale (Default)";

    [ObservableProperty]
    private bool _startMinimized;

    [ObservableProperty]
    private bool _showOnlineStatus = true;

    public void ResetToDefaults()
    {
        SoundVolume = 80;
        PlaySoundOnMessage = true;
        ShowDesktopNotifications = true;
        EnableAeroGlass = true;
        ThemeName = "Aero Royale (Default)";
        StartMinimized = false;
        ShowOnlineStatus = true;
    }
}
