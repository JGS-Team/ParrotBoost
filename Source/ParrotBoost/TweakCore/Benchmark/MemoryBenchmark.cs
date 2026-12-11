// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace ParrotTweak.Benchmark;

public static unsafe class MemoryBenchmark
{
    public static Dictionary<string, double> RunPass(Action<string, double, string>? onLive = null)
    {
        const nuint bufferBytes = 128 * 1024 * 1024; // 128 MB aligned native buffer
        byte* src = (byte*)NativeMemory.AlignedAlloc(bufferBytes, 64);
        byte* dst = (byte*)NativeMemory.AlignedAlloc(bufferBytes, 64);

        try
        {
            // Warmup & touch physical pages
            NativeMemory.Fill(src, bufferBytes, 0x5A);
            NativeMemory.Fill(dst, bufferBytes, 0xA5);

            double writeGbs = MeasureSimdWrite(dst, bufferBytes);
            onLive?.Invoke("RAM Write", writeGbs, "GB/s");

            double readGbs = MeasureSimdRead(src, bufferBytes);
            onLive?.Invoke("RAM Read", readGbs, "GB/s");

            double copyGbs = MeasureSimdCopy(src, dst, bufferBytes);
            onLive?.Invoke("RAM Copy", copyGbs, "GB/s");

            double latencyNs = MeasurePointerChaseLatencyNs(64 * 1024 * 1024);
            onLive?.Invoke("RAM Latency", latencyNs, "ns");

            return new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
            {
                ["mem_read_gbs"] = readGbs,
                ["mem_write_gbs"] = writeGbs,
                ["mem_copy_gbs"] = copyGbs,
                ["mem_latency_ns"] = latencyNs
            };
        }
        finally
        {
            NativeMemory.AlignedFree(src);
            NativeMemory.AlignedFree(dst);
        }
    }

    public static int ComputeScore(IReadOnlyDictionary<string, double> m)
    {
        double bwAvg = (m.GetValueOrDefault("mem_read_gbs") + m.GetValueOrDefault("mem_write_gbs") + m.GetValueOrDefault("mem_copy_gbs")) / 3.0;
        double latNs = Math.Max(15.0, m.GetValueOrDefault("mem_latency_ns", 90.0));
        double bwScore = bwAvg * 145.0;
        double latScore = 240_000.0 / latNs;
        return Math.Max(100, (int)Math.Round(bwScore * 0.55 + latScore * 0.45));
    }

    private static double MeasureSimdWrite(byte* ptr, nuint sizeBytes)
    {
        nuint vecCount = sizeBytes / 128;
        var val = Vector256.Create(0x123456789ABCDEF0UL);
        long totalBytes = 0;

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 400)
        {
            byte* p = ptr;
            for (nuint i = 0; i < vecCount; i++)
            {
                Vector256.Store(val, (ulong*)p);
                Vector256.Store(val, (ulong*)(p + 32));
                Vector256.Store(val, (ulong*)(p + 64));
                Vector256.Store(val, (ulong*)(p + 96));
                p += 128;
            }
            totalBytes += (long)sizeBytes;
        }
        sw.Stop();
        return (totalBytes / (1024.0 * 1024.0 * 1024.0)) / sw.Elapsed.TotalSeconds;
    }

    private static double MeasureSimdRead(byte* ptr, nuint sizeBytes)
    {
        nuint vecCount = sizeBytes / 128;
        var acc0 = Vector256<ulong>.Zero;
        var acc1 = Vector256<ulong>.Zero;
        long totalBytes = 0;

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 400)
        {
            byte* p = ptr;
            for (nuint i = 0; i < vecCount; i++)
            {
                acc0 += Vector256.Load((ulong*)p) ^ Vector256.Load((ulong*)(p + 32));
                acc1 += Vector256.Load((ulong*)(p + 64)) ^ Vector256.Load((ulong*)(p + 96));
                p += 128;
            }
            totalBytes += (long)sizeBytes;
        }
        sw.Stop();
        if (acc0.GetElement(0) == 1 && acc1.GetElement(0) == 2) Console.Write("");
        return (totalBytes / (1024.0 * 1024.0 * 1024.0)) / sw.Elapsed.TotalSeconds;
    }

    private static double MeasureSimdCopy(byte* src, byte* dst, nuint sizeBytes)
    {
        nuint vecCount = sizeBytes / 128;
        long totalBytes = 0;

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 400)
        {
            byte* s = src;
            byte* d = dst;
            for (nuint i = 0; i < vecCount; i++)
            {
                Vector256.Store(Vector256.Load(s), d);
                Vector256.Store(Vector256.Load(s + 32), d + 32);
                Vector256.Store(Vector256.Load(s + 64), d + 64);
                Vector256.Store(Vector256.Load(s + 96), d + 96);
                s += 128;
                d += 128;
            }
            totalBytes += (long)sizeBytes * 2; // Read + Write traffic
        }
        sw.Stop();
        return (totalBytes / (1024.0 * 1024.0 * 1024.0)) / sw.Elapsed.TotalSeconds;
    }

    private static double MeasurePointerChaseLatencyNs(int workingSetBytes)
    {
        // 16 ints per 64-byte cache line -> true single-cycle Sattolo permutation defeating spatial prefetch
        const int strideInts = 16;
        int lineCount = workingSetBytes / 64;
        int totalInts = lineCount * strideInts;
        int* ring = (int*)NativeMemory.AlignedAlloc((nuint)(totalInts * sizeof(int)), 64);

        try
        {
            int[] order = new int[lineCount];
            for (int i = 0; i < lineCount; i++) order[i] = i;

            var rng = new Random(0x5177696B);
            for (int i = lineCount - 1; i > 0; i--)
            {
                int j = rng.Next(i); // Sattolo single cycle across all cache lines
                (order[i], order[j]) = (order[j], order[i]);
            }

            for (int i = 0; i < lineCount - 1; i++)
                ring[order[i] * strideInts] = order[i + 1] * strideInts;
            ring[order[lineCount - 1] * strideInts] = order[0] * strideInts;

            int idx = 0;
            for (int w = 0; w < lineCount; w++)
                idx = ring[idx];

            const int steps = 4_000_000;
            var sw = Stopwatch.StartNew();
            for (int s = 0; s < steps; s++)
                idx = ring[idx];
            sw.Stop();

            if (idx == -1) Console.Write("");
            return (sw.Elapsed.TotalNanoseconds) / steps;
        }
        finally
        {
            NativeMemory.AlignedFree(ring);
        }
    }
}
