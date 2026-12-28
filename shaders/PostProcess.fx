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
// =============================================================================
// UnderrailPerf - Degrau 1: Shader Model 3.0 Multi-Pass Revitalization Pipeline
//   Pass 1 (BrightPass):   Soft-knee quadratic bright extraction + chroma boost
//   Pass 2 (Downsample):   4-tap box filter (Half-Res -> Quarter-Res wide halo)
//   Pass 3 (GaussianBlur): Separable 9-tap Gaussian blur (used for Tight + Wide)
//   Pass 4 (Composite):    FXAA -> CAS Sharpening -> Dual-Scale Volumetric Bloom
//                          -> Light-Catching Underground Dust Haze -> ACES Filmic
//                          -> Vibrance & Split-Tone Grading -> Vignette
//                          -> Subtle Film Grain -> Interleaved Gradient Dither
// =============================================================================

sampler2D SceneSampler      : register(s0);
sampler2D BloomTightSampler : register(s1);
sampler2D BloomWideSampler  : register(s2);

float2 TexelSize;       // Source texture texel size (1.0 / srcW, 1.0 / srcH)
float2 DstTexelSize;    // Destination RT texel size (1.0 / dstW, 1.0 / dstH) for D3D9 half-pixel alignment
float2 BlurDirection;   // (1,0) for horizontal, (0,1) for vertical

// Bloom parameters (Dual-Scale: Tight Core + Wide Atmospheric Halo)
float EnableBloom;
float BloomThreshold;
float BloomSoftKnee;
float BloomIntensity;
float BloomWideIntensity;
float BloomRadius;

// Anti-Aliasing (0=Off, 1=FXAA Fast, 2=FXAA 3.11 HQ, 3=SMAA-Edge Iso), Sharpening, Clarity & Contact Shadows
float EnableFxaa;
float AntiAliasingMode;
float FxaaStrength;
float EnableSharpening;
float SharpenStrength;
float LocalClarity;
float ContactShadowStrength;
float LampFlickerStrength;

// Tone mapping, Vibrance & Underground Grading
float EnableToneMapping;
float Exposure;
float Contrast;
float Saturation;
float Vibrance;
float Gamma;
float AtmosphereStrength;
float3 ShadowTint;      // e.g. cool steel-blue (0.90, 0.97, 1.10)
float3 HighlightTint;   // e.g. warm industrial-amber (1.08, 1.01, 0.92)

// Underground Light-Catching Dust / Haze, Vignette, Grain & Dither
float EnableLightHaze;
float LightHazeStrength;
float EnableVignette;
float VignetteIntensity;
float VignetteSmoothness;
float FilmGrainStrength;
float EnableDither;
float FrameTime;

struct VSInput
{
    float3 Position : POSITION0;
    float2 TexCoord : TEXCOORD0;
};

struct VSOutput
{
    float4 Position : POSITION0;
    float2 TexCoord : TEXCOORD0;
};

VSOutput VS_Fullscreen(VSInput input)
{
    VSOutput output;
    // Direct3D 9 exact half-texel alignment: shift clip-space by (-1/dstW, +1/dstH)
    output.Position = float4(
        input.Position.x - DstTexelSize.x,
        input.Position.y + DstTexelSize.y,
        0.0,
        1.0);
    output.TexCoord = input.TexCoord;
    return output;
}

// -----------------------------------------------------------------------------
// Helper Functions
// -----------------------------------------------------------------------------
float GetLuma(float3 c)
{
    return dot(c, float3(0.2126, 0.7152, 0.0722));
}

// ACES Filmic Tone Mapping approximation (Krzysztof Narkowicz)
float3 ACESFilm(float3 x)
{
    float a = 2.51;
    float b = 0.03;
    float c = 2.43;
    float d = 0.59;
    float e = 0.14;
    return saturate((x * (a * x + b)) / (x * (c * x + d) + e));
}

// Interleaved Gradient Noise (Jorge Jimenez) - smooth anti-banding dither
float InterleavedGradientNoise(float2 pixelPos)
{
    float3 magic = float3(0.06711056, 0.00583715, 52.9829189);
    return frac(magic.z * frac(dot(pixelPos, magic.xy)));
}

