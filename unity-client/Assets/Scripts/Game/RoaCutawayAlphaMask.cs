using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Conservative texture coverage of an alpha-clipped surface.</summary>
    public sealed class RoaCutawayAlphaMask
    {
        private const int GridLimit = 256;
        private const int BlockSize = 16;
        public const int CatalogMagic = 0x31414352; // RCA1
        private static Dictionary<string, RoaCutawayAlphaMask> _catalog;
        private readonly int _blocksAcross;
        private readonly byte[] _blocks;
        private readonly byte _maximum;
        public readonly int Width;
        public readonly int Height;
        public readonly byte[] Alpha;

        public RoaCutawayAlphaMask(int width, int height, byte[] alpha)
        {
            Width = width;
            Height = height;
            Alpha = alpha;
            _blocksAcross = (width + BlockSize - 1) / BlockSize;
            _blocks = new byte[_blocksAcross * ((height + BlockSize - 1) / BlockSize)];
            for (int y = 0; y < height; ++y)
            for (int x = 0; x < width; ++x)
            {
                byte value = alpha[y * width + x];
                int block = y / BlockSize * _blocksAcross + x / BlockSize;
                if (value > _blocks[block]) _blocks[block] = value;
                if (value > _maximum) _maximum = value;
            }
        }

        public static string Key(Texture texture)
        {
            int w = texture.width, h = texture.height;
            int a = w, b = h;
            while (b != 0) { int remainder = a % b; a = b; b = remainder; }
            int mips = texture.mipmapCount > 1 ? 1 : 0;
            return $"{texture.name}\n{w / a}:{h / a}/{(int)texture.wrapModeU}/{(int)texture.wrapModeV}/{(int)texture.filterMode}/{mips}";
        }

        public static RoaCutawayAlphaMask Find(Texture2D texture)
        {
            if (texture == null || texture.width < 1 || texture.height < 1) return null;
            if (_catalog == null) Load();
            if (!texture.isReadable)
                return _catalog.TryGetValue(Key(texture), out var baked) ? baked : null;
            try { return Bake(texture, texture.GetPixels32()); }
            catch (UnityException) { return null; }
        }

#if UNITY_EDITOR
        public static void ResetEditorCache() => _catalog = null;
#endif

        public static RoaCutawayAlphaMask Bake(Texture2D source, Color32[] pixels)
        {
            int sw = source.width, sh = source.height;
            int w = Math.Min(sw, GridLimit), h = Math.Min(sh, GridLimit);
            var coverage = new byte[w * h];
            byte smallest = 255, largest = 0;
            int pad = source.filterMode == FilterMode.Point ? 0 : 1;
            TextureWrapMode wrapU = source.wrapModeU, wrapV = source.wrapModeV;
            for (int y = 0; y < h; ++y)
            for (int x = 0; x < w; ++x)
            {
                byte maximum = 0;
                int endY = ((y + 1) * sh + h - 1) / h + pad;
                int endX = ((x + 1) * sw + w - 1) / w + pad;
                for (int iy = y * sh / h - pad; iy < endY; ++iy)
                {
                    int row = WrapPixel(iy, sh, wrapV) * sw;
                    for (int ix = x * sw / w - pad; ix < endX; ++ix)
                    {
                        byte a = pixels[row + WrapPixel(ix, sw, wrapU)].a;
                        if (a > maximum) maximum = a;
                    }
                }
                coverage[y * w + x] = maximum;
                if (maximum < smallest) smallest = maximum;
                if (maximum > largest) largest = maximum;
            }
            return smallest == largest
                ? new RoaCutawayAlphaMask(1, 1, new[] { largest })
                : new RoaCutawayAlphaMask(w, h, coverage);
        }

        private static int WrapPixel(int pixel, int size, TextureWrapMode mode)
        {
            if (mode != TextureWrapMode.Repeat) return Mathf.Clamp(pixel, 0, size - 1);
            return (pixel % size + size) % size;
        }

        public bool Overlaps(ReadOnlySpan<Vector2> polygon, float cutoff, TextureWrapMode wrapU, TextureWrapMode wrapV)
        {
            int minimum = Mathf.CeilToInt(cutoff * 255f);
            if (minimum <= 0) return true;
            if (minimum > _maximum) return false;
            if (Width == 1 && Height == 1) return true;
            if (!SupportedWrap(wrapU) || !SupportedWrap(wrapV)) return true;

            Vector2 low = polygon[0], high = polygon[0];
            foreach (Vector2 uv in polygon)
            {
                low = Vector2.Min(low, uv);
                high = Vector2.Max(high, uv);
            }
            // Pathological UVs can span thousands of texture repeats.
            if (!(low.x >= -8192f && high.x <= 8192f && low.y >= -8192f && high.y <= 8192f))
                return true;
            bool repeatU = wrapU != TextureWrapMode.Clamp, repeatV = wrapV != TextureWrapMode.Clamp;
            int u0 = repeatU ? Mathf.FloorToInt(low.x) : 0, u1 = repeatU ? Mathf.FloorToInt(high.x) : 0;
            int v0 = repeatV ? Mathf.FloorToInt(low.y) : 0, v1 = repeatV ? Mathf.FloorToInt(high.y) : 0;
            if ((u1 - u0 + 1) * (v1 - v0 + 1) > 16) return true;

            Span<Vector2> local = stackalloc Vector2[8];
            for (int v = v0; v <= v1; ++v)
            for (int u = u0; u <= u1; ++u)
            {
                bool mirrorU = wrapU == TextureWrapMode.Mirror && (u & 1) != 0;
                bool mirrorV = wrapV == TextureWrapMode.Mirror && (v & 1) != 0;
                for (int i = 0; i < polygon.Length; ++i)
                    local[i] = new Vector2(mirrorU ? 1f - (polygon[i].x - u) : polygon[i].x - u,
                        mirrorV ? 1f - (polygon[i].y - v) : polygon[i].y - v);
                Vector2 min = new Vector2(mirrorU ? 1f - (high.x - u) : low.x - u,
                    mirrorV ? 1f - (high.y - v) : low.y - v);
                Vector2 max = new Vector2(mirrorU ? 1f - (low.x - u) : high.x - u,
                    mirrorV ? 1f - (low.y - v) : high.y - v);
                if (OverlapsTile(local.Slice(0, polygon.Length), min, max, minimum, !repeatU, !repeatV))
                    return true;
            }
            return false;
        }

        private static bool SupportedWrap(TextureWrapMode mode)
            => mode == TextureWrapMode.Clamp || mode == TextureWrapMode.Repeat || mode == TextureWrapMode.Mirror;

        private bool OverlapsTile(ReadOnlySpan<Vector2> polygon, Vector2 min, Vector2 max,
            int minimum, bool clampU, bool clampV)
        {
            int firstX = Mathf.Clamp(Mathf.FloorToInt(min.x * Width), 0, Width - 1);
            int lastX = Mathf.Clamp(Mathf.FloorToInt(max.x * Width), 0, Width - 1);
            int firstY = Mathf.Clamp(Mathf.FloorToInt(min.y * Height), 0, Height - 1);
            int lastY = Mathf.Clamp(Mathf.FloorToInt(max.y * Height), 0, Height - 1);
            for (int by = firstY / BlockSize; by <= lastY / BlockSize; ++by)
            for (int bx = firstX / BlockSize; bx <= lastX / BlockSize; ++bx)
            {
                if (_blocks[by * _blocksAcross + bx] < minimum) continue;
                int startY = Math.Max(firstY, by * BlockSize), endY = Math.Min(lastY, (by + 1) * BlockSize - 1);
                int startX = Math.Max(firstX, bx * BlockSize), endX = Math.Min(lastX, (bx + 1) * BlockSize - 1);
                for (int y = startY; y <= endY; ++y)
                for (int x = startX; x <= endX; ++x)
                {
                    if (Alpha[y * Width + x] < minimum) continue;
                    float left = clampU && x == 0 ? Mathf.Min(min.x, 0f) : (float)x / Width;
                    float right = clampU && x == Width - 1 ? Mathf.Max(max.x, 1f) : (float)(x + 1) / Width;
                    float bottom = clampV && y == 0 ? Mathf.Min(min.y, 0f) : (float)y / Height;
                    float top = clampV && y == Height - 1 ? Mathf.Max(max.y, 1f) : (float)(y + 1) / Height;
                    if (IntersectsCell(polygon, left, right, bottom, top)) return true;
                }
            }
            return false;
        }

        private static bool IntersectsCell(ReadOnlySpan<Vector2> polygon, float left, float right, float bottom, float top)
        {
            // The polygon's AABB already overlaps this cell. Test the remaining separating axes.
            Vector2 previous = polygon[polygon.Length - 1];
            foreach (Vector2 next in polygon)
            {
                var axis = new Vector2(previous.y - next.y, next.x - previous.x);
                previous = next;
                float near = axis.x * (axis.x >= 0f ? left : right) + axis.y * (axis.y >= 0f ? bottom : top);
                float far = axis.x * (axis.x >= 0f ? right : left) + axis.y * (axis.y >= 0f ? top : bottom);
                bool above = true, below = true;
                foreach (Vector2 p in polygon)
                {
                    float along = Vector2.Dot(axis, p);
                    above &= along > far;
                    below &= along < near;
                    if (!above && !below) break;
                }
                if (above || below) return false;
            }
            return true;
        }

        private static void Load()
        {
            _catalog = new Dictionary<string, RoaCutawayAlphaMask>(StringComparer.Ordinal);
            var resource = Resources.Load<TextAsset>("RealmOfAshes/WorldCutawayAlpha");
            if (resource == null) return;
            byte[] bytes = resource.bytes;
            Resources.UnloadAsset(resource);
            using var stream = new MemoryStream(bytes, false);
            using var reader = new BinaryReader(stream);
            if (reader.ReadInt32() != CatalogMagic) throw new InvalidDataException("Invalid cutaway alpha catalog.");
            int count = reader.ReadInt32();
            for (int i = 0; i < count; ++i)
            {
                string key = reader.ReadString();
                int width = reader.ReadUInt16(), height = reader.ReadUInt16();
                if (width == 0 || width > GridLimit || height == 0 || height > GridLimit)
                    throw new InvalidDataException("Invalid cutaway alpha grid.");
                byte[] alpha = reader.ReadBytes(width * height);
                if (alpha.Length != width * height) throw new EndOfStreamException();
                _catalog.Add(key, new RoaCutawayAlphaMask(width, height, alpha));
            }
            if (stream.Position != stream.Length) throw new InvalidDataException("Extra cutaway alpha data.");
        }
    }
}
