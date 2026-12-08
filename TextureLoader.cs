using System.Buffers.Binary;
using System.IO.Compression;

namespace IslandsGame.Render;

public static class TextureLoader
{
    public const int LayerSize = 512;
    public const int LayerCount = 6;

    // Порядок слоёв должен совпадать с worldTexArray в WorldFragmentGlsl
    public static readonly string[] LayerFiles =
    [
        "grass.png",   // 0
        "sand.png",    // 1
        "rock.png",    // 2
        "wood.png",    // 3
        "bark.png",    // 4
        "foliage.png"  // 5
    ];

    public static byte[] BuildTextureArrayData()
    {
        int layerBytes = LayerSize * LayerSize * 4;
        byte[] all = new byte[layerBytes * LayerCount];

        for (int i = 0; i < LayerCount; i++)
        {
            byte[]? loaded = TryLoadPngResized(LayerFiles[i], LayerSize, LayerSize);
            byte[] src = loaded ?? GenerateFallbackLayer(i, LayerSize);
            Buffer.BlockCopy(src, 0, all, i * layerBytes, layerBytes);
        }

        return all;
    }

    public static byte[] BuildItemAtlasData(out int width, out int height)
    {
        width = 1024;
        height = 1024;
        try
        {
            string? path = ResolveTexturePath("items_atlas.png");
            if (path != null)
            {
                byte[] raw = File.ReadAllBytes(path);
                if (TryDecodePng(raw, out int srcW, out int srcH, out byte[] srcRgba))
                {
                    if (srcW == width && srcH == height) return srcRgba;
                    return ResizeBilinear(srcRgba, srcW, srcH, width, height);
                }
            }
        }
        catch { }

        byte[] fallback = new byte[width * height * 4];
        for (int row = 0; row < 4; row++)
        {
            for (int col = 0; col < 4; col++)
            {
                byte r = (byte)(90 + col * 42);
                byte g = (byte)(110 + row * 32);
                byte b = (byte)(170 - row * 22);
                for (int y = row * 256 + 32; y < (row + 1) * 256 - 32; y++)
                {
                    for (int x = col * 256 + 32; x < (col + 1) * 256 - 32; x++)
                    {
                        int idx = (y * width + x) * 4;
                        fallback[idx] = r; fallback[idx + 1] = g; fallback[idx + 2] = b; fallback[idx + 3] = 255;
                    }
                }
            }
        }
        return fallback;
    }

    private static string? ResolveTexturePath(string fileName)
    {
        string p1 = Path.Combine(AppContext.BaseDirectory, "textures", fileName);
        if (File.Exists(p1)) return p1;
        string p2 = Path.Combine(Directory.GetCurrentDirectory(), "textures", fileName);
        if (File.Exists(p2)) return p2;
        return null;
    }

    private static byte[]? TryLoadPngResized(string fileName, int dstW, int dstH)
    {
        try
        {
            string? path = ResolveTexturePath(fileName);
            if (path == null) return null;

            byte[] raw = File.ReadAllBytes(path);
            if (!TryDecodePng(raw, out int srcW, out int srcH, out byte[] srcRgba))
                return null;

            if (srcW == dstW && srcH == dstH)
                return srcRgba;

            return ResizeBilinear(srcRgba, srcW, srcH, dstW, dstH);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] ResizeBilinear(byte[] src, int sw, int sh, int dw, int dh)
    {
        byte[] dst = new byte[dw * dh * 4];
        for (int y = 0; y < dh; y++)
        {
            float fy = (y + 0.5f) * sh / dh - 0.5f;
            int y0 = Math.Clamp((int)MathF.Floor(fy), 0, sh - 1);
            int y1 = Math.Clamp(y0 + 1, 0, sh - 1);
            float ty = Math.Clamp(fy - y0, 0f, 1f);

            for (int x = 0; x < dw; x++)
            {
                float fx = (x + 0.5f) * sw / dw - 0.5f;
                int x0 = Math.Clamp((int)MathF.Floor(fx), 0, sw - 1);
                int x1 = Math.Clamp(x0 + 1, 0, sw - 1);
                float tx = Math.Clamp(fx - x0, 0f, 1f);

                int i00 = (y0 * sw + x0) * 4;
                int i10 = (y0 * sw + x1) * 4;
                int i01 = (y1 * sw + x0) * 4;
                int i11 = (y1 * sw + x1) * 4;
                int di = (y * dw + x) * 4;

                for (int c = 0; c < 4; c++)
                {
                    float top = src[i00 + c] + (src[i10 + c] - src[i00 + c]) * tx;
                    float bot = src[i01 + c] + (src[i11 + c] - src[i01 + c]) * tx;
                    dst[di + c] = (byte)Math.Clamp((int)MathF.Round(top + (bot - top) * ty), 0, 255);
                }
            }
        }
        return dst;
    }

    private static bool TryDecodePng(byte[] data, out int width, out int height, out byte[] rgba)
    {
        width = 0;
        height = 0;
        rgba = [];

        if (data.Length < 33) return false;
        ReadOnlySpan<byte> sig = [137, 80, 78, 71, 13, 10, 26, 10];
        if (!data.AsSpan(0, 8).SequenceEqual(sig)) return false;

        int pos = 8;
        byte bitDepth = 0;
        byte colorType = 0;
        byte[]? palette = null;
        byte[]? trns = null;
        using var idatStream = new MemoryStream();

        while (pos + 12 <= data.Length)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos, 4));
            var type = data.AsSpan(pos + 4, 4);
            int dataPos = pos + 8;
            if (dataPos + (long)len + 4 > data.Length) break;

