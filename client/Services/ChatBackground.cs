using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AeroChat.Services;

/// <summary>
/// The wallpaper behind the messages: the default Bliss photo, a colour gradient preset
/// or a picture chosen by the user. Saved on this computer and shared by every window.
/// </summary>
public sealed class ChatBackground : ObservableObject
{
    public const string Default = "Bliss";
    public const string Custom = "Custom";

    private const string CustomFilePrefix = "chat-background-";

    /// <summary>The colour presets, in the order they are shown in Settings.</summary>
    public static IReadOnlyList<string> GradientNames { get; } = ["Sky", "Mint", "Sunset", "Lavender", "Night"];

    private static readonly Dictionary<string, (string Top, string Bottom)> Gradients = new()
    {
        ["Sky"] = ("#D6EBFF", "#7DB7EE"),
        ["Mint"] = ("#DDF7E8", "#84D2A4"),
        ["Sunset"] = ("#FFE0BF", "#F29DB6"),
        ["Lavender"] = ("#E8E0FF", "#A89BE6"),
        ["Night"] = ("#2A3B57", "#0F1A2B")
    };

    public static ChatBackground Instance { get; } = new();

    private string _preset = Default;
    private string? _customPath;
    private Bitmap? _customBitmap;

    private ChatBackground()
    {
        Load();
    }

    private static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AeroChat");

    private static string SettingsFile => Path.Combine(Folder, "chat-background.json");

    public string Preset => _preset;

    /// <summary>The chosen picture, already decoded; null when there is none or it could not be read.</summary>
    public Bitmap? CustomBitmap => _customBitmap;

    public bool UseCustom => _preset == Custom && _customBitmap is not null;

    public bool UseGradient => Gradients.ContainsKey(_preset);

    /// <summary>Bliss is shown whenever nothing else can be: also as a fallback for a lost picture.</summary>
    public bool UseDefault => !UseCustom && !UseGradient;

    public IBrush? GradientBrush => CreateGradientBrush(_preset);

    /// <summary>A brush for the named colour preset, or null if there is no such preset.</summary>
    public static IBrush? CreateGradientBrush(string name)
    {
        if (!Gradients.TryGetValue(name, out var colors))
        {
            return null;
        }

        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse(colors.Top), 0),
                new GradientStop(Color.Parse(colors.Bottom), 1)
            }
        };
    }

    public void SelectPreset(string name)
    {
        if (name != Default && !Gradients.ContainsKey(name))
        {
            return;
        }

        _preset = name;
        Changed();
    }

    /// <summary>
    /// Copies the picked picture into app data and uses it as the wallpaper.
    /// Returns false (and changes nothing) when the file is not a readable image or cannot be copied.
    /// </summary>
    public bool SetCustom(string sourcePath)
    {
        Bitmap bitmap;
        string target;
        try
        {
            // Decode first: a file that is not an image must not replace a working wallpaper.
            bitmap = LoadBitmap(sourcePath);

            Directory.CreateDirectory(Folder);
            // A new name every time, so picking the stored file again never copies it onto itself.
            target = Path.Combine(
                Folder,
                CustomFilePrefix + DateTime.UtcNow.Ticks + Path.GetExtension(sourcePath).ToLowerInvariant());
            File.Copy(sourcePath, target, overwrite: true);
        }
        catch (Exception)
        {
            // File errors, or the image decoder's own exception types for a broken picture.
            return false;
        }

        var oldBitmap = _customBitmap;
        _customBitmap = bitmap;
        _customPath = target;
        _preset = Custom;
        Changed();

        oldBitmap?.Dispose();
        DeleteOldPictures(keep: target);
        return true;
    }

    private static Bitmap LoadBitmap(string path)
    {
        using var stream = File.OpenRead(path);
        return new Bitmap(stream);
    }

    private static void DeleteOldPictures(string keep)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(Folder, CustomFilePrefix + "*"))
            {
                if (!string.Equals(file, keep, StringComparison.Ordinal))
                {
                    File.Delete(file);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Leftover files are harmless.
        }
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(Preset));
        OnPropertyChanged(nameof(CustomBitmap));
        OnPropertyChanged(nameof(UseDefault));
        OnPropertyChanged(nameof(UseGradient));
        OnPropertyChanged(nameof(UseCustom));
        OnPropertyChanged(nameof(GradientBrush));
        Save();
    }

    private void Load()
    {
        Saved? saved;
        try
        {
            if (!File.Exists(SettingsFile))
            {
                return;
            }

            saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(SettingsFile));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Broken or unreadable file: keep the default wallpaper.
            return;
        }

        if (saved?.Preset is not { } preset)
        {
            return;
        }

        if (Gradients.ContainsKey(preset))
        {
            _preset = preset;
        }
        else if (preset == Custom && !string.IsNullOrEmpty(saved.CustomPath))
        {
            try
            {
                _customBitmap = LoadBitmap(saved.CustomPath);
                _customPath = saved.CustomPath;
                _preset = Custom;
            }
            catch (Exception)
            {
                // The picture was moved, deleted or damaged: fall back to Bliss.
            }
        }
        // Anything else (Bliss, or a preset this version does not know) stays on the default.
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new Saved(_preset, _customPath)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not being able to remember the choice is not worth an error.
        }
    }

    private sealed record Saved(string? Preset, string? CustomPath);
}
