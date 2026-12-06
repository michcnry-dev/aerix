using System.Diagnostics;
using System.Xml.Linq;
using Aerix.Core.Tweaks;

namespace Aerix.Core.Games;

/// <summary>
/// Roblox. Changes are made only in Roblox's own user settings file
/// (%LOCALAPPDATA%\Roblox\GlobalBasicSettings_N.xml), the file the in-game Settings menu writes, and
/// only to values that menu offers. Nothing in the Roblox installation is touched, and no
/// "FFlag" files are created. Roblox rewrites this file when it exits, so it must be closed first.
/// </summary>
public sealed class RobloxProfile : GameProfile
{
    private readonly IReadOnlyList<Tweak> _tweaks;

    public RobloxProfile()
    {
        _tweaks = IsInstalled
            ? new Tweak[] { new RobloxGraphicsQualityTweak(), new RobloxFullscreenTweak() }
            : Array.Empty<Tweak>();
    }

    public override IReadOnlyList<string> ProcessNames { get; } = new[] { "RobloxPlayerBeta" };

    public override string FpsCounterHint =>
        "In a Roblox game press Shift+F5 for its frame-rate and frame-time counter (Shift+F3 shows network stats).";

    /// <summary>The running player, or the newest installed version (Roblox installs each update in a new folder).</summary>
    public override string? ExecutablePath()
    {
        try
        {
            var running = Process.GetProcessesByName("RobloxPlayerBeta").FirstOrDefault();
            if (running != null)
                using (running)
                    return running.MainModule?.FileName;
        }
        catch
        {
            // Access to another process can fail; fall back to the install folder.
        }
        var versions = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "Versions");
        if (!Directory.Exists(versions)) return null;
        return new DirectoryInfo(versions).GetDirectories()
            .Select(d => new FileInfo(System.IO.Path.Combine(d.FullName, "RobloxPlayerBeta.exe")))
            .Where(f => f.Exists)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault()?.FullName;
    }

    /// <summary>
    /// Presets only use values Roblox's own Settings menu offers (graphics quality and fullscreen).
    /// The frame-rate cap is advice only: Roblox may ignore an edited cap, so AERIX doesn't write it.
    /// </summary>
    public override IReadOnlyList<GamePreset> GetPresets(GameCheckContext context)
    {
        var cap = BestCapFor(context.MaxRefreshHz);
        var capText = $" In Roblox's Settings, set Maximum Frame Rate to {cap} to match your monitor.";
        return new[]
        {
            new GamePreset("performance", "Performance",
                "Graphics quality 1 and fullscreen. Highest and steadiest FPS; games look simpler." + capText,
                new[] { new PresetChange("roblox.graphics-quality", "1"), new PresetChange("roblox.fullscreen", "true") }),
            new GamePreset("balanced", "Balanced",
                "Graphics quality 5 and fullscreen. A good middle for most PCs." + capText,
                new[] { new PresetChange("roblox.graphics-quality", "5"), new PresetChange("roblox.fullscreen", "true") }),
            new GamePreset("quality", "Quality",
                "Graphics quality 10 and fullscreen. Best looks; needs a strong graphics card in detailed games." + capText,
                new[] { new PresetChange("roblox.graphics-quality", "10"), new PresetChange("roblox.fullscreen", "true") }),
        };
    }

    /// <summary>The highest Maximum Frame Rate choice (60, 120, 144, 240) that doesn't exceed the monitor's refresh rate.</summary>
    public static int BestCapFor(int refreshHz)
    {
        foreach (var fps in new[] { 240, 144, 120 })
            if (refreshHz >= fps - 1) return fps;
        return 60;
    }

    public override string Id => "roblox";
    public override string Name => "Roblox";
    public override string Approach =>
        "AERIX changes Roblox only through its own settings file — the same values as Roblox's in-game Settings menu. " +
        "Game files are never modified. Close Roblox before making changes, because it saves its settings when it exits.";
    public override bool IsInstalled => RobloxSettingsFile.Path != null;
    public override bool IsRunning() => RobloxSettingsFile.IsRobloxRunning();
    public override IReadOnlyList<Tweak> Tweaks => _tweaks;

    public override IReadOnlyList<GameCheck> Check(GameCheckContext context)
    {
        var checks = new List<GameCheck>();
        var cap = RobloxSettingsFile.Read("int", "FramerateCap");
        if (cap != null && int.TryParse(cap, out var fps))
        {
            // Roblox's menu offers 60, 120, 144 and 240 (Default = 60, saved as -1). Higher saved values
            // come from other tools; Roblox still stops at 240.
            var best = BestCapFor(context.MaxRefreshHz);
            var current = fps <= 0 ? 60 : fps;
            var monitor = context.MaxRefreshHz > 0 ? $" (your monitor is {context.MaxRefreshHz} Hz)" : "";
            string why;
            CheckStatus status;
            if (current < best)
            {
                status = CheckStatus.Suggestion;
                why = "Your monitor can show more frames than this cap allows. Raising it makes games smoother if your PC keeps up.";
            }
            else if (current > 240)
            {
                status = CheckStatus.Good;
                why = "This value is above Roblox's highest menu choice, probably set by another tool. Roblox stops at 240 FPS anyway. " +
                      $"Choosing {best} in the menu keeps the graphics card cooler with no visible difference on your monitor.";
            }
            else
            {
                status = CheckStatus.Good;
                why = current > best
                    ? "Higher than your monitor shows. That's fine; a lower cap would only save power and heat."
                    : "The cap matches what your monitor can show.";
            }
            checks.Add(new GameCheck("Maximum frame rate", fps <= 0 ? "Default (60 FPS)" : $"{fps} FPS",
                $"{best} FPS{monitor}", status, why, "Roblox → Settings → Maximum Frame Rate"));
        }

        var quality = RobloxSettingsFile.Read("token", "SavedQualityLevel");
        checks.Add(new GameCheck("Graphics quality",
            quality is null or "0" ? "Automatic" : $"Level {quality}",
            "A fixed level (see Optimize)",
            quality is null or "0" ? CheckStatus.Suggestion : CheckStatus.Good,
            "Automatic lowers and raises quality as FPS changes, which causes visible jumps. A fixed level gives steadier frame times."));
        return checks;
    }
}

