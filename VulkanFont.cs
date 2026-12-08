using System.Numerics;
using System.Runtime.InteropServices;

namespace IslandsGame.UI;

public readonly record struct GlyphInfo(Vector2 UvMin, Vector2 UvMax, float Width, float Height, float Advance);

public sealed class VulkanFontAtlas
{
    public const int AtlasWidth = 1024;
    public const int AtlasHeight = 1024;
    public const int BaseFontSizePx = 42;

    public byte[] PixelsRgba { get; }
    public Dictionary<char, GlyphInfo> Glyphs { get; } = [];
    public Vector2 WhiteUv { get; }

    public VulkanFontAtlas()
    {
        PixelsRgba = new byte[AtlasWidth * AtlasHeight * 4];
        WhiteUv = new Vector2(8f / AtlasWidth, 8f / AtlasHeight);

        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
                SetPixel(x, y, 255, 255, 255, 255);

        if (OperatingSystem.IsWindows() && TryBuildWindowsFontAtlas())
            return;

        BuildFallbackBitmapAtlas();
    }

    private void SetPixel(int x, int y, byte r, byte g, byte b, byte a)
    {
        int idx = (y * AtlasWidth + x) * 4;
        PixelsRgba[idx] = r;
        PixelsRgba[idx + 1] = g;
        PixelsRgba[idx + 2] = b;
        PixelsRgba[idx + 3] = a;
    }

    private static string BuildCharset()
    {
        var chars = new List<char>(220);
        for (char c = (char)32; c <= (char)126; c++) chars.Add(c);
        for (char c = 'А'; c <= 'Я'; c++) chars.Add(c);
        for (char c = 'а'; c <= 'я'; c++) chars.Add(c);
        chars.Add('Ё'); chars.Add('ё');
        chars.Add('«'); chars.Add('»');
        chars.Add('—'); chars.Add('·');
        chars.Add('→'); chars.Add('№');
        chars.Add('•');
        return new string([.. chars]);
    }

    private unsafe bool TryBuildWindowsFontAtlas()
    {
        IntPtr hdc = IntPtr.Zero;
        IntPtr hBmp = IntPtr.Zero;
        IntPtr hFont = IntPtr.Zero;
        IntPtr oldBmp = IntPtr.Zero;
        IntPtr oldFont = IntPtr.Zero;

        try
        {
            hdc = CreateCompatibleDC(IntPtr.Zero);
            if (hdc == IntPtr.Zero) return false;

            var bmi = new BitmapInfo
            {
                bmiHeader = new BitmapInfoHeader
                {
                    biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                    biWidth = AtlasWidth,
                    biHeight = -AtlasHeight,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };

            hBmp = CreateDIBSection(hdc, ref bmi, 0, out IntPtr bitsPtr, IntPtr.Zero, 0);
            if (hBmp == IntPtr.Zero || bitsPtr == IntPtr.Zero) return false;

            oldBmp = SelectObject(hdc, hBmp);
            ReadOnlySpan<string> candidates = ["Bahnschrift", "Trebuchet MS", "Tahoma", "Arial"];
            foreach (string face in candidates)
            {
                hFont = CreateFontW(-BaseFontSizePx, 0, 0, 0, 500, 0, 0, 0, 1, 0, 0, 4, 0, face);
                if (hFont != IntPtr.Zero) break;
            }
            if (hFont == IntPtr.Zero) return false;

            oldFont = SelectObject(hdc, hFont);
            SetBkMode(hdc, 1);
            SetBkColor(hdc, 0x00000000);
            SetTextColor(hdc, 0x00FFFFFF);

            new Span<byte>((void*)bitsPtr, AtlasWidth * AtlasHeight * 4).Clear();

            int curX = 32;
            int curY = 32;
            int rowH = BaseFontSizePx + 20;

            foreach (char ch in BuildCharset())
            {
                string s = ch.ToString();
                if (!GetTextExtentPoint32W(hdc, s, 1, out Size sz)) continue;

                int adv = Math.Max(6, sz.cx);
                int gw = adv + 10;
                int gh = Math.Max(BaseFontSizePx + 10, sz.cy + 6);

                if (curX + gw + 10 >= AtlasWidth)
                {
                    curX = 32;
                    curY += rowH;
                    if (curY + rowH >= AtlasHeight) break;
                }

                TextOutW(hdc, curX + 4, curY + 2, s, 1);

                Glyphs[ch] = new GlyphInfo(
                    new Vector2((float)curX / AtlasWidth, (float)curY / AtlasHeight),
                    new Vector2((float)(curX + gw) / AtlasWidth, (float)(curY + gh) / AtlasHeight),
                    gw, gh, adv
                );

                curX += gw + 8;
            }

            byte* src = (byte*)bitsPtr;
            for (int y = 0; y < AtlasHeight; y++)
            {
                for (int x = 0; x < AtlasWidth; x++)
                {
                    if (x < 16 && y < 16) continue;
                    int idx = (y * AtlasWidth + x) * 4;
                    byte lum = (byte)((src[idx] + src[idx + 1] + src[idx + 2]) / 3);
                    PixelsRgba[idx] = 255;
                    PixelsRgba[idx + 1] = 255;
                    PixelsRgba[idx + 2] = 255;
                    PixelsRgba[idx + 3] = lum;
                }
            }

            return Glyphs.Count > 50;
        }
        catch { return false; }
        finally
        {
            if (oldFont != IntPtr.Zero) SelectObject(hdc, oldFont);
            if (oldBmp != IntPtr.Zero) SelectObject(hdc, oldBmp);
            if (hFont != IntPtr.Zero) DeleteObject(hFont);
            if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
            if (hdc != IntPtr.Zero) DeleteDC(hdc);
        }
    }

    private void BuildFallbackBitmapAtlas()
    {
        int curX = 32, curY = 32;
        foreach (char c in BuildCharset())
        {
            if (curX + 16 >= AtlasWidth) { curX = 32; curY += 18; }
            for (int r = 0; r < 7; r++)
                for (int col = 0; col < 5; col++)
                    SetPixel(curX + col * 2, curY + r * 2, 255, 255, 255, (byte)(c == ' ' ? 0 : 255));
            Glyphs[c] = new GlyphInfo(
                new Vector2((float)curX / AtlasWidth, (float)curY / AtlasHeight),
                new Vector2((float)(curX + 12) / AtlasWidth, (float)(curY + 14) / AtlasHeight),
                12f, 14f, 12f);
            curX += 16;
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Size { public int cx; public int cy; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfoHeader { public uint biSize; public int biWidth; public int biHeight; public ushort biPlanes; public ushort biBitCount; public uint biCompression; public uint biSizeImage; public int biXPelsPerMeter; public int biYPelsPerMeter; public uint biClrUsed; public uint biClrImportant; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { public BitmapInfoHeader bmiHeader; public uint bmiColors; }

    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateFontW(int cHeight, int cWidth, int cEscapement, int cOrientation, int cWeight, uint bItalic, uint bUnderline, uint bStrikeOut, uint iCharSet, uint iOutPrecision, uint iClipPrecision, uint iQuality, uint iPitchAndFamily, string pszFaceName);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfo pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetBkColor(IntPtr hdc, uint color);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern bool GetTextExtentPoint32W(IntPtr hdc, string lpString, int c, out Size psizl);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern bool TextOutW(IntPtr hdc, int x, int y, string lpString, int c);
}
