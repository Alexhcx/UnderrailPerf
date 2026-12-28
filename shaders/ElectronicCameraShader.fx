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
// UnderrailPerf - Degrau 3: Tactical CCTV / Electronic Camera Shader (SM 3.0)
// Replaces Underrail's vanilla ps_2_0 ElectronicCameraShader.xnb while keeping
// 100% contract compatibility (MatrixTransform, DitherThresholdMatrix,
// PixelOffset, BlendIdx.x exclusions, and Fog-of-War).
//
// Upgrades:
//   1. Crisp CRT Surveillance Scanlines + Subtle Scrolling Signal Wave
//   2. Micro-Edge Clarity & Relief (makes security camera feeds sharper)
//   3. Selectable Monitor Phosphor Palette (Green CCTV / Cold Cyan / Amber CRT)
//   4. Subtle Electronic Noise + Corner Monitor Vignette
//   5. Smooth Fog-of-War & Filmic IGN Cutaway Dissolve
// ============================================================================

float4x4 MatrixTransform;
float4x4 DitherThresholdMatrix;
float2   PixelOffset;
float2   TargetSize;
Texture2D NightvisionGrainTexture;

// Live UnderrailPerf Degrau 3 uniforms (updated per-batch by SpriteBatchOptimizer)
float CameraShaderEnabled    = 1.0;
float CameraScanlineStrength = 0.24;
float CameraNoiseStrength    = 0.10;
float CameraTintMode         = 0.0; // 0 = Green CCTV, 1 = Security Cyan, 2 = Amber Industrial
float CameraTime             = 0.0;
float SmoothWorldFog         = 1.0;
float SmoothWorldDither      = 1.0;

// s0 has NO sampler_state block so GraphicsDevice.SamplerStates[0] is preserved!
sampler2D SpriteSampler : register(s0);

struct VSInput
{
    float4 Position : POSITION0;
    float4 Color    : COLOR0;
    float2 TexCoord : TEXCOORD0;
    float2 Extra    : NORMAL0;       // x = cutaway opacity, y = LOS vision mix
    float4 BlendIdx : BLENDINDICES0; // x > 0 -> CCTV phosphor; x <= 0 -> keep original color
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

float3 GetMonitorTint(float mode)
{
    // 0: Tactical Green CCTV, 1: Cold Security Cyan, 2: Industrial Amber CRT
    if (mode > 1.5) return float3(1.42, 0.92, 0.24);
    if (mode > 0.5) return float3(0.36, 1.12, 1.38);
    return float3(0.24, 1.48, 0.34);
}

float4 PS_Main(VSOutput input) : COLOR0
{
    // 1. Cutaway dither clip
    float ditherLevel = (input.Extra.x + 0.25) * 0.8;
    if (ditherLevel < 0.985)
    {
        float threshold = (CameraShaderEnabled > 0.5 && SmoothWorldDither > 0.5)
            ? SampleIGN(input.ScreenPos)
            : SampleBayer4x4(input.ScreenPos);
        clip(ditherLevel - threshold);
    }

    float4 tex = tex2D(SpriteSampler, input.TexCoord);
    float4 lit = tex * input.Color;

    // Exact vanilla path when toggled OFF
    if (CameraShaderEnabled < 0.5)
    {
        float avgV = max((lit.r + lit.g + lit.b) * 0.333333343, 1e-6);
        float3 camV = (input.BlendIdx.x > 0.0) ? (pow(avgV, 1.25) * float3(0.25, 2.5, 0.25)) : lit.rgb;
        float fogV = pow(avgV, 0.8) * 0.55;
        return float4(lerp(float3(fogV, fogV, fogV), camV, input.Extra.y), lit.a);
    }

    // Derivatives outside branches for sharp CCTV micro-edge clarity
    float2 du = ddx(input.TexCoord);
    float2 dv = ddy(input.TexCoord);
    float duLen = length(du);
    float dvLen = length(dv);
    float uvValid = step(1e-6, duLen) * step(1e-6, dvLen) * step(duLen, 0.06) * step(dvLen, 0.06);
    float opaqueMask = smoothstep(0.18, 0.65, tex.a) * smoothstep(0.12, 0.40, input.Color.a) * uvValid;

    float edgeClarity = 1.0;
    if (opaqueMask > 0.001)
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
        float lap = clamp(hC - 0.25 * (hL + hR + hU + hD), -0.20, 0.20);
        edgeClarity = 1.0 + lap * 1.15 * opaqueMask;
    }

