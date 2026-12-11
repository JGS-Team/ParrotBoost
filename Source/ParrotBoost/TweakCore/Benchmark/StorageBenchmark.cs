// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ParrotTweak.Interop;

namespace ParrotTweak.Benchmark;

public static unsafe class StorageBenchmark
{
    public static Dictionary<string, double> RunPass(Action<string, double, string>? onLive = null)
    {
        const int fileSizeMb = 128;
        const int seqBlockSize = 1024 * 1024; // 1 MB
        const int rndBlockSize = 4096;        // 4 KB sector-aligned
        long totalBytes = fileSizeMb * 1024L * 1024L;

        string benchDir = Path.Combine(Path.GetTempPath(), "ParrotBoostBench");
        Directory.CreateDirectory(benchDir);
        string filePath = Path.Combine(benchDir, $"io_{Guid.NewGuid():N}.bin");

        byte* alignedBuf = (byte*)NativeMemory.AlignedAlloc(seqBlockSize, 4096);
        for (int i = 0; i < seqBlockSize; i++)
            alignedBuf[i] = (byte)(i * 31 + 7);

        nint hFile = nint.Zero;
        try
        {
            hFile = NativeMethods.CreateFile(
                filePath,
                NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE,
                0,
                nint.Zero,
                NativeMethods.CREATE_ALWAYS,
                NativeMethods.FILE_FLAG_NO_BUFFERING | NativeMethods.FILE_FLAG_WRITE_THROUGH,
                nint.Zero);

            if (hFile == new nint(-1) || hFile == nint.Zero)
                throw new IOException($"Could not open unbuffered benchmark file (Win32 error {Marshal.GetLastWin32Error()}).");

            // 1. Sequential Write
            var sw = Stopwatch.StartNew();
            for (int b = 0; b < fileSizeMb; b++)
            {
                if (!NativeMethods.WriteFile(hFile, alignedBuf, seqBlockSize, out uint written, nint.Zero) || written != seqBlockSize)
                    throw new IOException("Unbuffered sequential write failed.");
            }
            sw.Stop();
            double seqWriteMbs = fileSizeMb / sw.Elapsed.TotalSeconds;
            onLive?.Invoke("Storage Seq Write", seqWriteMbs, "MB/s");

            // 2. Sequential Read
            NativeMethods.SetFilePointerEx(hFile, 0, out _, 0);
            sw.Restart();
            for (int b = 0; b < fileSizeMb; b++)
            {
                if (!NativeMethods.ReadFile(hFile, alignedBuf, seqBlockSize, out uint read, nint.Zero) || read != seqBlockSize)
                    throw new IOException("Unbuffered sequential read failed.");
            }
            sw.Stop();
            double seqReadMbs = fileSizeMb / sw.Elapsed.TotalSeconds;
            onLive?.Invoke("Storage Seq Read", seqReadMbs, "MB/s");

            // 3. Random 4K Read IOPS & Latency
            int maxPages = (int)(totalBytes / rndBlockSize);
            var rng = new Random(0x4B34);
            long rndReads = 0;
            sw.Restart();
            while (sw.ElapsedMilliseconds < 550)
            {
                long offset = (long)rng.Next(maxPages) * rndBlockSize;
                NativeMethods.SetFilePointerEx(hFile, offset, out _, 0);
                NativeMethods.ReadFile(hFile, alignedBuf, rndBlockSize, out _, nint.Zero);
                rndReads++;
            }
            sw.Stop();
            double rndReadIops = rndReads / sw.Elapsed.TotalSeconds;
            double rndReadLatUs = (sw.Elapsed.TotalMicroseconds) / Math.Max(1, rndReads);
            onLive?.Invoke("Storage 4K Read", rndReadIops, "IOPS");

            // 4. Random 4K Write IOPS
            long rndWrites = 0;
            sw.Restart();
            while (sw.ElapsedMilliseconds < 500)
            {
                long offset = (long)rng.Next(maxPages) * rndBlockSize;
                NativeMethods.SetFilePointerEx(hFile, offset, out _, 0);
                NativeMethods.WriteFile(hFile, alignedBuf, rndBlockSize, out _, nint.Zero);
                rndWrites++;
            }
            sw.Stop();
            double rndWriteIops = rndWrites / sw.Elapsed.TotalSeconds;
            onLive?.Invoke("Storage 4K Write", rndWriteIops, "IOPS");

            return new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
            {
                ["storage_seq_read_mbs"] = seqReadMbs,
                ["storage_seq_write_mbs"] = seqWriteMbs,
                ["storage_4k_read_iops"] = rndReadIops,
                ["storage_4k_write_iops"] = rndWriteIops,
                ["storage_4k_latency_us"] = rndReadLatUs
            };
        }
        finally
        {
            if (hFile != nint.Zero && hFile != new nint(-1))
                NativeMethods.CloseHandle(hFile);
            NativeMemory.AlignedFree(alignedBuf);
            try { if (File.Exists(filePath)) File.Delete(filePath); } catch { }
        }
    }

    public static int ComputeScore(IReadOnlyDictionary<string, double> m)
    {
        double seq = (m.GetValueOrDefault("storage_seq_read_mbs") + m.GetValueOrDefault("storage_seq_write_mbs")) * 0.5;
        double iops = (m.GetValueOrDefault("storage_4k_read_iops") + m.GetValueOrDefault("storage_4k_write_iops")) * 0.5;
        return Math.Max(100, (int)Math.Round(seq * 1.15 + iops * 0.38));
    }
}
