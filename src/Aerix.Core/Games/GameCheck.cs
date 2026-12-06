using Aerix.Core.Tweaks;

namespace Aerix.Core.Games;

public enum CheckStatus
{
    /// <summary>Already set the way AERIX recommends.</summary>
    Good,
    /// <summary>Changing it is likely to help.</summary>
    Suggestion,
    /// <summary>Could not be read (e.g. the game never saved this value).</summary>
    Unknown,
    /// <summary>A value to set in the game's own menu that AERIX cannot read (shown as a guide, not a finding).</summary>
    Guide
}

/// <summary>
/// A read-only finding: what a setting is now, what AERIX recommends and why. Used where AERIX
/// must not or cannot change the value itself (no documented API, or the game syncs it to the cloud).
/// </summary>
public sealed record GameCheck(
    string Title,
    string Current,
    string Recommended,
    CheckStatus Status,
    string Why,
    string? WhereToChange = null,
    string? ActionUri = null);

/// <summary>A supported game that AERIX found on this PC.</summary>
public abstract class GameProfile
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    /// <summary>How AERIX handles this game, shown at the top of its tab.</summary>
    public abstract string Approach { get; }
    public abstract bool IsInstalled { get; }
    public abstract bool IsRunning();
    /// <summary>Changes AERIX can make (backed up and reversible through the TweakEngine).</summary>
    public abstract IReadOnlyList<Tweak> Tweaks { get; }
    /// <summary>Reads the game's current settings and compares them with recommendations.</summary>
public abstract IReadOnlyList<GameCheck> Check(GameCheckContext context);

    /// <summary>Process names (without .exe) of the running game, for the live monitor.</summary>
    public abstract IReadOnlyList<string> ProcessNames { get; }

    /// <summary>Full path of the game's executable, used to look up its Windows graphics preference.</summary>
    public virtual string? ExecutablePath() => null;

    /// <summary>Where the game's own frame-rate counter is (AERIX doesn't capture frames itself).</summary>
    public abstract string FpsCounterHint { get; }

    /// <summary>Presets for this game. The first one is selected by default.</summary>
    public virtual IReadOnlyList<GamePreset> GetPresets(GameCheckContext context) => Array.Empty<GamePreset>();

    /// <summary>
    /// Values to set in the game's own menu for a guide preset (settings AERIX can't read). Shown as a guide,
    /// never as findings about this PC.
    /// </summary>
    public virtual IReadOnlyList<GameCheck> GetGuide(string presetId) => Array.Empty<GameCheck>();

    /// <summary>Aim-based games also get the Windows mouse checks.</summary>
    public virtual bool IsShooter => false;

    /// <summary>Preset id of a guide preset that shows current values without recommendations.</summary>
    public const string CustomPresetId = "custom";
}


/// <summary>Hardware facts that change the advice (e.g. Reflex needs an NVIDIA GPU).</summary>
public sealed record GameCheckContext(
    bool HasNvidiaGpu,
    int MaxRefreshHz,
    int CurrentRefreshHz = 0,
    int GpuCount = 1,
    int ScreenWidth = 0,
    int ScreenHeight = 0,
    string? PresetId = null);

/// <summary>One change a preset makes: a game tweak and the option to set.</summary>
public sealed record PresetChange(string TweakId, string OptionId);

/// <summary>
/// A named set of recommendations for a game. When <see cref="Changes"/> is empty the preset is a
/// guide only (the game's settings can't be changed by AERIX) and drives the settings check instead.
/// </summary>
public sealed record GamePreset(string Id, string Name, string Description, IReadOnlyList<PresetChange> Changes)
{
    public bool CanApply => Changes.Count > 0;
}

/// <summary>Detects supported games. Detection only reads registry uninstall entries and file paths.</summary>
public static class GameCatalog
{
    private static IReadOnlyList<GameProfile>? _installed;
    private static readonly List<GameProfile> Extra = new();

    public static IReadOnlyList<GameProfile> Installed =>
        _installed ??= new GameProfile[] { new ValorantProfile(), new RobloxProfile() }
            .Concat(Extra)
            .Where(g => IsInstalledSafe(g))
            .ToList();

    /// <summary>Adds games from the AERIX Pro add-on. Must be called before <see cref="Installed"/> is first read.</summary>
    public static void AddGames(IEnumerable<GameProfile> games)
    {
        Extra.AddRange(games.Where(g => Extra.All(e => e.Id != g.Id)));
        _installed = null;
    }

    private static bool IsInstalledSafe(GameProfile game)
    {
        try { return game.IsInstalled; }
        catch (Exception ex)
        {
            Logging.Log.Warning($"Detecting {game.Name} failed.", ex);
            return false;
        }
    }
}
