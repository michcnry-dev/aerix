using Aerix.Core.Nvidia;
using Xunit;
using Xunit.Abstractions;

namespace Aerix.Tests;

public sealed class NvidiaTests
{
    private readonly ITestOutputHelper _out;
    public NvidiaTests(ITestOutputHelper output) => _out = output;

    /// <summary>Read-only: reads a few driver settings from the global profile and two game profiles.</summary>
    [Fact]
    public void Driver_settings_can_be_read()
    {
        if (!NvApi.IsAvailable)
        {
            _out.WriteLine("No NVIDIA driver on this PC; skipped.");
            return;
        }

        foreach (var (name, id) in new[] { ("VSync", 0x00A879CFu), ("Max FPS", 0x10835002u), ("Power", 0x1057EB71u),
                     ("Texture quality", 0x00CE2691u), ("Shader cache", 0x00198FFFu) })
        {
            var v = NvApi.Read(null, id);
            _out.WriteLine($"Global {name}: 0x{v!.Value:x8} ({v.Source})");
        }
        _out.WriteLine($"Struct size: {NvApi.DetectedSettingSize}");
        Assert.NotNull(NvApi.DetectedSettingSize);

        foreach (var exe in new[] { "RobloxPlayerBeta.exe", "VALORANT-Win64-Shipping.exe", "aerix-no-such-game.exe" })
        {
            var v = NvApi.Read(exe, 0x10835002u);
            _out.WriteLine($"{exe}: {(v == null ? "no profile" : $"max fps 0x{v.Value:x} ({v.Source})")}");
        }
        Assert.Null(NvApi.Read("aerix-no-such-game.exe", 0x10835002u));
    }

    [Fact]
    public void Captured_states_match_the_right_option()
    {
        var global = new NvidiaSettingTweak(NvidiaSettings.VSync, null);
        Assert.Equal("off", global.MatchOption("Profile:0x08416747"));
        Assert.Equal("default", global.MatchOption("DriverDefault:0x00000000"));
        Assert.Equal("default", global.MatchOption("Profile:0x60925292")); // explicit "let the game decide"
        Assert.Equal("Let the game decide (default)", global.DescribeState("DriverDefault:0x00000000"));

        var game = new NvidiaSettingTweak(NvidiaSettings.MaxFps, NvidiaSettings.Games[0]);
        Assert.Equal("default", game.MatchOption("Inherited:0x00000000"));
        Assert.Equal("144", game.MatchOption("Profile:0x00000090"));
        Assert.Null(game.MatchOption("Profile:0x0000009D"));             // 157 FPS set elsewhere: custom
        Assert.Equal("157 FPS", game.DescribeState("Profile:0x0000009D"));
        Assert.Equal("Off (from global settings)", game.DescribeState("Inherited:0x00000000"));
        Assert.Equal("nvidia.roblox.maxfps", game.Id);
    }

    [Fact]
    public void States_round_trip()
    {
        var (source, value) = NvidiaSettingTweak.ParseState("Predefined:0x00000001");
        Assert.Equal(NvSettingSource.Predefined, source);
        Assert.Equal(1u, value);
        Assert.Throws<Aerix.Core.Tweaks.TweakException>(() => NvidiaSettingTweak.ParseState("garbage"));
    }

    [Fact]
    public void No_nvidia_setting_is_pushed_by_the_optimizer() =>
        Assert.All(NvidiaSettings.CreateTweaks(), t => Assert.Null(t.RecommendedOptionId));

    /// <summary>
    /// Opt-in (set AERIX_NVIDIA_WRITE_TEST=1): applies every option of every NVIDIA setting, reads it back from the
    /// driver, then restores the exact original state. Changes real driver settings for a few seconds.
    /// </summary>
    [Fact]
    public void Every_option_applies_and_restores()
    {
        if (Environment.GetEnvironmentVariable("AERIX_NVIDIA_WRITE_TEST") != "1" || !NvApi.IsAvailable)
        {
            _out.WriteLine("Skipped (opt-in).");
            return;
        }

        var failures = new List<string>();
        foreach (var tweak in NvidiaSettings.CreateTweaks().Cast<NvidiaSettingTweak>())
        {
            if (!tweak.IsAvailable(out var why))
            {
                _out.WriteLine($"{tweak.Id}: not available ({why})");
                continue;
            }
            var original = tweak.CaptureState();
            try
            {
                foreach (var option in tweak.GetOptions())
                {
                    tweak.ApplyOption(option.Id);
                    var state = tweak.CaptureState();
                    var matched = tweak.MatchOption(state);
                    var ok = matched == option.Id;
                    _out.WriteLine($"{tweak.Id} → {option.Id}: read back {state} = {matched ?? "custom"} {(ok ? "OK" : "MISMATCH")}");
                    if (!ok) failures.Add($"{tweak.Id} {option.Id}: got {state}");
                }
            }
            catch (Exception ex)
            {
                failures.Add($"{tweak.Id}: {ex.Message}");
            }
            finally
            {
                tweak.RestoreState(original);
                var after = tweak.CaptureState();
                var same = tweak.MatchOption(after) == tweak.MatchOption(original) && tweak.DescribeState(after) == tweak.DescribeState(original);
                _out.WriteLine($"{tweak.Id}: restored {original} → {after} {(same ? "OK" : "DIFFERENT")}");
                if (!same) failures.Add($"{tweak.Id}: restore gave {after}, expected {original}");
            }
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void Nvml_reports_live_readings()
    {
        using var monitor = NvidiaMonitor.TryOpen();
        if (monitor == null)
        {
            _out.WriteLine("NVML not available; skipped.");
            return;
        }
        var r = monitor.Read();
        _out.WriteLine(r.ToString());
        Assert.False(string.IsNullOrEmpty(r.Name));
    }
}
