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
// UnderrailPerf - Degrau 2: World Shader Revitalization (LocaleOmniShader SM 3.0)
// Replaces Underrail's vanilla ps_2_0 LocaleOmniShader.xnb while preserving 100%
// of vanilla vertex semantics, depth-buffer cutaways, premultiplied alpha, and
// Fog-of-War gameplay readability.
//
// Upgrades (all live-tunable via Insert menu & hot-reloadable via F11):
//   1. Procedural 2D Micro-Relief Normal Mapping (ddx/ddy Sobel height gradient
//      lit by Underrail's real-time per-vertex light gradient + isometric key)
//   2. Per-Pixel Micro-AO / Cavity Depth (carves brick mortar, grates & seams)
//   3. Dynamic Light-Driven Specular Sheen (metallic/wet bevel gleam tinted by
//      each local light source color; zero shine in unlit shadow)
//   4. Smooth Banding-Free Fog-of-War (removes vanilla's 26-step floor() banding)
//   5. Filmic Interleaved Gradient Noise Cutaway Dissolve (replaces blocky 4x4
//      Bayer checkerboard on occluding walls while preserving depth-buffer clip)
// ============================================================================

float4x4 MatrixTransform;
float4x4 DitherThresholdMatrix;
float2   TargetSize;

// Live UnderrailPerf Degrau 2 uniforms (updated per-batch by SpriteBatchOptimizer)
float WorldShaderEnabled    = 1.0;
float WorldBumpStrength     = 0.85;
float WorldSpecularStrength = 0.34;
float WorldReliefDepth      = 0.28;
float WorldLightingContrast = 0.18;
float SmoothWorldFog        = 1.0;
float SmoothWorldDither     = 1.0;

sampler2D SpriteSampler : register(s0);

struct VSInput
{
    float4 Position : POSITION0;
    float4 Color    : COLOR0;
    float2 TexCoord : TEXCOORD0;
    float2 Extra    : NORMAL0;       // x = cutaway opacity (0..1), y = LOS vision mix (0=FogOfWar, 1=Visible)
    float4 BlendIdx : BLENDINDICES0; // preserved for contract compatibility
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
    // Match vanilla Bayer [1/17..16/17] range so Extra.x == 1.0 is NEVER clipped
    return lerp(0.04, 0.96, n);
}

float GetStraightLuma(float4 texSample)
{
    float l = dot(texSample.rgb, float3(0.299, 0.587, 0.114));
    return l / max(texSample.a, 0.08);
}

