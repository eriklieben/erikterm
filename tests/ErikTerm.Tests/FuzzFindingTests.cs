using System.Text;
using ErikTerm.Core;
using ErikTerm.Core.Images;

namespace ErikTerm.Tests;

/// <summary>
/// Regression tests for what fuzz/ErikTerm.Fuzz found (docs/development/fuzzing.md). Each input is a minimal one
/// written for the bug, not the fuzzer's.
/// </summary>
public class FuzzFindingTests
{
    private static void Feed(Terminal t, string s) => t.Feed(Encoding.UTF8.GetBytes(s));

    /// <summary>A kitty a=T of one RGB pixel with the given placement keys.</summary>
    private static string KittyPixel(string keys) => $"\e_Ga=T,f=24,s=1,v=1,q=2,{keys};{Convert.ToBase64String([1, 2, 3])}\e\\";

    [Test]
    [Arguments("c=2147483647")]
    [Arguments("c=4294967295")]
    public async Task Kitty_placement_wider_than_any_screen_leaves_the_cursor_on_the_screen(string keys)
    {
        // Arrange
        var t = new Terminal(20, 5);
        Feed(t, "\e[1;6H");

        // Act
        Feed(t, KittyPixel(keys));
        Feed(t, "ab");

        // Assert
        await Assert.That(t.CursorX).IsBetween(0, 19);
        await Assert.That(t.CursorY).IsBetween(0, 4);
    }

    [Test]
    public async Task Kitty_placement_taller_than_any_screen_moves_the_cursor_in_bounded_time()
    {
        // Arrange
        var t = new Terminal(20, 5);

        // Act
        var cpu = ThreadCpuTime.Measure(() =>
        {
            Feed(t, KittyPixel("r=2147483647"));
            Feed(t, "ab");
        });

        // Assert
        await Assert.That(t.CursorY).IsEqualTo(4);
        await Assert.That(cpu).IsLessThan(TimeSpan.FromSeconds(2)).Because("one line feed per requested row");
    }

