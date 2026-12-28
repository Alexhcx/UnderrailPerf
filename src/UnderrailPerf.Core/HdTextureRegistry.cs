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
using System.Reflection;
using System.Text;
using Microsoft.Xna.Framework.Graphics;

namespace UnderrailPerf.Core
{
    /// <summary>
    /// Tracks overridden HD Texture2D instances whose pixel dimensions are larger than Underrail's
    /// original 1x .xnb assets (e.g. 2x 2048x2048 replacing 1024x1024).
    /// Used by SpriteBatchOptimizer's UrGenericSpriteBatchBase enqueue hook so UV rectangles,
    /// origins, and screen-space quad dimensions remain 100% identical to 1x vanilla while
    /// sampling the full 2x/4x HD texture with smooth LinearClamp supersampling.
    /// </summary>
    public static class HdTextureRegistry
    {
        private struct LogicalSize
        {
            public int Width;
            public int Height;
        }

        private static readonly object Sync = new object();
        private static readonly Dictionary<Texture2D, LogicalSize> ScaledMap = new Dictionary<Texture2D, LogicalSize>(128);
        private static readonly HashSet<Texture2D> AllHdTextures = new HashSet<Texture2D>();

        // Cached XNA 4.0 internal LZX DecompressStream type for zero-GPU XNB dimension inspection
        private static readonly Type DecompressStreamType =
            typeof(Microsoft.Xna.Framework.Vector2).Assembly.GetType("Microsoft.Xna.Framework.Content.DecompressStream");

        public static volatile bool HasScaledTextures;
        public static volatile bool HasAnyHdTextures;

        public static int ScaledTextureCount
        {
            get { lock (Sync) return ScaledMap.Count; }
        }

        public static void Register(Texture2D tex, int logicalWidth, int logicalHeight)
        {
            if (tex == null) return;
            lock (Sync)
            {
                AllHdTextures.Add(tex);
                HasAnyHdTextures = true;
                if (logicalWidth > 0 && logicalHeight > 0 && (tex.Width != logicalWidth || tex.Height != logicalHeight))
                {
                    ScaledMap[tex] = new LogicalSize { Width = logicalWidth, Height = logicalHeight };
                    HasScaledTextures = true;
                }
            }
        }

        public static bool TryGetLogicalSize(Texture2D tex, out int logicalWidth, out int logicalHeight)
        {
            if (!HasScaledTextures || tex == null)
            {
                logicalWidth = 0;
                logicalHeight = 0;
                return false;
            }
            lock (Sync)
            {
                LogicalSize sz;
                if (ScaledMap.TryGetValue(tex, out sz))
                {
                    logicalWidth = sz.Width;
                    logicalHeight = sz.Height;
                    return true;
                }
            }
            logicalWidth = 0;
            logicalHeight = 0;
            return false;
        }

        public static bool IsHdTexture(Texture tex)
        {
            if (!HasAnyHdTextures || tex == null) return false;
            Texture2D t2 = tex as Texture2D;
            if (t2 == null) return false;
            lock (Sync) return AllHdTextures.Contains(t2);
        }

        public static void Clear()
        {
            lock (Sync)
            {
                ScaledMap.Clear();
                AllHdTextures.Clear();
                HasScaledTextures = false;
                HasAnyHdTextures = false;
            }
        }

        /// <summary>
        /// Reads ONLY the Texture2D header (surfaceFormat, width, height) from a vanilla XNA 4.0 .xnb file
        /// (supports both uncompressed and LZX-compressed XNBs) without creating a GPU texture.
        /// </summary>
        public static bool TryReadVanillaXnbDimensions(string xnbPath, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (string.IsNullOrEmpty(xnbPath) || !File.Exists(xnbPath))
                return false;

            try
            {
                byte[] fileBytes = File.ReadAllBytes(xnbPath);
                if (fileBytes.Length < 16 || fileBytes[0] != 'X' || fileBytes[1] != 'N' || fileBytes[2] != 'B')
                    return false;

                bool compressed = (fileBytes[5] & 0x80) != 0;
                Stream payload;

                if (compressed)
                {
                    if (DecompressStreamType == null || fileBytes.Length < 18)
                        return false;
                    int compSize = BitConverter.ToInt32(fileBytes, 6) - 14;
                    int decompSize = BitConverter.ToInt32(fileBytes, 10);
                    if (compSize <= 0 || decompSize <= 16 || 14 + compSize > fileBytes.Length)
                        return false;

                    var ms = new MemoryStream(fileBytes, 14, compSize);
                    payload = (Stream)Activator.CreateInstance(
                        DecompressStreamType,
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                        null,
                        new object[] { ms, compSize, decompSize },
                        null);
                }
                else
                {
                    payload = new MemoryStream(fileBytes, 10, fileBytes.Length - 10);
                }

                using (var br = new BinaryReader(payload, Encoding.UTF8))
                {
                    int readerCount = Read7BitInt(br);
                    if (readerCount <= 0 || readerCount > 64) return false;

                    bool isTexture2D = false;
                    for (int i = 0; i < readerCount; i++)
                    {
                        string readerName = Read7BitString(br);
                        br.ReadInt32(); // reader version
                        if (i == 0 && readerName.IndexOf("Texture2DReader", StringComparison.OrdinalIgnoreCase) >= 0)
                            isTexture2D = true;
                    }
                    if (!isTexture2D) return false;

                    int sharedResources = Read7BitInt(br);
                    if (sharedResources < 0) return false;

                    int typeIdx = Read7BitInt(br);
                    if (typeIdx != 1) return false;

                    /* int surfaceFormat = */ br.ReadInt32();
                    int w = br.ReadInt32();
                    int h = br.ReadInt32();
                    if (w > 0 && w <= 16384 && h > 0 && h <= 16384)
                    {
                        width = w;
                        height = h;
                        return true;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        private static int Read7BitInt(BinaryReader br)
        {
            int count = 0;
            int shift = 0;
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
            byte[] bytes = br.ReadBytes(len);
            return Encoding.UTF8.GetString(bytes);
        }
    }
}
