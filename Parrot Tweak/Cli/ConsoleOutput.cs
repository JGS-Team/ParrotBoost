using ParrotTweak.Benchmark;
using ParrotTweak.Models;

namespace ParrotTweak.Cli;

public static class ConsoleOutput
{
    public static void Header(string title)
    {
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine($"\n══ {title.ToUpperInvariant()} ══════════════════════════════════════════════════");
        Console.ResetColor();
    }

    public static void Status(bool ok, string message)
    {
        Console.ForegroundColor = ok ? ConsoleColor.Green : ConsoleColor.Red;
        Console.Write(ok ? "  [OK] " : "  [ERR] ");
        Console.ResetColor();
        Console.WriteLine(message);
    }

    public static void Info(string message)
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.Write("  [i] ");
        Console.ResetColor();
        Console.WriteLine(message);
    }

    public static void PrintBenchmarkResult(BenchmarkRunResult run)
    {
        Header(run.Mode == "full" ? "Full System Benchmark Result" : $"{run.Mode.ToUpperInvariant()} Benchmark Result");
        Console.WriteLine($"  Hardware : {run.Hardware.Cpu} ({run.Hardware.LogicalProcessors} threads)");
        Console.WriteLine($"  Graphics : {run.Hardware.Gpu}");
        Console.WriteLine($"  Memory   : {run.Hardware.RamGb:F1} GB RAM | Drive: {run.Hardware.SystemDrive}");
        Console.WriteLine($"  Stability: {(run.Stable ? "STABLE" : "UNSTABLE")} (max pass spread {run.MaxSpreadPercent:F1}%)");
        Console.WriteLine();

        if (run.Mode == "full")
        {
            Console.ForegroundColor = ConsoleColor.Green;
            string deltaStr = run.PreviousOverallScore > 0
                ? $" ({FormatSigned(run.OverallScore - run.PreviousOverallScore)} pts / {FormatPct(run.OverallDeltaPercent)} vs prev)"
                : " (baseline run)";
            Console.WriteLine($"  OVERALL SCORE: {run.OverallScore:N0}{deltaStr}");
            Console.ResetColor();
            Console.WriteLine();
        }

        int maxScore = Math.Max(1, run.Modules.Max(m => Math.Max(m.Score, m.PreviousScore)));
        foreach (var mod in run.Modules)
        {
            if (mod.Error is not null)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"  {mod.Label,-12} [SKIPPED] {mod.Error}");
                Console.ResetColor();
                continue;
            }

            int barLen = (int)Math.Round((double)mod.Score / maxScore * 24);
            string bar = new string('█', Math.Clamp(barLen, 1, 24)).PadRight(24, '░');
            string delta = mod.PreviousScore > 0 ? FormatPct(mod.DeltaPercent) : "new";
            Console.WriteLine($"  {mod.Label,-12} {bar}  {mod.Score,7:N0} pts  ({delta})");

            foreach (var (k, v) in mod.Metrics)
            {
                if (!BenchmarkSuite.MetricCatalog.TryGetValue(k, out var info))
                    continue;
                string fmtVal = v.ToString($"F{info.Decimals}");
                string prevPart = mod.PreviousMetrics.TryGetValue(k, out double pv)
                    ? $"{pv.ToString($"F{info.Decimals}")} -> "
                    : string.Empty;
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.WriteLine($"      {info.Label,-30} {prevPart}{fmtVal} {info.Unit}");
                Console.ResetColor();
            }
        }

        if (run.TopInsight is { } ins)
        {
            Console.WriteLine();
            Console.ForegroundColor = ins.Better ? ConsoleColor.Green : ConsoleColor.Yellow;
            string verb = ins.Better ? "improved" : "dropped";
            Console.WriteLine($"  Biggest change: {ins.Module} ({ins.Metric}) {verb} {ins.From.ToString($"F{ins.Decimals}")} -> {ins.To.ToString($"F{ins.Decimals}")} {ins.Unit}");
            Console.ResetColor();
        }
    }

    private static string FormatSigned(int diff) => diff >= 0 ? $"+{diff:N0}" : $"{diff:N0}";
    private static string FormatPct(double pct)
    {
        int r = (int)Math.Round(pct);
        return r > 0 ? $"+{r}%" : r < 0 ? $"{r}%" : "0%";
    }
}
