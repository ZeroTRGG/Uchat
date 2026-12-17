using System.Text.Json;
using AeroChat.Models;

namespace AeroChat.Services;

public static class LocalSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AeroChat", "settings.json");

    public static void LoadInto(AppSettings settings)
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return;
            }

            var json = File.ReadAllText(FilePath);
            var data = JsonSerializer.Deserialize<StoredSettings>(json);
            if (data is null)
            {
                return;
            }

            if (data.ThemeName is AppSettings.AeroRoyale or AppSettings.ClassicBlue or AppSettings.Midnight or AppSettings.TeaGarden)
            {
                settings.ThemeName = data.ThemeName;
            }

            if (data.SoundVolume is double volume && !double.IsNaN(volume) && !double.IsInfinity(volume))
            {
                settings.SoundVolume = Math.Clamp(volume, 0, 100);
            }

            if (data.PlaySoundOnMessage is bool playSound)
            {
                settings.PlaySoundOnMessage = playSound;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
        }
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            var path = FilePath;
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var data = new StoredSettings(
                settings.ThemeName,
                Math.Clamp(settings.SoundVolume, 0, 100),
                settings.PlaySoundOnMessage);

            var json = JsonSerializer.Serialize(data, JsonOptions);
            var tempPath = path + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed record StoredSettings(
        string? ThemeName,
        double? SoundVolume,
        bool? PlaySoundOnMessage);
}
