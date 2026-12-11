// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using ParrotTweak.Interop;

namespace ParrotTweak.Benchmark;

public static class SmoothnessBenchmark
{
    public static Dictionary<string, double> RunPass(Action<string, double, string>? onLive = null)
    {
        NativeMethods.NtQueryTimerResolution(out _, out _, out int current100Ns);
        double timerStepMs = current100Ns / 10_000.0;

        // 1. Sleep(1) actual OS wakeup precision
        const int sleepSamples = 80;
        var sleepMs = new double[sleepSamples];
        long freq = Stopwatch.Frequency;
        Thread.Sleep(1);
        for (int i = 0; i < sleepSamples; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            Thread.Sleep(1);
            long t1 = Stopwatch.GetTimestamp();
            sleepMs[i] = (t1 - t0) * 1000.0 / freq;
        }
        Array.Sort(sleepMs);
        double sleepMedianMs = sleepMs[sleepSamples / 2];
        double sleepP99Ms = sleepMs[(int)(sleepSamples * 0.99)];
        onLive?.Invoke("OS Sleep(1) Precision", sleepMedianMs, "ms");

        // 2. Simulated 240 Hz game-loop frame-pacing & OS scheduler jitter test (~1.0 s)
        const int frameCount = 240;
        const double targetFrameMs = 1000.0 / 240.0; // 4.1667 ms
        var frameTimesMs = new double[frameCount];

        using var bgCts = new CancellationTokenSource();
        // Light realistic background scheduler contention
        var bgTasks = Enumerable.Range(0, Math.Max(1, Environment.ProcessorCount / 2))
            .Select(_ => Task.Run(() =>
            {
                double x = 1.1;
                while (!bgCts.IsCancellationRequested)
                {
                    for (int k = 0; k < 25_000; k++) x = x * 0.99999 + 0.00001;
                    Thread.Yield();
                }
                return x;
            }))
            .ToArray();

        try
        {
            long targetTicks = (long)(targetFrameMs * freq / 1000.0);
            long sleepCutoffTicks = (long)(Math.Max(1.8, sleepMedianMs * 1.35) * freq / 1000.0);

            for (int f = 0; f < frameCount; f++)
            {
                long frameStart = Stopwatch.GetTimestamp();
                // Simulated game frame CPU work (~1.6 ms)
                long workEnd = frameStart + (long)(0.0016 * freq);
                double acc = f + 1.0;
                while (Stopwatch.GetTimestamp() < workEnd)
                {
                    for (int k = 0; k < 400; k++)
                        acc = acc * 0.999991 + 0.000009;
                }

                // Frame pacer: sleep if enough margin above OS timer granularity, then spin-wait to vsync deadline
                long deadline = frameStart + targetTicks;
                if (deadline - Stopwatch.GetTimestamp() > sleepCutoffTicks)
                    Thread.Sleep(1);
                while (Stopwatch.GetTimestamp() < deadline)
                    Thread.SpinWait(16);

                long frameEnd = Stopwatch.GetTimestamp();
                frameTimesMs[f] = (frameEnd - frameStart) * 1000.0 / freq + (acc * 0.0);
            }
        }
        finally
        {
            bgCts.Cancel();
            try { Task.WaitAll(bgTasks, 500); } catch { }
        }

        // Compute frame-to-frame jitter (µs), 1% low FPS, and stutter spikes
        double jitterSumUs = 0;
        int spikes = 0;
        for (int i = 1; i < frameCount; i++)
        {
            double diffMs = Math.Abs(frameTimesMs[i] - frameTimesMs[i - 1]);
            jitterSumUs += diffMs * 1000.0;
            if (frameTimesMs[i] > targetFrameMs * 1.5)
                spikes++;
        }
        double avgJitterUs = jitterSumUs / (frameCount - 1);

        var sortedFrames = (double[])frameTimesMs.Clone();
        Array.Sort(sortedFrames);
        double worst1PctMs = sortedFrames[(int)(frameCount * 0.99)];
        double low1Fps = 1000.0 / Math.Max(0.1, worst1PctMs);
        onLive?.Invoke("1% Low Frame Pacing", low1Fps, "FPS");

        return new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["smooth_low1_fps"] = low1Fps,
            ["smooth_jitter_us"] = avgJitterUs,
            ["smooth_sleep1_ms"] = sleepMedianMs,
            ["smooth_sleep1_p99_ms"] = sleepP99Ms,
            ["smooth_timer_step_ms"] = timerStepMs,
            ["info_stutter_spikes"] = spikes
        };
    }

    public static int ComputeScore(IReadOnlyDictionary<string, double> m)
    {
        double low1 = m.GetValueOrDefault("smooth_low1_fps", 120.0);
        double jitterUs = Math.Max(5.0, m.GetValueOrDefault("smooth_jitter_us", 250.0));
        double sleepMs = Math.Max(0.5, m.GetValueOrDefault("smooth_sleep1_ms", 15.6));

        double pacingPts = low1 * 22.0;
        double jitterPts = 90_000.0 / (jitterUs + 35.0);
        double timerPts = 2_400.0 / Math.Sqrt(sleepMs);
        return Math.Max(100, (int)Math.Round(pacingPts * 0.50 + jitterPts * 0.30 + timerPts * 0.20));
    }
}
