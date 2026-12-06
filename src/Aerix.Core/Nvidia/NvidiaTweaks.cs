using System.Globalization;
using Aerix.Core.Tweaks;

namespace Aerix.Core.Nvidia;

/// <summary>One choice for a driver setting. A null value means "remove AERIX's/the profile's own value" (default).</summary>
public sealed record NvChoice(string Id, string Label, uint? Value);

/// <summary>A documented NVIDIA driver setting (ids from NvApiDriverSettings.h in NVIDIA's public NVAPI SDK).</summary>
public sealed record NvSettingDefinition(
    string Key,
    uint SettingId,
    string SdkName,
    string Name,
    string Summary,
    string Description,
    string Effect,
    uint DefaultValue,
    IReadOnlyList<NvChoice> Choices,
    IReadOnlyDictionary<uint, string> ValueNames);

/// <summary>A game whose NVIDIA driver profile AERIX can adjust (only if NVIDIA ships a profile for it).</summary>
public sealed record NvGameTarget(string Key, string Name, string Exe);

public static class NvidiaSettings
{
    public const uint VSyncId = 0x00A879CF;
    public const uint MaxFpsId = 0x10835002;
    public const uint PowerId = 0x1057EB71;
    public const uint TextureQualityId = 0x00CE2691;
    public const uint ShaderCacheId = 0x00198FFF;

    public static readonly NvSettingDefinition Power = new(
        "power", PowerId, "PREFERRED_PSTATE", "Power management mode",
        "How quickly the graphics card lowers its clock speeds.",
        "\"Normal\" lets the card drop to low clock speeds whenever it can, to save power. \"Prefer maximum performance\" keeps " +
        "clock speeds high while a 3D app runs, so the card doesn't have to ramp up again after quiet moments.",
        "Can make frame times steadier in games where the load goes up and down. It does not raise the card's top speed. " +
        "The card uses more power and runs warmer while the setting is active; set per game it only applies while that game runs.",
        5,
        new NvChoice[] { new("default", "Normal (NVIDIA default)", null), new("adaptive", "Adaptive", 0), new("max", "Prefer maximum performance", 1) },
        new Dictionary<uint, string>
        {
            [0] = "Adaptive", [1] = "Prefer maximum performance", [2] = "Driver controlled",
            [3] = "Prefer consistent performance", [4] = "Prefer minimum power", [5] = "Normal",
        });

    public static readonly NvSettingDefinition VSync = new(
        "vsync", VSyncId, "VSYNCMODE", "Vertical sync",
        "Whether frames wait for the monitor's refresh.",
        "Vertical sync makes the graphics card wait for the monitor before showing a new frame, which stops screen tearing. " +
        "\"Let the game decide\" uses each game's own VSync option.",
        "Off gives the lowest input delay but can tear. On removes tearing but adds input delay when the frame rate reaches " +
        "the refresh rate. With G-SYNC, NVIDIA recommends On together with a frame rate cap just below the refresh rate.",
        0x60925292,
        new NvChoice[]
        {
            new("default", "Let the game decide (default)", null), new("off", "Off", 0x08416747),
            new("on", "On", 0x47814940), new("fast", "Fast", 0x18888888),
        },
        new Dictionary<uint, string>
        {
            [0x60925292] = "Let the game decide", [0x08416747] = "Off", [0x47814940] = "On", [0x18888888] = "Fast",
            [0x32610244] = "Half refresh rate", [0x71271021] = "Third refresh rate", [0x13245256] = "Quarter refresh rate",
        });

    public static readonly NvSettingDefinition MaxFps = new(
        "maxfps", MaxFpsId, "FRL_FPS", "Max frame rate",
        "A frame rate limit set in the driver.",
        "Stops the graphics card from rendering more frames per second than this, in every game the setting applies to.",
        "Lowers power use, heat and fan noise when a game would run far above your refresh rate, and can make frame pacing " +
        "steadier. It never raises the frame rate. With G-SYNC or FreeSync, a limit a few FPS below the refresh rate keeps it in range.",
        0,
        new NvChoice[]
        {
            new("default", "Off (default)", null), new("60", "60 FPS", 60), new("120", "120 FPS", 120),
            new("144", "144 FPS", 144), new("165", "165 FPS", 165), new("240", "240 FPS", 240),
        },
        new Dictionary<uint, string> { [0] = "Off" });

