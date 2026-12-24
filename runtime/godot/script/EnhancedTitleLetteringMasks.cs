// SPDX-License-Identifier: MIT
// Managed-only preparation for title lettering. Godot objects stay on the
// caller's scene thread; this helper may run on a bounded background worker.
using System;
using System.IO;

internal static class EnhancedTitleLetteringMasks
{
    internal sealed record Pixels(int Width, int Height, byte[] Rgba);
    // Owned, linear coverage planes on the caller's supersampled grid. Title
    // callers supply 16x input; this API performs no reduction or quantization.
    internal sealed record MaskPlanes(int Width, int Height, float[] Ink, float[] VisibleShadow);
    private const int MaximumDensity = 16;
    private const int MaximumNativeWidth = 400;
    private const int MaximumNativeHeight = 40;

    // Width/height describe the supersampled input, not native title pixels.
    // The returned channels are linear coverage: R=ink, G=visible shadow,
    // B=0, A=255. They must not be interpreted as an sRGB color texture.
    internal static Pixels Build(float[] ink, int width, int height, int density, int outputDensity, bool special, bool expandSpecialInk = true)
    {
        if (outputDensity < 1 || outputDensity > density)
            throw new InvalidDataException("Invalid title lettering output density");
        MaskPlanes planes = BuildPlanes(ink, width, height, density, special, expandSpecialInk);
        return Reduce(planes, density, outputDensity);
    }

