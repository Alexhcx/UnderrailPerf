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
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace UnderrailPerf.TexTool
{
    /// <summary>
    /// UnderrailPerf HD Texture Upscaler & Extractor (x86 / .NET 4.0).
    /// Reads Underrail's original Data\*.xnb Texture2D assets READ-ONLY (never modifies game files!),
    /// decodes LZX + Color/DXT1/DXT3/DXT5, applies 2x Catmull-Rom + Edge-Adaptive Micro-Detail
    /// enhancement (strictly respecting XNA 4.0 HiDef 4096x4096 max texture limit), and writes
    /// straight-alpha PNG overrides into Mods\Textures\ for automatic loading by PerfContentManager
    /// and 1x-logical UV/size scaling by SpriteBatchOptimizer!
    /// </summary>
    internal static class Program
    {
        private static readonly Type DecompressStreamType =
            typeof(Microsoft.Xna.Framework.Vector2).Assembly.GetType("Microsoft.Xna.Framework.Content.DecompressStream");

        private const int HiDefMaxTexSize = 4096;

        private static int Main(string[] args)
        {
            Console.WriteLine("=====================================================================");
            Console.WriteLine("  UnderrailPerf.TexTool - Degrau 3 HD Texture Upscaler (2x HiDef)    ");
            Console.WriteLine("=====================================================================");

            string gameDir = FindUnderrailGameDir();
            string outRoot = Path.Combine(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods"), "Textures");
            string preset = "world";
            string customCategory = null;
            int targetScale = 2;
            float sharpness = 0.55f;
            int maxFiles = 0;
            bool exportOnly = false;
            bool cleanFirst = false;
            bool overwrite = false;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if ((a == "--game-dir" || a == "-g") && i + 1 < args.Length) gameDir = args[++i];
                else if ((a == "--out" || a == "-o") && i + 1 < args.Length) outRoot = args[++i];
                else if ((a == "--preset" || a == "-p") && i + 1 < args.Length) preset = args[++i].ToLowerInvariant();
                else if ((a == "--category" || a == "-c") && i + 1 < args.Length) customCategory = args[++i];
                else if ((a == "--scale" || a == "-s") && i + 1 < args.Length) int.TryParse(args[++i], out targetScale);
                else if ((a == "--sharpness" || a == "-k") && i + 1 < args.Length) float.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out sharpness);
                else if ((a == "--limit" || a == "-n") && i + 1 < args.Length) int.TryParse(args[++i], out maxFiles);
                else if (a == "--export-only") { exportOnly = true; targetScale = 1; }
                else if (a == "--clean") cleanFirst = true;
                else if (a == "--overwrite" || a == "-f") overwrite = true;
                else if (a == "--help" || a == "-h") { PrintHelp(); return 0; }
            }

            if (cleanFirst && Directory.Exists(outRoot))
            {
                Console.WriteLine("Cleaning existing HD textures in: " + outRoot);
                Directory.Delete(outRoot, true);
                if (args.Length == 1) return 0;
            }

            if (string.IsNullOrEmpty(gameDir) || !Directory.Exists(Path.Combine(gameDir, "Data")))
            {
                Console.WriteLine("ERROR: Could not locate Underrail Data folder. Pass --game-dir \"<path>\"");
                return 1;
            }

            string dataDir = Path.Combine(gameDir, "Data");
            var folders = new List<string>();
            if (!string.IsNullOrEmpty(customCategory))
            {
                folders.Add(customCategory);
            }
            else if (preset == "walls")
            {
                folders.Add(@"locale\walls");
            }
            else if (preset == "world")
            {
                folders.Add(@"locale\walls");
                folders.Add(@"locale\floor");
            }
            else if (preset == "locale")
            {
                folders.Add(@"locale\walls");
                folders.Add(@"locale\floor");
                folders.Add(@"locale\doors");
                folders.Add(@"locale\objects");
            }
            else if (preset == "full")
            {
                folders.Add(@"locale\walls");
                folders.Add(@"locale\floor");
                folders.Add(@"locale\doors");
                folders.Add(@"locale\objects");
                folders.Add(@"locale\creatures");
                folders.Add(@"portraits");
            }
            else
            {
                Console.WriteLine("Unknown preset '" + preset + "'. Use: walls, world, locale, full.");
                return 1;
            }

            targetScale = Math.Max(1, Math.Min(4, targetScale));
            sharpness = Math.Max(0f, Math.Min(1.5f, sharpness));

            Console.WriteLine("Source Data : " + dataDir + " (READ-ONLY)");
            Console.WriteLine("Output Dir  : " + outRoot);
            Console.WriteLine("Mode        : " + (exportOnly ? "Export 1x PNGs" : (targetScale + "x HD Catmull-Rom + Edge-Adaptive Micro-Detail (sharp=" + sharpness.ToString("0.00", CultureInfo.InvariantCulture) + ")")));
            Console.WriteLine("Categories  : " + string.Join(", ", folders.ToArray()));
            Console.WriteLine();

            var files = new List<string>();
            foreach (string relFolder in folders)
            {
                string dir = Path.Combine(dataDir, relFolder);
                if (Directory.Exists(dir))
                    files.AddRange(Directory.GetFiles(dir, "*.xnb", SearchOption.AllDirectories));
            }
            files.Sort(StringComparer.OrdinalIgnoreCase);
            if (maxFiles > 0 && files.Count > maxFiles)
                files = files.GetRange(0, maxFiles);

            if (files.Count == 0)
            {
                Console.WriteLine("No .xnb files found in selected categories.");
                return 0;
            }

            Stopwatch sw = Stopwatch.StartNew();
            int converted = 0, skipped = 0, errors = 0;

            for (int i = 0; i < files.Count; i++)
            {
                string xnbPath = files[i];
                string rel = GetRelativePath(dataDir, xnbPath);
                string relNoExt = Path.ChangeExtension(rel, null);
                string dstPng = Path.Combine(outRoot, relNoExt + ".png");

                if (!overwrite && File.Exists(dstPng))
                {
                    skipped++;
                    continue;
                }

                try
                {
                    int w, h;
                    byte[] rgbaStraight = DecodeXnbTextureToStraightRgba(xnbPath, out w, out h);
                    if (rgbaStraight == null || w <= 0 || h <= 0)
                    {
                        skipped++;
                        continue;
                    }

                    int actualScale = targetScale;
                    while (actualScale > 1 && (w * actualScale > HiDefMaxTexSize || h * actualScale > HiDefMaxTexSize))
                        actualScale--;

                    int outW = w * actualScale;
                    int outH = h * actualScale;
                    byte[] finalRgba;

                    if (exportOnly)
                    {
                        finalRgba = rgbaStraight;
                    }
                    else if (actualScale > 1)
                    {
                        finalRgba = UpscaleCatmullRomAndEnhance(rgbaStraight, w, h, outW, outH, sharpness);
                    }
                    else
                    {
                        finalRgba = EnhanceMicroDetailInPlace(rgbaStraight, w, h, sharpness * 0.7f);
                    }

                    string dstDir = Path.GetDirectoryName(dstPng);
                    if (!Directory.Exists(dstDir)) Directory.CreateDirectory(dstDir);
                    SaveStraightRgbaToPng(finalRgba, outW, outH, dstPng);
                    converted++;

                    Console.WriteLine(string.Format("[{0}/{1}] {2} : {3}x{4} -> {5}x{6} ({7}x)",
                        i + 1, files.Count, relNoExt, w, h, outW, outH, actualScale));
                }
                catch (Exception ex)
                {
                    errors++;
                    Console.WriteLine(string.Format("[{0}/{1}] WARN {2}: {3}", i + 1, files.Count, relNoExt, ex.Message));
                }
            }

            sw.Stop();
            Console.WriteLine();
            Console.WriteLine(string.Format("Done in {0:0.1}s! Generated={1}, Skipped={2}, Errors={3}",
                sw.Elapsed.TotalSeconds, converted, skipped, errors));
            Console.WriteLine("Launch UnderrailPerf.Launcher.exe — your HD textures will load automatically!");
            return errors > 0 && converted == 0 ? 1 : 0;
        }

        private static void PrintHelp()
        {
            Console.WriteLine("Usage: UnderrailPerf.TexTool.exe [options]");
            Console.WriteLine("  --preset <walls|world|locale|full>  Asset set to upscale (default: world = walls + floor)");
            Console.WriteLine("  --category <relPath>                Custom Data subfolder, e.g. locale\\objects");
            Console.WriteLine("  --scale <1|2|4>                     Upscale factor (default: 2, capped at 4096px HiDef limit)");
            Console.WriteLine("  --sharpness <0.0..1.5>              Edge-adaptive micro-detail strength (default: 0.55)");
            Console.WriteLine("  --export-only                       Dump clean 1x straight-alpha PNGs (for external AI upscalers)");
            Console.WriteLine("  --overwrite                         Regenerate existing PNG files");
            Console.WriteLine("  --clean                             Delete generated Mods\\Textures folder");
            Console.WriteLine("  --game-dir <path>                   Underrail installation folder");
            Console.WriteLine("  --out <path>                        Output Mods\\Textures directory");
            Console.WriteLine("  --limit <N>                         Process only the first N files (quick test)");
        }

        private static string FindUnderrailGameDir()
        {
            string[] candidates =
            {
                AppDomain.CurrentDomain.BaseDirectory,
                @"D:\SteamLibrary\steamapps\common\Underrail",
                @"C:\Program Files (x86)\Steam\steamapps\common\Underrail",
                @"C:\Program Files\Steam\steamapps\common\Underrail",
                @"E:\SteamLibrary\steamapps\common\Underrail",
                @"C:\GOG Games\Underrail"
            };
            foreach (string c in candidates)
            {
                if (!string.IsNullOrEmpty(c) && File.Exists(Path.Combine(c, "underrail.exe")))
                    return c;
            }
            return null;
        }

        private static string GetRelativePath(string root, string fullPath)
        {
            if (!root.EndsWith("\\")) root += "\\";
            if (fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return fullPath.Substring(root.Length);
            return Path.GetFileName(fullPath);
        }

        // ====================================================================
        // XNA 4.0 XNB Texture2D Decoder (LZX + Color / DXT1 / DXT3 / DXT5)
        // Returns straight-alpha RGBA byte[] (4 bytes per pixel)
        // ====================================================================
        public static byte[] DecodeXnbTextureToStraightRgba(string xnbPath, out int width, out int height)
        {
            width = 0;
            height = 0;
            byte[] fileBytes = File.ReadAllBytes(xnbPath);
            if (fileBytes.Length < 16 || fileBytes[0] != 'X' || fileBytes[1] != 'N' || fileBytes[2] != 'B')
                return null;

            bool compressed = (fileBytes[5] & 0x80) != 0;
            byte[] payload;
            if (compressed)
            {
                if (DecompressStreamType == null)
                    throw new InvalidOperationException("XNA DecompressStream not available.");
                int compSize = BitConverter.ToInt32(fileBytes, 6) - 14;
                int decompSize = BitConverter.ToInt32(fileBytes, 10);
                using (var ms = new MemoryStream(fileBytes, 14, compSize))
                using (var ds = (Stream)Activator.CreateInstance(
                    DecompressStreamType,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                    null,
                    new object[] { ms, compSize, decompSize },
                    null))
                {
                    payload = new byte[decompSize];
                    int read = 0;
                    while (read < decompSize)
                    {
                        int n = ds.Read(payload, read, decompSize - read);
                        if (n <= 0) break;
                        read += n;
                    }
                }
            }
            else
            {
                payload = new byte[fileBytes.Length - 10];
                Buffer.BlockCopy(fileBytes, 10, payload, 0, payload.Length);
            }

            using (var ms = new MemoryStream(payload))
            using (var br = new BinaryReader(ms, Encoding.UTF8))
            {
                int readerCount = Read7BitInt(br);
                bool isTex2D = false;
                for (int i = 0; i < readerCount; i++)
                {
                    string name = Read7BitString(br);
                    br.ReadInt32();
                    if (i == 0 && name.IndexOf("Texture2DReader", StringComparison.OrdinalIgnoreCase) >= 0)
                        isTex2D = true;
                }
                if (!isTex2D) return null;

                /* int shared = */ Read7BitInt(br);
                int typeIdx = Read7BitInt(br);
                if (typeIdx != 1) return null;

                int surfaceFormat = br.ReadInt32();
                width = br.ReadInt32();
                height = br.ReadInt32();
                int mipCount = br.ReadInt32();
                if (width <= 0 || height <= 0 || mipCount <= 0) return null;

                int dataSize = br.ReadInt32();
                byte[] mip0 = br.ReadBytes(dataSize);

                byte[] rgba;
                if (surfaceFormat == 0) // SurfaceFormat.Color (RGBA32 premultiplied)
                {
                    rgba = mip0;
                }
                else if (surfaceFormat == 4) // Dxt1
                {
                    rgba = DecodeDxt(mip0, width, height, 1);
                }
                else if (surfaceFormat == 5) // Dxt3
                {
                    rgba = DecodeDxt(mip0, width, height, 3);
                }
                else if (surfaceFormat == 6) // Dxt5
                {
                    rgba = DecodeDxt(mip0, width, height, 5);
                }
                else
                {
                    return null;
                }

                // Un-premultiply alpha so bicubic upscaling & PNG export never create dark border fringes!
                byte[] straight = new byte[width * height * 4];
                int pixels = width * height;
                for (int i = 0; i < pixels; i++)
                {
                    int o = i * 4;
                    byte a = rgba[o + 3];
                    if (a == 0)
                    {
                        straight[o + 0] = 0;
                        straight[o + 1] = 0;
                        straight[o + 2] = 0;
                        straight[o + 3] = 0;
                    }
                    else if (a == 255)
                    {
                        straight[o + 0] = rgba[o + 0];
                        straight[o + 1] = rgba[o + 1];
                        straight[o + 2] = rgba[o + 2];
                        straight[o + 3] = 255;
                    }
                    else
                    {
                        float invA = 255.0f / a;
                        straight[o + 0] = ClampByte(rgba[o + 0] * invA);
                        straight[o + 1] = ClampByte(rgba[o + 1] * invA);
                        straight[o + 2] = ClampByte(rgba[o + 2] * invA);
                        straight[o + 3] = a;
                    }
                }
                return straight;
            }
        }

        private static byte[] DecodeDxt(byte[] src, int width, int height, int dxtMode)
        {
            byte[] dst = new byte[width * height * 4];
            int bw = (width + 3) / 4;
            int bh = (height + 3) / 4;
            int blockBytes = (dxtMode == 1) ? 8 : 16;
            int off = 0;

            for (int by = 0; by < bh; by++)
            {
                for (int bx = 0; bx < bw; bx++)
                {
                    if (off + blockBytes > src.Length) break;
                    int colorOff = (dxtMode == 1) ? off : (off + 8);
                    ushort c0 = (ushort)(src[colorOff] | (src[colorOff + 1] << 8));
                    ushort c1 = (ushort)(src[colorOff + 2] | (src[colorOff + 3] << 8));
                    uint bits = (uint)(src[colorOff + 4] | (src[colorOff + 5] << 8) | (src[colorOff + 6] << 16) | (src[colorOff + 7] << 24));

                    byte[] cr = new byte[4];
                    byte[] cg = new byte[4];
                    byte[] cb = new byte[4];
                    byte[] ca = new byte[] { 255, 255, 255, 255 };

                    Rgb565(c0, out cr[0], out cg[0], out cb[0]);
                    Rgb565(c1, out cr[1], out cg[1], out cb[1]);

                    if (c0 > c1 || dxtMode != 1)
                    {
                        cr[2] = (byte)((2 * cr[0] + cr[1]) / 3);
                        cg[2] = (byte)((2 * cg[0] + cg[1]) / 3);
                        cb[2] = (byte)((2 * cb[0] + cb[1]) / 3);
                        cr[3] = (byte)((cr[0] + 2 * cr[1]) / 3);
                        cg[3] = (byte)((cg[0] + 2 * cg[1]) / 3);
                        cb[3] = (byte)((cb[0] + 2 * cb[1]) / 3);
                    }
                    else
                    {
                        cr[2] = (byte)((cr[0] + cr[1]) / 2);
                        cg[2] = (byte)((cg[0] + cg[1]) / 2);
                        cb[2] = (byte)((cb[0] + cb[1]) / 2);
                        cr[3] = cg[3] = cb[3] = ca[3] = 0;
                    }

                    byte[] aLUT = null;
                    ulong aBits = 0;
                    if (dxtMode == 5)
                    {
                        aLUT = new byte[8];
                        aLUT[0] = src[off];
                        aLUT[1] = src[off + 1];
                        if (aLUT[0] > aLUT[1])
                        {
                            for (int k = 1; k <= 6; k++)
                                aLUT[k + 1] = (byte)(((7 - k) * aLUT[0] + k * aLUT[1]) / 7);
                        }
                        else
                        {
                            for (int k = 1; k <= 4; k++)
                                aLUT[k + 1] = (byte)(((5 - k) * aLUT[0] + k * aLUT[1]) / 5);
                            aLUT[6] = 0;
                            aLUT[7] = 255;
                        }
                        for (int k = 0; k < 6; k++)
                            aBits |= ((ulong)src[off + 2 + k]) << (8 * k);
                    }

                    for (int py = 0; py < 4; py++)
                    {
                        int y = by * 4 + py;
                        if (y >= height) continue;
                        for (int px = 0; px < 4; px++)
                        {
                            int x = bx * 4 + px;
                            if (x >= width) continue;
                            int idx = py * 4 + px;
                            int ci = (int)((bits >> (idx * 2)) & 3);
                            byte alpha = ca[ci];
                            if (dxtMode == 3)
                            {
                                byte ab = src[off + (idx >> 1)];
                                int nibble = (idx & 1) == 0 ? (ab & 0x0F) : (ab >> 4);
                                alpha = (byte)(nibble * 17);
                            }
                            else if (dxtMode == 5)
                            {
                                int ai = (int)((aBits >> (idx * 3)) & 7);
                                alpha = aLUT[ai];
                            }

                            int o = (y * width + x) * 4;
                            dst[o + 0] = cr[ci];
                            dst[o + 1] = cg[ci];
                            dst[o + 2] = cb[ci];
                            dst[o + 3] = alpha;
                        }
                    }
                    off += blockBytes;
                }
            }
            return dst;
        }

        private static void Rgb565(ushort c, out byte r, out byte g, out byte b)
        {
            r = (byte)(((c >> 11) & 31) * 255 / 31);
            g = (byte)(((c >> 5) & 63) * 255 / 63);
            b = (byte)((c & 31) * 255 / 31);
        }

        // ====================================================================
        // Alpha-Weighted Catmull-Rom 2x/4x Upscaler + Edge-Adaptive Micro-Detail
        // ====================================================================
        private static float CubicCatmullRom(float x)
        {
            x = Math.Abs(x);
            if (x < 1f) return 1.5f * x * x * x - 2.5f * x * x + 1.0f;
            if (x < 2f) return -0.5f * x * x * x + 2.5f * x * x - 4.0f * x + 2.0f;
            return 0f;
        }

        public static byte[] UpscaleCatmullRomAndEnhance(byte[] src, int sw, int sh, int dw, int dh, float sharpness)
        {
            byte[] up = new byte[dw * dh * 4];
            float scaleX = (float)sw / dw;
            float scaleY = (float)sh / dh;

            Parallel.For(0, dh, dy =>
            {
                float sy = (dy + 0.5f) * scaleY - 0.5f;
                int iy = (int)Math.Floor(sy);
                float fy = sy - iy;
                float wy0 = CubicCatmullRom(fy + 1f);
                float wy1 = CubicCatmullRom(fy);
                float wy2 = CubicCatmullRom(1f - fy);
                float wy3 = CubicCatmullRom(2f - fy);
                float[] wy = { wy0, wy1, wy2, wy3 };

                int rowOut = dy * dw * 4;
                for (int dx = 0; dx < dw; dx++)
                {
                    float sx = (dx + 0.5f) * scaleX - 0.5f;
                    int ix = (int)Math.Floor(sx);
                    float fx = sx - ix;
                    float wx0 = CubicCatmullRom(fx + 1f);
                    float wx1 = CubicCatmullRom(fx);
                    float wx2 = CubicCatmullRom(1f - fx);
                    float wx3 = CubicCatmullRom(2f - fx);
                    float[] wx = { wx0, wx1, wx2, wx3 };

                    float sumR = 0f, sumG = 0f, sumB = 0f, sumA = 0f;
                    float sumWColor = 0f, sumWAlpha = 0f;

                    for (int ky = -1; ky <= 2; ky++)
                    {
                        int py = iy + ky;
                        if (py < 0) py = 0; else if (py >= sh) py = sh - 1;
                        float wY = wy[ky + 1];
                        int rowIn = py * sw * 4;

                        for (int kx = -1; kx <= 2; kx++)
                        {
                            int px = ix + kx;
                            if (px < 0) px = 0; else if (px >= sw) px = sw - 1;
                            float w = wY * wx[kx + 1];
                            int o = rowIn + px * 4;

                            float a = src[o + 3];
                            sumA += a * w;
                            sumWAlpha += w;

                            // Weight RGB by alpha so transparent texels NEVER bleed dark/garbage colors into sprite edges!
                            float cw = w * (a * (1f / 255f));
                            sumR += src[o + 0] * cw;
                            sumG += src[o + 1] * cw;
                            sumB += src[o + 2] * cw;
                            sumWColor += cw;
                        }
                    }

                    int outOff = rowOut + dx * 4;
                    float finalA = sumWAlpha > 1e-5f ? (sumA / sumWAlpha) : 0f;
                    if (finalA < 2f || sumWColor <= 1e-5f)
                    {
                        up[outOff + 0] = 0;
                        up[outOff + 1] = 0;
                        up[outOff + 2] = 0;
                        up[outOff + 3] = 0;
                    }
                    else
                    {
                        float invCw = 1f / sumWColor;
                        up[outOff + 0] = ClampByte(sumR * invCw);
                        up[outOff + 1] = ClampByte(sumG * invCw);
                        up[outOff + 2] = ClampByte(sumB * invCw);
                        up[outOff + 3] = ClampByte(finalA);
                    }
                }
            });

            if (sharpness > 0.01f)
                return EnhanceMicroDetailInPlace(up, dw, dh, sharpness);
            return up;
        }

        /// <summary>
        /// CAS-style Contrast-Adaptive Luminance Micro-Detail sharpening:
        /// sharpens fine brick/metal/stone details without ringing or altering transparent edges.
        /// </summary>
        public static byte[] EnhanceMicroDetailInPlace(byte[] src, int w, int h, float strength)
        {
            byte[] dst = new byte[src.Length];
            Buffer.BlockCopy(src, 0, dst, 0, src.Length);

            Parallel.For(1, h - 1, y =>
            {
                int row = y * w * 4;
                for (int x = 1; x < w - 1; x++)
                {
                    int o = row + x * 4;
                    byte a = src[o + 3];
                    if (a < 24) continue;

                    int oL = o - 4, oR = o + 4, oU = o - w * 4, oD = o + w * 4;
                    // Guard sprite silhouettes: skip sharpening if any neighbor is transparent
                    if (src[oL + 3] < 96 || src[oR + 3] < 96 || src[oU + 3] < 96 || src[oD + 3] < 96)
                        continue;

                    float lC = 0.299f * src[o] + 0.587f * src[o + 1] + 0.114f * src[o + 2];
                    float lL = 0.299f * src[oL] + 0.587f * src[oL + 1] + 0.114f * src[oL + 2];
                    float lR = 0.299f * src[oR] + 0.587f * src[oR + 1] + 0.114f * src[oR + 2];
                    float lU = 0.299f * src[oU] + 0.587f * src[oU + 1] + 0.114f * src[oU + 2];
                    float lD = 0.299f * src[oD] + 0.587f * src[oD + 1] + 0.114f * src[oD + 2];

                    float minL = Math.Min(lC, Math.Min(Math.Min(lL, lR), Math.Min(lU, lD)));
                    float maxL = Math.Max(lC, Math.Max(Math.Max(lL, lR), Math.Max(lU, lD)));

                    // Adaptive CAS weight: stronger on subtle textures, softly clamped on hard high-contrast edges (zero halo!)
                    float headroom = Math.Min(minL, 255f - maxL) / Math.Max(maxL, 1f);
                    float adaptive = (float)Math.Sqrt(Math.Max(0f, Math.Min(1f, headroom))) * strength;

                    float avgL = 0.25f * (lL + lR + lU + lD);
                    float delta = (lC - avgL) * adaptive * 1.35f;
                    if (delta > 32f) delta = 32f; else if (delta < -32f) delta = -32f;

                    dst[o + 0] = ClampByte(src[o + 0] + delta);
                    dst[o + 1] = ClampByte(src[o + 1] + delta);
                    dst[o + 2] = ClampByte(src[o + 2] + delta);
                }
            });
            return dst;
        }

        private static void SaveStraightRgbaToPng(byte[] rgba, int w, int h, string pngPath)
        {
            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int stride = bd.Stride;
                    byte[] bgra = new byte[stride * h];
                    for (int y = 0; y < h; y++)
                    {
                        int srcRow = y * w * 4;
                        int dstRow = y * stride;
                        for (int x = 0; x < w; x++)
                        {
                            int s = srcRow + x * 4;
                            int d = dstRow + x * 4;
                            bgra[d + 0] = rgba[s + 2]; // B
                            bgra[d + 1] = rgba[s + 1]; // G
                            bgra[d + 2] = rgba[s + 0]; // R
                            bgra[d + 3] = rgba[s + 3]; // A
                        }
                    }
                    Marshal.Copy(bgra, 0, bd.Scan0, bgra.Length);
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }
                bmp.Save(pngPath, ImageFormat.Png);
            }
        }

        private static byte ClampByte(float v)
        {
            if (v <= 0f) return 0;
            if (v >= 255f) return 255;
            return (byte)(v + 0.5f);
        }

        private static int Read7BitInt(BinaryReader br)
        {
            int count = 0, shift = 0;
            while (shift < 35)
            {
                byte b = br.ReadByte();
                count |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) return count;
                shift += 7;
            }
            return -1;
        }

        private static string Read7BitString(BinaryReader br)
        {
            int len = Read7BitInt(br);
            if (len <= 0 || len > 4096) return "";
            return Encoding.UTF8.GetString(br.ReadBytes(len));
        }
    }
}
