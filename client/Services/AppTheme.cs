using System.Text.Json;
using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AeroChat.Services;

/// <summary>
/// Light or dark look for the whole app. Switching it swaps every palette brush at once
/// (see the ThemeDictionaries in Styles/AeroTheme.axaml) and is remembered on this computer.
/// </summary>
public sealed class AppTheme : ObservableObject
{
    public static AppTheme Instance { get; } = new();

    private bool _isDark;

    private AppTheme()
    {
        _isDark = Load();
    }

    private static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AeroChat");

    private static string SettingsFile => Path.Combine(Folder, "theme.json");

    public bool IsDark
    {
        get => _isDark;
        set
        {
            if (SetProperty(ref _isDark, value))
            {
                Apply();
                Save();
            }
        }
    }

    /// <summary>Puts the saved theme on the running application.</summary>
    public void Apply()
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = _isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        }
    }

    private static bool Load()
    {
        try
        {
            if (!File.Exists(SettingsFile))
            {
                return false;
            }

            return JsonSerializer.Deserialize<Saved>(File.ReadAllText(SettingsFile))?.Dark ?? false;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Broken or unreadable file: start in the light theme.
            return false;
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new Saved(_isDark)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not being able to remember the choice is not worth an error.
        }
    }

    private sealed record Saved(bool Dark);
}
