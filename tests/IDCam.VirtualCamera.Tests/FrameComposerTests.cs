using Xunit;

namespace IDCam.VirtualCamera.Tests;

public class FrameComposerTests
{
    /// <summary>Gambar w x h dengan piksel (x, y) bernilai B = x, G = y, R = 7, A = 255, sehingga posisi asal tiap piksel bisa dilacak.</summary>
    private static byte[] Marked(int w, int h)
    {
        var data = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                data[i] = (byte)x; data[i + 1] = (byte)y; data[i + 2] = 7; data[i + 3] = 255;
            }
        return data;
    }

    private static (int B, int G, int R, int A) Pixel(FrameComposer c, int x, int y)
    {
        var i = (y * c.Width + x) * 4;
        return (c.Canvas[i], c.Canvas[i + 1], c.Canvas[i + 2], c.Canvas[i + 3]);
    }

    [Fact]
    public void Same_size_is_copied_unchanged()
    {
        var composer = new FrameComposer(8, 6);
        var frame = Marked(8, 6);
        composer.Compose(frame, 8, 6, 0, false);
        Assert.Equal(frame, composer.Canvas);
    }

    [Fact]
    public void Mirror_flips_horizontally()
    {
        var composer = new FrameComposer(8, 6);
        composer.Compose(Marked(8, 6), 8, 6, 0, true);
        Assert.Equal((7, 2, 7, 255), Pixel(composer, 0, 2));   // x asal 7 ada di kolom 0
        Assert.Equal((0, 2, 7, 255), Pixel(composer, 7, 2));
    }

    [Fact]
    public void Rotate_180_flips_both_axes()
    {
        var composer = new FrameComposer(8, 6);
        composer.Compose(Marked(8, 6), 8, 6, 180, false);
        Assert.Equal((7, 5, 7, 255), Pixel(composer, 0, 0));
        Assert.Equal((0, 0, 7, 255), Pixel(composer, 7, 5));
    }

    [Fact]
    public void Rotate_90_is_clockwise_like_the_preview()
    {
        // Sumber 6x8 (potret) diputar 90 searah jarum jam menjadi 8x6: piksel kiri-atas asal (0,0) pindah ke kanan-atas (7,0).
        var composer = new FrameComposer(8, 6);
        composer.Compose(Marked(6, 8), 6, 8, 90, false);
        Assert.Equal((0, 0, 7, 255), Pixel(composer, 7, 0));
        Assert.Equal((0, 7, 7, 255), Pixel(composer, 0, 0));   // kiri-bawah asal menjadi kiri-atas
    }

    [Fact]
    public void Rotate_270_is_counter_clockwise()
    {
        var composer = new FrameComposer(8, 6);
        composer.Compose(Marked(6, 8), 6, 8, 270, false);
        Assert.Equal((0, 0, 7, 255), Pixel(composer, 0, 5));   // kiri-atas asal menjadi kiri-bawah
        Assert.Equal((5, 0, 7, 255), Pixel(composer, 0, 0));   // kanan-atas asal menjadi kiri-atas
    }

    [Fact]
    public void Portrait_into_landscape_canvas_gets_black_side_bars_with_opaque_alpha()
    {
        var composer = new FrameComposer(16, 8);
        var white = new byte[4 * 8 * 4];
        Array.Fill(white, (byte)255);
        composer.Compose(white, 4, 8, 0, false);
        Assert.Equal((0, 0, 0, 255), Pixel(composer, 0, 4));
        Assert.Equal((0, 0, 0, 255), Pixel(composer, 15, 4));
        Assert.Equal((255, 255, 255, 255), Pixel(composer, 8, 4));
    }

    [Fact]
    public void Four_by_three_output_crops_widescreen_without_stretching()
    {
        var composer = new FrameComposer(24, 18, cropToCanvas: true);
        var frame = Marked(32, 18);
        composer.Compose(frame, 32, 18, 0, false);
        Assert.Equal((4, 0, 7, 255), Pixel(composer, 0, 0));
        Assert.Equal((27, 17, 7, 255), Pixel(composer, 23, 17));
    }

    [Fact]
    public void Four_by_three_crop_preserves_center_after_rotation_and_scaling()
    {
        var composer = new FrameComposer(8, 6, cropToCanvas: true);
        composer.Compose(Marked(6, 16), 6, 16, 90, false);
        Assert.Equal((0, 11, 7, 255), Pixel(composer, 0, 0));
        Assert.Equal((5, 4, 7, 255), Pixel(composer, 7, 5));
    }

    [Fact]
    public void Flat_color_stays_the_same_color_when_scaled()
    {
        var composer = new FrameComposer(64, 36);
        var frame = new byte[32 * 18 * 4];
        for (var i = 0; i < frame.Length; i += 4) { frame[i] = 30; frame[i + 1] = 200; frame[i + 2] = 10; frame[i + 3] = 255; }
        composer.Compose(frame, 32, 18, 0, false);
        for (var i = 0; i < composer.Canvas.Length; i += 4)
            Assert.Equal((30, 200, 10, 255), (composer.Canvas[i] + 0, composer.Canvas[i + 1] + 0, composer.Canvas[i + 2] + 0, composer.Canvas[i + 3] + 0));
    }

    [Theory]
    [InlineData(1280, 720, 1280, 720, 0, 0, 1280, 720)]
    [InlineData(720, 1280, 1280, 720, 438, 0, 404, 720)]
    [InlineData(640, 480, 1280, 720, 160, 0, 960, 720)]
    public void FitRect_matches_the_native_implementation(int sw, int sh, int dw, int dh, int x, int y, int w, int h)
    {
        var rect = FrameComposer.FitRect(sw, sh, dw, dh);
        Assert.Equal((x, y, w, h), rect);
    }

    [Fact]
    public void Cached_scaling_maps_remain_correct_across_repeated_frames_and_source_size_changes()
    {
        var reused = new FrameComposer(64, 36);
        foreach (var (width, height) in new[] { (32, 18), (40, 30), (32, 18), (64, 36) })
        {
            var frame = Marked(width, height);
            reused.Compose(frame, width, height, 0, false);
            var fresh = new FrameComposer(64, 36);
            fresh.Compose(frame, width, height, 0, false);
            Assert.Equal(fresh.Canvas, reused.Canvas);
        }
    }

    [Fact]
    public void Invalid_input_is_rejected()
    {
        var composer = new FrameComposer(8, 6);
        Assert.Throws<ArgumentException>(() => composer.Compose(new byte[10], 8, 6, 0, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => composer.Compose(new byte[8 * 6 * 4], 8, 6, 45, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FrameComposer(4000, 2000));
    }
}
