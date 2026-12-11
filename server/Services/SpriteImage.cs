using System.Buffers.Binary;
using Klippyface.Server.Models;

namespace Klippyface.Server.Services;

/// <summary>
/// An image sprite's pixels. The data is width × height 16-bit RGB565 values,
/// little-endian, row by row. A mask may follow when some pixels are see-through:
/// one bit per pixel in rows padded to whole bytes, leftmost pixel in the top bit,
/// 1 = drawn. Nodes fetch these bytes as they are (GET /api/sprites/{id}/raw).
/// </summary>
public static class SpriteImage
{
    /// <summary><see cref="Sprite.Format"/> of an image; '' is a 1-bit sprite.</summary>
    public const string Format = "rgb565";

    /// <summary>The largest panel side anything here draws on.</summary>
    public const int MaxSide = 480;

    // 4×4 ordered dither, the same table the firmware and the Web UI use on monochrome panels
    private static readonly byte[,] Bayer =
    {
        { 0, 8, 2, 10 },
        { 12, 4, 14, 6 },
        { 3, 11, 1, 9 },
        { 15, 7, 13, 5 },
    };

    public static bool IsImage(Sprite sprite) => sprite.Format == Format;

    public static int PixelBytes(int width, int height) => width * height * 2;

    public static int MaskBytes(int width, int height) => (width + 7) / 8 * height;

    /// <summary>The sprite's bytes when they are a whole image of its size, with or without a mask; else null.</summary>
    public static byte[]? Decode(Sprite sprite)
    {
        if (sprite.Width is < 1 or > MaxSide || sprite.Height is < 1 or > MaxSide) return null;
        byte[] data;
        try
        {
            data = Convert.FromBase64String(sprite.DataBase64);
        }
        catch (FormatException)
        {
            return null;
        }
        var pixels = PixelBytes(sprite.Width, sprite.Height);
        return data.Length == pixels || data.Length == pixels + MaskBytes(sprite.Width, sprite.Height) ? data : null;
    }

    /// <summary>
    /// Changes whenever the pixels do (FNV-1a), so a node knows the copy it holds is
    /// stale. Never 0, which the firmware reads as "no version".
    /// </summary>
    public static uint Version(ReadOnlySpan<byte> data)
    {
        var hash = 2166136261u;
        foreach (var b in data)
            hash = (hash ^ b) * 16777619u;
        return hash == 0 ? 1 : hash;
    }

    /// <summary>Brightness 0–255 of an RGB565 pixel.</summary>
    public static int Luminance(ushort pixel)
    {
        var r = ((pixel >> 11) * 527 + 23) >> 6;
        var g = (((pixel >> 5) & 0x3F) * 259 + 33) >> 6;
        var b = ((pixel & 0x1F) * 527 + 23) >> 6;
        return (r * 77 + g * 150 + b * 29) >> 8;
    }

    /// <summary>Whether a pixel of this brightness is lit at (x, y) on a monochrome panel.</summary>
    public static bool Lit(int luminance, int x, int y) => luminance > Bayer[y & 3, x & 3] * 16 + 8;

    /// <summary>
    /// The image as a 1-bit sprite, dithered, for firmware that only knows those:
    /// rows padded to whole bytes, leftmost pixel in the top bit.
    /// </summary>
    public static byte[] ToOneBit(ReadOnlySpan<byte> data, int width, int height)
    {
        var stride = (width + 7) / 8;
        var pixels = PixelBytes(width, height);
        var mask = data.Length > pixels ? data[pixels..] : default;
        var bits = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var bit = (byte)(0x80 >> (x % 8));
                if (!mask.IsEmpty && (mask[y * stride + x / 8] & bit) == 0) continue;
                var pixel = BinaryPrimitives.ReadUInt16LittleEndian(data[((y * width + x) * 2)..]);
                if (Lit(Luminance(pixel), x, y)) bits[y * stride + x / 8] |= bit;
            }
        }
        return bits;
    }
}