    public static readonly NvSettingDefinition TextureQuality = new(
        "texture", TextureQualityId, "QUALITY_ENHANCEMENTS", "Texture filtering quality",
        "Trade-off between texture sharpness and speed.",
        "Controls the driver's texture filtering optimisations. \"Performance\" settings let the driver filter textures with " +
        "slightly less work; \"High quality\" turns those optimisations off.",
        "On modern NVIDIA cards the difference in speed is usually very small and hard to measure. Performance settings can make " +
        "distant textures look a little blurrier or shimmer.",
        0,
        new NvChoice[]
        {
            new("default", "Quality (default)", null), new("highquality", "High quality", 0xFFFFFFF6),
            new("performance", "Performance", 0x0A), new("highperformance", "High performance", 0x14),
        },
        new Dictionary<uint, string> { [0xFFFFFFF6] = "High quality", [0] = "Quality", [0x0A] = "Performance", [0x14] = "High performance" });

    public static readonly NvSettingDefinition ShaderCache = new(
        "shadercache", ShaderCacheId, "PS_SHADERDISKCACHE", "Shader cache",
        "Keeps compiled shaders on disk so games don't rebuild them.",
        "Games compile shaders (small GPU programs) the first time they need them. The shader cache stores the result on disk so " +
        "the next launch can reuse it.",
        "Keep it on. Turning it off makes games compile shaders again every time, which means longer loading and more stutter. " +
        "Only turn it off briefly to troubleshoot; to free space, clear the cache in Optimization › Cleanup instead.",
        1,
        new NvChoice[] { new("default", "On (default)", null), new("off", "Off", 0) },
        new Dictionary<uint, string> { [0] = "Off", [1] = "On" });

    public static readonly IReadOnlyList<NvSettingDefinition> Global = new[] { Power, VSync, MaxFps, TextureQuality, ShaderCache };
    public static readonly IReadOnlyList<NvSettingDefinition> PerGame = new[] { Power, VSync, MaxFps };

    public static readonly IReadOnlyList<NvGameTarget> Games = new[]
    {
        new NvGameTarget("roblox", "Roblox", "RobloxPlayerBeta.exe"),
        new NvGameTarget("valorant", "VALORANT", "VALORANT-Win64-Shipping.exe"),
    };

    public static IReadOnlyList<Tweak> CreateTweaks() =>
        Global.Select(d => (Tweak)new NvidiaSettingTweak(d, null))
            .Concat(Games.SelectMany(g => PerGame.Select(d => (Tweak)new NvidiaSettingTweak(d, g))))
            .ToList();
}

/// <summary>
/// One NVIDIA driver setting in the global profile or in a game's profile, read and written through NVAPI's
/// driver-settings interface (the one NVIDIA Control Panel uses). The previous value is captured exactly,
/// including whether it was the profile's own value, NVIDIA's preset for the game, or inherited.
/// </summary>
public sealed class NvidiaSettingTweak : Tweak
{
    private readonly NvSettingDefinition _def;
    private readonly NvGameTarget? _game;

    public NvidiaSettingTweak(NvSettingDefinition definition, NvGameTarget? game)
    {
        _def = definition;
        _game = game;
    }

    public NvSettingDefinition Definition => _def;
    public NvGameTarget? Game => _game;

    public override string Id => _game == null ? $"nvidia.global.{_def.Key}" : $"nvidia.{_game.Key}.{_def.Key}";
    public override string Name => _def.Name;
    public override string Summary => _def.Summary;
    public override string Category => "NVIDIA";
    public override string Group => _game?.Name ?? "Global";
    public override string Description => _def.Description;
    public override string Effect => _def.Effect;
    public override RiskLevel Risk => RiskLevel.Low;
    public override string RiskReason => "Stored in the NVIDIA driver's own settings, exactly like a change in NVIDIA Control Panel. Fully reversible.";
    public override string Mechanism => $"NVAPI driver settings · {_def.SdkName} (0x{_def.SettingId:X8})";
    public override string DocumentationUrl => "https://github.com/NVIDIA/nvapi";
    // NVAPI lets a standard user save driver settings (verified on a GeForce driver), so no admin prompt.
    public override bool RequiresAdmin => false;
    public override string Scope => _game == null ? "Every game and 3D app (global profile)" : $"Only {_game.Name} (its NVIDIA profile)";
    public override string? ApplyNote => "Takes effect the next time a game starts.";

