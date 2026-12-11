// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Text;

namespace ParrotTweak.Optimization;

public sealed record CommandOutput(int ExitCode, string StdOut, string StdErr)
{
    public bool IsSuccess => ExitCode == 0;
    public string Combined => string.IsNullOrWhiteSpace(StdErr) ? StdOut.Trim() : $"{StdOut}\n{StdErr}".Trim();
}

public static class ProcessRunner
{
    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    static ProcessRunner()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static CommandOutput Run(string fileName, string arguments, int timeoutMs = 60_000)
    {
        try
        {
            Encoding enc = fileName.StartsWith("powershell", StringComparison.OrdinalIgnoreCase)
                ? Encoding.UTF8
                : Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);

            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = enc,
                StandardErrorEncoding = enc
            };

            using var process = Process.Start(psi);
            if (process is null)
                return new CommandOutput(-1, string.Empty, $"Failed to start {fileName}");

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return new CommandOutput(-2, string.Empty, $"{fileName} timed out after {timeoutMs} ms");
            }

            Task.WaitAll([stdoutTask, stderrTask], 5_000);
            return new CommandOutput(
                process.ExitCode,
                stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty,
                stderrTask.IsCompletedSuccessfully ? stderrTask.Result : string.Empty);
        }
        catch (Exception ex)
        {
            return new CommandOutput(-1, string.Empty, ex.Message);
        }
    }

    public static CommandOutput RunPowerShell(string script, int timeoutMs = 90_000)
    {
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return Run(
            "powershell.exe",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand {encoded}",
            timeoutMs);
    }
}