    internal static MaskPlanes BuildPlanes(float[] ink, int width, int height, int density, bool special, bool expandSpecialInk = true)
    {
        if (ink == null || density is < 1 or > MaximumDensity ||
            width < density || height < density || width % density != 0 || height % density != 0 ||
            width > MaximumNativeWidth * density || height > MaximumNativeHeight * density ||
            ink.LongLength != (long)width * height)
            throw new InvalidDataException("Invalid title lettering mask extent or density");

        // Four float planes at most (62.5 MiB for a 400x40 cell at 16x), plus
        // small separable kernels/deque. Returned arrays never alias the input.
        // The caller's source remains unchanged even if validation fails.
        var coverage = new float[ink.Length];
        for (int i = 0; i < ink.Length; i++)
        {
            if (!float.IsFinite(ink[i])) throw new InvalidDataException("Invalid title lettering coverage");
            coverage[i] = Math.Clamp(ink[i], 0, 1);
        }
        var first = new float[ink.Length];
        var second = new float[ink.Length];
        var deque = new int[Math.Max(width, height)];
        if (special && expandSpecialInk)
        {
            // The measured DB title ink expands by 1/16 native pixel: exactly
            // one supersample pixel at the calibrated 16x extraction density.
            float inkRadius = density / 16f;
            Maximum(coverage, first, width, height, inkRadius, false, deque);
            Maximum(first, coverage, width, height, inkRadius, true, deque);
        }

        // Measured v3 model: an inner edge plus a wider, softer downward drop.
        // All radii, sigmas and offsets below are native source-pixel units.
        Maximum(coverage, first, width, height, 1.5f * density, false, deque);
        Maximum(first, second, width, height, 1.5f * density, true, deque);
        float[] edgeKernel = GaussianKernel(.25f * density);
        Blur(second, first, width, height, edgeKernel, false);
        Blur(first, second, width, height, edgeKernel, true);
        // second now holds the inner edge, retained while the drop is built.
        var drop = new float[ink.Length];
        Maximum(coverage, first, width, height, .625f * density, false, deque);
        Maximum(first, drop, width, height, .625f * density, true, deque);
        float[] dropKernel = GaussianKernel(2.25f * density);
        Blur(drop, first, width, height, dropKernel, false);
        Blur(first, drop, width, height, dropKernel, true);

        float edgeOpacity = special ? 1f : .7643636273f;
        float dropOpacity = special ? .9124909163f : .8432526134f;
        float offsetX = 1.125f * density, offsetY = 1.75f * density;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int at = y * width + x;
                // Read a separate source plane: fractional 2D translation is
                // bilinear with zero outside, independent of traversal order.
                float shifted = Bilinear(drop, width, height, x - offsetX, y - offsetY);
                float edge = Math.Clamp(second[at] * edgeOpacity, 0, 1);
                float displaced = Math.Clamp(shifted * dropOpacity, 0, 1);
                float shadow = 1 - (1 - edge) * (1 - displaced);
                first[at] = (1 - coverage[at]) * Math.Clamp(shadow, 0, 1);
            }
        }
        return new MaskPlanes(width, height, coverage, first);
    }

    private static Pixels Reduce(MaskPlanes planes, int density, int outputDensity)
    {
        int width = planes.Width, height = planes.Height;
        float[] coverage = planes.Ink, visibleShadow = planes.VisibleShadow;
        int outputWidth = width / density * outputDensity;
        int outputHeight = height / density * outputDensity;
        var rgba = new byte[checked(outputWidth * outputHeight * 4)];
        double ratio = (double)density / outputDensity;
        double area = ratio * ratio;
        // Integrate both already-composited coverage planes. Reducing raw
        // shadow first and multiplying by reduced ink would darken the edges.
        for (int y = 0; y < outputHeight; y++)
            for (int x = 0; x < outputWidth; x++)
            {
                double left = x * ratio, right = (x + 1) * ratio;
                double top = y * ratio, bottom = (y + 1) * ratio;
                double inkSum = 0, shadowSum = 0;
                int lastY = Math.Min(height, (int)Math.Ceiling(bottom));
                int lastX = Math.Min(width, (int)Math.Ceiling(right));
                for (int yy = (int)Math.Floor(top); yy < lastY; yy++)
                {
                    double vertical = Math.Max(0, Math.Min(yy + 1, bottom) - Math.Max(yy, top));
                    for (int xx = (int)Math.Floor(left); xx < lastX; xx++)
                    {
                        double weight = vertical * Math.Max(0, Math.Min(xx + 1, right) - Math.Max(xx, left));
                        int source = yy * width + xx;
                        inkSum += Math.Clamp(coverage[source], 0, 1) * weight;
                        shadowSum += visibleShadow[source] * weight;
                    }
                }
                int at = (y * outputWidth + x) * 4;
                int inkByte = Math.Clamp((int)Math.Round(255 * inkSum / area, MidpointRounding.ToEven), 0, 255);
                int shadowByte = Math.Clamp((int)Math.Round(255 * shadowSum / area, MidpointRounding.ToEven), 0, 255 - inkByte);
                rgba[at] = (byte)inkByte;
                rgba[at + 1] = (byte)shadowByte;
                rgba[at + 3] = 255;
            }
        return new Pixels(outputWidth, outputHeight, rgba);
    }

    private static float Bilinear(float[] source, int width, int height, float x, float y)
    {
        int left = (int)MathF.Floor(x), top = (int)MathF.Floor(y);
        float dx = x - left, dy = y - top;
        float a = Sample(source, width, height, left, top);
        float b = Sample(source, width, height, left + 1, top);
        float c = Sample(source, width, height, left, top + 1);
        float d = Sample(source, width, height, left + 1, top + 1);
        return (a + (b - a) * dx) * (1 - dy) + (c + (d - c) * dx) * dy;
    }

    private static float Sample(float[] source, int width, int height, int x, int y) =>
        x >= 0 && x < width && y >= 0 && y < height ? source[y * width + x] : 0;

    private static void Maximum(float[] source, float[] target, int width, int height, float radius, bool vertical, int[] deque)
    {
        int whole = (int)MathF.Floor(radius);
        float fraction = radius - whole;
        int length = vertical ? height : width, lines = vertical ? width : height;
        int step = vertical ? width : 1;
        for (int line = 0; line < lines; line++)
        {
            int start = vertical ? line : line * width;
            int head = 0, tail = 0, next = 0;
            for (int position = 0; position < length; position++)
            {
                int last = Math.Min(length - 1, position + whole);
                while (next <= last)
                {
                    float value = source[start + next * step];
                    while (tail > head && source[start + deque[tail - 1] * step] <= value) tail--;
                    deque[tail++] = next++;
                }
                while (head < tail && deque[head] < position - whole) head++;
                float maximum = source[start + deque[head] * step];
                if (fraction > 0)
                {
                    // Interpolate the adjacent integer radii when density is
                    // not a multiple of eight; calibrated 16x radii are exact.
                    float outer = maximum;
                    int before = position - whole - 1, after = position + whole + 1;
                    if (before >= 0) outer = Math.Max(outer, source[start + before * step]);
                    if (after < length) outer = Math.Max(outer, source[start + after * step]);
                    maximum += fraction * (outer - maximum);
                }
                target[start + position * step] = maximum;
            }
        }
    }

    private static float[] GaussianKernel(float sigma)
    {
        int radius = (int)Math.Ceiling(sigma * 3);
        var kernel = new float[radius * 2 + 1];
        double sum = 0;
        for (int i = -radius; i <= radius; i++)
        {
            kernel[i + radius] = (float)Math.Exp(-i * i / (2.0 * sigma * sigma));
            sum += kernel[i + radius];
        }
        for (int i = 0; i < kernel.Length; i++) kernel[i] = (float)(kernel[i] / sum);
        return kernel;
    }

    private static void Blur(float[] source, float[] target, int width, int height, float[] kernel, bool vertical)
    {
        int radius = kernel.Length / 2;
        int length = vertical ? height : width, lines = vertical ? width : height;
        int step = vertical ? width : 1;
        for (int line = 0; line < lines; line++)
        {
            int start = vertical ? line : line * width;
            for (int position = 0; position < length; position++)
            {
                float value = 0;
                int first = Math.Max(-radius, -position), last = Math.Min(radius, length - position - 1);
                for (int offset = first; offset <= last; offset++)
                    value += source[start + (position + offset) * step] * kernel[offset + radius];
                target[start + position * step] = value;
            }
        }
    }
}