    public override IReadOnlyList<TweakOption> GetOptions() =>
        _def.Choices.Select(c => new TweakOption(c.Id, c.Id == "default" && _game != null ? "Default for this game" : c.Label)).ToList();

    public override bool IsAvailable(out string reason)
    {
        if (!NvApi.IsAvailable)
        {
            reason = "Needs an NVIDIA graphics card with its driver installed.";
            return false;
        }
        if (_game != null && !NvApi.HasProfile(_game.Exe))
        {
            reason = $"The NVIDIA driver has no profile for {_game.Name}.";
            return false;
        }
        reason = "";
        return true;
    }

    /// <summary>"Profile:0x…", "Predefined:0x…", "Inherited:0x…" or "DriverDefault:0".</summary>
    public override string CaptureState()
    {
        var v = Read();
        return $"{v.Source}:0x{v.Value:X8}";
    }

    public static (NvSettingSource Source, uint Value) ParseState(string raw)
    {
        var parts = raw.Split(':');
        if (parts.Length != 2 || !Enum.TryParse<NvSettingSource>(parts[0], out var source))
            throw new TweakException($"Unrecognised NVIDIA setting state '{raw}'.");
        var hex = parts[1].StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? parts[1][2..] : parts[1];
        return (source, uint.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    public override string? MatchOption(string rawState)
    {
        var (source, value) = ParseState(rawState);
        if (source != NvSettingSource.Profile) return "default";
        return _def.Choices.FirstOrDefault(c => c.Value == value)?.Id
               ?? (value == _def.DefaultValue && _game == null ? "default" : null);
    }

    public override string DescribeState(string rawState)
    {
        var (source, value) = ParseState(rawState);
        var effective = source == NvSettingSource.DriverDefault ? _def.DefaultValue : value;
        var name = NameOf(effective);
        return source switch
        {
            NvSettingSource.Profile => name,
            NvSettingSource.Predefined => $"{name} (NVIDIA's preset for {_game?.Name ?? "this profile"})",
            NvSettingSource.Inherited when _game != null => $"{name} (from global settings)",
            _ => $"{name} (default)",
        };
    }

    public string NameOf(uint value) =>
        _def.ValueNames.TryGetValue(value, out var n) ? n
        : _def.SettingId == NvidiaSettings.MaxFpsId ? $"{value} FPS"
        : $"Custom (0x{value:X})";

    public override void ApplyOption(string optionId)
    {
        var choice = _def.Choices.FirstOrDefault(c => c.Id == optionId)
                     ?? throw new TweakException($"Unknown option '{optionId}'.");
        Run(() =>
        {
            if (choice.Value is { } v) NvApi.Write(_game?.Exe, _def.SettingId, v);
            else NvApi.Reset(_game?.Exe, _def.SettingId);
        });
    }

    public override void RestoreState(string rawState)
    {
        var (source, value) = ParseState(rawState);
        Run(() =>
        {
            if (source == NvSettingSource.Profile) NvApi.Write(_game?.Exe, _def.SettingId, value);
            else NvApi.Reset(_game?.Exe, _def.SettingId); // back to NVIDIA's preset / inherited / driver default
        });
    }

    private NvSettingValue Read()
    {
        try
        {
            return NvApi.Read(_game?.Exe, _def.SettingId)
                   ?? throw new TweakException($"The NVIDIA driver has no profile for {_game?.Name}.");
        }
        catch (NvApiException ex)
        {
            throw new TweakException(ex.Message, ex);
        }
    }

    private static void Run(Action action)
    {
        try { action(); }
        catch (NvApiException ex) { throw new TweakException(ex.Message, ex); }
    }
}
