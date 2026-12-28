/*
    Copyright (C) 2026 alexhcx

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU General Public License as published by
    the Free Software Foundation, either version 3 of the License, or
    (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program.  If not, see <https://www.gnu.org/licenses/>.

    Contact: ale.df.hc@gmail.com
*/
// ============================================================================
// UnderrailPerf - Degrau 3: Tactical Gen-3 Nightvision Shader (SM 3.0)
// Replaces Underrail's vanilla ps_2_0 LocaleNightvisionShader.xnb while keeping
// 100% compatibility with MatrixTransform, DitherThresholdMatrix, PixelOffset,
// GrainFrameX/Y, NightvisionGrainTexture (s1), BlendIdx.x exclusions, & FoW.
//
// Upgrades:
//   1. Tactical Gen-3 Green Phosphor OR Modern Military White Phosphor mode
//   2. Procedural 2D Micro-Relief Normal Shading (gives dark caves 3D depth!)
//   3. Highlight Soft-Knee Compression (prevents lamps from blowing out to white)
//   4. Refined Optical Phosphor Grain + Subtle Micro-Channel Scanlines & Tube Vignette
//   5. Smooth Fog-of-War & Filmic IGN Cutaway Dissolve
// ============================================================================

float4x4 MatrixTransform;
float4x4 DitherThresholdMatrix;
float2   PixelOffset;
float2   TargetSize;
int      GrainFrameX;
int      GrainFrameY;

Texture2D NightvisionGrainTexture;

// Live UnderrailPerf Degrau 3 uniforms (updated per-batch by SpriteBatchOptimizer)
float NvgEnabled          = 1.0;
float NvgWhitePhosphor    = 0.0; // 0 = Gen-3 Green Phosphor, 1 = Tactical White/Cyan Phosphor
float NvgGain             = 1.15;
float NvgBumpStrength     = 0.75;
float NvgGrainStrength    = 0.55;
float NvgScanlineStrength = 0.16;
float SmoothWorldFog      = 1.0;
float SmoothWorldDither   = 1.0;

// s0 has NO sampler_state block so GraphicsDevice.SamplerStates[0] is preserved!
sampler2D SpriteSampler : register(s0);

// s1 matches vanilla samplerMask bit 1 (0x00000002)
sampler2D OccluderDepthTextureSampler : register(s1) = sampler_state
{
    Texture   = <NightvisionGrainTexture>;
    AddressU  = Wrap;
    AddressV  = Wrap;
    MinFilter = Linear;
    MagFilter = Linear;
    MipFilter = None;
};

struct VSInput
{
    float4 Position : POSITION0;
    float4 Color    : COLOR0;
    float2 TexCoord : TEXCOORD0;
    float2 Extra    : NORMAL0;       // x = cutaway opacity, y = LOS vision mix
    float4 BlendIdx : BLENDINDICES0; // x > 0 -> apply NVG phosphor; x <= 0 -> keep original color
};

struct VSOutput
{
    float4 Position  : POSITION0;
    float4 Color     : COLOR0;
    float2 TexCoord  : TEXCOORD0;
    float4 BlendIdx  : TEXCOORD1;
    float2 ScreenPos : TEXCOORD2;
    float2 Extra     : TEXCOORD3;
};

VSOutput VS_Main(VSInput input)
{
    VSOutput output;
    output.Position  = mul(input.Position, MatrixTransform);
    output.Color     = input.Color;
    output.TexCoord  = input.TexCoord;
    output.BlendIdx  = input.BlendIdx;
    output.ScreenPos = input.Position.xy;
    output.Extra     = input.Extra;
    return output;
}

float SampleBayer4x4(float2 screenPos)
{
    int bx = (int)floor(fmod(abs(screenPos.x), 4.0));
    int by = (int)floor(fmod(abs(screenPos.y), 4.0));
    return DitherThresholdMatrix[bx][by];
}

float SampleIGN(float2 screenPos)
{
    float2 p = floor(screenPos);
    float n = frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715))));
    return lerp(0.04, 0.96, n);
}

float GetStraightLuma(float4 s)
{
    return dot(s.rgb, float3(0.299, 0.587, 0.114)) / max(s.a, 0.08);
}

