using System.Numerics;

namespace ErikTerm.Core.Images;

/// <summary>
/// Sixel decoder (DEC STD 070 / VT340): color registers (<c>#Pc;Pu;Px;Py;Pz</c>, HLS and RGB), raster attributes
/// (<c>"Pan;Pad;Ph;Pv</c>), repeat (<c>!Pn</c>), carriage return (<c>$</c>) and new band (<c>-</c>).
/// Pixels that are never painted stay transparent. Aspect ratio parameters are ignored (square pixels).
/// </summary>
public static class Sixel
{
    private const int MaxRegisters = 1024;

    /// <summary>
    /// Largest sixel image, in pixels: 4096×4096, 64 MB of RGBA (a 4K screen is 8.3 million). Lower than
    /// <see cref="ImageLimits.MaxPixels"/> because a few bytes of sixel can declare or paint an image this large: the
    /// bands being painted and the RGBA result together then stay a small part of what one image may cost.
    /// An image declared or painted larger is refused, like a PNG whose header is over the limit.
    /// </summary>
    public const long MaxPixels = 4096L * 4096;

    /// <summary>Decodes sixel data; anything wrong with it (or too large) is an <see cref="ImageDecodeException"/>.</summary>
    public static DecodedImage Decode(ReadOnlySpan<byte> data) => Decode(data, MaxPixels);

    /// <summary>
    /// Decodes sixel data into an image of at most <paramref name="maxPixels"/> pixels (never more than
    /// <see cref="MaxPixels"/>); anything wrong with it, or larger, is an <see cref="ImageDecodeException"/>.
    /// </summary>
    public static DecodedImage Decode(ReadOnlySpan<byte> data, long maxPixels)
    {
        try { return DecodeWithin(data, maxPixels, out _); }
        catch (ImageDecodeException) { throw; }
        catch (Exception e) when (e is not ThreadInterruptedException) { throw new ImageDecodeException("bad sixel data"); }
    }

    /// <summary>
    /// Decodes like <see cref="Decode(ReadOnlySpan{byte}, long)"/> without its catch-all, and reports the pixels of all
    /// the canvases it allocated (also when the image is refused), which tests hold against the limits.
    /// </summary>
    internal static DecodedImage DecodeWithin(ReadOnlySpan<byte> data, long maxPixels, out long canvasPixels)
    {
        var palette = new uint[MaxRegisters];
        DefaultPalette.CopyTo(palette);
        for (int r = 16; r < MaxRegisters; r++) palette[r] = DefaultPalette[r % 16];

        // Raster attributes and repeat counts make an image as large as they say for a few bytes: the same proportion
        // between pixels and data as for every other format decides how large this one may get.
        var canvas = new Canvas(palette, Math.Min(Math.Clamp(maxPixels, 0, MaxPixels), ImageLimits.MaxPixelsFor(data.Length)));
        try
        {
            Draw(data, canvas);
            return canvas.ToImage();
        }
        finally { canvasPixels = canvas.AllocatedPixels; }
    }

    /// <summary>Draws the data on the canvas, until the data ends or the image goes over its limit.</summary>
    private static void Draw(ReadOnlySpan<byte> data, Canvas canvas)
    {
        Span<int> args = stackalloc int[5];
        int i = 0;
        while (i < data.Length && !canvas.TooLarge)
        {
            byte b = data[i++];
            switch (b)
            {
                case >= 0x3F and <= 0x7E: canvas.Paint(b - 0x3F, 1); break;
                case (byte)'!': ReadRepeat(data, ref i, canvas); break;
                case (byte)'#': ReadColor(data, ref i, args, canvas); break;
                case (byte)'"': ReadRaster(data, ref i, args, canvas); break;
                case (byte)'$': canvas.CarriageReturn(); break;
                case (byte)'-': canvas.NextBand(); break;
                default: break; // whitespace, stray bytes
            }
        }
    }

    private static void ReadRepeat(ReadOnlySpan<byte> data, ref int i, Canvas canvas)
    {
        int n = ReadNumber(data, ref i);
        if (i < data.Length && data[i] is >= 0x3F and <= 0x7E)
        {
            canvas.Paint(data[i] - 0x3F, Math.Clamp(n, 1, ImageLimits.MaxDimension));
            i++;
        }
    }

