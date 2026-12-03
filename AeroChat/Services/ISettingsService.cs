using AeroChat.Models;
using AeroChat.Datainfo;
namespace AeroChat.Services;

/// <summary>
/// Settings management service contract.
/// </summary>
public interface ISettingsService
{
    /// <summary>Active application preferences.</summary>
    AppSettings Settings { get; }

    /// <summary>Raised whenever any setting is modified.</summary>
    event EventHandler<AppSettings>? SettingsChanged;

    /// <summary>Loads stored settings asynchronously.</summary>
    Task<AppSettings> LoadSettingsAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves current settings asynchronously.</summary>
    Task SaveSettingsAsync(CancellationToken cancellationToken = default);

    /// <summary>Resets all preferences to factory Aero defaults.</summary>
    void ResetToDefaults();
}
