using System.Diagnostics;
using System.Globalization;
using System.Text;
using Aerix.Core.Logging;

namespace Aerix.Core.Common;

/// <summary>Result of running a console tool.</summary>
public sealed record ProcessResult(int ExitCode, string Output, string Error)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>
/// Runs built-in Windows console tools (powercfg, ipconfig) from System32 with a timeout
/// and captures their output. Only executables in the System32 folder can be run.
/// </summary>
public static class ProcessRunner
{
    static ProcessRunner() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>
    /// Runs one fixed command in the built-in Windows PowerShell (System32), e.g. the documented
    /// DeliveryOptimization cmdlets. Commands are constants in AERIX, never user input.
    /// </summary>
    public static ProcessResult RunPowerShell(string command, int timeoutMs = 30000) =>
        Run(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{command.Replace("\"", "\\\"")}\"", timeoutMs);

    public static ProcessResult RunSystemTool(string exeName, string arguments, int timeoutMs = 15000)
    {
        if (exeName.Contains('\\') || exeName.Contains('/'))
            throw new ArgumentException("Pass only the executable name; it is resolved inside System32.", nameof(exeName));
        return Run(Path.Combine(Environment.SystemDirectory, exeName), arguments, timeoutMs);
    }

    private static ProcessResult Run(string path, string arguments, int timeoutMs)
    {
        var exeName = Path.GetFileName(path);
        // Console tools write using the OEM code page.
        var encoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);

        var psi = new ProcessStartInfo(path, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding
        };

        Log.Debug($"Running {exeName} {arguments}");
        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {exeName}.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(timeoutMs))
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw new TimeoutException($"{exeName} did not finish within {timeoutMs / 1000} seconds.");
        }

        var result = new ProcessResult(process.ExitCode, stdout.Result.Trim(), stderr.Result.Trim());
        if (!result.Succeeded)
            Log.Warning($"{exeName} {arguments} exited with {result.ExitCode}: {result.Error}{result.Output}");
        return result;
    }
}
