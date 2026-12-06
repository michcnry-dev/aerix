using System.Diagnostics;
using Aerix.Core.Tweaks;
using Microsoft.Win32;

namespace Aerix.Core.Games;

/// <summary>
/// VALORANT. Riot stores video settings with your account and syncs them from its servers, and
/// the game is protected by Vanguard, so AERIX never edits VALORANT files. It reads the local
/// copy of your settings and tells you exactly what to change in the game's own menu.
/// Presets only change what the check recommends; they are a guide, not something AERIX applies.
/// </summary>
public sealed class ValorantProfile : GameProfile
{
    public const string Competitive = "competitive";
    public const string Balanced = "balanced";
    public const string Custom = CustomPresetId;

    private readonly string? _installDir;

    public ValorantProfile()
    {
        _installDir = FindInstallDir();
    }

    public override string Id => "valorant";
    public override string Name => "VALORANT";
    public override string Approach =>
        "VALORANT saves video settings to your Riot account, and its anti-cheat protects the game files, so AERIX only " +
        "reads your settings and shows what to change in VALORANT → Settings → Video. Nothing in the game is modified.";
    public override bool IsInstalled => _installDir != null;
    public override bool IsRunning() => Process.GetProcessesByName("VALORANT-Win64-Shipping").Length > 0;
    public override IReadOnlyList<Tweak> Tweaks => Array.Empty<Tweak>();
    public override IReadOnlyList<string> ProcessNames { get; } = new[] { "VALORANT-Win64-Shipping" };

    public override bool IsShooter => true;

    public override IReadOnlyList<GameCheck> GetGuide(string presetId) => Guide(presetId);

    public override string FpsCounterHint =>
        "VALORANT → Settings → Video → Stats: set Client FPS, Network RTT and Packet Loss to Text to see them while you play.";

    public override string? ExecutablePath()
    {
        if (_installDir == null) return null;
        var exe = Path.Combine(_installDir, "ShooterGame", "Binaries", "Win64", "VALORANT-Win64-Shipping.exe");
        return File.Exists(exe) ? exe : null;
    }

    public override IReadOnlyList<GamePreset> GetPresets(GameCheckContext context) => new[]
    {
        new GamePreset(Competitive, "Competitive",
            "Lowest latency and the clearest picture of enemies: low quality, effects off, VSync off, Reflex on.",
            Array.Empty<PresetChange>()),
        new GamePreset(Balanced, "Balanced",
            "Better-looking maps with FPS still well above your refresh rate on most PCs: medium quality, a little anti-aliasing.",
            Array.Empty<PresetChange>()),
        new GamePreset(Custom, "Custom",
            "Your own choices. AERIX shows what you have set without judging it.",
            Array.Empty<PresetChange>()),
    };

    private static string ConfigRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VALORANT", "Saved", "Config");