    /// <summary>
    /// Decodes <paramref name="sixel"/> within <paramref name="maxPixels"/>: the image (null when refused), the pixels
    /// of every band array the decoder allocated (those it grew out of included), and all bytes allocated on this thread.
    /// </summary>
    private static (DecodedImage? Image, long CanvasPixels, long Allocated) DecodeSixel(string sixel, long maxPixels = Sixel.MaxPixels)
    {
        byte[] data = Encoding.ASCII.GetBytes(sixel);
        long canvasPixels = 0, before = GC.GetAllocatedBytesForCurrentThread();
        DecodedImage? image;
        try { image = Sixel.DecodeWithin(data, maxPixels, out canvasPixels); }
        catch (ImageDecodeException) { image = null; } // canvasPixels is still set: the decoder reports it on the way out
        return (image, canvasPixels, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    /// <summary>
    /// The most the band arrays of one sixel image may add up to, those grown out of included: each band doubles as it
    /// gets wider, so less than twice what it ends at, which is less than twice its painted width.
    /// </summary>
    private const long SixelCanvasBound = 4 * Sixel.MaxPixels;

    /// <summary>All a sixel decode may allocate, 4 bytes a pixel: the bands and the RGBA result. It was 800 MB before.</summary>
    private const long SixelAllocationBound = (SixelCanvasBound + Sixel.MaxPixels) * 4 + (1 << 20);

    [Test]
    [Arguments("\"1;1;6103;6103!7071~$-\"1;1;3052;7071")]
    [Arguments("\"1;1;1525;1000!32767~$\"1;1;1000;1525\"1;1;32768;1525-----")]
    [Arguments("-----\"1;1;32767;1000\"1;1;1526;1525!32768~--")]
    [Arguments("\"1;1;4096;4096!4096~$-!4096~\"1;1;4096;4000-----!4096~")]
    [Arguments("!4096~------------------------------------------------!2730~$-!4096~")]
    public async Task Sixel_of_the_2026_12_12_out_of_memory_finding_allocates_a_bounded_amount(string sixel)
    {
        // The weekly fuzz run's sixel input (56 bytes) took the decoder past the 1 GB heap limit in Canvas.Ensure from
        // Paint. The input itself stays private (docs/development/fuzzing.md); these are inputs of that size that make
        // the old canvas allocate the most: a declared size allocated up front, then painting that grows it in the
        // other direction, then another declaration (up to 750 MB of canvases plus a 200 MB result).

        // Act
        var (image, canvasPixels, allocated) = DecodeSixel(sixel);

        // Assert
        await Assert.That(canvasPixels).IsLessThanOrEqualTo(SixelCanvasBound);
        await Assert.That(allocated).IsLessThan(SixelAllocationBound);
        if (image is not null) await Assert.That((long)image.Width * image.Height).IsLessThanOrEqualTo(Sixel.MaxPixels);
    }

    [Test]
    [Arguments("\"1;1;32768;32768#1~")]
    [Arguments("\"1;1;4097;4096#1~")]
    [Arguments("#1~\"1;1;8000;2000\"1;1;2000;8000")]
    public async Task Sixel_declared_larger_than_the_pixel_limit_is_refused_before_allocating_for_it(string sixel)
    {
        // Act
        var (image, canvasPixels, allocated) = DecodeSixel(sixel);

        // Assert
        await Assert.That(image).IsNull();
        await Assert.That(canvasPixels).IsLessThanOrEqualTo(6).Because("at most the one pixel painted before the declaration");
        await Assert.That(allocated).IsLessThan(1L << 20);
    }

    [Test]
    public async Task Sixel_declared_larger_than_painted_allocates_only_for_what_is_painted()
    {
        // Act
        // The limit for these few bytes: a picture may have ImageLimits.MaxPixelsPerEncodedByte pixels for each (ImageSizeProportionTests).
        var (image, canvasPixels, _) = DecodeSixel("\"1;1;600;600#1;2;100;0;0#1~");

        // Assert: the declared size is the image (transparent where unpainted), but the canvas is one band one pixel wide
        await Assert.That(image).IsNotNull();
        await Assert.That((image!.Width, image.Height)).IsEqualTo((600, 600));
        await Assert.That(image.Rgba.AsSpan(0, 4).ToArray()).IsEquivalentTo(new byte[] { 255, 0, 0, 255 }, CollectionOrdering.Matching);
        await Assert.That(image.Rgba[4 * 600 * 6 + 3]).IsEqualTo((byte)0);
        await Assert.That(canvasPixels).IsEqualTo(6);
    }

    [Test]
    public async Task Sixel_huge_repeat_is_clamped_to_the_width_limit_before_allocating()
    {
        // Act
        var (image, canvasPixels, _) = DecodeSixel("#1!999999~$!999999~");

        // Assert
        await Assert.That(image).IsNotNull();
        await Assert.That((image!.Width, image.Height)).IsEqualTo((ImageLimits.MaxDimension, 6));
        await Assert.That(canvasPixels).IsEqualTo(ImageLimits.MaxDimension * 6L);
    }

    [Test]
    public async Task Sixel_huge_repeats_band_after_band_are_refused_once_past_the_pixel_limit()
    {
        // Each band is 32768 wide: the 86th takes the image past 16.7 million pixels.

        // Arrange
        var sb = new StringBuilder("#1!999999~");
        for (int band = 1; band < 200; band++) sb.Append("-!999999~");

        // Act
        var (image, canvasPixels, _) = DecodeSixel(sb.ToString());

        // Assert
        await Assert.That(image).IsNull();
        await Assert.That(canvasPixels).IsLessThanOrEqualTo(Sixel.MaxPixels);
    }

    [Test]
    public async Task Sixel_growing_one_column_at_a_time_near_the_pixel_limit_allocates_a_bounded_amount()
    {
        // A tall declared image, painted wide enough that doubling its width no longer fits, then one column more at a time.

        // Arrange
        // The line breaks (ignored in sixel data) make it long enough for an image of this size (ImageLimits.MaxPixelsPerEncodedByte).
        string sixel = "\"1;1;8;4096" + new string('\n', 300) + new string('-', 4000 / 6) + "!4000~" + new string('~', 96);

        // Act
        var (image, canvasPixels, allocated) = DecodeSixel(sixel);

        // Assert
        await Assert.That(image).IsNotNull();
        await Assert.That((image!.Width, image.Height)).IsEqualTo((4096, 4096));
        await Assert.That(canvasPixels).IsLessThan(2 * 4096 * 6).Because("only the painted band, grown once");
        await Assert.That(allocated).IsLessThan(SixelAllocationBound);
    }

    [Test]
    public async Task Sixel_image_without_raster_attributes_still_grows_to_the_pixel_limit()
    {
        // Nothing on the way may clip a plain image: one band 4096 wide, then bands below it up to exactly 4096 rows
        // (the last band paints four rows: 4092 is a multiple of 6, 4096 is not).

        // Arrange
        var sb = new StringBuilder("!4096~");
        for (int band = 1; band < 4092 / 6; band++) sb.Append("-!4096~");
        sb.Append("-!4096N");

        // Act
        var (image, canvasPixels, _) = DecodeSixel(sb.ToString());

        // Assert
        await Assert.That(image).IsNotNull();
        await Assert.That((image!.Width, image.Height)).IsEqualTo((4096, 4096));
        await Assert.That(image.Rgba[^1]).IsEqualTo((byte)255);
        await Assert.That(canvasPixels).IsLessThan(Sixel.MaxPixels + 4096 * 6);
    }

    [Test]
    public async Task Sixel_growing_by_turns_in_width_and_height_near_the_pixel_limit_allocates_a_bounded_amount()
    {
        // Each step paints one band lower and one column wider than anything before it, near half the pixel limit.

        // Arrange
        var sb = new StringBuilder("\"1;1;2800;2800").Append('-', 2800 / 6);
        for (int k = 1; k <= 40; k++) sb.Append("-!").Append(2800 + k).Append('~');

        // Act
        var (image, canvasPixels, allocated) = DecodeSixel(sb.ToString());

        // Assert: the image isn't refused, and each band is allocated once at its own width
        await Assert.That(image).IsNotNull();
        await Assert.That((image!.Width, image.Height)).IsEqualTo((2840, 2802 + 40 * 6));
        await Assert.That(canvasPixels).IsEqualTo(Enumerable.Range(1, 40).Sum(k => (2800L + k) * 6));
        await Assert.That(allocated).IsLessThan(SixelAllocationBound);
    }

    [Test]
    public async Task Sixel_limit_below_the_maximum_refuses_the_image_before_its_bands_pass_it()
    {
        // The limit a terminal passes when its image budget is small: 100,000 pixels.

        // Arrange
        var sb = new StringBuilder("#1!1000~");
        for (int band = 1; band < 50; band++) sb.Append("-!1000~");

        // Act
        var (image, canvasPixels, _) = DecodeSixel(sb.ToString(), maxPixels: 100_000);

        // Assert
        await Assert.That(image).IsNull();
        await Assert.That(canvasPixels).IsLessThanOrEqualTo(100_000);
    }

    [Test]
    public async Task Many_partial_sixel_images_stay_within_the_terminal_image_budget()
    {
        // Sixel strings each cut short by the next one (ESC P), some larger than the whole budget, then text: every
        // image in progress is held to what the budget can keep, the stored ones never add up past it, and the
        // stream is parsed on as before.

        // Arrange
        var t = new Terminal(40, 10) { CellPixelWidth = 10, CellPixelHeight = 20 };
        t.Images.MemoryLimit = 3 * 300 * 300 * 4;
        var sb = new StringBuilder();
        for (int i = 0; i < 60; i++)
            sb.Append(i % 3 == 2 ? "\eP0;1;0q\"1;1;600;600#1!600~" : "\eP0;1;0q\"1;1;300;300#1!300~-!300~");

        // Act
        Feed(t, sb.Append("\e\\\r\nafter").ToString());

        // Assert
        await Assert.That(t.Images.Images.Count).IsGreaterThan(0);
        await Assert.That(t.Images.MemoryUsed).IsLessThanOrEqualTo(t.Images.MemoryLimit);
        await Assert.That(t.Images.Images.All(img => img.Width == 300)).IsTrue().Because("the 600 x 600 ones are over the budget");
        await Assert.That(Enumerable.Range(0, t.Rows)).Contains(y => t.GetLineText(y).Contains("after", StringComparison.Ordinal));
    }

    /// <summary>A GIF89a with a two-color table and one frame, whose LZW data is one pixel of index 1.</summary>
    private static byte[] GifWithFrame(int screenW, int screenH, int frameW, int frameH, bool interlaced = false)
    {
        var gif = new List<byte>("GIF89a"u8.ToArray());
        gif.AddRange([(byte)screenW, (byte)(screenW >> 8), (byte)screenH, (byte)(screenH >> 8), 0x80, 0, 0]);
        gif.AddRange([0, 0, 0, 255, 255, 255]);
        gif.AddRange([0x2C, 0, 0, 0, 0, (byte)frameW, (byte)(frameW >> 8), (byte)frameH, (byte)(frameH >> 8), (byte)(interlaced ? 0x40 : 0)]);
        gif.AddRange([2, 2, 0x4C, 0x01, 0, 0x3B]); // clear, 1, end
        return [.. gif];
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Gif_frame_far_larger_than_its_screen_allocates_for_the_screen_only(bool interlaced)
    {
        // Arrange
        byte[] gif = GifWithFrame(2, 1, 7000, 7000, interlaced);
        long before = GC.GetAllocatedBytesForCurrentThread();

        // Act
        var image = Gif.Decode(gif);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Assert
        await Assert.That(image.Width).IsEqualTo(2);
        await Assert.That(image.Height).IsEqualTo(1);
        // The second pixel is one the data never reached: it stays transparent.
        await Assert.That(image.Rgba).IsEquivalentTo(new byte[] { 255, 255, 255, 255, 0, 0, 0, 0 }, CollectionOrdering.Matching);
        await Assert.That(allocated).IsLessThan(1L << 20).Because("the frame's 49 MB of indices were held before painting");
    }

    // ---- Found next to them --------------------------------------------------------------------------------------

    private static byte[] JpegSegment(byte marker, params byte[] body) =>
        [0xFF, marker, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2), .. body];

    /// <summary>
    /// A progressive grayscale JPEG of <paramref name="size"/>² with a restart interval of one MCU and
    /// <paramref name="scans"/> DC scans that each carry a single byte of data.
    /// </summary>
    private static byte[] JpegOfEmptyScans(int size, int scans)
    {
        byte[] oneCode = [1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]; // one code of length 1, symbol 0
        var jpg = new List<byte> { 0xFF, 0xD8 };
        jpg.AddRange(JpegSegment(0xDB, [0, .. Enumerable.Repeat((byte)1, 64)]));
        jpg.AddRange(JpegSegment(0xC2, 8, (byte)(size >> 8), (byte)size, (byte)(size >> 8), (byte)size, 1, 1, 0x11, 0));
        jpg.AddRange(JpegSegment(0xC4, [0x00, .. oneCode, 0x10, .. oneCode]));
        jpg.AddRange(JpegSegment(0xDD, 0, 1));
        for (int i = 0; i < scans; i++)
        {
            jpg.AddRange(JpegSegment(0xDA, 1, 1, 0x00, 0, 0, 0));
            jpg.Add(0);
        }
        jpg.AddRange([0xFF, 0xD9]);
        return [.. jpg];
    }

    [Test]
    public async Task Jpeg_scans_without_data_are_not_decoded_restart_interval_by_restart_interval()
    {
        // Arrange: 1000 scans of a 256 × 256 MCU image, each with one byte of data
        byte[] jpg = JpegOfEmptyScans(2048, 1000);
        const long mcusPerScan = 256 * 256;

        // Act
        var image = Jpeg.Decode(jpg, out long mcusScanned);

        // Assert: the work done, not the time it took, so a slow or busy machine can't fail it. Going through the
        // padding of every scan was 1000 × 65,536 MCUs; a scan whose data has run out stops at once, so all of them
        // together go through fewer than a single scan's worth.
        await Assert.That(image.Width).IsEqualTo(2048);
        await Assert.That(mcusScanned).IsLessThan(mcusPerScan).Because("16 KB of scan headers decoded 65 million MCUs of padding");
    }
}