/// <summary>Reads and writes single values in Roblox's GlobalBasicSettings file.</summary>
internal static class RobloxSettingsFile
{
    public static string? Path
    {
        get
        {
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox");
            if (!Directory.Exists(dir)) return null;
            // GlobalBasicSettings_13.xml today; pick the highest version, never the Studio file.
            return Directory.GetFiles(dir, "GlobalBasicSettings_*.xml")
                .Where(f => !f.Contains("Studio", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => int.TryParse(System.IO.Path.GetFileNameWithoutExtension(f).Split('_').Last(), out var n) ? n : 0)
                .FirstOrDefault();
        }
    }

    public static bool IsRobloxRunning() => Process.GetProcessesByName("RobloxPlayerBeta").Length > 0;

    public static string? Read(string type, string name)
    {
        var path = Path;
        if (path == null) return null;
        try
        {
            return Find(XDocument.Load(path), type, name)?.Value;
        }
        catch (Exception ex) when (ex is IOException or System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>Changes one existing value. Never adds new keys, so only values Roblox itself saved are touched.</summary>
    public static void Write(string type, string name, string value)
    {
        if (IsRobloxRunning())
            throw new TweakException("Close Roblox first. It saves its settings when it exits and would overwrite this change.");
        var path = Path ?? throw new TweakException("Roblox settings file not found.");
        var doc = XDocument.Load(path, LoadOptions.PreserveWhitespace);
        var element = Find(doc, type, name)
                      ?? throw new TweakException($"Roblox has not saved '{name}' yet. Open Roblox Settings once, then try again.");
        element.Value = value;

        var temp = path + ".aerix.tmp";
        doc.Save(temp, SaveOptions.DisableFormatting);
        File.Move(temp, path, overwrite: true);
    }

    private static XElement? Find(XDocument doc, string type, string name) =>
        doc.Descendants(type).FirstOrDefault(e => (string?)e.Attribute("name") == name);
}

/// <summary>Roblox → Settings → Graphics Quality (Automatic or a fixed level 1–10).</summary>
public sealed class RobloxGraphicsQualityTweak : Tweak
{
    public override string Id => "roblox.graphics-quality";
    public override string Name => "Graphics quality";
    public override string Summary => "Lower levels reduce texture detail, shadows and view distance for higher FPS.";
    public override string Category => "Game:roblox";
    public override string Group => "Roblox";
    public override string Description =>
        "Sets Roblox's Graphics Quality slider. Automatic lets Roblox change quality while you play; a fixed level keeps it steady. " +
        "Level 1–3 lowers textures, shadows, lighting and draw distance the most.";
    public override string Effect =>
        "Lower levels raise FPS on most PCs, especially in detailed games. How much depends on the game and your hardware.";
    public override RiskLevel Risk => RiskLevel.Low;
    public override string RiskReason => "Same value as the in-game slider. Reversible here or in Roblox.";
    public override string Mechanism => "Roblox user settings file · GlobalBasicSettings · SavedQualityLevel";
    public override string DocumentationUrl => "https://en.help.roblox.com/hc/en-us/search?query=graphics+quality";
    public override string? ApplyNote => "Takes effect the next time Roblox starts.";

    private static readonly TweakOption[] Options =
    {
        new("0", "Automatic"), new("1", "1 · Fastest"), new("3", "3"), new("5", "5"), new("7", "7"), new("10", "10 · Best"),
    };
    public override IReadOnlyList<TweakOption> GetOptions() => Options;

    public override bool IsAvailable(out string reason)
    {
        if (RobloxSettingsFile.IsRobloxRunning()) { reason = "Close Roblox to change this."; return false; }
        reason = "";
        return true;
    }

    public override string CaptureState() =>
        RobloxSettingsFile.Read("token", "SavedQualityLevel") ?? throw new TweakException("Graphics quality not found in the Roblox settings file.");

    public override string? MatchOption(string rawState) => Options.Any(o => o.Id == rawState) ? rawState : null;
    public override string DescribeState(string rawState) => rawState == "0" ? "Automatic" : $"Level {rawState}";
    public override void ApplyOption(string optionId) => RobloxSettingsFile.Write("token", "SavedQualityLevel", optionId);
    public override void RestoreState(string rawState) => RobloxSettingsFile.Write("token", "SavedQualityLevel", rawState);
}

/// <summary>Roblox → Settings → Fullscreen. Only shown when Roblox is set to windowed.</summary>
public sealed class RobloxFullscreenTweak : Tweak
{
    public override string Id => "roblox.fullscreen";
    public override string Name => "Play Roblox in fullscreen";
    public override string Summary => "Fullscreen skips some desktop composition work compared with a window.";
    public override string Category => "Game:roblox";
    public override string Group => "Roblox";
    public override bool IsRecommended => true;
    public override string? RecommendedOptionId => "true";
    public override string Description => "Starts Roblox in fullscreen, the same as pressing F11 or the Fullscreen option in Roblox Settings.";
    public override string Effect =>
        "Fullscreen lets Windows present frames more directly, which can lower latency slightly and stops other windows drawing on top.";
    public override RiskLevel Risk => RiskLevel.Low;
    public override string RiskReason => "Same as the in-game option; press F11 to switch back at any time.";
    public override string Mechanism => "Roblox user settings file · GlobalBasicSettings · Fullscreen";
    public override string DocumentationUrl => "https://en.help.roblox.com/hc/en-us/search?query=graphics+quality";
    public override string? ApplyNote => "Takes effect the next time Roblox starts.";

    private static readonly TweakOption[] Options = { new("false", "Windowed"), new("true", "Fullscreen") };
    public override IReadOnlyList<TweakOption> GetOptions() => Options;

    public override bool IsApplicable() => RobloxSettingsFile.Read("bool", "Fullscreen") == "false";

    public override bool IsAvailable(out string reason)
    {
        if (RobloxSettingsFile.IsRobloxRunning()) { reason = "Close Roblox to change this."; return false; }
        reason = "";
        return true;
    }

    public override string CaptureState() =>
        RobloxSettingsFile.Read("bool", "Fullscreen") ?? throw new TweakException("Fullscreen not found in the Roblox settings file.");

    public override string? MatchOption(string rawState) => rawState is "true" or "false" ? rawState : null;
    public override void ApplyOption(string optionId) => RobloxSettingsFile.Write("bool", "Fullscreen", optionId);
    public override void RestoreState(string rawState) => RobloxSettingsFile.Write("bool", "Fullscreen", rawState);
}

