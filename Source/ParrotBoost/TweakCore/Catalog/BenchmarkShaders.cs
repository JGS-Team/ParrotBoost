// <auto-usings>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace ParrotTweak.Catalog;

public static class BenchmarkShaders
{
    public const string ComputeHlsl = """
RWStructuredBuffer<float4> data : register(u0);
[numthreads(256, 1, 1)]
void cs(uint3 id : SV_DispatchThreadID) {
    float4 v = data[id.x];
    [loop] for (int i = 0; i < 512; ++i)
        v = v * 0.9999 + float4(0.3, 0.2, 0.1, 0.05) * sin(v.yzwx);
    data[id.x] = v;
}
""";

    public const string BlitHlsl = """
Texture2D src : register(t0);
SamplerState samp : register(s0);
struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD; };
VSOut vs(uint id : SV_VertexID) {
    VSOut o;
    o.uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(o.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}
float4 ps(VSOut i) : SV_Target { return src.Sample(samp, i.uv); }
""";

    public const string SceneHlsl = """
cbuffer Frame : register(b0) {
    float4x4 viewProj;
    float3 eye; float time;
    int iterations; int instanceBase; float2 pad;
};
StructuredBuffer<float4> blocks : register(t0);

struct VSIn { float3 pos : POSITION; float3 nrm : NORMAL; uint inst : SV_InstanceID; };
struct VSOut { float4 pos : SV_Position; float3 world : WORLD; float3 nrm : NORMAL; float seed : SEED; };

float hash(float3 p) { return frac(sin(dot(p, float3(12.9898, 78.233, 37.719))) * 43758.5453); }

VSOut vs(VSIn v) {
    float4 b = blocks[instanceBase + v.inst];
    float3 world = b.xyz + float3((v.pos.x - 0.5) * 0.8, v.pos.y * b.w, (v.pos.z - 0.5) * 0.8);
    VSOut o;
    o.pos = mul(float4(world, 1), viewProj);
    o.world = world;
    o.nrm = v.nrm;
    o.seed = hash(b.xyz);
    return o;
}

float4 ps(VSOut i) : SV_Target {
    float3 n = normalize(i.nrm);
    float3 l = normalize(float3(0.4, 0.9, 0.25));
    float diff = saturate(dot(n, l)) * 0.6 + 0.4;
    float3 base = lerp(float3(0.07, 0.094, 0.082), float3(0.118, 0.176, 0.141), i.seed);
    float3 c = base * diff;

    // Windows on the sides: a few lit green, most dark.
    if (abs(n.y) < 0.5) {
        float3 cell = floor(i.world * float3(3, 4, 3));
        float2 f = frac(float2(dot(i.world.xz, abs(n.zx)) * 3, i.world.y * 4));
        float win = step(0.25, f.x) * step(f.x, 0.75) * step(0.3, f.y) * step(f.y, 0.8);
        float lit = step(0.86, hash(cell + i.seed));
        c += win * lerp(float3(0.02, 0.03, 0.025), float3(0.0, 1.0, 0.4) * 0.8, lit);
    }

    // The heavy part: an iterated fractal per pixel (pure ALU work).
    float3 p = i.world * 0.15 + time * 0.02;
    float acc = 0;
    [loop] for (int k = 0; k < iterations; ++k) {
        p = abs(p) / max(dot(p, p), 0.05) - 0.53;
        acc += exp(-abs(length(p) - 0.5) * 3);
    }
    c += float3(0.0, 1.0, 0.4) * saturate(acc / max(iterations, 1)) * 0.08;

    float fog = saturate(length(i.world - eye) / 220);
    return float4(lerp(c, float3(0.02, 0.031, 0.027), fog * fog), 1);
}
""";
}