    float luma = dot(lit.rgb, float3(0.299, 0.587, 0.114)) * edgeClarity;

    // Animated electronic noise + subtle scrolling CRT refresh bar
    float timeSeed = floor(CameraTime * 24.0);
    float staticNoise = frac(52.9829189 * frac(dot(floor(input.ScreenPos) + float2(timeSeed * 13.0, timeSeed * 29.0), float2(0.06711056, 0.00583715))));
    float noiseDelta = (staticNoise - 0.5) * CameraNoiseStrength;

    float normY = (TargetSize.y > 1.0) ? (input.ScreenPos.y / TargetSize.y) : frac(input.ScreenPos.y * 0.001);
    float scanBar = exp(-pow((frac(normY - CameraTime * 0.16) - 0.5) * 9.0, 2.0)) * (CameraNoiseStrength * 0.85);

    // Response curve with highlight protection
    float val = pow(max(luma, 1e-6), 1.15) * saturate(luma * 500.0) * 1.45;
    float compressed = val / (1.0 + 0.28 * val);

    float3 tint = GetMonitorTint(CameraTintMode);
    float3 camRgb = (compressed + scanBar * 0.16) * tint + pow(saturate(compressed), 3.2) * 0.25;
    camRgb += tint * (noiseDelta * 0.35 * lit.a);

    // Crisp horizontal CRT scanlines (2px period), Degrau 4 CCTV lens chromatic fringe & monitor vignette
    if (CameraScanlineStrength > 0.001)
    {
        float scan = 1.0 - CameraScanlineStrength * (0.5 + 0.5 * sin(input.ScreenPos.y * 3.14159265));
        camRgb *= scan;

        if (TargetSize.x > 1.0 && TargetSize.y > 1.0)
        {
            float2 uvScreen = input.ScreenPos / TargetSize;
            float2 d = (uvScreen - 0.5) * 2.0;
            float r2 = dot(d, d);

            // Subtle security-camera lens chromatic aberration toward screen edges + refresh-bar sync shift
            if (uvValid > 0.5 && (r2 > 0.16 || scanBar > 0.02))
            {
                float caAmt = (smoothstep(0.16, 1.4, r2) * 1.15 + scanBar * 2.4) * saturate(CameraScanlineStrength * 2.0);
                float2 caShift = du * (d.x * 1.4 * caAmt);
                float4 tShiftR = tex2Dgrad(SpriteSampler, input.TexCoord + caShift, du, dv);
                float4 tShiftB = tex2Dgrad(SpriteSampler, input.TexCoord - caShift, du, dv);
                float lR = dot((tShiftR * input.Color).rgb, float3(0.299, 0.587, 0.114));
                float lB = dot((tShiftB * input.Color).rgb, float3(0.299, 0.587, 0.114));
                float maskR = smoothstep(0.2, 0.7, tShiftR.a);
                float maskB = smoothstep(0.2, 0.7, tShiftB.a);
                camRgb.r = lerp(camRgb.r, camRgb.r + (lR - luma) * 0.75 * tint.r, maskR * 0.65);
                camRgb.b = lerp(camRgb.b, camRgb.b + (lB - luma) * 0.75 * tint.b, maskB * 0.65);
            }

            float vig = 1.0 - r2 * (CameraScanlineStrength * 0.38);
            camRgb *= saturate(vig);
        }
    }

    // Preserve BlendIdx.x <= 0 non-camera markers in original color
    float3 liveRgb = (input.BlendIdx.x > 0.0) ? camRgb : lit.rgb;

    // Smooth Fog-of-War for camera view
    float fogL = pow(max(luma, 1e-6), 0.82) * saturate(luma * 1000.0) * 0.52;
    float3 fogRgb = (SmoothWorldFog > 0.5)
        ? (fogL * lerp(float3(1.0, 1.0, 1.0), tint * 0.65, 0.35))
        : float3(fogL, fogL, fogL);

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