    private static void ReadColor(ReadOnlySpan<byte> data, ref int i, Span<int> args, Canvas canvas)
    {
        int count = ReadArgs(data, ref i, args);
        int reg = Math.Clamp(args[0], 0, MaxRegisters - 1);
        if (count >= 5)
        {
            if (args[1] == 2)
                canvas.Palette[reg] = Rgb(args[2] * 255 / 100, args[3] * 255 / 100, args[4] * 255 / 100);
            else if (args[1] == 1)
                canvas.Palette[reg] = Hls(args[2], args[3], args[4]);
        }
        canvas.Color = canvas.Palette[reg];
    }

    private static void ReadRaster(ReadOnlySpan<byte> data, ref int i, Span<int> args, Canvas canvas)
    {
        int count = ReadArgs(data, ref i, args);
        if (count >= 4 && args[2] > 0 && args[3] > 0)
            canvas.Declare(Math.Min(args[2], ImageLimits.MaxDimension), Math.Min(args[3], ImageLimits.MaxDimension));
    }

    /// <summary>
    /// The pixels painted so far, band by band, with the sixel cursor and the extent of the image. Memory follows the
    /// data that actually arrives: a band (six rows) is allocated when something is painted in it, as wide as what is
    /// painted (doubling as it gets wider, never wider than the pixel limit leaves room for), and nothing is allocated
    /// up front for a declared size or a repeat count. Growing copies only that band; all bands together hold at most
    /// about twice the pixel limit, and what they ever allocated (bands grown out of included) about four times.
    /// </summary>
    private sealed class Canvas(uint[] palette, long maxPixels)
    {
        private const int BandRows = 6;

        public readonly uint[] Palette = palette;
        public uint Color = palette[0];
        private readonly long _maxPixels = maxPixels;
        private uint[]?[] _bands = []; // per band: BandRows rows, the stride is the length / BandRows
        private int _width, _height; // extent of the image: painted, or declared by raster attributes
        private int _x, _band;

        /// <summary>The image is larger than its pixel limit: it is refused, and nothing more is drawn.</summary>
        public bool TooLarge { get; private set; }

        /// <summary>Pixels of all the band arrays allocated so far, those grown out of included.</summary>
        public long AllocatedPixels { get; private set; }

        public void CarriageReturn() => _x = 0;

        public void NextBand()
        {
            _x = 0;
            _band = Math.Min(_band + 1, ImageLimits.MaxDimension / BandRows + 1);
        }

        /// <summary>
        /// Raster attributes: the size of the image, whose unpainted pixels stay transparent. Nothing is allocated for
        /// it; an image declared larger than the pixel limit is refused.
        /// </summary>
        public void Declare(int w, int h)
        {
            // The image keeps the widest and the tallest declaration, so check them together: two that each fit can
            // still add up to far more than the limit.
            int nw = Math.Max(_width, w), nh = Math.Max(_height, h);
            if ((long)nw * nh > _maxPixels) { TooLarge = true; return; }
            _width = nw;
            _height = nh;
        }

        public void Paint(int bits, int repeat)
        {
            int y0 = _band * BandRows;
            // Positions past the largest image only move the cursor (saturating: x never overflows), and a repeat paints
            // no further than that.
            if (y0 > ImageLimits.MaxDimension - BandRows || _x >= ImageLimits.MaxDimension) { _x = Advance(_x, repeat); return; }
            int x1 = Math.Min(_x + repeat, ImageLimits.MaxDimension);
            if (bits != 0)
            {
                // Only the rows the sixel paints: the last band of an image at the limit can reach below it.
                int width = Math.Max(_width, x1), height = Math.Max(_height, y0 + 32 - BitOperations.LeadingZeroCount((uint)bits));
                if ((long)width * height > _maxPixels) { TooLarge = true; return; }
                var band = BandFor(x1, (int)(_maxPixels / height));
                int stride = band.Length / BandRows;
                for (int k = 0; k < BandRows; k++)
                    if ((bits & (1 << k)) != 0) band.AsSpan(k * stride + _x, x1 - _x).Fill(Color | 0xFF000000);
                _width = width;
                _height = height;
            }
            _x = Advance(_x, repeat);
        }

        private static int Advance(int x, int repeat) => (int)Math.Min((long)x + repeat, ImageLimits.MaxDimension);

