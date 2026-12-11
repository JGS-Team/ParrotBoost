// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using ParrotTweak.Catalog;

namespace ParrotTweak.Benchmark;

public static unsafe class GpuBenchmark
{
    private const uint D3D_DRIVER_TYPE_HARDWARE = 1;
    private const uint D3D11_SDK_VERSION = 7;
    private const uint D3D_FEATURE_LEVEL_11_0 = 0xB000;

    private const uint D3D11_BIND_VERTEX_BUFFER = 0x1;
    private const uint D3D11_BIND_CONSTANT_BUFFER = 0x4;
    private const uint D3D11_BIND_SHADER_RESOURCE = 0x8;
    private const uint D3D11_BIND_RENDER_TARGET = 0x20;
    private const uint D3D11_BIND_UNORDERED_ACCESS = 0x80;
    private const uint D3D11_RESOURCE_MISC_BUFFER_STRUCTURED = 0x40;

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_BUFFER_DESC
    {
        public uint ByteWidth;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
        public uint StructureByteStride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_SUBRESOURCE_DATA
    {
        public void* pSysMem;
        public uint SysMemPitch;
        public uint SysMemSlicePitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_UNORDERED_ACCESS_VIEW_DESC
    {
        public uint Format;
        public uint ViewDimension;
        public uint FirstElement;
        public uint NumElements;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_SHADER_RESOURCE_VIEW_DESC
    {
        public uint Format;
        public uint ViewDimension;
        public uint FirstElement;
        public uint NumElements;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_QUERY_DESC
    {
        public uint Query; // 0 = D3D11_QUERY_EVENT
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_VIEWPORT
    {
        public float TopLeftX, TopLeftY, Width, Height, MinDepth, MaxDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_INPUT_ELEMENT_DESC
    {
        public byte* SemanticName;
        public uint SemanticIndex;
        public uint Format;
        public uint InputSlot;
        public uint AlignedByteOffset;
        public uint InputSlotClass;
        public uint InstanceDataStepRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameConstants
    {
        public Matrix4x4 ViewProj;
        public Vector3 Eye;
        public float Time;
        public int Iterations;
        public int InstanceBase;
        public Vector2 Pad;
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(
        nint pAdapter,
        uint DriverType,
        nint Software,
        uint Flags,
        uint* pFeatureLevels,
        uint FeatureLevels,
        uint SDKVersion,
        out nint ppDevice,
        out uint pFeatureLevel,
        out nint ppImmediateContext);

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true)]
    private static extern int D3DCompile(
        byte* pSrcData,
        nuint SrcDataSize,
        byte* pSourceName,
        nint pDefines,
        nint pInclude,
        byte* pEntrypoint,
        byte* pTarget,
        uint Flags1,
        uint Flags2,
        out nint ppCode,
        out nint ppErrorMsgs);

    public static Dictionary<string, double> RunPass(Action<string, double, string>? onLive = null)
    {
        uint fl = D3D_FEATURE_LEVEL_11_0;
        int hr = D3D11CreateDevice(nint.Zero, D3D_DRIVER_TYPE_HARDWARE, nint.Zero, 0, &fl, 1, D3D11_SDK_VERSION,
            out nint device, out _, out nint ctx);
        if (hr < 0 || device == nint.Zero || ctx == nint.Zero)
            throw new InvalidOperationException($"DirectX 11 hardware GPU device unavailable (HRESULT 0x{hr:X8}).");

        nint eventQuery = nint.Zero;
        try
        {
            eventQuery = CreateEventQuery(device);

            // 1. Offscreen Compute Shader benchmark using exact ParrotTweak ComputeHlsl
            double computeGflops = RunComputeShaderBench(device, ctx, eventQuery);
            onLive?.Invoke("GPU Compute Shader", computeGflops, "GFLOPS");

            // 2. Offscreen 1080p 3D Fractal City Shader benchmark using exact ParrotTweak SceneHlsl
            var (sceneFps, mpixPerSec) = RunFractalSceneBench(device, ctx, eventQuery);
            onLive?.Invoke("GPU Fractal Scene", sceneFps, "FPS");

            return new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
            {
                ["gpu_compute_gflops"] = computeGflops,
                ["gpu_scene_fps"] = sceneFps,
                ["gpu_pixel_mpixs"] = mpixPerSec
            };
        }
        finally
        {
            ReleaseCom(eventQuery);
            ReleaseCom(ctx);
            ReleaseCom(device);
        }
    }

    public static int ComputeScore(IReadOnlyDictionary<string, double> m)
    {
        double comp = m.GetValueOrDefault("gpu_compute_gflops") * 5.2;
        double fps = m.GetValueOrDefault("gpu_scene_fps") * 0.95;
        return Math.Max(100, (int)Math.Round(comp * 0.45 + fps * 0.55));
    }

    private static double RunComputeShaderBench(nint device, nint ctx, nint query)
    {
        const int numElements = 262_144; // 1024 groups * 256 threads
        const int groups = numElements / 256;

        nint csBlob = CompileHlsl(BenchmarkShaders.ComputeHlsl, "cs", "cs_5_0");
        nint cs = nint.Zero, buf = nint.Zero, uav = nint.Zero;
        try
        {
            var (csPtr, csLen) = GetBlobBuffer(csBlob);
            // ID3D11Device::CreateComputeShader = vtable[18]
            int hr = ((delegate* unmanaged[Stdcall]<nint, void*, nuint, nint, nint*, int>)(*(*(void***)device + 18)))(device, (void*)csPtr, csLen, nint.Zero, &cs);
            if (hr < 0) throw new InvalidOperationException($"CreateComputeShader failed: 0x{hr:X8}");

            var bdesc = new D3D11_BUFFER_DESC
            {
                ByteWidth = numElements * 16u,
                Usage = 0,
                BindFlags = D3D11_BIND_UNORDERED_ACCESS | D3D11_BIND_SHADER_RESOURCE,
                MiscFlags = D3D11_RESOURCE_MISC_BUFFER_STRUCTURED,
                StructureByteStride = 16
            };
            // ID3D11Device::CreateBuffer = vtable[3]
            hr = ((delegate* unmanaged[Stdcall]<nint, D3D11_BUFFER_DESC*, D3D11_SUBRESOURCE_DATA*, nint*, int>)(*(*(void***)device + 3)))(device, &bdesc, null, &buf);
            if (hr < 0) throw new InvalidOperationException($"CreateBuffer failed: 0x{hr:X8}");

            var udesc = new D3D11_UNORDERED_ACCESS_VIEW_DESC
            {
                Format = 0, // DXGI_FORMAT_UNKNOWN for structured buffer
                ViewDimension = 1, // D3D11_UAV_DIMENSION_BUFFER
                FirstElement = 0,
                NumElements = numElements
            };
            // ID3D11Device::CreateUnorderedAccessView = vtable[8]
            hr = ((delegate* unmanaged[Stdcall]<nint, nint, D3D11_UNORDERED_ACCESS_VIEW_DESC*, nint*, int>)(*(*(void***)device + 8)))(device, buf, &udesc, &uav);
            if (hr < 0) throw new InvalidOperationException($"CreateUAV failed: 0x{hr:X8}");

            // Bind CS (vtable[69]) & UAV (vtable[68])
            ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)(*(*(void***)ctx + 69)))(ctx, cs, null, 0);
            uint initCounts = 0;
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, uint*, void>)(*(*(void***)ctx + 68)))(ctx, 0, 1, &uav, &initCounts);

            // Warmup dispatch (vtable[41])
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, void>)(*(*(void***)ctx + 41)))(ctx, groups, 1, 1);
            WaitForGpuIdle(ctx, query);

            long dispatches = 0;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 600)
            {
                for (int i = 0; i < 8; i++)
                {
                    ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, void>)(*(*(void***)ctx + 41)))(ctx, groups, 1, 1);
                    dispatches++;
                }
                WaitForGpuIdle(ctx, query);
            }
            sw.Stop();

            // Each thread runs 512 loop iterations * ~16 FLOPs (mul + add + sin(float4) + mul)
            double totalFlops = dispatches * (double)numElements * 512.0 * 16.0;
            return (totalFlops / 1_000_000_000.0) / sw.Elapsed.TotalSeconds;
        }
        finally
        {
            ReleaseCom(uav);
            ReleaseCom(buf);
            ReleaseCom(cs);
            ReleaseCom(csBlob);
        }
    }

    private static (double Fps, double MPixPerSec) RunFractalSceneBench(nint device, nint ctx, nint query)
    {
        const uint width = 1280;
        const uint height = 720;
        const int numBlocks = 256;

        nint vsBlob = CompileHlsl(BenchmarkShaders.SceneHlsl, "vs", "vs_5_0");
        nint psBlob = CompileHlsl(BenchmarkShaders.SceneHlsl, "ps", "ps_5_0");
        nint vs = nint.Zero, ps = nint.Zero, tex = nint.Zero, rtv = nint.Zero;
        nint vbuf = nint.Zero, cbuf = nint.Zero, blockBuf = nint.Zero, blockSrv = nint.Zero, layout = nint.Zero;

        try
        {
            var (vsPtr, vsLen) = GetBlobBuffer(vsBlob);
            var (psPtr, psLen) = GetBlobBuffer(psBlob);

            // CreateVertexShader = vtable[12], CreatePixelShader = vtable[15]
            ((delegate* unmanaged[Stdcall]<nint, void*, nuint, nint, nint*, int>)(*(*(void***)device + 12)))(device, (void*)vsPtr, vsLen, nint.Zero, &vs);
            ((delegate* unmanaged[Stdcall]<nint, void*, nuint, nint, nint*, int>)(*(*(void***)device + 15)))(device, (void*)psPtr, psLen, nint.Zero, &ps);

            // InputLayout: POSITION (R32G32B32_FLOAT=6), NORMAL (R32G32B32_FLOAT=6)
            byte* semPos = stackalloc byte[] { (byte)'P', (byte)'O', (byte)'S', (byte)'I', (byte)'T', (byte)'I', (byte)'O', (byte)'N', 0 };
            byte* semNrm = stackalloc byte[] { (byte)'N', (byte)'O', (byte)'R', (byte)'M', (byte)'A', (byte)'L', 0 };
            var elems = stackalloc D3D11_INPUT_ELEMENT_DESC[2];
            elems[0] = new D3D11_INPUT_ELEMENT_DESC { SemanticName = semPos, Format = 6, AlignedByteOffset = 0 };
            elems[1] = new D3D11_INPUT_ELEMENT_DESC { SemanticName = semNrm, Format = 6, AlignedByteOffset = 12 };
            // CreateInputLayout = vtable[11]
            ((delegate* unmanaged[Stdcall]<nint, D3D11_INPUT_ELEMENT_DESC*, uint, void*, nuint, nint*, int>)(*(*(void***)device + 11)))(device, elems, 2, (void*)vsPtr, vsLen, &layout);

            // RenderTarget Texture2D (DXGI_FORMAT_R8G8B8A8_UNORM = 28) -> CreateTexture2D = vtable[5]
            var tdesc = new D3D11_TEXTURE2D_DESC
            {
                Width = width, Height = height, MipLevels = 1, ArraySize = 1,
                Format = 28, SampleCount = 1, BindFlags = D3D11_BIND_RENDER_TARGET
            };
            ((delegate* unmanaged[Stdcall]<nint, D3D11_TEXTURE2D_DESC*, nint, nint*, int>)(*(*(void***)device + 5)))(device, &tdesc, nint.Zero, &tex);
            // CreateRenderTargetView = vtable[9]
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)(*(*(void***)device + 9)))(device, tex, nint.Zero, &rtv);

            // Unit cube triangles (36 vertices * 6 floats)
            float[] cubeVerts = BuildCubeVertices();
            fixed (float* pCube = cubeVerts)
            {
                var vbDesc = new D3D11_BUFFER_DESC { ByteWidth = (uint)(cubeVerts.Length * 4), BindFlags = D3D11_BIND_VERTEX_BUFFER };
                var vbInit = new D3D11_SUBRESOURCE_DATA { pSysMem = pCube };
                ((delegate* unmanaged[Stdcall]<nint, D3D11_BUFFER_DESC*, D3D11_SUBRESOURCE_DATA*, nint*, int>)(*(*(void***)device + 3)))(device, &vbDesc, &vbInit, &vbuf);
            }

            // StructuredBuffer<float4> blocks
            var blocks = new Vector4[numBlocks];
            for (int i = 0; i < numBlocks; i++)
                blocks[i] = new Vector4((i % 16 - 8) * 3.5f, 0f, (i / 16 - 8) * 3.5f, 4f + (i * 7 % 14));
            fixed (Vector4* pBlocks = blocks)
            {
                var bbDesc = new D3D11_BUFFER_DESC
                {
                    ByteWidth = numBlocks * 16u, BindFlags = D3D11_BIND_SHADER_RESOURCE,
                    MiscFlags = D3D11_RESOURCE_MISC_BUFFER_STRUCTURED, StructureByteStride = 16
                };
                var bbInit = new D3D11_SUBRESOURCE_DATA { pSysMem = pBlocks };
                ((delegate* unmanaged[Stdcall]<nint, D3D11_BUFFER_DESC*, D3D11_SUBRESOURCE_DATA*, nint*, int>)(*(*(void***)device + 3)))(device, &bbDesc, &bbInit, &blockBuf);
            }
            var srvDesc = new D3D11_SHADER_RESOURCE_VIEW_DESC { Format = 0, ViewDimension = 1, FirstElement = 0, NumElements = numBlocks };
            // CreateShaderResourceView = vtable[7]
            ((delegate* unmanaged[Stdcall]<nint, nint, D3D11_SHADER_RESOURCE_VIEW_DESC*, nint*, int>)(*(*(void***)device + 7)))(device, blockBuf, &srvDesc, &blockSrv);

            // Frame ConstantBuffer
            var frame = new FrameConstants
            {
                ViewProj = Matrix4x4.Transpose(
                    Matrix4x4.CreateLookAt(new Vector3(0, 26, -38), new Vector3(0, 4, 0), Vector3.UnitY)
                    * Matrix4x4.CreatePerspectiveFieldOfView(0.85f, (float)width / height, 0.5f, 400f)),
                Eye = new Vector3(0, 26, -38),
                Time = 1.5f,
                Iterations = 18,
                InstanceBase = 0
            };
            var cbDesc = new D3D11_BUFFER_DESC { ByteWidth = (uint)sizeof(FrameConstants), BindFlags = D3D11_BIND_CONSTANT_BUFFER };
            var cbInit = new D3D11_SUBRESOURCE_DATA { pSysMem = &frame };
            ((delegate* unmanaged[Stdcall]<nint, D3D11_BUFFER_DESC*, D3D11_SUBRESOURCE_DATA*, nint*, int>)(*(*(void***)device + 3)))(device, &cbDesc, &cbInit, &cbuf);

            // Bind pipeline: OMSetRenderTargets[33], RSSetViewports[44], IASetInputLayout[17], IASetVertexBuffers[18], IASetPrimitiveTopology[24]
            ((delegate* unmanaged[Stdcall]<nint, uint, nint*, nint, void>)(*(*(void***)ctx + 33)))(ctx, 1, &rtv, nint.Zero);
            var vp = new D3D11_VIEWPORT { Width = width, Height = height, MaxDepth = 1.0f };
            ((delegate* unmanaged[Stdcall]<nint, uint, D3D11_VIEWPORT*, void>)(*(*(void***)ctx + 44)))(ctx, 1, &vp);
            ((delegate* unmanaged[Stdcall]<nint, nint, void>)(*(*(void***)ctx + 17)))(ctx, layout);
            uint stride = 24, offset = 0;
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, uint*, uint*, void>)(*(*(void***)ctx + 18)))(ctx, 0, 1, &vbuf, &stride, &offset);
            ((delegate* unmanaged[Stdcall]<nint, uint, void>)(*(*(void***)ctx + 24)))(ctx, 4); // TRIANGLELIST = 4

            // VSSetShader[11], PSSetShader[9], VSSetConstantBuffers[7], PSSetConstantBuffers[16], VSSetShaderResources[25]
            ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)(*(*(void***)ctx + 11)))(ctx, vs, null, 0);
            ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)(*(*(void***)ctx + 9)))(ctx, ps, null, 0);
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)(*(*(void***)ctx + 7)))(ctx, 0, 1, &cbuf);
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)(*(*(void***)ctx + 16)))(ctx, 0, 1, &cbuf);
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)(*(*(void***)ctx + 25)))(ctx, 0, 1, &blockSrv);

            // Warmup DrawInstanced[20]
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, void>)(*(*(void***)ctx + 20)))(ctx, 36, numBlocks, 0, 0);
            WaitForGpuIdle(ctx, query);

            long frames = 0;
            float* clearColor = stackalloc float[4] { 0.02f, 0.03f, 0.027f, 1.0f };
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 650)
            {
                for (int f = 0; f < 4; f++)
                {
                    // ClearRenderTargetView = vtable[50]
                    ((delegate* unmanaged[Stdcall]<nint, nint, float*, void>)(*(*(void***)ctx + 50)))(ctx, rtv, clearColor);
                    ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, void>)(*(*(void***)ctx + 20)))(ctx, 36, numBlocks, 0, 0);
                    frames++;
                }
                WaitForGpuIdle(ctx, query);
            }
            sw.Stop();

            double fps = frames / sw.Elapsed.TotalSeconds;
            double mpix = fps * (width * height / 1_000_000.0);
            return (fps, mpix);
        }
        finally
        {
            ReleaseCom(blockSrv);
            ReleaseCom(blockBuf);
            ReleaseCom(cbuf);
            ReleaseCom(vbuf);
            ReleaseCom(rtv);
            ReleaseCom(tex);
            ReleaseCom(layout);
            ReleaseCom(ps);
            ReleaseCom(vs);
            ReleaseCom(psBlob);
            ReleaseCom(vsBlob);
        }
    }

    private static nint CompileHlsl(string source, string entryPoint, string profile)
    {
        byte[] srcBytes = Encoding.UTF8.GetBytes(source);
        byte[] epBytes = Encoding.ASCII.GetBytes(entryPoint + "\0");
        byte[] profBytes = Encoding.ASCII.GetBytes(profile + "\0");

        fixed (byte* pSrc = srcBytes)
        fixed (byte* pEp = epBytes)
        fixed (byte* pProf = profBytes)
        {
            int hr = D3DCompile(pSrc, (nuint)srcBytes.Length, null, nint.Zero, nint.Zero, pEp, pProf, 1 << 15 /* OPTIMIZATION_LEVEL3 */, 0, out nint blob, out nint errBlob);
            if (hr < 0)
            {
                string errMsg = $"0x{hr:X8}";
                if (errBlob != nint.Zero)
                {
                    var (ep, el) = GetBlobBuffer(errBlob);
                    errMsg = Marshal.PtrToStringUTF8((nint)ep, (int)el) ?? errMsg;
                    ReleaseCom(errBlob);
                }
                throw new InvalidOperationException($"HLSL compile failed ({entryPoint}/{profile}): {errMsg}");
            }
            ReleaseCom(errBlob);
            return blob;
        }
    }

    private static (nint Ptr, nuint Size) GetBlobBuffer(nint blob)
    {
        // ID3DBlob::GetBufferPointer = vtable[3], GetBufferSize = vtable[4]
        nint ptr = ((delegate* unmanaged[Stdcall]<nint, nint>)(*(*(void***)blob + 3)))(blob);
        nuint sz = ((delegate* unmanaged[Stdcall]<nint, nuint>)(*(*(void***)blob + 4)))(blob);
        return (ptr, sz);
    }

    private static nint CreateEventQuery(nint device)
    {
        var qdesc = new D3D11_QUERY_DESC { Query = 0 };
        nint query = nint.Zero;
        // ID3D11Device::CreateQuery = vtable[24]
        ((delegate* unmanaged[Stdcall]<nint, D3D11_QUERY_DESC*, nint*, int>)(*(*(void***)device + 24)))(device, &qdesc, &query);
        return query;
    }

    private static void WaitForGpuIdle(nint ctx, nint query)
    {
        if (query == nint.Zero) return;
        // ID3D11DeviceContext::End = vtable[28], GetData = vtable[29], Flush = vtable[111]
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)(*(*(void***)ctx + 28)))(ctx, query);
        ((delegate* unmanaged[Stdcall]<nint, void>)(*(*(void***)ctx + 111)))(ctx);

        int done = 0;
        var spin = new SpinWait();
        while (((delegate* unmanaged[Stdcall]<nint, nint, void*, uint, uint, int>)(*(*(void***)ctx + 29)))(ctx, query, &done, sizeof(int), 0) != 0 || done == 0)
        {
            spin.SpinOnce();
        }
    }

    private static void ReleaseCom(nint ptr)
    {
        if (ptr != nint.Zero)
            ((delegate* unmanaged[Stdcall]<nint, uint>)(*(*(void***)ptr + 2)))(ptr);
    }

    private static float[] BuildCubeVertices()
    {
        var list = new List<float>(36 * 6);
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n)
        {
            foreach (var v in new[] { a, b, c, a, c, d })
            {
                list.Add(v.X); list.Add(v.Y); list.Add(v.Z);
                list.Add(n.X); list.Add(n.Y); list.Add(n.Z);
            }
        }
        Quad(new(0, 0, 0), new(0, 1, 0), new(1, 1, 0), new(1, 0, 0), new(0, 0, -1));
        Quad(new(1, 0, 1), new(1, 1, 1), new(0, 1, 1), new(0, 0, 1), new(0, 0, 1));
        Quad(new(0, 0, 1), new(0, 1, 1), new(0, 1, 0), new(0, 0, 0), new(-1, 0, 0));
        Quad(new(1, 0, 0), new(1, 1, 0), new(1, 1, 1), new(1, 0, 1), new(1, 0, 0));
        Quad(new(0, 1, 0), new(0, 1, 1), new(1, 1, 1), new(1, 1, 0), new(0, 1, 0));
        Quad(new(0, 0, 1), new(0, 0, 0), new(1, 0, 0), new(1, 0, 1), new(0, -1, 0));
        return [.. list];
    }
}