    private static string? FindInstallDir()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Riot Game valorant.live");
            if (key?.GetValue("InstallLocation") is string dir && Directory.Exists(dir)) return dir;
        }
        catch
        {
            // fall through to the default path
        }
        const string defaultDir = @"C:\Riot Games\VALORANT\live";
        if (Directory.Exists(defaultDir)) return defaultDir;
        return Directory.Exists(ConfigRoot) ? ConfigRoot : null;
    }

    public override IReadOnlyList<GameCheck> Check(GameCheckContext context)
    {
        var preset = context.PresetId ?? Competitive;

        // Each Riot account has its own folder; the most recently written one is the account played last.
        var account = Directory.Exists(ConfigRoot)
            ? new DirectoryInfo(ConfigRoot).GetDirectories()
                .Select(d => new FileInfo(Path.Combine(d.FullName, "Windows", "RiotUserSettings.ini")))
                .Where(f => f.Exists)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault()
            : null;

        if (account == null)
            return new[]
            {
                new GameCheck("Settings not found", "—", "Play one match", CheckStatus.Unknown,
                    "VALORANT writes its settings file after you change a setting or finish a match.")
            };

        var riot = ReadIni(account.FullName);
        var client = ReadIni(Path.Combine(account.Directory!.Parent!.FullName, "WindowsClient", "GameUserSettings.ini"));
        return Evaluate(riot, client, context, preset);
    }

    /// <summary>Builds the check from the two settings files (separate so it can be tested with sample data).</summary>
    public static IReadOnlyList<GameCheck> Evaluate(
        IReadOnlyDictionary<string, string> riot, IReadOnlyDictionary<string, string> client, GameCheckContext context, string preset)
    {
        const string video = "VALORANT → Settings → Video";
        var custom = preset == Custom;
        var competitive = preset == Competitive;
        var checks = new List<GameCheck>();

        GameCheck Judge(string title, string current, string target, bool matches, string why, string where, bool known = true) =>
            new(title, current, custom ? "Your choice" : target,
                !known ? CheckStatus.Unknown : custom || matches ? CheckStatus.Good : CheckStatus.Suggestion,
                why, where);

        // ---- Display
        var mode = client.GetValueOrDefault("PreferredFullscreenMode");
        checks.Add(Judge("Display mode",
            mode switch { "0" => "Fullscreen", "1" => "Windowed fullscreen", "2" => "Windowed", _ => "Not set" },
            "Fullscreen", mode == "0",
            "Fullscreen gives the game direct control of the display, which usually has the lowest latency.",
            $"{video} → General", known: mode != null));

        if (int.TryParse(client.GetValueOrDefault("ResolutionSizeX"), out var w) && int.TryParse(client.GetValueOrDefault("ResolutionSizeY"), out var h))
        {
            var native = context.ScreenWidth > 0 && w == context.ScreenWidth && h == context.ScreenHeight;
            checks.Add(new GameCheck("Resolution", $"{w}×{h}",
                context.ScreenWidth > 0 ? $"{context.ScreenWidth}×{context.ScreenHeight} (your monitor)" : "Your monitor's resolution",
                CheckStatus.Good,
                native
                    ? "Matches your monitor, so the picture is sharpest."
                    : "Differs from your monitor. A lower resolution raises FPS but looks softer; some players choose it on purpose.",
                $"{video} → General"));
        }

        var vsync = client.GetValueOrDefault("bUseVSync");
        checks.Add(Judge("VSync",
            vsync == null ? "Not set" : IsTrue(vsync) ? "On" : "Off",
            "Off", vsync != null && !IsTrue(vsync),
            "VSync waits for the monitor before showing each frame, which adds noticeable input lag.",
            $"{video} → Graphics Quality", known: vsync != null));

        // ---- Frame rate
        if (context.HasNvidiaGpu)
        {
            var reflex = riot.GetValueOrDefault("EAresIntSettingName::NvidiaReflexLowLatencySetting", "0");
            checks.Add(Judge("NVIDIA Reflex Low Latency",
                reflex switch { "2" => "On + Boost", "1" => "On", _ => "Off" },
                competitive ? "On + Boost" : "On", competitive ? reflex == "2" : reflex is "1" or "2",
                "Reflex keeps the GPU's frame queue short, which is the biggest single cut in input lag VALORANT offers. " +
                "Boost also keeps GPU clocks up when the CPU is the bottleneck, using a little more power.",
                $"{video} → Graphics Quality"));
        }

        // ---- Quality (Riot saves 0 = Low, 1 = Medium, 2 = High and leaves out values never changed)
        var qualityTarget = competitive ? "0" : "1";
        checks.Add(Quality(riot, "MaterialQuality", "Material quality", qualityTarget, custom,
            "Has the largest effect on frame rate of VALORANT's quality settings.", video));
        checks.Add(Quality(riot, "TextureQuality", "Texture quality", qualityTarget, custom,
            "Lower textures use less video memory. On GPUs with 6 GB or more it changes FPS little; it helps most on 2–4 GB cards.", video));
        checks.Add(Quality(riot, "DetailQuality", "Detail quality", qualityTarget, custom,
            "Removes extra props and geometry, which also makes maps less cluttered.", video));
        checks.Add(Quality(riot, "UIQuality", "UI quality", qualityTarget, custom,
            "Affects menus and the HUD only; a small FPS gain on lower-end PCs.", video));

        return checks;
    }

    /// <summary>
    /// Settings VALORANT doesn't store in a way AERIX can read reliably. Shown as a guide with the
    /// preset's value, never as a finding about your PC.
    /// </summary>
    public static IReadOnlyList<GameCheck> Guide(string preset)
    {
        if (preset == Custom) return Array.Empty<GameCheck>();
        var c = preset == Competitive;
        const string gq = "VALORANT → Settings → Video → Graphics Quality";
        const string general = "VALORANT → Settings → Video → General";
        GameCheck G(string title, string value, string why, string where) => new(title, "Set in game", value, CheckStatus.Guide, why, where);

        return new[]
        {
            G("Multithreaded rendering", "On", "Uses more CPU cores to prepare frames. Leave it on unless the game is unstable.", gq),
            G("Anti-aliasing", c ? "MSAA 2x" : "MSAA 4x", "Smooths jagged edges. 2x is a light cost; 4x looks better and costs more.", gq),
            G("Anisotropic filtering", c ? "2x" : "4x", "Keeps floor textures sharp at an angle. Cheap on modern GPUs.", gq),
            G("Improve clarity", "Off", "Extra sharpening and contrast that costs a little FPS.", gq),
            G("Experimental sharpening", "Off", "Sharpening filter; a matter of taste, small FPS cost.", gq),
            G("Bloom", c ? "Off" : "On", "Glow around bright lights. Off keeps the picture clean.", gq),
            G("Distortion", "Off", "Heat-haze effects from abilities that can hide enemies.", gq),
            G("Cast shadows", c ? "Off" : "On", "Shadows from characters. Off is faster and is what most competitive players use.", gq),
            G("Limit FPS in menu", "On, 60–120", "Saves power and heat while you're not in a match.", general),
            G("Limit FPS in background", "On, 30", "Saves power when you alt-tab away.", general),
            G("Limit FPS always", c ? "Off, or 2–3× your refresh rate" : "Off, or slightly above your refresh rate",
                "A cap smooths frame times if your FPS swings a lot. With Reflex on, a cap isn't needed for latency.", general),
            G("Raw input buffer", "On for 1000 Hz+ mice", "Reads mouse input more efficiently. Most useful with high polling-rate mice.",
                "VALORANT → Settings → General → Mouse"),
        };
    }

    private static bool IsTrue(string value) => value.Equals("True", StringComparison.OrdinalIgnoreCase);

    private static GameCheck Quality(IReadOnlyDictionary<string, string> riot, string key, string title, string target, bool custom, string why, string where)
    {
        var value = riot.GetValueOrDefault("EAresIntSettingName::" + key);
        string Label(string? v) => v switch { "0" => "Low", "1" => "Medium", "2" or "3" => "High", null => "Game default", _ => v };
        var status = value == null ? CheckStatus.Unknown
            : custom ? CheckStatus.Good
            : int.TryParse(value, out var v) && v <= int.Parse(target) ? CheckStatus.Good
            : CheckStatus.Suggestion;
        return new GameCheck(title, Label(value), custom ? "Your choice" : Label(target), status, why, $"{where} → Graphics Quality");
    }

    public static Dictionary<string, string> ReadIni(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return map;
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                var i = line.IndexOf('=');
                if (i > 0 && line.Length < 300) map[line[..i].Trim()] = line[(i + 1)..].Trim();
            }
        }
        catch (IOException)
        {
            // File in use by the game; report what we have.
        }
        return map;
    }
}