float4 PS_Main(VSOutput input) : COLOR0
{
    // 1. Cutaway dither clip
    float ditherLevel = (input.Extra.x + 0.25) * 0.8;
    if (ditherLevel < 0.985)
    {
        float threshold = (NvgEnabled > 0.5 && SmoothWorldDither > 0.5)
            ? SampleIGN(input.ScreenPos)
            : SampleBayer4x4(input.ScreenPos);
        clip(ditherLevel - threshold);
    }

    // 2. Sample sprite & clip fully transparent pixels (matches vanilla NVG texkill r2)
    float4 tex = tex2D(SpriteSampler, input.TexCoord);
    clip(tex.a - 0.001);

    // Sample Underrail's animated NightvisionGrainTexture (s1)
    float2 grainUv = frac((input.ScreenPos - PixelOffset) * 0.00048828125 + float2(GrainFrameX, GrainFrameY) * 0.125);
    float grainSample = tex2D(OccluderDepthTextureSampler, grainUv).r;

    float4 lit = tex * input.Color;

    // Exact vanilla path when toggled OFF
    if (NvgEnabled < 0.5)
    {
        float sumRgb = lit.r + lit.g + lit.b;
        float grainModV = 1.0 - grainSample * (1.0 - 0.25 * sumRgb);
        float avgV = max(sumRgb * 0.333333343, 1e-6);
        float nvgVal = pow(avgV, 1.65) * grainModV;
        float3 nvgRgbV = (input.BlendIdx.x > 0.0) ? (nvgVal * float3(0.25, 2.5, 0.25)) : lit.rgb;

        float fogVal = floor(pow(avgV, 0.8) * grainModV * 26.4);
        float3 fogRgbV = fogVal * float3(0.0229166672, 0.020833334, 0.0187500007);
        return float4(lerp(fogRgbV, nvgRgbV, input.Extra.y), lit.a);
    }

    // Screen-space derivatives outside divergent branches
    float2 du = ddx(input.TexCoord);
    float2 dv = ddy(input.TexCoord);
    float duLen = length(du);
    float dvLen = length(dv);
    float uvValid = step(1e-6, duLen) * step(1e-6, dvLen) * step(duLen, 0.06) * step(dvLen, 0.06);
    float opaqueMask = smoothstep(0.18, 0.65, tex.a) * smoothstep(0.12, 0.40, input.Color.a) * uvValid;

    // 3. Procedural 2D micro-relief & edge clarity for NVG depth perception in dark caves
    float reliefFactor = 1.0;
    float edgeBoost = 0.0;
    if (opaqueMask > 0.001 && NvgBumpStrength > 0.001)
    {
        float hC = GetStraightLuma(tex);
        float4 tL = tex2Dgrad(SpriteSampler, input.TexCoord - du, du, dv);
        float4 tR = tex2Dgrad(SpriteSampler, input.TexCoord + du, du, dv);
        float4 tU = tex2Dgrad(SpriteSampler, input.TexCoord - dv, du, dv);
        float4 tD = tex2Dgrad(SpriteSampler, input.TexCoord + dv, du, dv);

        float hL = lerp(hC, GetStraightLuma(tL), smoothstep(0.20, 0.70, tL.a));
        float hR = lerp(hC, GetStraightLuma(tR), smoothstep(0.20, 0.70, tR.a));
        float hU = lerp(hC, GetStraightLuma(tU), smoothstep(0.20, 0.70, tU.a));
        float hD = lerp(hC, GetStraightLuma(tD), smoothstep(0.20, 0.70, tD.a));

        float gx = clamp(hL - hR, -0.45, 0.45);
        float gy = clamp(hU - hD, -0.45, 0.45);
        float3 N = normalize(float3(gx * NvgBumpStrength * 2.8 * opaqueMask, gy * NvgBumpStrength * 2.8 * opaqueMask, 1.0));
        float3 L = normalize(float3(-0.38, -0.52, 0.76));
        reliefFactor = clamp(saturate(dot(N, L)) / 0.76, 0.70, 1.34);

        // Subtle high-frequency edge accentuation (helps spot traps, grates & silhouettes in dark tunnels)
        float avgNbr = 0.25 * (hL + hR + hU + hD);
        edgeBoost = clamp(hC - avgNbr, -0.18, 0.22) * 0.65 * NvgBumpStrength * opaqueMask;
    }

    // 4. Optical Gen-3 Phosphor Amplification + Highlight Roll-Off
    float luma = dot(lit.rgb, float3(0.299, 0.587, 0.114));
    float amp = max(luma * reliefFactor + edgeBoost * luma, 0.0);

    // Refined phosphor grain (stronger in shadows, subtle in bright areas, zero muddy blotches)
    float fineNoise = frac(52.9829189 * frac(dot(floor(input.ScreenPos) + float2(GrainFrameX * 17.0, GrainFrameY * 31.0), float2(0.06711056, 0.00583715))));
    float combinedGrain = lerp(grainSample, fineNoise, 0.42);
    float darkWeight = saturate(1.0 - luma * 1.15);
    float grainMod = 1.0 + (combinedGrain - 0.5) * 0.45 * NvgGrainStrength * (0.35 + 0.65 * darkWeight);

    // Smooth response curve with highlight protection (preserves bright lamp details!)
    float resp = pow(max(amp, 1e-6), 1.32) * saturate(amp * 500.0) * NvgGain * 1.45 * grainMod;
    float compressed = resp / (1.0 + 0.32 * resp);

    // Phosphor palette: Gen-3 Green (with crisp mint-white hot core) vs Modern White Phosphor (ice-blue/cyan)
    float3 greenPhosphor = compressed * float3(0.20, 1.55, 0.30) + pow(saturate(compressed), 3.0) * float3(0.32, 0.25, 0.22);
    float3 whitePhosphor = compressed * float3(0.68, 1.08, 1.32) + pow(saturate(compressed), 3.0) * float3(0.38, 0.32, 0.22);
    float3 nvgRgb = lerp(greenPhosphor, whitePhosphor, saturate(NvgWhitePhosphor));

    // Fine micro-channel plate scanlines, subtle tube vignette & Degrau 4 perimeter optical lens dispersion
    if (NvgScanlineStrength > 0.001)
    {
        float scan = 1.0 - NvgScanlineStrength * 0.45 * (0.5 + 0.5 * sin(input.ScreenPos.y * 3.14159265));
        nvgRgb *= scan;

        if (TargetSize.x > 1.0 && TargetSize.y > 1.0)
        {
            float2 uvScreen = input.ScreenPos / TargetSize;
            float2 d = (uvScreen - 0.5) * float2(1.0, TargetSize.y / TargetSize.x * 1.15);
            float radial = length(d);

            // Subtle optical glass chromatic dispersion near the perimeter of the NVG tube
            if (uvValid > 0.5 && radial > 0.28)
            {
                float edgeFactor = smoothstep(0.28, 0.78, radial) * saturate(NvgScanlineStrength * 2.2);
                float2 caShift = du * (d.x * 1.8 * edgeFactor) + dv * (d.y * 1.8 * edgeFactor);
                float4 tOuter = tex2Dgrad(SpriteSampler, input.TexCoord + caShift, du, dv);
                float lOuter = dot((tOuter * input.Color).rgb, float3(0.299, 0.587, 0.114));
                float fringe = clamp((lOuter - luma) * 1.35 * edgeFactor * smoothstep(0.2, 0.7, tOuter.a), -0.14, 0.18);
                nvgRgb.b += fringe * 0.65;
                nvgRgb.r -= fringe * 0.25;
            }

            float tubeVig = 1.0 - smoothstep(0.36, 0.88, radial) * (NvgScanlineStrength * 1.65);
            nvgRgb *= saturate(tubeVig);
        }
    }

    // Respect BlendIdx.x <= 0 (keep thermal/emissive/highlighted non-NVG objects in true color!)
    float3 liveRgb = (input.BlendIdx.x > 0.0) ? nvgRgb : (lit.rgb * reliefFactor);

    // 5. Fog-of-War (Smooth vs Vanilla)
    float3 fogRgb;
    if (SmoothWorldFog > 0.5)
    {
        float fogL = pow(max(luma * reliefFactor, 1e-6), 0.82) * saturate(luma * 1000.0) * (0.85 + 0.15 * grainMod);
        float3 fogGreen = fogL * float3(0.24, 0.46, 0.30);
        float3 fogWhite = fogL * float3(0.34, 0.44, 0.52);
        fogRgb = lerp(fogGreen, fogWhite, saturate(NvgWhitePhosphor));
    }
    else
    {
        float avgV = max((lit.r + lit.g + lit.b) * 0.333333343, 1e-6);
        float fogVal = floor(pow(avgV, 0.8) * (1.0 - grainSample * (1.0 - 0.25 * (lit.r + lit.g + lit.b))) * 26.4);
        fogRgb = fogVal * float3(0.0229166672, 0.020833334, 0.0187500007);
    }

    return float4(lerp(fogRgb, liveRgb, input.Extra.y), lit.a);
}

technique LocaleOmniShader
{
    pass Pass0
    {
        VertexShader = compile vs_3_0 VS_Main();
        PixelShader  = compile ps_3_0 PS_Main();
    }
}
