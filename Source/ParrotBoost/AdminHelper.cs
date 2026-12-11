using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;

namespace ParrotBoost;

internal static class AdminHelper
{
    public const string ElevateAttemptedFlag = "--elevate-attempted";
    public const string NoAutoElevateFlag = "--no-elevate";

    public static bool IsRunningAsAdmin()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static string? ResolveLaunchExecutablePath()
    {
        // For Microsoft Store MSIX packages, prefer the stable AppExecutionAlias in %LocalAppData%\Microsoft\WindowsApps\ParrotBoost.exe
        // so ShellExecute("runas") and Task Scheduler preserve MSIX package identity and survive Store version updates.
        if (ApplicationUpdateService.IsPackagedMsix())
        {
            string aliasPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft",
                "WindowsApps",
                "ParrotBoost.exe");
            if (File.Exists(aliasPath))
            {
                return aliasPath;
            }
        }

        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            try
            {
                exePath = Process.GetCurrentProcess().MainModule?.FileName;
            }
            catch
            {
            }
        }
        return exePath;
    }

    public static bool ShouldAutoElevateOnStartup(string[]? args)
    {
        if (IsRunningAsAdmin())
        {
            return false;
        }

        string[] effectiveArgs = args ?? Array.Empty<string>();
        if (effectiveArgs.Contains("--self-diagnostics", StringComparer.OrdinalIgnoreCase)
            || effectiveArgs.Contains(NoAutoElevateFlag, StringComparer.OrdinalIgnoreCase)
            || effectiveArgs.Contains(ElevateAttemptedFlag, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public static bool RestartAsAdmin(IEnumerable<string>? forwardArgs = null, bool exitCurrentProcess = true)
    {
        string? primaryTarget = ResolveLaunchExecutablePath();
        string? fallbackTarget = Environment.ProcessPath;

        List<string> candidates = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(primaryTarget))
        {
            candidates.Add(primaryTarget);
        }
        if (!string.IsNullOrWhiteSpace(fallbackTarget)
            && !candidates.Contains(fallbackTarget, StringComparer.OrdinalIgnoreCase))
        {
            candidates.Add(fallbackTarget);
        }

        if (candidates.Count == 0)
        {
            return false;
        }

        List<string> argList = new List<string>();
        if (!string.IsNullOrWhiteSpace(Environment.ProcessPath)
            && string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            string[] cmdArgs = Environment.GetCommandLineArgs();
            if (cmdArgs.Length > 0 && cmdArgs[0].EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                argList.Add(cmdArgs[0]);
            }
        }
        argList.AddRange((forwardArgs ?? Array.Empty<string>())
            .Where(a => !string.IsNullOrWhiteSpace(a) && !string.Equals(a, ElevateAttemptedFlag, StringComparison.OrdinalIgnoreCase)));
        argList.Add(ElevateAttemptedFlag);
        string joinedArgs = string.Join(" ", argList.Select(QuoteArgument));

        foreach (string target in candidates)
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = target,
                    Arguments = joinedArgs,
                    UseShellExecute = true,
                    Verb = "runas"
                };

                string? workDir = Path.GetDirectoryName(target);
                if (!string.IsNullOrWhiteSpace(workDir) && Directory.Exists(workDir))
                {
                    startInfo.WorkingDirectory = workDir;
                }

                var process = Process.Start(startInfo);
                if (process != null)
                {
                    if (exitCurrentProcess)
                    {
                        if (System.Windows.Application.Current != null)
                        {
                            System.Windows.Application.Current.Shutdown(0);
                        }
                        else
                        {
                            Environment.Exit(0);
                        }
                    }
                    return true;
                }
            }
            catch (Win32Exception w32) when (w32.NativeErrorCode == 1223)
            {
                // User explicitly clicked "No" on the UAC prompt - stop trying fallback targets so we don't prompt twice.
                return false;
            }
            catch
            {
                // Try fallback target if MSIX alias wasn't registered yet.
            }
        }

        return false;
    }

    private static string QuoteArgument(string arg)
    {
        if (string.IsNullOrEmpty(arg))
        {
            return "\"\"";
        }
        if (!arg.Any(c => char.IsWhiteSpace(c) || c == '"'))
        {
            return arg;
        }
        return "\"" + arg.Replace("\"", "\\\"") + "\"";
    }
}