// Smooth 2D value noise for drifting metro dust / atmospheric mist
float Hash21(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float SmoothNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = Hash21(i);
    float b = Hash21(i + float2(1.0, 0.0));
    float c = Hash21(i + float2(0.0, 1.0));
    float d = Hash21(i + float2(1.0, 1.0));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

// Mode 1: Lightweight edge-aware FXAA Fast (4 diagonal + center luma gradient)
float3 SampleWithFxaaFast(float2 uv, float3 center)
{
    float3 nw = tex2D(SceneSampler, uv + float2(-TexelSize.x, -TexelSize.y)).rgb;
    float3 ne = tex2D(SceneSampler, uv + float2( TexelSize.x, -TexelSize.y)).rgb;
    float3 sw = tex2D(SceneSampler, uv + float2(-TexelSize.x,  TexelSize.y)).rgb;
    float3 se = tex2D(SceneSampler, uv + float2( TexelSize.x,  TexelSize.y)).rgb;

    float lC  = GetLuma(center);
    float lNW = GetLuma(nw);
    float lNE = GetLuma(ne);
    float lSW = GetLuma(sw);
    float lSE = GetLuma(se);

    float lMin = min(lC, min(min(lNW, lNE), min(lSW, lSE)));
    float lMax = max(lC, max(max(lNW, lNE), max(lSW, lSE)));
    float range = lMax - lMin;

    // Skip flat or very low-contrast areas to keep pixel detail pristine
    if (range < max(0.045, lMax * 0.125))
        return center;

    float2 dir;
    dir.x = -((lNW + lNE) - (lSW + lSE));
    dir.y =  ((lNW + lSW) - (lNE + lSE));

    float dirReduce = max((lNW + lNE + lSW + lSE) * 0.03125, 0.0078125);
    float rcpDirMin = 1.0 / (min(abs(dir.x), abs(dir.y)) + dirReduce);
    dir = clamp(dir * rcpDirMin, float2(-4.0, -4.0), float2(4.0, 4.0)) * TexelSize;

    float3 rgbA = 0.5 * (
        tex2D(SceneSampler, uv + dir * (1.0 / 3.0 - 0.5)).rgb +
        tex2D(SceneSampler, uv + dir * (2.0 / 3.0 - 0.5)).rgb);

    float3 rgbB = rgbA * 0.5 + 0.25 * (
        tex2D(SceneSampler, uv + dir * -0.5).rgb +
        tex2D(SceneSampler, uv + dir *  0.5).rgb);

    float lB = GetLuma(rgbB);
    float3 aa = (lB < lMin || lB > lMax) ? rgbA : rgbB;
    return lerp(center, aa, saturate(FxaaStrength));
}

// Mode 2: FXAA 3.11 Quality (3x3 Sobel orientation + subpixel aliasing filter + bidirectional edge search)
float3 SampleWithFxaa311Hq(float2 uv, float3 center)
{
    float lM  = GetLuma(center);
    float lN  = GetLuma(tex2D(SceneSampler, uv + float2(0.0, -TexelSize.y)).rgb);
    float lS  = GetLuma(tex2D(SceneSampler, uv + float2(0.0,  TexelSize.y)).rgb);
    float lW  = GetLuma(tex2D(SceneSampler, uv + float2(-TexelSize.x, 0.0)).rgb);
    float lE  = GetLuma(tex2D(SceneSampler, uv + float2( TexelSize.x, 0.0)).rgb);

    float lMin = min(lM, min(min(lN, lS), min(lW, lE)));
    float lMax = max(lM, max(max(lN, lS), max(lW, lE)));
    float range = lMax - lMin;

    if (range < max(0.0312, lMax * 0.125))
        return center;

    float lNW = GetLuma(tex2D(SceneSampler, uv + float2(-TexelSize.x, -TexelSize.y)).rgb);
    float lNE = GetLuma(tex2D(SceneSampler, uv + float2( TexelSize.x, -TexelSize.y)).rgb);
    float lSW = GetLuma(tex2D(SceneSampler, uv + float2(-TexelSize.x,  TexelSize.y)).rgb);
    float lSE = GetLuma(tex2D(SceneSampler, uv + float2( TexelSize.x,  TexelSize.y)).rgb);

    float lNS = lN + lS;
    float lWE = lW + lE;
    float lNWNE = lNW + lNE;
    float lSWSE = lSW + lSE;
    float lNWSW = lNW + lSW;
    float lNESE = lNE + lSE;

    // Subpixel aliasing factor (tames 1px shimmering on grates/fences/fine tiles)
    float subpixRcp = saturate(abs((2.0 * (lNS + lWE) + lNWNE + lSWSE) * (1.0 / 12.0) - lM) / range);
    float subpix = (-2.0 * subpixRcp + 3.0) * subpixRcp * subpixRcp;
    float subpixOffset = subpix * subpix * 0.70;

    // Determine horizontal vs vertical edge orientation
    float edgeH = abs(-2.0 * lW + lNWSW) + abs(-2.0 * lM + lNS) * 2.0 + abs(-2.0 * lE + lNESE);
    float edgeV = abs(-2.0 * lN + lNWNE) + abs(-2.0 * lM + lWE) * 2.0 + abs(-2.0 * lS + lSWSE);
    bool isHoriz = (edgeH >= edgeV);

    float l1 = isHoriz ? lN : lW;
    float l2 = isHoriz ? lS : lE;
    float grad1 = abs(l1 - lM);
    float grad2 = abs(l2 - lM);

    float stepLen = isHoriz ? TexelSize.y : TexelSize.x;
    float lLocalAvg;
    if (grad1 >= grad2)
    {
        stepLen = -stepLen;
        lLocalAvg = 0.5 * (l1 + lM);
    }
    else
    {
        lLocalAvg = 0.5 * (l2 + lM);
    }
    float gradScaled = 0.25 * max(grad1, grad2);

    float2 curUv = uv;
    if (isHoriz) curUv.y += stepLen * 0.5;
    else         curUv.x += stepLen * 0.5;

    float2 off = isHoriz ? float2(TexelSize.x, 0.0) : float2(0.0, TexelSize.y);
    float2 uv1 = curUv - off;
    float2 uv2 = curUv + off;

    float lEnd1 = GetLuma(tex2D(SceneSampler, uv1).rgb) - lLocalAvg;
    float lEnd2 = GetLuma(tex2D(SceneSampler, uv2).rgb) - lLocalAvg;
    bool reached1 = abs(lEnd1) >= gradScaled;
    bool reached2 = abs(lEnd2) >= gradScaled;

    // Progressive 4-step edge tangent search (covers long isometric stair-steps)
    [unroll]
    for (int s = 0; s < 3; s++)
    {
        float mult = (s == 0) ? 1.5 : ((s == 1) ? 2.0 : 4.0);
        if (!reached1)
        {
            uv1 -= off * mult;
            lEnd1 = GetLuma(tex2D(SceneSampler, uv1).rgb) - lLocalAvg;
            reached1 = abs(lEnd1) >= gradScaled;
        }
        if (!reached2)
        {
            uv2 += off * mult;
            lEnd2 = GetLuma(tex2D(SceneSampler, uv2).rgb) - lLocalAvg;
            reached2 = abs(lEnd2) >= gradScaled;
        }
    }

    float d1 = isHoriz ? (uv.x - uv1.x) : (uv.y - uv1.y);
    float d2 = isHoriz ? (uv2.x - uv.x) : (uv2.y - uv.y);
    bool isDir1 = (d1 < d2);
    float dMin = min(d1, d2);
    float span = max(d1 + d2, 1e-5);

    bool isLumaCenterSmaller = lM < lLocalAvg;
    bool correctVar = ((isDir1 ? lEnd1 : lEnd2) < 0.0) != isLumaCenterSmaller;
    float edgeOffset = correctVar ? (0.5 - dMin / span) : 0.0;

    float finalOffset = max(edgeOffset, subpixOffset);
    float2 finalUv = uv;
    if (isHoriz) finalUv.y += finalOffset * stepLen;
    else         finalUv.x += finalOffset * stepLen;

    float3 aa = tex2D(SceneSampler, finalUv).rgb;
    return lerp(center, aa, saturate(FxaaStrength));
}

// Mode 3: SMAA-Edge Isometric (Luma + Chroma edge detection + 2:1 isometric diagonal smoothing)
float3 SampleWithSmaaIso(float2 uv, float3 center)
{
    float3 cN  = tex2D(SceneSampler, uv + float2(0.0, -TexelSize.y)).rgb;
    float3 cS  = tex2D(SceneSampler, uv + float2(0.0,  TexelSize.y)).rgb;
    float3 cW  = tex2D(SceneSampler, uv + float2(-TexelSize.x, 0.0)).rgb;
    float3 cE  = tex2D(SceneSampler, uv + float2( TexelSize.x, 0.0)).rgb;

    // Max-channel chroma+luma delta catches colored edges (red pipes, green consoles, blue walls)
    float3 dN3 = abs(center - cN); float dN = max(dN3.r, max(dN3.g, dN3.b));
    float3 dS3 = abs(center - cS); float dS = max(dS3.r, max(dS3.g, dS3.b));
    float3 dW3 = abs(center - cW); float dW = max(dW3.r, max(dW3.g, dW3.b));
    float3 dE3 = abs(center - cE); float dE = max(dE3.r, max(dE3.g, dE3.b));

    float maxDelta = max(max(dN, dS), max(dW, dE));
    if (maxDelta < 0.055)
        return center;

    // Sample 2:1 isometric diagonal slopes (Underrail's exact wall/floor/railing geometry!)
    float3 cIso1A = tex2D(SceneSampler, uv + float2(-2.0 * TexelSize.x, -TexelSize.y)).rgb;
    float3 cIso1B = tex2D(SceneSampler, uv + float2( 2.0 * TexelSize.x,  TexelSize.y)).rgb;
    float3 cIso2A = tex2D(SceneSampler, uv + float2( 2.0 * TexelSize.x, -TexelSize.y)).rgb;
    float3 cIso2B = tex2D(SceneSampler, uv + float2(-2.0 * TexelSize.x,  TexelSize.y)).rgb;

    float3 cNW = tex2D(SceneSampler, uv + float2(-TexelSize.x, -TexelSize.y)).rgb;
    float3 cNE = tex2D(SceneSampler, uv + float2( TexelSize.x, -TexelSize.y)).rgb;
    float3 cSW = tex2D(SceneSampler, uv + float2(-TexelSize.x,  TexelSize.y)).rgb;
    float3 cSE = tex2D(SceneSampler, uv + float2( TexelSize.x,  TexelSize.y)).rgb;

    // Measure continuity along each candidate edge direction (lower diff = stronger tangent continuity)
    float errH    = length(cW - cE);
    float errV    = length(cN - cS);
    float errIso1 = length(cIso1A - cIso1B) * 0.88 + length(cNW - cSE) * 0.12;
    float errIso2 = length(cIso2A - cIso2B) * 0.88 + length(cNE - cSW) * 0.12;

    float wH    = 1.0 / (errH    + 0.035);
    float wV    = 1.0 / (errV    + 0.035);
    float wIso1 = 1.0 / (errIso1 + 0.035);
    float wIso2 = 1.0 / (errIso2 + 0.035);

    // Sub-pixel edge-tangent filter weighted strongly toward the cleanest continuous edge
    float3 dirH    = 0.5 * (cW + cE);
    float3 dirV    = 0.5 * (cN + cS);
    float3 dirIso1 = 0.25 * (cIso1A + cIso1B + cNW + cSE);
    float3 dirIso2 = 0.25 * (cIso2A + cIso2B + cNE + cSW);

    // Raise weights to 3rd power to lock tightly onto the winning edge without cross-blurring
    float pH    = wH * wH * wH;
    float pV    = wV * wV * wV;
    float pIso1 = wIso1 * wIso1 * wIso1;
    float pIso2 = wIso2 * wIso2 * wIso2;
    float pSum  = pH + pV + pIso1 + pIso2 + 1e-5;

    float3 blended = (dirH * pH + dirV * pV + dirIso1 * pIso1 + dirIso2 * pIso2) / pSum;

    // Clamp to 3x3 local neighborhood bounds to guarantee zero ringing or color bleed
    float3 mn = min(center, min(min(cN, cS), min(cW, cE)));
    float3 mx = max(center, max(max(cN, cS), max(cW, cE)));
    blended = clamp(blended, mn, mx);

    float edgeMask = smoothstep(0.055, 0.24, maxDelta);
    return lerp(center, blended, saturate(FxaaStrength) * edgeMask * 0.85);
}

float3 ApplyAntiAliasing(float2 uv, float3 center)
{
    if (EnableFxaa < 0.5 || AntiAliasingMode < 0.5 || FxaaStrength <= 0.001)
        return center;
    if (AntiAliasingMode < 1.5)
        return SampleWithFxaaFast(uv, center);
    if (AntiAliasingMode < 2.5)
        return SampleWithFxaa311Hq(uv, center);
    return SampleWithSmaaIso(uv, center);
}

// -----------------------------------------------------------------------------
// Pass 1: Bright-Pass Extraction (4-tap box + soft-knee quadratic threshold)
// -----------------------------------------------------------------------------
float4 PS_BrightPass(float2 uv : TEXCOORD0) : COLOR0
{
    float2 off = TexelSize * 0.5;
    float3 c0 = tex2D(SceneSampler, uv + float2(-off.x, -off.y)).rgb;
    float3 c1 = tex2D(SceneSampler, uv + float2( off.x, -off.y)).rgb;
    float3 c2 = tex2D(SceneSampler, uv + float2(-off.x,  off.y)).rgb;
    float3 c3 = tex2D(SceneSampler, uv + float2( off.x,  off.y)).rgb;
    float3 color = (c0 + c1 + c2 + c3) * 0.25;

    float brightness = max(color.r, max(color.g, color.b));
    float knee = BloomThreshold * BloomSoftKnee + 1e-4;
    float soft = brightness - BloomThreshold + knee;
    soft = clamp(soft, 0.0, 2.0 * knee);
    soft = (soft * soft) / (4.0 * knee + 1e-4);

    float contrib = max(soft, brightness - BloomThreshold) / max(brightness, 1e-4);
    contrib = saturate(contrib);

    // Favor colorful emissives (Psi cyan/violet, terminals green, plasma/fire amber)
    float luma = GetLuma(color);
    float chroma = saturate(length(color - luma) * 1.45);
    float3 bloom = color * contrib * (0.85 + chroma * 0.55);

    return float4(bloom, 1.0);
}

// -----------------------------------------------------------------------------
// Pass 2: 4-Tap Box Downsample (Half-Res -> Quarter-Res for Wide Halo)
// -----------------------------------------------------------------------------
float4 PS_Downsample(float2 uv : TEXCOORD0) : COLOR0
{
    float2 off = TexelSize;
    float3 c0 = tex2D(SceneSampler, uv + float2(-off.x, -off.y)).rgb;
    float3 c1 = tex2D(SceneSampler, uv + float2( off.x, -off.y)).rgb;
    float3 c2 = tex2D(SceneSampler, uv + float2(-off.x,  off.y)).rgb;
    float3 c3 = tex2D(SceneSampler, uv + float2( off.x,  off.y)).rgb;
    return float4((c0 + c1 + c2 + c3) * 0.25, 1.0);
}

// -----------------------------------------------------------------------------
// Pass 3: Separable 9-Tap Gaussian Blur (used for both Tight & Wide Bloom)
// -----------------------------------------------------------------------------
float4 PS_GaussianBlur(float2 uv : TEXCOORD0) : COLOR0
{
    float2 stepUv = BlurDirection * TexelSize * BloomRadius;

    float3 acc = tex2D(SceneSampler, uv).rgb * 0.204164;
    acc += tex2D(SceneSampler, uv + stepUv * 1.407333).rgb * 0.304005;
    acc += tex2D(SceneSampler, uv - stepUv * 1.407333).rgb * 0.304005;
    acc += tex2D(SceneSampler, uv + stepUv * 3.294215).rgb * 0.093913;
    acc += tex2D(SceneSampler, uv - stepUv * 3.294215).rgb * 0.093913;

    return float4(acc, 1.0);
}

// -----------------------------------------------------------------------------
// Pass 4: Final Composite (FXAA + CAS + Dual Bloom + Light Haze + ACES + Grading + Vignette + Grain + Dither)
// -----------------------------------------------------------------------------
float4 PS_Composite(float2 uv : TEXCOORD0) : COLOR0
{
    float3 center = tex2D(SceneSampler, uv).rgb;
    float3 baseColor = ApplyAntiAliasing(uv, center);

    float3 color = baseColor;

    // 1. Contrast-Adaptive Sharpening (CAS-inspired 5-tap)
    if (EnableSharpening > 0.5 && SharpenStrength > 0.001)
    {
        float3 n = tex2D(SceneSampler, uv + float2(0.0, -TexelSize.y)).rgb;
        float3 s = tex2D(SceneSampler, uv + float2(0.0,  TexelSize.y)).rgb;
        float3 w = tex2D(SceneSampler, uv + float2(-TexelSize.x, 0.0)).rgb;
        float3 e = tex2D(SceneSampler, uv + float2( TexelSize.x, 0.0)).rgb;

        float3 mn = min(baseColor, min(min(n, s), min(w, e)));
        float3 mx = max(baseColor, max(max(n, s), max(w, e)));

        float3 rcpMax = 1.0 / max(mx, float3(0.001, 0.001, 0.001));
        float3 amp = sqrt(saturate(min(mn, 1.0 - mx) * rcpMax));

        float peak = -1.0 / lerp(8.0, 4.8, saturate(SharpenStrength));
        float3 weight = amp * peak;
        float3 rcpWeight = 1.0 / (1.0 + 4.0 * weight);

        float3 sharp = saturate((baseColor + (n + s + w + e) * weight) * rcpWeight);
        color = lerp(baseColor, sharp, saturate(SharpenStrength));
    }

    // 1b. Photorealistic Local Micro-Contrast / Clarity (enhances 3D material depth without haloing)
    if (LocalClarity > 0.001)
    {
        float2 off2 = TexelSize * 2.25;
        float3 avgLocal = 0.25 * (
            tex2D(SceneSampler, uv + float2(-off2.x, -off2.y)).rgb +
            tex2D(SceneSampler, uv + float2( off2.x, -off2.y)).rgb +
            tex2D(SceneSampler, uv + float2(-off2.x,  off2.y)).rgb +
            tex2D(SceneSampler, uv + float2( off2.x,  off2.y)).rgb);

        float lCur = GetLuma(color);
        float lAvg = GetLuma(avgLocal);
        float diff = clamp(lCur - lAvg, -0.18, 0.18);
        // Protect deep shadows (fog of war) and bright specular highlights from clipping
        float midMask = smoothstep(0.02, 0.16, lCur) * (1.0 - smoothstep(0.76, 0.98, lCur));
        color = saturate(color + color * (diff * LocalClarity * 1.45 * midMask));
    }

    // 1c. Degrau 4: Screen-Space 2D Micro-SSAO / Contact Shadows
    // Grounds walls, crates, furniture & characters into the floor by darkening subtle recessed
    // luminance cavities (with isometric upward bias), while keeping lights & Fog-of-War pristine.
    if (ContactShadowStrength > 0.001)
    {
        float lC = GetLuma(color);
        float litMask = smoothstep(0.03, 0.16, lC) * (1.0 - smoothstep(0.62, 0.90, lC));
        if (litMask > 0.001)
        {
            float2 r1 = TexelSize * 2.8;
            float2 r2 = TexelSize * 6.5;

            // Inner ring (tight wall seams & floor grates) + outer ring (soft contact occlusion)
            float lN1 = GetLuma(tex2D(SceneSampler, uv + float2( 0.0, -r1.y)).rgb);
            float lS1 = GetLuma(tex2D(SceneSampler, uv + float2( 0.0,  r1.y)).rgb);
            float lW1 = GetLuma(tex2D(SceneSampler, uv + float2(-r1.x,  0.0)).rgb);
            float lE1 = GetLuma(tex2D(SceneSampler, uv + float2( r1.x,  0.0)).rgb);

            float lNW2 = GetLuma(tex2D(SceneSampler, uv + float2(-r2.x, -r2.y)).rgb);
            float lNE2 = GetLuma(tex2D(SceneSampler, uv + float2( r2.x, -r2.y)).rgb);
            float lSW2 = GetLuma(tex2D(SceneSampler, uv + float2(-r2.x,  r2.y)).rgb);
            float lSE2 = GetLuma(tex2D(SceneSampler, uv + float2( r2.x,  r2.y)).rgb);

            // Asymmetric isometric weighting (stronger upward bias for bases of walls/objects)
            float avgInner = (lN1 * 1.35 + lS1 * 0.75 + lW1 * 0.95 + lE1 * 0.95) * 0.25;
            float avgOuter = (lNW2 * 1.25 + lNE2 * 1.25 + lSW2 * 0.75 + lSE2 * 0.75) * 0.25;

            // Cavity-only occlusion: only darken pixels recessed relative to surroundings (never darkens bright edges)
            float cavInner = smoothstep(0.012, 0.22, max(0.0, avgInner - lC));
            float cavOuter = smoothstep(0.020, 0.28, max(0.0, avgOuter - lC));
            float occlusion = saturate(cavInner * 0.62 + cavOuter * 0.38) * litMask * saturate(ContactShadowStrength);

            // Subtle cool-tinted ambient occlusion keeps shadows rich instead of flat gray
            float3 aoTint = lerp(float3(1.0, 1.0, 1.0), float3(0.56, 0.60, 0.68), occlusion * 0.68);
            color *= aoTint;
        }
    }

    // 2. Dual-Scale Volumetric Bloom (Tight Core + Wide Atmospheric Halo + Optional Organic Lamp Flicker)
    float3 bloomWide = float3(0.0, 0.0, 0.0);
    if (EnableBloom > 0.5 && (BloomIntensity > 0.001 || BloomWideIntensity > 0.001))
    {
        float3 bloomTight = tex2D(BloomTightSampler, uv).rgb * BloomIntensity;
        bloomWide = tex2D(BloomWideSampler, uv).rgb;
        float3 bloomTotal = bloomTight + bloomWide * BloomWideIntensity;

        // Degrau 4: Spatially varying subtle organic flicker on light sources / warm lamps
        if (LampFlickerStrength > 0.001)
        {
            float spatialPhase = SmoothNoise(uv * float2(4.2, 2.8)) * 6.2831853;
            float wave = sin(FrameTime * 5.3 + spatialPhase) * 0.45
                       + sin(FrameTime * 11.7 + spatialPhase * 1.7) * 0.35
                       + sin(FrameTime * 23.1 + spatialPhase * 2.9) * 0.20;
            // Emphasize warm/bright emissive light pools (lamps, fire, flickering tubes)
            float warmth = saturate((bloomTotal.r - bloomTotal.b) * 1.6 + 0.55);
            float flickerMod = 1.0 + wave * 0.14 * saturate(LampFlickerStrength) * warmth;
            bloomTotal *= flickerMod;
            bloomWide  *= flickerMod;
        }

        // Soft-screen blend preserves color saturation inside bright glows
        color = color + bloomTotal * (1.0 - saturate(color * 0.38));
    }

    // 3. Subtle Animated Underground Dust / Mist catching light around blooms & lamps
    if (EnableLightHaze > 0.5 && LightHazeStrength > 0.001)
    {
        float t = FrameTime * 0.14;
        float2 p1 = uv * float2(11.0, 7.0) + float2(t * 0.7, -t * 0.35);
        float2 p2 = uv * float2(23.0, 15.0) + float2(-t * 0.45, -t * 0.65);
        float mist = SmoothNoise(p1) * 0.62 + SmoothNoise(p2) * 0.38;
        mist = smoothstep(0.32, 0.86, mist);

        // Catch light primarily around emissive halos & lit areas (keeps black fog-of-war pure dark!)
        float sceneLit = smoothstep(0.03, 0.32, GetLuma(color));
        float3 lightCarrier = bloomWide * 1.4 + color * 0.25;
        color += lightCarrier * mist * sceneLit * LightHazeStrength;
    }

    // 4. ACES Filmic Tone Mapping + Split-Tone Underground Color Grading + Vibrance
    if (EnableToneMapping > 0.5)
    {
        color *= Exposure;

        // Split-tone atmospheric grading (cool deep shadows, warm industrial highlights)
        if (AtmosphereStrength > 0.001)
        {
            float l = GetLuma(color);
            float3 grade = lerp(ShadowTint, HighlightTint, smoothstep(0.08, 0.82, l));
            color *= lerp(float3(1.0, 1.0, 1.0), grade, AtmosphereStrength);
        }

        // ACES Filmic curve blended cleanly to add depth without crushing UI/tiles
        float3 aces = ACESFilm(color * 1.12);
        color = lerp(saturate(color), aces, 0.48);

        // Contrast around mid-grey
        color = saturate((color - 0.5) * Contrast + 0.5);

        // Smart Vibrance (boosts muted colors more than already-vivid colors)
        if (abs(Vibrance) > 0.001)
        {
            float cMax = max(color.r, max(color.g, color.b));
            float cMin = min(color.r, min(color.g, color.b));
            float curSat = cMax - cMin;
            float vibAmount = Vibrance * (1.0 - saturate(curSat * 1.5));
            float lumaV = GetLuma(color);
            color = saturate(lerp(float3(lumaV, lumaV, lumaV), color, 1.0 + vibAmount));
        }

        // Global Saturation
        float luma = GetLuma(color);
        color = saturate(lerp(float3(luma, luma, luma), color, Saturation));

        // Gamma
        color = pow(max(color, 1e-5), 1.0 / max(Gamma, 0.1));
    }

    // 5. Subtle Atmospheric Vignette
    if (EnableVignette > 0.5 && VignetteIntensity > 0.001)
    {
        float2 centered = uv * 2.0 - 1.0;
        float dist = dot(centered, centered);
        float vig = smoothstep(1.68, 1.68 - VignetteSmoothness * 1.25, dist);
        color *= lerp(1.0 - VignetteIntensity, 1.0, vig);
    }

    // 6. Optional Subtle Analog Film Grain (weighted toward mid/dark tones, avoids pure black)
    float2 pixelPos = uv / max(TexelSize, float2(1e-5, 1e-5));
    if (FilmGrainStrength > 0.001)
    {
        float gNoise = InterleavedGradientNoise(pixelPos + frac(FrameTime * 17.3) * 191.0) - 0.5;
        float l = GetLuma(color);
        float grainMask = smoothstep(0.015, 0.12, l) * (1.0 - smoothstep(0.75, 1.0, l) * 0.6);
        color += gNoise * FilmGrainStrength * grainMask;
    }

    // 7. Anti-Banding Interleaved Gradient Dither (eliminates dark cave gradient steps)
    if (EnableDither > 0.5)
    {
        float dNoise = InterleavedGradientNoise(pixelPos) - 0.5;
        color += (dNoise / 255.0) * 1.5;
    }

    return float4(saturate(color), 1.0);
}

technique BrightPass
{
    pass P0
    {
        VertexShader = compile vs_3_0 VS_Fullscreen();
        PixelShader  = compile ps_3_0 PS_BrightPass();
    }
}

technique Downsample
{
    pass P0
    {
        VertexShader = compile vs_3_0 VS_Fullscreen();
        PixelShader  = compile ps_3_0 PS_Downsample();
    }
}

technique GaussianBlur
{
    pass P0
    {
        VertexShader = compile vs_3_0 VS_Fullscreen();
        PixelShader  = compile ps_3_0 PS_GaussianBlur();
    }
}

technique Composite
{
    pass P0
    {
        VertexShader = compile vs_3_0 VS_Fullscreen();
        PixelShader  = compile ps_3_0 PS_Composite();
    }
}