        /// <summary>
        /// The current band, at least <paramref name="w"/> wide: allocated, or grown to twice its width (at most
        /// <paramref name="maxW"/>, as wide as the image can still get, which is at least <paramref name="w"/>).
        /// </summary>
        private uint[] BandFor(int w, int maxW)
        {
            if (_band >= _bands.Length) Array.Resize(ref _bands, Math.Max(_band + 1, _bands.Length * 2));
            var band = _bands[_band] ?? [];
            int stride = band.Length / BandRows;
            if (w <= stride) return band;
            int nw = Math.Max(w, Math.Min(stride * 2, Math.Min(maxW, ImageLimits.MaxDimension)));
            var next = new uint[nw * BandRows];
            for (int k = 0; k < BandRows; k++) band.AsSpan(k * stride, stride).CopyTo(next.AsSpan(k * nw));
            AllocatedPixels += next.Length;
            return _bands[_band] = next;
        }

        public DecodedImage ToImage()
        {
            if (TooLarge) throw new ImageDecodeException("sixel image too large");
            if (_width == 0 || _height == 0) throw new ImageDecodeException("empty sixel image");
            var rgba = new byte[(long)_width * _height * 4];
            for (int b = 0; b < _bands.Length; b++)
            {
                if (_bands[b] is not { } band) continue;
                int stride = band.Length / BandRows, rows = Math.Min(BandRows, _height - b * BandRows);
                for (int k = 0; k < rows; k++)
                    CopyRow(band.AsSpan(k * stride, Math.Min(stride, _width)), rgba.AsSpan((int)((long)(b * BandRows + k) * _width * 4)));
            }
            return new DecodedImage(_width, _height, rgba);
        }

        private static void CopyRow(ReadOnlySpan<uint> row, Span<byte> rgba)
        {
            for (int px = 0; px < row.Length; px++)
            {
                uint c = row[px];
                int o = px * 4;
                rgba[o] = (byte)(c >> 16);
                rgba[o + 1] = (byte)(c >> 8);
                rgba[o + 2] = (byte)c;
                rgba[o + 3] = (byte)(c >> 24);
            }
        }
    }

    private static int ReadNumber(ReadOnlySpan<byte> d, ref int i)
    {
        int n = 0;
        while (i < d.Length && d[i] is >= (byte)'0' and <= (byte)'9')
        {
            n = Math.Min(n * 10 + (d[i] - '0'), 1_000_000);
            i++;
        }
        return n;
    }

    private static int ReadArgs(ReadOnlySpan<byte> d, ref int i, Span<int> args)
    {
        args.Clear();
        int count = 0;
        while (true)
        {
            int n = ReadNumber(d, ref i);
            if (count < args.Length) args[count] = n;
            count++;
            if (i < d.Length && d[i] == ';') { i++; continue; }
            return count;
        }
    }

    private static uint Rgb(int r, int g, int b) => (uint)(Math.Clamp(r, 0, 255) << 16 | Math.Clamp(g, 0, 255) << 8 | Math.Clamp(b, 0, 255));

    /// <summary>DEC HLS: hue 0–360 with 0 = blue (red at 120), lightness and saturation 0–100.</summary>
    private static uint Hls(int h, int l, int s)
    {
        double hue = ((h + 240) % 360) / 360.0, light = Math.Clamp(l, 0, 100) / 100.0, sat = Math.Clamp(s, 0, 100) / 100.0;
        if (sat == 0) { int v = (int)Math.Round(light * 255); return Rgb(v, v, v); }
        double q = light < 0.5 ? light * (1 + sat) : light + sat - light * sat, p = 2 * light - q;
        return Rgb((int)Math.Round(Hue(p, q, hue + 1 / 3.0) * 255), (int)Math.Round(Hue(p, q, hue) * 255), (int)Math.Round(Hue(p, q, hue - 1 / 3.0) * 255));

        static double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1 / 6.0) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2 / 3.0) return p + (q - p) * (2 / 3.0 - t) * 6;
            return p;
        }
    }

    /// <summary>VT340 default color registers.</summary>
    private static ReadOnlySpan<uint> DefaultPalette =>
    [
        0x000000, 0x3333CC, 0xCC2121, 0x33CC33, 0xCC33CC, 0x33CCCC, 0xCCCC33, 0x878787,
        0x424242, 0x545499, 0x994242, 0x549954, 0x995499, 0x549999, 0x999954, 0xCCCCCC,
    ];
}