float4 PS_Main(VSOutput input) : COLOR0
{
    // ------------------------------------------------------------------------
    // 1. Cutaway / Occlusion Dither Clip (preserves exact depth-buffer sorting)
    //    Vanilla formula: clip((Extra.x + 0.25) * 0.8 - threshold)
    // ------------------------------------------------------------------------
    float ditherLevel = (input.Extra.x + 0.25) * 0.8;
    if (ditherLevel < 0.985)
    {
        float threshold = (WorldShaderEnabled > 0.5 && SmoothWorldDither > 0.5)
            ? SampleIGN(input.ScreenPos)
            : SampleBayer4x4(input.ScreenPos);
        clip(ditherLevel - threshold);
    }

    // ------------------------------------------------------------------------
    // 2. Base Sprite Sample & Vertex Dynamic Lighting
    // ------------------------------------------------------------------------
    float4 tex = tex2D(SpriteSampler, input.TexCoord);
    float4 lit = tex * input.Color;

    // Early exact-vanilla path when Degrau 2 world shader is toggled OFF
    if (WorldShaderEnabled < 0.5)
    {
        float avgV = (lit.r + lit.g + lit.b) * 0.333333343;
        float liftedV = pow(max(avgV, 1e-6), 0.8) * saturate(avgV * 1000.0);
        float steppedV = floor(liftedV * 26.4);
        float4 fogVanilla = float4(steppedV * float3(0.0229166672, 0.020833334, 0.0187500007), lit.a);
        return lerp(fogVanilla, lit, input.Extra.y);
    }

    // Screen-space derivatives MUST be computed outside divergent alpha branches
    float2 du = ddx(input.TexCoord);
    float2 dv = ddy(input.TexCoord);
    float vLuma = dot(input.Color.rgb, float3(0.299, 0.587, 0.114));
    float2 lightGrad = float2(ddx(vLuma), ddy(vLuma));

    // Only apply 3D surface relief to sufficiently opaque sprite interiors
    // (keeps transparent borders, soft smoke, shadow decals & additive glows 100% artifact-free)
    float duLen = length(du);
    float dvLen = length(dv);
    float uvValid = step(1e-6, duLen) * step(1e-6, dvLen) * step(duLen, 0.06) * step(dvLen, 0.06);
    float opaqueMask = smoothstep(0.18, 0.65, tex.a) * smoothstep(0.12, 0.40, input.Color.a) * uvValid;

    float3 shadedRgb = lit.rgb;

    // ------------------------------------------------------------------------
    // 3. Procedural 2D Micro-Relief Normal Map + Cavity Micro-AO + Specular
    // ------------------------------------------------------------------------
    if (opaqueMask > 0.001 && (WorldBumpStrength > 0.001 || WorldSpecularStrength > 0.001 || WorldReliefDepth > 0.001))
    {
        float hC = GetStraightLuma(tex);

        // Sample 4 cardinal neighbors using explicit derivatives (100% ps_3_0 flow-control safe)
        float4 tL = tex2Dgrad(SpriteSampler, input.TexCoord - du, du, dv);
        float4 tR = tex2Dgrad(SpriteSampler, input.TexCoord + du, du, dv);
        float4 tU = tex2Dgrad(SpriteSampler, input.TexCoord - dv, du, dv);
        float4 tD = tex2Dgrad(SpriteSampler, input.TexCoord + dv, du, dv);

        // Fade neighbor height back to center near transparent sprite silhouettes
        // so edges never develop dark/bright outlines
        float hL = lerp(hC, GetStraightLuma(tL), smoothstep(0.20, 0.70, tL.a));
        float hR = lerp(hC, GetStraightLuma(tR), smoothstep(0.20, 0.70, tR.a));
        float hU = lerp(hC, GetStraightLuma(tU), smoothstep(0.20, 0.70, tU.a));
        float hD = lerp(hC, GetStraightLuma(tD), smoothstep(0.20, 0.70, tD.a));

        // Surface normal from central height differences
        float gx = clamp(hL - hR, -0.50, 0.50);
        float gy = clamp(hU - hD, -0.50, 0.50);
        float bumpScale = WorldBumpStrength * 3.1 * opaqueMask;
        float3 N = normalize(float3(gx * bumpScale, gy * bumpScale, 1.0));

        // Combine isometric upper-left key light with real-time per-vertex light gradient
        float2 dynLight = clamp(lightGrad * 20.0, -0.55, 0.55);
        float3 L = normalize(float3(-0.36 + dynLight.x, -0.54 + dynLight.y, 0.76));

        // Relative diffuse micro-relief (neutral flat pixel == 1.0)
        float ndotl = saturate(dot(N, L));
        float relief = clamp(ndotl / max(L.z, 0.38), 0.68, 1.35);

        // Local cavity / crevice micro-AO (darkens mortar/cracks, gently lifts raised edges)
        float avgNbr = 0.25 * (hL + hR + hU + hD);
        float cavity = clamp(hC - avgNbr, -0.26, 0.26);
        float microAo = 1.0 + cavity * WorldReliefDepth * 1.65 * opaqueMask;

        shadedRgb *= (relief * microAo);

        // Dynamic light-driven bevel/metallic specular sheen
        if (WorldSpecularStrength > 0.001)
        {
            float3 H = normalize(L + float3(0.0, 0.0, 1.0));
            float spec = pow(saturate(dot(N, H)), 22.0);
            float baseSpec = pow(saturate(H.z), 22.0);
            float facetSpec = max(0.0, spec - baseSpec * 0.78);

            // Modulate by real incoming light strength & material reflectance
            // Unlit shadows stay matte; surfaces bathed in lamps/fire/psi gleam subtly
            float lightPower = smoothstep(0.14, 0.85, vLuma);
            float matReflect = smoothstep(0.20, 0.80, hC);
            float3 lightTint = input.Color.rgb / max(vLuma, 0.08);
            lightTint = lerp(float3(1.0, 1.0, 1.0), saturate(lightTint), 0.70);

            // Multiply by lit.a to stay strictly premultiplied-alpha safe!
            shadedRgb += lightTint * (facetSpec * WorldSpecularStrength * 0.90 * lightPower * matReflect * opaqueMask * lit.a);
        }
    }

    // ------------------------------------------------------------------------
    // 4. Subtle Per-Tile Dynamic Lighting Depth (live vision areas)
    // ------------------------------------------------------------------------
    if (WorldLightingContrast > 0.001 && lit.a > 0.001)
    {
        // Work in straight space briefly to shape shadow/light falloff cleanly
        float3 straight = shadedRgb / max(lit.a, 0.001);
        float l = dot(straight, float3(0.299, 0.587, 0.114));
        // Gentle S-curve lift on bright pools & slight grounding on mid-shadows
        float curve = lerp(1.0, lerp(0.90, 1.12, smoothstep(0.06, 0.72, l)), WorldLightingContrast * opaqueMask);
        shadedRgb = (straight * curve) * lit.a;
    }

    // ------------------------------------------------------------------------
    // 5. Fog-of-War / Out-of-LOS Explored Areas (Extra.y == 0 -> Fog, 1 -> Live)
    // ------------------------------------------------------------------------
    float3 fogRgb;
    if (SmoothWorldFog > 0.5)
    {
        float avgS = dot(shadedRgb, float3(0.299, 0.587, 0.114));
        float liftedS = pow(max(avgS, 1e-6), 0.82) * saturate(avgS * 1000.0);
        // Smooth atmospheric sepia-slate memory vision matching vanilla brightness
        fogRgb = liftedS * float3(0.57, 0.535, 0.495);
        // Retain subtle 14% desaturated color cue for richer map readability
        fogRgb = lerp(fogRgb, shadedRgb * 0.52, 0.14);
    }
    else
    {
        float avgV = (shadedRgb.r + shadedRgb.g + shadedRgb.b) * 0.333333343;
        float liftedV = pow(max(avgV, 1e-6), 0.8) * saturate(avgV * 1000.0);
        float steppedV = floor(liftedV * 26.4);
        fogRgb = steppedV * float3(0.0229166672, 0.020833334, 0.0187500007);
    }

    float3 finalRgb = lerp(fogRgb, shadedRgb, input.Extra.y);
    return float4(finalRgb, lit.a);
}

technique LocaleOmniShader
{
    pass Pass0
    {
        VertexShader = compile vs_3_0 VS_Main();
        PixelShader  = compile ps_3_0 PS_Main();
    }
}
