using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Aerix.Core.Logging;

namespace Aerix.Core.Maintenance;

/// <summary>The two repair tools Windows ships with.</summary>
public enum RepairTool
{
    /// <summary><c>sfc /scannow</c>: checks protected system files and replaces damaged ones from the local store.</summary>
    SystemFileCheck,
    /// <summary><c>DISM /Online /Cleanup-Image /RestoreHealth</c>: repairs that local store, downloading clean copies from Windows Update.</summary>
    ImageRepair,
}

public enum RepairVerdict
{
    /// <summary>Nothing was wrong.</summary>
    Healthy,
    /// <summary>Problems were found and fixed.</summary>
    Repaired,
    /// <summary>Problems were found that the tool could not fix.</summary>
    NotRepaired,
    /// <summary>The tool could not run or stopped with an error.</summary>
    Failed,
    /// <summary>Finished, but the result text was not recognised (e.g. non-English Windows).</summary>
    Unknown,
}

public sealed record RepairProgress(double? Percent, string Line);

public sealed record RepairOutcome(RepairTool Tool, int ExitCode, RepairVerdict Verdict, string Summary, string? LogPath);

/// <summary>
/// Runs Microsoft's own repair tools and reports their progress.
/// <see href="https://learn.microsoft.com/troubleshoot/windows-server/installing-updates-features-roles/system-file-check-sfc-scan-and-repair-system-files"/>
/// <see href="https://learn.microsoft.com/windows-hardware/manufacture/desktop/repair-a-windows-image"/>
///
/// Both need administrator rights. Neither is stopped part-way: Microsoft advises letting them
/// finish, so AERIX offers no cancel button for them.
/// </summary>
public static class RepairTools
{
    private static readonly Regex PercentPattern = new(@"(\d{1,3}(?:[.,]\d+)?)\s?%", RegexOptions.Compiled);

    public static string CommandLine(RepairTool tool) => tool switch
    {
        RepairTool.SystemFileCheck => "sfc /scannow",
        _ => "DISM /Online /Cleanup-Image /RestoreHealth",
    };

    public static async Task<RepairOutcome> RunAsync(RepairTool tool, IProgress<RepairProgress>? progress, CancellationToken cancellationToken = default)
    {
        var (exe, args) = tool switch
        {
            RepairTool.SystemFileCheck => ("sfc.exe", "/scannow"),
            _ => ("dism.exe", "/Online /Cleanup-Image /RestoreHealth /English"),
        };
        var path = Path.Combine(Environment.SystemDirectory, exe);
        var psi = new ProcessStartInfo(path, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        Log.Info($"Starting {exe} {args}");
        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {exe}.");
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);

        var output = new StringBuilder();
        var stream = process.StandardOutput.BaseStream;
        var buffer = new byte[4096];
        Decoder? decoder = null;
        var line = new StringBuilder();
        var chars = new char[8192];

        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            // sfc writes UTF-16 when its output is redirected; DISM writes in the console code page.
            decoder ??= LooksLikeUtf16(buffer, read)
                ? Encoding.Unicode.GetDecoder()
                : ConsoleEncoding().GetDecoder();
            var count = decoder.GetChars(buffer, 0, read, chars, 0);
            for (var i = 0; i < count; i++)
            {
                var c = chars[i];
                if (c is '\r' or '\n')
                {
                    Flush(line, output, progress);
                    continue;
                }
                if (c != '\0') line.Append(c);
            }
        }
        Flush(line, output, progress);
        await process.WaitForExitAsync(cancellationToken);

        var text = output.ToString();
        var error = await errorTask;
        if (!string.IsNullOrWhiteSpace(error)) text += Environment.NewLine + error;

        var (verdict, summary) = tool == RepairTool.SystemFileCheck
            ? InterpretSfc(text, process.ExitCode)
            : InterpretDism(text, process.ExitCode);

