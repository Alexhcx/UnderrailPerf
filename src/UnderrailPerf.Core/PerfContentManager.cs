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
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace UnderrailPerf.Core
{
    /// <summary>
    /// Drop-in replacement for Underrail's custom ContentManager (ewl @ 0x0041c9bd).
    /// Intercepts Texture2D and Effect loads to support external HD PNG/JPG textures
    /// in Mods\Textures\ and custom HLSL shaders in Mods\Shaders\ without modifying .xnb files.
    /// </summary>
    public sealed class PerfContentManager : ContentManager
    {
        private readonly ModConfig _config;
        private readonly string _texturesDir;
        private readonly string _fallbackTexturesDir;
        private readonly string _shadersDir;
        private readonly GraphicsDevice _graphicsDevice;

        // Optional RAM alpha-mask cache for overridden HD textures
        private readonly Dictionary<Texture2D, byte[]> _alphaMaskCache = new Dictionary<Texture2D, byte[]>();

        public int OverriddenTextureCount { get; private set; }
        public int OverriddenShaderCount { get; private set; }
        public int TotalLoads { get; private set; }

        public PerfContentManager(IServiceProvider serviceProvider, string rootDirectory, GraphicsDevice gd, string modRootDir, ModConfig config, string gameDir = null)
            : base(serviceProvider, rootDirectory)
        {
            _graphicsDevice = gd;
            _config = config;
            _texturesDir = Path.Combine(Path.Combine(modRootDir, "Mods"), "Textures");
            _shadersDir = Path.Combine(Path.Combine(modRootDir, "Mods"), "Shaders");
            if (!string.IsNullOrEmpty(gameDir))
            {
                string gameTex = Path.Combine(Path.Combine(gameDir, "Mods"), "Textures");
                if (!string.Equals(gameTex.TrimEnd('\\', '/'), _texturesDir.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    _fallbackTexturesDir = gameTex;
            }
        }

        public override T Load<T>(string assetName)
        {
            TotalLoads++;

            if (!string.IsNullOrEmpty(assetName) && _graphicsDevice != null && !_graphicsDevice.IsDisposed)
            {
                // 1. Intercept Texture2D loads for HD texture packs
                if (_config.EnableHdTextureOverrides && typeof(T) == typeof(Texture2D))
                {
                    Texture2D customTex = TryLoadCustomTexture(assetName);
                    if (customTex != null)
                    {
                        OverriddenTextureCount++;
                        return (T)(object)customTex;
                    }
                }

                // 2. Intercept Effect loads for custom HLSL / compiled shaders
                if (_config.EnableShaderOverrides && typeof(T) == typeof(Effect))
                {
                    string loadedPath;
                    Effect customEffect = TryLoadCustomEffect(assetName, out loadedPath);
                    if (customEffect != null)
                    {
                        OverriddenShaderCount++;
                        WorldShaderKind kind;
                        if (TryClassifyWorldShader(assetName, out kind))
                        {
                            string fxPath = Path.Combine(_shadersDir, GetDefaultShaderFileName(kind));
                            SpriteBatchOptimizer.RegisterWorldShader(kind, customEffect, _graphicsDevice, File.Exists(fxPath) ? fxPath : loadedPath, true);
                        }
                        return (T)(object)customEffect;
                    }
                }
            }

            // Default behavior identical to Underrail's ewl::Load<T>:
            // calls ReadAsset<T>(assetName, null) so Underrail's DynamicResourceManager handles lifetime.
            T asset = ReadAsset<T>(assetName, null);
            if (typeof(T) == typeof(Effect) && asset != null)
            {
                WorldShaderKind kind;
                if (TryClassifyWorldShader(assetName, out kind))
                {
                    string fxPath = Path.Combine(_shadersDir, GetDefaultShaderFileName(kind));
                    SpriteBatchOptimizer.RegisterWorldShader(kind, (Effect)(object)asset, _graphicsDevice, fxPath, false);
                }
            }
            return asset;
        }

        private static bool TryClassifyWorldShader(string assetName, out WorldShaderKind kind)
        {
            kind = WorldShaderKind.Omni;
            if (string.IsNullOrEmpty(assetName)) return false;
            if (assetName.IndexOf("LocaleOmniShader", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                kind = WorldShaderKind.Omni;
                return true;
            }
            if (assetName.IndexOf("LocaleNightvisionShader", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                kind = WorldShaderKind.Nightvision;
                return true;
            }
            if (assetName.IndexOf("ElectronicCameraShader", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                kind = WorldShaderKind.Camera;
                return true;
            }
            return false;
        }

        private static string GetDefaultShaderFileName(WorldShaderKind kind)
        {
            switch (kind)
            {
                case WorldShaderKind.Nightvision: return "LocaleNightvisionShader.fx";
                case WorldShaderKind.Camera:      return "ElectronicCameraShader.fx";
                default:                          return "LocaleOmniShader.fx";
            }
        }

        private Texture2D TryLoadCustomTexture(string assetName)
        {
            string[] roots = string.IsNullOrEmpty(_fallbackTexturesDir)
                ? new[] { _texturesDir }
                : new[] { _texturesDir, _fallbackTexturesDir };

            string rel = assetName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            string[] exts = { ".png", ".jpg", ".bmp" };
            foreach (string rootDir in roots)
            {
                if (string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir)) continue;
                foreach (string ext in exts)
                {
                    string fullPath = Path.Combine(rootDir, rel + ext);
                    if (!File.Exists(fullPath)) continue;

                    try
                    {
                        using (FileStream fs = File.OpenRead(fullPath))
                        {
                            Texture2D tex = Texture2D.FromStream(_graphicsDevice, fs);
                            PremultiplyAlpha(tex);

                            // Inspect vanilla .xnb dimensions (<0.5ms, zero GPU memory) so 2x/4x HD textures
                            // automatically map to exact 1x logical UVs and world dimensions in UrGenericSpriteBatchBase!
                            int origW = 0, origH = 0;
                            string vanillaXnb = Path.Combine(RootDirectory, rel + ".xnb");
                            HdTextureRegistry.TryReadVanillaXnbDimensions(vanillaXnb, out origW, out origH);
                            HdTextureRegistry.Register(tex, origW > 0 ? origW : tex.Width, origH > 0 ? origH : tex.Height);

                            if (origW > 0 && (tex.Width != origW || tex.Height != origH))
                            {
                                ModLogger.Info(string.Format("Loaded {0:0.0}x HD texture override: {1} ({2}x{3} -> {4}x{5})",
                                    (float)tex.Width / origW, assetName, origW, origH, tex.Width, tex.Height));
                            }
                            else
                            {
                                ModLogger.Debug("Loaded HD texture override: " + assetName + " <- " + fullPath);
                            }
                            return tex;
                        }
                    }
                    catch (Exception ex)
                    {
                        ModLogger.Warn("Failed loading HD texture override '" + fullPath + "': " + ex.Message);
                    }
                }
            }
            return null;
        }

        private Effect TryLoadCustomEffect(string assetName, out string loadedPath)
        {
            loadedPath = null;
            if (!Directory.Exists(_shadersDir)) return null;

            string rel = assetName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            // Try both full relative path (Mods\Shaders\Shaders\LocaleOmniShader.fx) and basename (Mods\Shaders\LocaleOmniShader.fx)
            string[] candidates =
            {
                Path.Combine(_shadersDir, rel + ".fx"),
                Path.Combine(_shadersDir, Path.GetFileName(rel) + ".fx"),
                Path.Combine(_shadersDir, rel + ".fxb"),
                Path.Combine(_shadersDir, Path.GetFileName(rel) + ".fxb")
            };

            foreach (string path in candidates)
            {
                if (!File.Exists(path)) continue;
                try
                {
                    byte[] bytecode;
                    if (path.EndsWith(".fx", StringComparison.OrdinalIgnoreCase))
                    {
                        string err;
                        bytecode = ShaderCompiler.CompileEffectFile(path, out err);
                        if (bytecode == null)
                        {
                            ModLogger.Warn("Custom shader compile failed (" + path + "): " + err);
                            continue;
                        }
                    }
                    else
                    {
                        WorldShaderKind k;
                        uint sm = 0x000000FFu;
                        if (TryClassifyWorldShader(assetName, out k))
                            sm = (k == WorldShaderKind.Nightvision) ? 0x00000002u : 0x00000000u;
                        bytecode = ShaderCompiler.EnsureXnaEffectHeader(File.ReadAllBytes(path), 1, sm);
                    }

                    Effect fx = new Effect(_graphicsDevice, bytecode);
                    loadedPath = path;
                    ModLogger.Info("Loaded custom shader override: " + assetName + " <- " + path);
                    return fx;
                }
                catch (Exception ex)
                {
                    ModLogger.Warn("Failed creating custom Effect from '" + path + "': " + ex.Message);
                }
            }
            return null;
        }

        /// <summary>
        /// XNA 4.0 BlendState.AlphaBlend expects premultiplied alpha. Texture2D.FromStream returns
        /// straight-alpha pixels; premultiplying prevents dark outlines around PNG sprites.
        /// </summary>
        private void PremultiplyAlpha(Texture2D tex)
        {
            int count = tex.Width * tex.Height;
            Color[] data = new Color[count];
            tex.GetData(data);

            byte[] mask = _config.CacheAlphaMasks ? new byte[(count + 7) >> 3] : null;
            for (int i = 0; i < count; i++)
            {
                Color c = data[i];
                if (c.A == 0)
                {
                    data[i] = Color.Transparent;
                }
                else
                {
                    if (mask != null && c.A > 16)
                        mask[i >> 3] |= (byte)(1 << (i & 7));
                    if (c.A < 255)
                    {
                        int a = c.A;
                        data[i] = new Color(
                            (byte)((c.R * a + 127) / 255),
                            (byte)((c.G * a + 127) / 255),
                            (byte)((c.B * a + 127) / 255),
                            c.A);
                    }
                }
            }
            tex.SetData(data);
            if (mask != null)
            {
                _alphaMaskCache[tex] = mask;
                PerformanceOptimizer.RegisterAlphaMask(tex, mask, tex.Width, tex.Height);
            }
        }
    }
}
