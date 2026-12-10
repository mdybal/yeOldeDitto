using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MyDitto.App.Services;

/// <summary>Decodes clipboard images (PNG, DIB, DIBV5) and produces PNG, thumbnails and DIBs (IMG-2, IMG-3, STO-3).</summary>
public static class ImageCodec
{
    private const int BI_RGB = 0, BI_BITFIELDS = 3, BI_JPEG = 4, BI_PNG = 5, BI_ALPHABITFIELDS = 6;
    public const int ThumbnailMax = 256;

    public static BitmapSource DecodePng(byte[] png)
    {
        using var ms = new MemoryStream(png);
        var decoder = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return ToBgra32(decoder.Frames[0]);
    }

    public static BitmapSource ToBgra32(BitmapSource source)
    {
        BitmapSource result = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        if (result.DpiX != 96 || result.DpiY != 96)
        {
            var px = GetPixels(result, out int stride);
            result = BitmapSource.Create(result.PixelWidth, result.PixelHeight, 96, 96, PixelFormats.Bgra32, null, px, stride);
        }
        if (result.CanFreeze) result.Freeze();
        return result;
    }

    public static byte[] GetPixels(BitmapSource bgra, out int stride)
    {
        stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    /// <summary>Decodes a packed DIB (CF_DIB / CF_DIBV5) to BGRA32.</summary>
    public static BitmapSource DecodeDib(byte[] dib)
    {
        if (dib.Length < 40) throw new InvalidDataException("DIB is too short.");
        int headerSize = BitConverter.ToInt32(dib, 0);
        int width = BitConverter.ToInt32(dib, 4);
        int rawHeight = BitConverter.ToInt32(dib, 8);
        int bitCount = BitConverter.ToInt16(dib, 14);
        int compression = BitConverter.ToInt32(dib, 16);
        int sizeImage = BitConverter.ToInt32(dib, 20);
        int clrUsed = BitConverter.ToInt32(dib, 32);
        bool topDown = rawHeight < 0;
        int height = Math.Abs(rawHeight);
        if (width <= 0 || height <= 0 || headerSize < 40 || headerSize > dib.Length)
            throw new InvalidDataException("Invalid DIB header.");

        if (compression is BI_JPEG or BI_PNG)
        {
            int len = sizeImage > 0 ? Math.Min(sizeImage, dib.Length - headerSize) : dib.Length - headerSize;
            using var ms = new MemoryStream(dib, headerSize, len);
            var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return ToBgra32(dec.Frames[0]);
        }

        uint rMask = 0x00FF0000, gMask = 0x0000FF00, bMask = 0x000000FF, aMask = 0;
        int maskBytes = 0;
        if (compression is BI_BITFIELDS or BI_ALPHABITFIELDS)
        {
            if (headerSize >= 52)
            {
                rMask = BitConverter.ToUInt32(dib, 40);
                gMask = BitConverter.ToUInt32(dib, 44);
                bMask = BitConverter.ToUInt32(dib, 48);
                if (headerSize >= 56) aMask = BitConverter.ToUInt32(dib, 52);
            }
            else
            {
                maskBytes = compression == BI_ALPHABITFIELDS ? 16 : 12;
                rMask = BitConverter.ToUInt32(dib, headerSize);
                gMask = BitConverter.ToUInt32(dib, headerSize + 4);
                bMask = BitConverter.ToUInt32(dib, headerSize + 8);
                if (compression == BI_ALPHABITFIELDS) aMask = BitConverter.ToUInt32(dib, headerSize + 12);
            }
        }
        else if (headerSize >= 56)
        {
            aMask = BitConverter.ToUInt32(dib, 52);
        }

        int paletteEntries = bitCount <= 8 ? (clrUsed == 0 ? 1 << bitCount : clrUsed) : clrUsed;
        int pixelOffset = headerSize + maskBytes + paletteEntries * 4;
        bool standardMasks = rMask == 0x00FF0000 && gMask == 0x0000FF00 && bMask == 0x000000FF;

        if (bitCount == 32 && (compression is BI_RGB or BI_BITFIELDS or BI_ALPHABITFIELDS) && standardMasks)
            return Decode32(dib, pixelOffset, width, height, topDown, useAlpha: aMask == 0xFF000000 || compression == BI_RGB);
        if (bitCount == 24 && compression == BI_RGB)
            return Decode24(dib, pixelOffset, width, height, topDown);

        // Anything else (palettes, 16 bpp, RLE...): let WIC's BMP decoder handle it.
        var file = new byte[14 + dib.Length];
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        BitConverter.TryWriteBytes(file.AsSpan(2), file.Length);
        BitConverter.TryWriteBytes(file.AsSpan(10), 14 + pixelOffset);
        dib.CopyTo(file, 14);
        using (var ms = new MemoryStream(file))
        {
            var dec = new BmpBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return ToBgra32(dec.Frames[0]);
        }
    }

    private static BitmapSource Decode32(byte[] dib, int offset, int width, int height, bool topDown, bool useAlpha)
    {
        int stride = width * 4;
        if ((long)offset + (long)stride * height > dib.Length)
            throw new InvalidDataException("DIB pixel data is truncated.");
        var pixels = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            int src = offset + (topDown ? y : height - 1 - y) * stride;
            Buffer.BlockCopy(dib, src, pixels, y * stride, stride);
        }

        // Many apps leave the alpha byte of CF_DIB at 0: treat an all-zero alpha channel as opaque.
        bool anyAlpha = false;
        if (useAlpha)
        {
            for (int i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0) { anyAlpha = true; break; }
            }
        }
        if (!anyAlpha)
        {
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        }
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bmp.Freeze();
        return bmp;
    }

    private static BitmapSource Decode24(byte[] dib, int offset, int width, int height, bool topDown)
    {
        int srcStride = (width * 3 + 3) & ~3;
        if ((long)offset + (long)srcStride * height > dib.Length)
            throw new InvalidDataException("DIB pixel data is truncated.");
        int stride = width * 4;
        var pixels = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            int src = offset + (topDown ? y : height - 1 - y) * srcStride;
            int dst = y * stride;
            for (int x = 0; x < width; x++)
            {
                pixels[dst++] = dib[src++];
                pixels[dst++] = dib[src++];
                pixels[dst++] = dib[src++];
                pixels[dst++] = 255;
            }
        }
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bmp.Freeze();
        return bmp;
    }

    public static byte[] EncodePng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    /// <summary>PNG thumbnail, at most <see cref="ThumbnailMax"/> px on the long side (STO-3).</summary>
    public static byte[] MakeThumbnail(BitmapSource source)
    {
        double scale = Math.Min(1.0, (double)ThumbnailMax / Math.Max(source.PixelWidth, source.PixelHeight));
        if (scale >= 1.0)
            return EncodePng(source);
        var target = new RenderTargetBitmap(
            Math.Max(1, (int)Math.Round(source.PixelWidth * scale)),
            Math.Max(1, (int)Math.Round(source.PixelHeight * scale)),
            96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
            dc.DrawImage(source, new Rect(0, 0, target.PixelWidth, target.PixelHeight));
        target.Render(visual);
        return EncodePng(target);
    }

    /// <summary>
    /// CF_DIB for older apps: 24 bpp, composited over white so transparent areas don't turn black (IMG-3).
    /// </summary>
    public static byte[] ToDib(BitmapSource bgra)
    {
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        var src = GetPixels(bgra, out int srcStride);
        int stride = (w * 3 + 3) & ~3;
        var dib = new byte[40 + stride * h];
        WriteInfoHeader(dib, 40, w, h, 24, BI_RGB, stride * h);
        for (int y = 0; y < h; y++)
        {
            int s = (h - 1 - y) * srcStride; // bottom-up
            int d = 40 + y * stride;
            for (int x = 0; x < w; x++, s += 4)
            {
                int a = src[s + 3];
                dib[d++] = (byte)((src[s] * a + 255 * (255 - a)) / 255);
                dib[d++] = (byte)((src[s + 1] * a + 255 * (255 - a)) / 255);
                dib[d++] = (byte)((src[s + 2] * a + 255 * (255 - a)) / 255);
            }
        }
        return dib;
    }

    /// <summary>CF_DIBV5: 32 bpp BI_BITFIELDS with an alpha mask (IMG-3).</summary>
    public static byte[] ToDibV5(BitmapSource bgra)
    {
        const int headerSize = 124;
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        var src = GetPixels(bgra, out int stride);
        var dib = new byte[headerSize + stride * h];
        WriteInfoHeader(dib, headerSize, w, h, 32, BI_BITFIELDS, stride * h);
        BitConverter.TryWriteBytes(dib.AsSpan(40), 0x00FF0000u);
        BitConverter.TryWriteBytes(dib.AsSpan(44), 0x0000FF00u);
        BitConverter.TryWriteBytes(dib.AsSpan(48), 0x000000FFu);
        BitConverter.TryWriteBytes(dib.AsSpan(52), 0xFF000000u);
        BitConverter.TryWriteBytes(dib.AsSpan(56), 0x73524742u); // LCS_sRGB
        BitConverter.TryWriteBytes(dib.AsSpan(108), 4);          // LCS_GM_IMAGES
        for (int y = 0; y < h; y++)
            Buffer.BlockCopy(src, (h - 1 - y) * stride, dib, headerSize + y * stride, stride);
        return dib;
    }

    private static void WriteInfoHeader(byte[] dib, int headerSize, int w, int h, short bitCount, int compression, int sizeImage)
    {
        BitConverter.TryWriteBytes(dib.AsSpan(0), headerSize);
        BitConverter.TryWriteBytes(dib.AsSpan(4), w);
        BitConverter.TryWriteBytes(dib.AsSpan(8), h);
        BitConverter.TryWriteBytes(dib.AsSpan(12), (short)1);
        BitConverter.TryWriteBytes(dib.AsSpan(14), bitCount);
        BitConverter.TryWriteBytes(dib.AsSpan(16), compression);
        BitConverter.TryWriteBytes(dib.AsSpan(20), sizeImage);
        BitConverter.TryWriteBytes(dib.AsSpan(24), 3780); // 96 DPI in pixels per meter
        BitConverter.TryWriteBytes(dib.AsSpan(28), 3780);
    }

    public static BitmapImage LoadForDisplay(byte[] png, int decodeHeight = 0)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = new MemoryStream(png);
        if (decodeHeight > 0) img.DecodePixelHeight = decodeHeight;
        img.EndInit();
        img.Freeze();
        return img;
    }
}