            if (type.SequenceEqual("IHDR"u8) && len >= 13)
            {
                width = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(dataPos, 4));
                height = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(dataPos + 4, 4));
                bitDepth = data[dataPos + 8];
                colorType = data[dataPos + 9];
                byte interlace = data[dataPos + 12];
                if (width <= 0 || height <= 0 || width > 8192 || height > 8192 || interlace != 0)
                    return false;
                if (bitDepth != 8 && bitDepth != 16)
                    return false;
            }
            else if (type.SequenceEqual("PLTE"u8))
            {
                palette = data.AsSpan(dataPos, (int)len).ToArray();
            }
            else if (type.SequenceEqual("tRNS"u8))
            {
                trns = data.AsSpan(dataPos, (int)len).ToArray();
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                idatStream.Write(data, dataPos, (int)len);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                break;
            }

            pos = dataPos + (int)len + 4;
        }

        if (width == 0 || height == 0 || idatStream.Length == 0) return false;

        int channels = colorType switch
        {
            0 => 1, // Grayscale
            2 => 3, // RGB
            3 => 1, // Palette
            4 => 2, // Gray + Alpha
            6 => 4, // RGBA
            _ => 0
        };
        if (channels == 0) return false;

        int bpp = channels * (bitDepth / 8);
        int stride = width * bpp;
        byte[] scanlines = new byte[height * stride];

        idatStream.Position = 0;
        using (var zlib = new ZLibStream(idatStream, CompressionMode.Decompress))
        {
            byte[] prevRow = new byte[stride];
            byte[] currRow = new byte[stride];

            for (int y = 0; y < height; y++)
            {
                int fByte = zlib.ReadByte();
                if (fByte < 0) return false;

                int read = 0;
                while (read < stride)
                {
                    int n = zlib.Read(currRow, read, stride - read);
                    if (n <= 0) return false;
                    read += n;
                }

                for (int i = 0; i < stride; i++)
                {
                    byte a = i >= bpp ? currRow[i - bpp] : (byte)0;
                    byte b = prevRow[i];
                    byte c = i >= bpp ? prevRow[i - bpp] : (byte)0;
                    byte rawVal = currRow[i];

                    currRow[i] = fByte switch
                    {
                        0 => rawVal,
                        1 => (byte)(rawVal + a),
                        2 => (byte)(rawVal + b),
                        3 => (byte)(rawVal + ((a + b) >> 1)),
                        4 => (byte)(rawVal + Paeth(a, b, c)),
                        _ => rawVal
                    };
                }

                Buffer.BlockCopy(currRow, 0, scanlines, y * stride, stride);
                (prevRow, currRow) = (currRow, prevRow);
            }
        }

        rgba = new byte[width * height * 4];
        int step = bitDepth == 16 ? 2 : 1;

        for (int y = 0; y < height; y++)
        {
            int rowOff = y * stride;
            for (int x = 0; x < width; x++)
            {
                int srcOff = rowOff + x * bpp;
                int dstOff = (y * width + x) * 4;

                switch (colorType)
                {
                    case 0:
                    {
                        byte g = scanlines[srcOff];
                        rgba[dstOff] = g; rgba[dstOff + 1] = g; rgba[dstOff + 2] = g; rgba[dstOff + 3] = 255;
                        break;
                    }
                    case 2:
                    {
                        rgba[dstOff] = scanlines[srcOff];
                        rgba[dstOff + 1] = scanlines[srcOff + step];
                        rgba[dstOff + 2] = scanlines[srcOff + step * 2];
                        rgba[dstOff + 3] = 255;
                        break;
                    }
                    case 3:
                    {
                        int idx = scanlines[srcOff];
                        if (palette != null && idx * 3 + 2 < palette.Length)
                        {
                            rgba[dstOff] = palette[idx * 3];
                            rgba[dstOff + 1] = palette[idx * 3 + 1];
                            rgba[dstOff + 2] = palette[idx * 3 + 2];
                            rgba[dstOff + 3] = (trns != null && idx < trns.Length) ? trns[idx] : (byte)255;
                        }
                        break;
                    }
                    case 4:
                    {
                        byte g = scanlines[srcOff];
                        rgba[dstOff] = g; rgba[dstOff + 1] = g; rgba[dstOff + 2] = g;
                        rgba[dstOff + 3] = scanlines[srcOff + step];
                        break;
                    }
                    case 6:
                    {
                        rgba[dstOff] = scanlines[srcOff];
                        rgba[dstOff + 1] = scanlines[srcOff + step];
                        rgba[dstOff + 2] = scanlines[srcOff + step * 2];
                        rgba[dstOff + 3] = scanlines[srcOff + step * 3];
                        break;
                    }
                }
            }
        }

        return true;
    }

    private static byte Paeth(byte a, byte b, byte c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        if (pb <= pc) return b;
        return c;
    }

    private static byte[] GenerateFallbackLayer(int layer, int size)
    {
        byte[] tex = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            float v = (float)y / size;
            for (int x = 0; x < size; x++)
            {
                float u = (float)x / size;
                float rF, gF, bF;

                switch (layer)
                {
                    case 0: // grass: многослойный луг с травинками и мягкой почвой
                    {
                        float macro = PeriodicFbm(u, v, 4, 3, 11);
                        float tuft = PeriodicFbm(u, v, 16, 4, 23);
                        float blades = PeriodicFbm(u * 1.4f, v * 0.85f, 28, 3, 47);
                        float detail = macro * 0.35f + tuft * 0.40f + blades * 0.25f;
                        rF = 76f + detail * 44f + (blades - 0.5f) * 14f;
                        gF = 116f + detail * 52f + (tuft - 0.5f) * 16f;
                        bF = 56f + detail * 28f;
                        break;
                    }
                    case 1: // sand: ветровая рябь и мелкие песчинки
                    {
                        float fbm = PeriodicFbm(u, v, 8, 4, 61);
                        float ripplePhase = (u * 6f + v * 2f + fbm * 1.4f) * MathF.Tau;
                        float ripple = 0.5f + 0.5f * MathF.Sin(ripplePhase);
                        float grain = PeriodicNoise(u * 48f, v * 48f, 48, 73);
                        float mixVal = ripple * 0.38f + fbm * 0.42f + grain * 0.20f;
                        rF = 186f + mixVal * 40f;
                        gF = 166f + mixVal * 36f;
                        bF = 126f + mixVal * 28f;
                        break;
                    }
                    case 2: // rock: трещиноватый гранит (Worley + FBM)
                    {
                        float worley = PeriodicWorley(u, v, 7, 101);
                        float crack = Math.Clamp((worley - 0.05f) * 3.8f, 0f, 1f);
                        float strata = PeriodicFbm(u, v, 10, 4, 113);
                        float grit = PeriodicNoise(u * 36f, v * 36f, 36, 127);
                        float lum = (84f + strata * 58f + grit * 22f) * (0.64f + 0.36f * crack);
                        rF = lum * 0.99f;
                        gF = lum * 1.01f;
                        bF = lum * 1.05f;
                        break;
                    }
                    case 3: // wood: доски с фасками, годичными кольцами и волокнами
                    {
                        int plankIdx = (int)(v * 5f);
                        float plankV = (v * 5f) - plankIdx;
                        float seam = MathF.Min(plankV, 1f - plankV);
                        float seamDark = Math.Clamp(seam / 0.045f, 0.38f, 1.0f);
                        float uOff = u + plankIdx * 0.37f;
                        float warp = PeriodicFbm(uOff, v, 6, 3, 139) * 0.16f;
                        float ring = 0.5f + 0.5f * MathF.Sin((v * 18f + warp * 12f + plankIdx * 1.9f) * MathF.Tau);
                        float fibers = PeriodicNoise(uOff * 4f, v * 52f, 52, 151);
                        float tone = 0.88f + ((plankIdx * 37) % 5) * 0.055f;
                        float grain = (0.72f + ring * 0.18f + fibers * 0.16f) * seamDark * tone;
                        rF = 148f * grain;
                        gF = 102f * grain;
                        bF = 64f * grain;
                        break;
                    }
                    case 4: // bark: глубокие вертикальные борозды коры
                    {
                        float warp = PeriodicFbm(u, v, 8, 3, 163) * 0.25f;
                        float ridge = MathF.Abs(PeriodicNoise((u + warp) * 24f, v * 5f, 24, 173) * 2f - 1f);
                        float moss = Math.Clamp((PeriodicFbm(u, v, 6, 3, 181) - 0.54f) * 3.0f, 0f, 0.35f);
                        float groove = 0.55f + 0.45f * MathF.Pow(1f - ridge, 0.7f);
                        rF = (88f * groove) * (1f - moss) + 56f * moss;
                        gF = (60f * groove) * (1f - moss) + 74f * moss;
                        bF = (42f * groove) * (1f - moss) + 40f * moss;
                        break;
                    }
                    default: // foliage: сосновая хвоя с тенью в глубине веток
                    {
                        float cluster = PeriodicFbm(u, v, 8, 4, 197);
                        float needles = PeriodicFbm(u * 2f, v * 2f, 24, 3, 211);
                        float speck = PeriodicNoise(u * 40f, v * 40f, 40, 223);
                        float shade = cluster * 0.45f + needles * 0.38f + speck * 0.17f;
                        rF = 44f + shade * 46f;
                        gF = 92f + shade * 72f;
                        bF = 48f + shade * 38f;
                        break;
                    }
                }

                int idx = (y * size + x) * 4;
                tex[idx] = (byte)Math.Clamp((int)rF, 0, 255);
                tex[idx + 1] = (byte)Math.Clamp((int)gF, 0, 255);
                tex[idx + 2] = (byte)Math.Clamp((int)bF, 0, 255);
                tex[idx + 3] = 255;
            }
        }
        return tex;
    }

    private static float Hash2D(int x, int y, int period, int seed)
    {
        int wx = ((x % period) + period) % period;
        int wy = ((y % period) + period) % period;
        uint h = (uint)(wx * 374761393 + wy * 668265263 + seed * 1442695041);
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h ^ (h >> 16)) & 0x00FFFFFFu) / 16777215f;
    }

    private static float PeriodicNoise(float x, float y, int period, int seed)
    {
        int x0 = (int)MathF.Floor(x);
        int y0 = (int)MathF.Floor(y);
        float fx = x - x0;
        float fy = y - y0;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);

        float a = Hash2D(x0, y0, period, seed);
        float b = Hash2D(x0 + 1, y0, period, seed);
        float c = Hash2D(x0, y0 + 1, period, seed);
        float d = Hash2D(x0 + 1, y0 + 1, period, seed);

        return (a + (b - a) * fx) + ((c + (d - c) * fx) - (a + (b - a) * fx)) * fy;
    }

    private static float PeriodicFbm(float u, float v, int baseFreq, int octaves, int seed)
    {
        float sum = 0f;
        float amp = 0.5f;
        float norm = 0f;
        int freq = baseFreq;
        for (int o = 0; o < octaves; o++)
        {
            sum += PeriodicNoise(u * freq, v * freq, freq, seed + o * 31) * amp;
            norm += amp;
            freq *= 2;
            amp *= 0.5f;
        }
        return sum / MathF.Max(0.0001f, norm);
    }

    private static float PeriodicWorley(float u, float v, int cells, int seed)
    {
        float gx = u * cells;
        float gy = v * cells;
        int cx = (int)MathF.Floor(gx);
        int cy = (int)MathF.Floor(gy);
        float f1 = 10f, f2 = 10f;

        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int nx = cx + dx;
                int ny = cy + dy;
                float px = nx + 0.15f + 0.70f * Hash2D(nx, ny, cells, seed);
                float py = ny + 0.15f + 0.70f * Hash2D(nx, ny, cells, seed + 97);
                float ddx = px - gx;
                float ddy = py - gy;
                float d = MathF.Sqrt(ddx * ddx + ddy * ddy);
                if (d < f1) { f2 = f1; f1 = d; }
                else if (d < f2) { f2 = d; }
            }
        }
        return f2 - f1;
    }
}