        var logPath = TryWriteLog(tool, text, process.ExitCode);
        Log.Info($"{exe} finished with exit code {process.ExitCode}: {verdict}");
        return new RepairOutcome(tool, process.ExitCode, verdict, summary, logPath);
    }

    private static void Flush(StringBuilder line, StringBuilder output, IProgress<RepairProgress>? progress)
    {
        if (line.Length == 0) return;
        var text = line.ToString().Trim();
        line.Clear();
        if (text.Length == 0) return;

        var percent = ParsePercent(text);
        // Progress lines repeat many times; keep only the last one of each kind in the saved text.
        if (percent == null) output.AppendLine(text);
        progress?.Report(new RepairProgress(percent, text));
    }

    /// <summary>Reads "Verification 45% complete." or "[=====  45.0%  ]" into 45.</summary>
    public static double? ParsePercent(string line)
    {
        var m = PercentPattern.Match(line);
        if (!m.Success) return null;
        var value = m.Groups[1].Value.Replace(',', '.');
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) && p is >= 0 and <= 100 ? p : null;
    }

    /// <summary>
    /// SFC prints one of a few fixed English sentences when it finishes. Its exit code is not
    /// documented, so the text decides; anything else is reported as Unknown with the log kept.
    /// </summary>
    public static (RepairVerdict, string) InterpretSfc(string output, int exitCode)
    {
        var o = Normalise(output);
        if (o.Contains("did not find any integrity violations"))
            return (RepairVerdict.Healthy, "No problems found. Your Windows system files are intact.");
        if (o.Contains("found corrupt files and successfully repaired them"))
            return (RepairVerdict.Repaired, "Damaged system files were found and repaired. Restart your PC to finish.");
        if (o.Contains("found corrupt files but was unable to fix"))
            return (RepairVerdict.NotRepaired, "Some damaged files could not be repaired. Run \"Repair Windows image\", restart, then check system files again.");
        if (o.Contains("system repair pending"))
            return (RepairVerdict.Failed, "Windows has a repair waiting for a restart. Restart your PC, then try again.");
        if (o.Contains("must be an administrator"))
            return (RepairVerdict.Failed, "This needs administrator rights.");
        if (o.Contains("could not perform the requested operation"))
            return (RepairVerdict.Failed, "Windows could not run the check. Restart your PC and try again.");
        return (RepairVerdict.Unknown, $"Finished (code {exitCode}). The result is in the log.");
    }

    /// <summary>DISM documents its exit codes; 0 means the image is healthy or was repaired.</summary>
    public static (RepairVerdict, string) InterpretDism(string output, int exitCode)
    {
        var o = Normalise(output);
        if (exitCode == 0)
        {
            if (o.Contains("corruption was repaired"))
                return (RepairVerdict.Repaired, "The Windows image was repaired. Now run \"Check system files\" to fix any damaged files.");
            return (RepairVerdict.Healthy, "The Windows image is healthy.");
        }

        var code = unchecked((uint)exitCode);
        return code switch
        {
            0x800F081F or 0x800F0906 or 0x800F0907 => (RepairVerdict.NotRepaired,
                "DISM could not download the files it needs. Check your internet connection and that Windows Update is working, then try again."),
            0x800F0954 => (RepairVerdict.NotRepaired, "DISM could not reach Windows Update (a policy may point it to a company server)."),
            0x80070005 or 740 => (RepairVerdict.Failed, "This needs administrator rights."),
            0x800F082F or 0x80070BC2 or 3010 => (RepairVerdict.Failed, "Windows has a restart pending. Restart your PC, then try again."),
            _ => (RepairVerdict.Failed, $"DISM stopped with error 0x{code:X8}. Details are in the log."),
        };
    }

    private static string Normalise(string s) => Regex.Replace(s, @"\s+", " ").ToLowerInvariant();

    private static bool LooksLikeUtf16(byte[] buffer, int count)
    {
        if (count >= 2 && buffer[0] == 0xFF && buffer[1] == 0xFE) return true;
        var zeros = 0;
        for (var i = 1; i < count; i += 2) if (buffer[i] == 0) zeros++;
        return count >= 4 && zeros >= count / 4;
    }

    private static Encoding ConsoleEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
    }

    private static string? TryWriteLog(RepairTool tool, string text, int exitCode)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDirectory);
            var name = tool == RepairTool.SystemFileCheck ? "sfc" : "dism";
            var path = Path.Combine(AppPaths.LogDirectory, $"{name}-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.txt");
            File.WriteAllText(path, $"{CommandLine(tool)}{Environment.NewLine}Exit code: {exitCode}{Environment.NewLine}{Environment.NewLine}{text}");
            return path;
        }
        catch (Exception ex)
        {
            Log.Warning("Could not save the repair log.", ex);
            return null;
        }
    }
}
