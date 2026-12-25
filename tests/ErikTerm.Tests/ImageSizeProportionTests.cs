using System.IO.Compression;
using System.Text;
using ErikTerm.Core;
using ErikTerm.Core.Images;

namespace ErikTerm.Tests;

/// <summary>
/// A picture's size is held against the bytes that arrived for it (<see cref="ImageLimits.CheckSize"/>): a header may
/// declare any size for free, and the decoders allocate and fill by it. Every format and every way a picture reaches
/// the terminal is refused before anything is allocated for a size its data is far too short for, pictures that
/// compress extremely well still decode, and where the data ends early the decoders stop instead of filling the rest.
/// </summary>
public class ImageSizeProportionTests
{
    private const long Megabyte = 1 << 20;

    // ---- The rule ------------------------------------------------------------------------------------------------

    [Test]
    [Arguments(1, 1, 1L, true)]
    [Arguments(128, 128, 1L, true)]        // 16384 pixels for one byte
    [Arguments(129, 128, 1L, false)]
    [Arguments(1000, 1000, 61L, false)]
    [Arguments(1000, 1000, 62L, true)]
    [Arguments(7000, 7000, 2990L, false)]
    [Arguments(7000, 7000, 2991L, true)]
    [Arguments(7071, 7071, 100_000_000L, true)]
    [Arguments(7072, 7072, 100_000_000L, false)] // over 50 megapixels, however much data
    [Arguments(32768, 1, 100L, true)]
    [Arguments(32769, 1, 100L, false)]     // a side over the limit
    [Arguments(1, 32769, 100L, false)]
    [Arguments(0, 5, 100L, false)]
    [Arguments(5, 5, 0L, false)]
    [Arguments(5, 5, -1L, false)]
    public async Task A_size_is_accepted_when_it_is_within_the_limits_and_in_proportion_to_the_data(int width, int height, long bytes, bool accepted)
    {
        // Act
        bool ok;
        try { ImageLimits.CheckSize(width, height, bytes); ok = true; }
        catch (ImageDecodeException) { ok = false; }

        // Assert
        await Assert.That(ok).IsEqualTo(accepted);
    }

    // ---- Headers that declare far more than was sent ------------------------------------------------------------

    /// <summary>A GIF header, a two-colour table and a frame descriptor of the screen's size, with no pixel data.</summary>
    private static byte[] GifHeaderOnly(int w, int h, int padding = 0)
    {
        var g = new List<byte>("GIF89a"u8.ToArray());
        g.AddRange([(byte)w, (byte)(w >> 8), (byte)h, (byte)(h >> 8), 0x80, 0, 0]);
        g.AddRange([0, 0, 0, 255, 255, 255]);
        for (; padding > 0; padding -= 255) g.AddRange([0x21, 0xFE, (byte)Math.Min(255, padding), .. new byte[Math.Min(255, padding)], 0]); // comment blocks
        g.AddRange([0x2C, 0, 0, 0, 0, (byte)w, (byte)(w >> 8), (byte)h, (byte)(h >> 8), 0]);
        g.AddRange([2, 0, 0x3B]);
        return [.. g];
    }

