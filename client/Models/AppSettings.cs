using CommunityToolkit.Mvvm.ComponentModel;

namespace AeroChat.Models;

public partial class AppSettings : ObservableObject
{
    public const string AeroRoyale = "Aero Royale";
    public const string ClassicBlue = "Classic Blue";
    public const string Midnight = "Terminal Dark";
    public const string TeaGarden = "Tea Garden";

    [ObservableProperty]
    private string _themeName = AeroRoyale;

    [ObservableProperty]
    private double _soundVolume = 80;

    [ObservableProperty]
    private bool _playSoundOnMessage = true;

    public void ResetToDefaults()
    {
        ThemeName = AeroRoyale;
        SoundVolume = 80;
        PlaySoundOnMessage = true;
    }
}
