// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Runtime.Intrinsics;
using System.Security.Cryptography;

namespace ParrotTweak.Benchmark;

public static class CpuBenchmark
{
    public static Dictionary<string, double> RunPass(Action<string, double, string>? onLive = null)
    {
        // 1. Single-Core Integer + FP ray/math loop (~0.6s)
        double singleCoreMops = MeasureSingleCore();
        onLive?.Invoke("CPU Single-Core", singleCoreMops, "Mops/s");

        // 2. Multi-Core Integer + FP (~0.8s)
        double multiCoreGops = MeasureMultiCore();
        onLive?.Invoke("CPU Multi-Core", multiCoreGops, "Gops/s");

        // 3. SIMD Vector256 floating-point throughput (~0.6s)
        double simdGflops = MeasureSimdVector256();
        onLive?.Invoke("CPU SIMD Vector256", simdGflops, "GFLOPS");

        // 4. SHA-256 cryptographic hashing throughput (~0.5s)
        double shaMbPerSec = MeasureSha256Throughput();
        onLive?.Invoke("CPU Crypto SHA-256", shaMbPerSec, "MB/s");

        return new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["cpu_single_mops"] = singleCoreMops,
            ["cpu_multi_gops"] = multiCoreGops,
            ["cpu_simd_gflops"] = simdGflops,
            ["cpu_sha256_mbs"] = shaMbPerSec
        };
    }

    public static int ComputeScore(IReadOnlyDictionary<string, double> m)
    {
        double single = m.GetValueOrDefault("cpu_single_mops") * 3.8;
        double multi = m.GetValueOrDefault("cpu_multi_gops") * 420.0;
        double simd = m.GetValueOrDefault("cpu_simd_gflops") * 18.0;
        double sha = m.GetValueOrDefault("cpu_sha256_mbs") * 0.9;
        return Math.Max(100, (int)Math.Round(single * 0.35 + multi * 0.35 + simd * 0.20 + sha * 0.10));
    }

    private static double MeasureSingleCore()
    {
        const int batch = 250_000;
        ulong state = 0x9E3779B97F4A7C15UL;
        double fp = 1.000001;
        long totalOps = 0;

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 550)
        {
            for (int i = 0; i < batch; i++)
            {
                state ^= state >> 12;
                state ^= state << 25;
                state ^= state >> 27;
                state *= 0x2545F4914F6CDD1DUL;
                fp = fp * 0.9999991 + (state & 0xFF) * 1e-7;
            }
            totalOps += batch * 6L;
        }
        sw.Stop();
        if (fp == -12345.0) Console.Write(state);
        return (totalOps / 1_000_000.0) / sw.Elapsed.TotalSeconds;
    }

    private static double MeasureMultiCore()
    {
        int threads = Math.Max(1, Environment.ProcessorCount);
        const int itersPerChunk = 400_000;
        long totalOps = 0;

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 650)
        {
            long roundOps = 0;
            Parallel.For(0, threads, t =>
            {
                ulong s = 0xBF58476D1CE4E5B9UL ^ (ulong)(t * 7919 + 17);
                double f = 1.5 + t * 0.01;
                for (int i = 0; i < itersPerChunk; i++)
                {
                    s ^= s >> 13;
                    s ^= s << 7;
                    s ^= s >> 17;
                    s *= 0x94D049BB133111EBUL;
                    f = f * 0.999998 + (s & 0x7F) * 1e-6;
                }
                if (f > -1e300)
                    Interlocked.Add(ref roundOps, itersPerChunk * 6L);
            });
            totalOps += roundOps;
        }
        sw.Stop();
        return (totalOps / 1_000_000_000.0) / sw.Elapsed.TotalSeconds;
    }

    private static double MeasureSimdVector256()
    {
        int threads = Math.Max(1, Environment.ProcessorCount);
        const int innerLoops = 200_000;
        long totalFlops = 0;

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 550)
        {
            long roundFlops = 0;
            Parallel.For(0, threads, t =>
            {
                var v0 = Vector256.Create(1.0001 + t * 1e-5, 1.0002, 1.0003, 1.0004);
                var v1 = Vector256.Create(0.9999, 0.9998, 0.9997, 0.9996);
                var mul = Vector256.Create(0.9999995);
                var add = Vector256.Create(0.0000005);

                for (int i = 0; i < innerLoops; i++)
                {
                    v0 = v0 * mul + add;
                    v1 = v1 * mul + v0 * add;
                    v0 = v0 + v1 * add;
                }

                if (v0.GetElement(0) != double.NaN)
                    Interlocked.Add(ref roundFlops, innerLoops * 24L); // 6 vec ops * 4 lanes
            });
            totalFlops += roundFlops;
        }
        sw.Stop();
        return (totalFlops / 1_000_000_000.0) / sw.Elapsed.TotalSeconds;
    }

    private static double MeasureSha256Throughput()
    {
        byte[] block = new byte[1024 * 1024]; // 1 MB
        Random.Shared.NextBytes(block);
        Span<byte> digest = stackalloc byte[32];
        long bytesProcessed = 0;

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 450)
        {
            SHA256.HashData(block, digest);
            block[0] ^= digest[0];
            bytesProcessed += block.Length;
        }
        sw.Stop();
        return (bytesProcessed / (1024.0 * 1024.0)) / sw.Elapsed.TotalSeconds;
    }
}