    private static byte[] JpegSegment(byte marker, params byte[] body) =>
        [0xFF, marker, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2), .. body];

    /// <summary>A baseline JPEG's tables, frame header and scan header, and no scan data (or <paramref name="data"/>).</summary>
    private static byte[] JpegHeaderOnly(int w, int h, int components, byte[]? data = null)
    {
        var j = new List<byte> { 0xFF, 0xD8 };
        j.AddRange(JpegSegment(0xDB, [0, .. Enumerable.Repeat((byte)1, 64)]));
        var frame = new List<byte> { 8, (byte)(h >> 8), (byte)h, (byte)(w >> 8), (byte)w, (byte)components };
        for (int i = 1; i <= components; i++) frame.AddRange([(byte)i, 0x11, 0]);
        j.AddRange(JpegSegment(0xC0, [.. frame]));
        byte[] oneCode = [1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]; // one code of length 1, symbol 0
        j.AddRange(JpegSegment(0xC4, [0x00, .. oneCode, 0x10, .. oneCode]));
        var scan = new List<byte> { (byte)components };
        for (int i = 1; i <= components; i++) scan.AddRange([(byte)i, 0x00]);
        scan.AddRange([0, 63, 0]);
        j.AddRange(JpegSegment(0xDA, [.. scan]));
        if (data is not null) j.AddRange(data);
        j.AddRange([0xFF, 0xD9]);
        return [.. j];
    }

    /// <summary>A PNG whose image data is all zeros (or cut to <paramref name="idatBytes"/>), compressed as far as zlib goes.</summary>
    private static byte[] ZeroPng(int w, int h, int depth, int colorType, int idatBytes = int.MaxValue)
    {
        int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, _ => 4 };
        long row = 1 + ((long)w * channels * depth + 7) / 8;
        var z = new MemoryStream();
        using (var deflate = new ZLibStream(z, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            var zeros = new byte[65536];
            for (long left = idatBytes == int.MaxValue ? row * h : Math.Min(row * h, 65536); left > 0; left -= zeros.Length)
                deflate.Write(zeros, 0, (int)Math.Min(zeros.Length, left));
        }
        byte[] idat = z.ToArray();
        if (idat.Length > idatBytes) idat = idat[..idatBytes];
        var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        PngTests.Chunk(png, "IHDR", [(byte)(w >> 24), (byte)(w >> 16), (byte)(w >> 8), (byte)w, (byte)(h >> 24), (byte)(h >> 16), (byte)(h >> 8), (byte)h, (byte)depth, (byte)colorType, 0, 0, 0]);
        if (colorType == 3) PngTests.Chunk(png, "PLTE", [10, 20, 30, 40, 50, 60]);
        PngTests.Chunk(png, "IDAT", idat);
        PngTests.Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static (bool Refused, long Allocated) Decode(byte[] file)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool refused = false;
        try { ImageDecoder.Decode(file); }
        catch (ImageDecodeException) { refused = true; }
        return (refused, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Test]
    [Arguments(7071, 7071)]
    [Arguments(2000, 2000)]
    [Arguments(32768, 1525)]
    public async Task A_gif_header_that_declares_far_more_than_its_data_is_refused_before_allocating(int w, int h)
    {
        // Arrange
        byte[] gif = GifHeaderOnly(w, h);

        // Act
        var (refused, allocated) = Decode(gif);

        // Assert
        await Assert.That(gif.Length).IsLessThan(100);
        await Assert.That(refused).IsTrue();
        await Assert.That(allocated).IsLessThan(Megabyte);
    }

    [Test]
    [Arguments(1)]
    [Arguments(3)]
    [Arguments(4)]
    public async Task A_jpeg_header_that_declares_far_more_than_its_data_is_refused_before_allocating(int components)
    {
        // Arrange
        byte[] jpeg = JpegHeaderOnly(32768, 1525, components);

        // Act
        var (refused, allocated) = Decode(jpeg);

        // Assert
        await Assert.That(jpeg.Length).IsLessThan(300);
        await Assert.That(refused).IsTrue();
        await Assert.That(allocated).IsLessThan(Megabyte);
    }

    [Test]
    [Arguments(1, 0)]
    [Arguments(8, 3)]
    [Arguments(16, 6)]
    public async Task A_png_header_that_declares_far_more_than_its_data_is_refused_before_allocating(int depth, int colorType)
    {
        // Arrange: 50 megapixels declared, 40 bytes of image data.
        byte[] png = ZeroPng(32768, 1525, depth, colorType, idatBytes: 40);

        // Act
        var (refused, allocated) = Decode(png);

        // Assert
        await Assert.That(refused).IsTrue();
        await Assert.That(allocated).IsLessThan(Megabyte);
    }

    [Test]
    public async Task A_png_is_not_given_scanlines_its_compressed_data_cannot_hold()
    {
        // Arrange: in proportion by the pixel count (16-bit RGBA, 8 bytes a pixel), yet deflate cannot expand
        // 3000 bytes to the 256 MB of scanlines the header asks for.
        byte[] png = ZeroPng(8000, 4000, 16, 6, idatBytes: 3000);

        // Act
        var (refused, allocated) = Decode(png);

        // Assert
        await Assert.That(refused).IsTrue();
        await Assert.That(allocated).IsLessThan(Megabyte);
    }

    [Test]
    [Arguments("\"1;1;4096;4096#1@")]                 // raster attributes, one pixel
    [Arguments("\"1;1;2000;1000#1!2000~")]            // declared, one band painted
    [Arguments("#1!32768~-!32768~-!32768~-!32768~")]  // repeat counts: 786432 pixels for 35 bytes
    public async Task A_sixel_that_declares_or_repeats_far_more_than_its_data_is_refused_before_allocating_the_image(string sixel)
    {
        // Arrange
        byte[] data = Encoding.ASCII.GetBytes(sixel);
        long before = GC.GetAllocatedBytesForCurrentThread();

        // Act
        bool refused = false;
        try { Sixel.Decode(data); }
        catch (ImageDecodeException) { refused = true; }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Assert
        await Assert.That(refused).IsTrue();
        await Assert.That(allocated).IsLessThan(2 * Megabyte);
    }

    [Test]
    public async Task A_gif_wider_than_the_side_limit_is_refused_like_the_other_formats()
    {
        // Arrange: 40000 × 1 pixels, with enough data for that many (the padding is a comment).
        byte[] gif = GifHeaderOnly(40000, 1, padding: 500);

        // Act
        var (refused, _) = Decode(gif);
        var (narrowerRefused, _) = Decode(GifHeaderOnly(32768, 1, padding: 500));

        // Assert
        await Assert.That(refused).IsTrue();
        await Assert.That(narrowerRefused).IsFalse();
    }

    // ---- The same through the terminal: iTerm2, sixel and kitty ---------------------------------------------------

    private static (Terminal Term, List<string> Replies) NewTerminal()
    {
        var t = new Terminal(80, 24) { CellPixelWidth = 10, CellPixelHeight = 20 };
        var replies = new List<string>();
        t.Response = d => replies.Add(Encoding.UTF8.GetString(d));
        return (t, replies);
    }

    private static long Fed(Terminal t, string output)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        t.Feed(Encoding.UTF8.GetBytes(output));
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static string B64(byte[] data) => Convert.ToBase64String(data);

    private static byte[] Deflated(byte[] data)
    {
        var z = new MemoryStream();
        using (var deflate = new ZLibStream(z, CompressionLevel.SmallestSize, leaveOpen: true)) deflate.Write(data);
        return z.ToArray();
    }

    [Test]
    public async Task An_iterm2_picture_out_of_proportion_shows_the_placeholder_and_costs_little()
    {
        // Arrange
        var (t, _) = NewTerminal();

        // Act
        long gif = Fed(t, $"\e]1337;File=inline=1;width=1;height=1:{B64(GifHeaderOnly(7071, 7071))}\a");
        long jpeg = Fed(t, $"\e]1337;File=inline=1;width=1;height=1:{B64(JpegHeaderOnly(32768, 1525, 4))}\a");

        // Assert: the 48×32 "unsupported image" box each time, not 190 MB.
        await Assert.That(gif).IsLessThan(Megabyte);
        await Assert.That(jpeg).IsLessThan(Megabyte);
        await Assert.That(t.Images.MemoryUsed).IsLessThan(Megabyte);
    }

    [Test]
    public async Task A_sixel_out_of_proportion_is_not_placed_and_costs_little()
    {
        // Arrange
        var (t, _) = NewTerminal();

        // Act
        long allocated = Fed(t, "\ePq\"1;1;4096;4096#1@\e\\");

        // Assert
        await Assert.That(allocated).IsLessThan(Megabyte);
        await Assert.That(t.Images.MemoryUsed).IsEqualTo(0);
    }

    [Test]
    [Arguments(24)]
    [Arguments(32)]
    public async Task Kitty_compressed_pixels_out_of_proportion_are_refused_before_they_are_inflated(int format)
    {
        // Arrange: 50 megapixels declared, 20 bytes of zlib data.
        var (t, replies) = NewTerminal();
        string payload = B64(Deflated(new byte[4096]));

        // Act
        long allocated = Fed(t, $"\e_Ga=T,f={format},s=32768,v=1525,o=z,i=5;{payload}\e\\");

        // Assert
        await Assert.That(replies).IsEquivalentTo(["\e_Gi=5;ENODATA:insufficient image data\e\\"], CollectionOrdering.Matching);
        await Assert.That(allocated).IsLessThan(Megabyte);
        await Assert.That(t.Images.MemoryUsed).IsEqualTo(0);
    }

    [Test]
    public async Task A_kitty_file_sent_compressed_is_held_against_the_bytes_that_arrived_not_the_inflated_file()
    {
        // Arrange: a valid PNG of 16 megapixels (about 2 KB of zeros compressed), sent zlib-compressed once more:
        // what arrives is about 100 bytes. Sent as it is, the same file is fine.
        var (t, replies) = NewTerminal();
        byte[] png = ZeroPng(4000, 4000, 1, 0);
        byte[] arrived = Deflated(png);

        // Act
        long twice = Fed(t, $"\e_Ga=T,f=100,o=z,i=5;{B64(arrived)}\e\\");
        long used = t.Images.MemoryUsed;
        Fed(t, $"\e_Ga=T,f=100,i=6;{B64(png)}\e\\");

        // Assert
        await Assert.That(arrived.Length * (long)ImageLimits.MaxPixelsPerEncodedByte).IsLessThan(16_000_000);
        await Assert.That(replies).IsEquivalentTo(["\e_Gi=5;EBADPNG:could not decode the image\e\\", "\e_Gi=6;OK\e\\"], CollectionOrdering.Matching);
        await Assert.That(twice).IsLessThan(4 * Megabyte);
        await Assert.That(used).IsEqualTo(0);
        await Assert.That(t.Images.MemoryUsed).IsEqualTo(4000L * 4000 * 4);
    }

    [Test]
    public async Task A_jpeg_is_held_to_what_the_format_can_hold_which_is_less_than_the_other_formats()
    {
        // Arrange: 1000 × 1000 with about 1.1 KB and with 400 bytes: every block of a JPEG costs a scan at least a bit.
        byte[] enough = JpegHeaderOnly(1000, 1000, 1, data: [.. new byte[1000]]), short_ = JpegHeaderOnly(1000, 1000, 1, data: [.. new byte[400]]);

        // Act
        var (enoughRefused, _) = Decode(enough);
        var (shortRefused, allocated) = Decode(short_);

        // Assert
        await Assert.That(enoughRefused).IsFalse();
        await Assert.That(shortRefused).IsTrue();
        await Assert.That(allocated).IsLessThan(Megabyte);
        await Assert.That(short_.Length * (long)ImageLimits.MaxPixelsPerEncodedByte).IsGreaterThan(1_000_000);
    }

    // ---- Pictures that compress extremely well still decode ------------------------------------------------------

    [Test]
    [Arguments(1, 0)] // a blank 1-bit page: the densest a PNG gets, about 8000 pixels a byte
    [Arguments(8, 3)]
    [Arguments(8, 2)]
    public async Task A_large_single_colour_png_decodes(int depth, int colorType)
    {
        // Arrange
        byte[] png = ZeroPng(5000, 4000, depth, colorType);

        // Act
        var image = ImageDecoder.Decode(png);

        // Assert
        await Assert.That((image.Width, image.Height)).IsEqualTo((5000, 4000));
        await Assert.That(20_000_000 / png.Length).IsLessThan(ImageLimits.MaxPixelsPerEncodedByte);
    }

    [Test]
    public async Task A_4k_single_colour_sixel_with_repeat_counts_decodes()
    {
        // Arrange: what an encoder writes for a solid picture: one repeat per band.
        var sixel = new StringBuilder("\"1;1;3840;2160#0;2;20;33;80#0");
        for (int band = 0; band < 2160 / 6; band++) sixel.Append("!3840~-");

        // Act
        var image = Sixel.Decode(Encoding.ASCII.GetBytes(sixel.ToString()));

        // Assert
        await Assert.That((image.Width, image.Height)).IsEqualTo((3840, 2160));
        await Assert.That(image.Rgba[^1]).IsEqualTo((byte)255);
    }

    [Test]
    public async Task Kitty_compressed_pixels_of_one_colour_decode()
    {
        // Arrange: 2000 × 2000 RGB zeros, about 12 KB compressed (deflate's best is 1032 to 1).
        var (t, replies) = NewTerminal();
        string payload = B64(Deflated(new byte[2000 * 2000 * 3]));

        // Act
        Fed(t, $"\e_Ga=T,f=24,s=2000,v=2000,o=z,i=5;{payload}\e\\");

        // Assert
        await Assert.That(replies).IsEquivalentTo(["\e_Gi=5;OK\e\\"], CollectionOrdering.Matching);
        await Assert.That(t.Images.MemoryUsed).IsEqualTo(2000L * 2000 * 4);
    }

    // ---- Where the data ends, the decoders stop ----------------------------------------------------------------

    [Test]
    public async Task A_jpeg_whose_data_ends_early_is_not_transformed_block_by_block_to_the_end()
    {
        // Arrange: 2048 × 2048 (65536 blocks), with enough bytes for that size and scan data for a quarter of the blocks
        // (two bits a block with these tables).
        byte[] jpeg = JpegHeaderOnly(2048, 2048, 1, data: [.. new byte[4200]]);

        // Act
        var image = Jpeg.Decode(jpeg, out _, out long blocksTransformed);

        // Assert: the rows of blocks the scan got to, not all 256; the rest is mid-gray as before.
        await Assert.That((image.Width, image.Height)).IsEqualTo((2048, 2048));
        await Assert.That(blocksTransformed).IsLessThan(65536 / 2);
        await Assert.That(image.Rgba.AsSpan(image.Rgba.Length - 4).ToArray()).IsEquivalentTo(new byte[] { 128, 128, 128, 255 }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_gif_whose_data_ends_early_leaves_the_rest_transparent()
    {
        // Arrange: a 3 × 2 frame whose data holds one pixel (clear, index 1, end).
        var g = new List<byte>("GIF89a"u8.ToArray());
        g.AddRange([3, 0, 2, 0, 0x80, 0, 0, 0, 0, 0, 255, 255, 255]);
        g.AddRange([0x2C, 0, 0, 0, 0, 3, 0, 2, 0, 0]);
        g.AddRange([2, 2, 0x4C, 0x01, 0, 0x3B]);

        // Act
        var image = Gif.Decode([.. g]);

        // Assert
        await Assert.That(image.Rgba.AsSpan(0, 4).ToArray()).IsEquivalentTo(new byte[] { 255, 255, 255, 255 }, CollectionOrdering.Matching);
        await Assert.That(image.Rgba.AsSpan(4).ToArray().All(b => b == 0)).IsTrue();
    }
}
