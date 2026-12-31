using System;

namespace MelonLoader.Installer.Core.Images;

/// <summary>
/// An 8-bit RGBA image (straight alpha), row-major.
/// </summary>
internal sealed class RgbaImage(int width, int height, byte[]? pixels = null)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Pixels { get; } = pixels ?? new byte[width * height * 4];

    /// <summary>
    /// Bounds of the pixels that aren't (almost) fully transparent, or the whole image if there are none.
    /// </summary>
    public (int X, int Y, int Width, int Height) VisibleBounds(byte threshold = 16)
    {
        int minX = Width, minY = Height, maxX = -1, maxY = -1;
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                if (Pixels[(y * Width + x) * 4 + 3] <= threshold)
                    continue;
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }
        }

        return maxX < 0 ? (0, 0, Width, Height) : (minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    public RgbaImage Crop(int x, int y, int width, int height)
    {
        RgbaImage result = new(width, height);
        for (int row = 0; row < height; row++)
            Buffer.BlockCopy(Pixels, ((y + row) * Width + x) * 4, result.Pixels, row * width * 4, width * 4);
        return result;
    }

    /// <summary>
    /// Bilinear resize in premultiplied alpha, with box pre-filtering when shrinking a lot.
    /// </summary>
    public RgbaImage Resize(int width, int height)
    {
        RgbaImage source = this;
        // Halve first so bilinear sampling never skips source pixels
        while (source.Width >= width * 2 && source.Height >= height * 2)
            source = source.Halve();

        RgbaImage result = new(width, height);
        float scaleX = (float)source.Width / width, scaleY = (float)source.Height / height;
        Span<float> sum = stackalloc float[4];

        for (int y = 0; y < height; y++)
        {
            float sy = Math.Clamp((y + 0.5f) * scaleY - 0.5f, 0, source.Height - 1);
            int y0 = (int)sy, y1 = Math.Min(y0 + 1, source.Height - 1);
            float fy = sy - y0;

            for (int x = 0; x < width; x++)
            {
                float sx = Math.Clamp((x + 0.5f) * scaleX - 0.5f, 0, source.Width - 1);
                int x0 = (int)sx, x1 = Math.Min(x0 + 1, source.Width - 1);
                float fx = sx - x0;

                sum.Clear();
                source.AddPremultiplied(sum, x0, y0, (1 - fx) * (1 - fy));
                source.AddPremultiplied(sum, x1, y0, fx * (1 - fy));
                source.AddPremultiplied(sum, x0, y1, (1 - fx) * fy);
                source.AddPremultiplied(sum, x1, y1, fx * fy);
                result.SetFromPremultiplied(x, y, sum);
            }
        }

        return result;
    }

    private RgbaImage Halve()
    {
        RgbaImage result = new(Width / 2, Height / 2);
        Span<float> sum = stackalloc float[4];
        for (int y = 0; y < result.Height; y++)
        {
            for (int x = 0; x < result.Width; x++)
            {
                sum.Clear();
                AddPremultiplied(sum, x * 2, y * 2, 0.25f);
                AddPremultiplied(sum, x * 2 + 1, y * 2, 0.25f);
                AddPremultiplied(sum, x * 2, y * 2 + 1, 0.25f);
                AddPremultiplied(sum, x * 2 + 1, y * 2 + 1, 0.25f);
                result.SetFromPremultiplied(x, y, sum);
            }
        }
        return result;
    }

    private void AddPremultiplied(Span<float> sum, int x, int y, float weight)
    {
        int i = (y * Width + x) * 4;
        float a = Pixels[i + 3] * weight;
        sum[0] += Pixels[i] * a;
        sum[1] += Pixels[i + 1] * a;
        sum[2] += Pixels[i + 2] * a;
        sum[3] += a;
    }

    private void SetFromPremultiplied(int x, int y, ReadOnlySpan<float> sum)
    {
        int i = (y * Width + x) * 4;
        if (sum[3] <= 0)
        {
            Pixels[i] = Pixels[i + 1] = Pixels[i + 2] = Pixels[i + 3] = 0;
            return;
        }
        Pixels[i] = ToByte(sum[0] / sum[3]);
        Pixels[i + 1] = ToByte(sum[1] / sum[3]);
        Pixels[i + 2] = ToByte(sum[2] / sum[3]);
        Pixels[i + 3] = ToByte(sum[3]);
    }

    /// <summary>
    /// Alpha-composites <paramref name="image"/> over this one with its top-left at (<paramref name="left"/>, <paramref name="top"/>).
    /// </summary>
    public void DrawOver(RgbaImage image, int left, int top)
    {
        for (int y = 0; y < image.Height; y++)
        {
            int ty = top + y;
            if (ty < 0 || ty >= Height)
                continue;

            for (int x = 0; x < image.Width; x++)
            {
                int tx = left + x;
                if (tx < 0 || tx >= Width)
                    continue;

                int s = (y * image.Width + x) * 4, d = (ty * Width + tx) * 4;
                float sa = image.Pixels[s + 3] / 255f;
                if (sa <= 0)
                    continue;

                float da = Pixels[d + 3] / 255f;
                float outA = sa + da * (1 - sa);
                for (int c = 0; c < 3; c++)
                    Pixels[d + c] = ToByte((image.Pixels[s + c] * sa + Pixels[d + c] * da * (1 - sa)) / outA);
                Pixels[d + 3] = ToByte(outA * 255);
            }
        }
    }

    private static byte ToByte(float value) => (byte)Math.Clamp((int)MathF.Round(value), 0, 255);
}
