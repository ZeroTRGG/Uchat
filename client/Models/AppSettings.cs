using CommunityToolkit.Mvvm.ComponentModel;

namespace AeroChat.Models;

/// <summary>
/// User application preferences and Aero appearance options.
/// </summary>
public partial class AppSettings : ObservableObject
{
    public const string AeroRoyale = "Aero Royale";
    public const string ClassicBlue = "Classic Blue";
    public const string Midnight = "Win95 Midnight";
    public const string Hacker = "Hacker";
    public const string Electric = "Electric Eclipse";
    public const string TeaGarden = "Tea Garden";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAero))]
    private string _themeName = AeroRoyale;

    public bool IsAero => ThemeName is AeroRoyale or TeaGarden;

    [ObservableProperty]
    private double _soundVolume = 80;

    [ObservableProperty]
    private bool _playSoundOnMessage = true;

    [ObservableProperty]
    private bool _showDesktopNotifications = true;

    [ObservableProperty]
    private bool _enableAeroGlass = true;

    [ObservableProperty]
    private bool _startMinimized;

    [ObservableProperty]
    private bool _showOnlineStatus = true;

    public void ResetToDefaults()
    {
        ThemeName = AeroRoyale;
        SoundVolume = 80;
        PlaySoundOnMessage = true;
        ShowDesktopNotifications = true;
        EnableAeroGlass = true;
        StartMinimized = false;
        ShowOnlineStatus = true;
    }
}
