using Aerix.Core.Common;
using Aerix.Core.Logging;

namespace Aerix.Core.Settings;

/// <summary>Light, Dark, or follow Windows.</summary>
public enum AppTheme
{
    System,
    Light,
    Dark
}

/// <summary>User preferences for AERIX itself (never Windows settings).</summary>
public sealed class AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.System;

    /// <summary>
    /// Which "Optimize My PC" steps are switched on, by step id. Steps missing from the map use
    /// their default (recommended steps on, optional steps off).
    /// </summary>
    public Dictionary<string, bool> OptimizeSteps { get; set; } = new();

    /// <summary>Optimization profile chosen on Home ("balanced", "competitive", ... or "custom").</summary>
    public string? OptimizeProfile { get; set; }

    /// <summary>AERIX Pro accent theme id; null = the standard aqua.</summary>
    public string? AccentTheme { get; set; }
}

/// <summary>Loads and saves <see cref="AppSettings"/> to <see cref="AppPaths.SettingsFile"/>.</summary>
public sealed class SettingsStore
{
    public AppSettings Current { get; }

    public SettingsStore()
    {
        Current = JsonFile.ReadOrDefault<AppSettings>(AppPaths.SettingsFile);
    }

    public void Save()
    {
        try
        {
            JsonFile.Write(AppPaths.SettingsFile, Current);
        }
        catch (Exception ex)
        {
            Log.Error("Failed to save settings.", ex);
            throw;
        }
    }
}
