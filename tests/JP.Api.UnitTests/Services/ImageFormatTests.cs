using JP.Api.Services;

namespace JP.Api.UnitTests.Services;

/// <summary>The format comes from the first bytes of the file, never from its name.</summary>
public class ImageFormatTests
{
    private static byte[] Padded(params byte[] start)
    {
        var header = new byte[ImageFormat.HeaderLength];
        start.CopyTo(header, 0);
        return header;
    }

    [Fact]
    public void Jpeg_IsRecognised() =>
        Assert.Equal(".jpg", ImageFormat.DetectExtension(Padded(0xFF, 0xD8, 0xFF, 0xE0)));

    [Fact]
    public void Png_IsRecognised() =>
        Assert.Equal(".png", ImageFormat.DetectExtension(Padded(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A)));

    [Fact]
    public void WebP_IsRecognised() =>
        Assert.Equal(".webp", ImageFormat.DetectExtension(
            [(byte)'R', (byte)'I', (byte)'F', (byte)'F', 1, 2, 3, 4, (byte)'W', (byte)'E', (byte)'B', (byte)'P']));

    [Fact]
    public void RiffThatIsNotWebP_IsRefused() =>
        Assert.Null(ImageFormat.DetectExtension(
            [(byte)'R', (byte)'I', (byte)'F', (byte)'F', 1, 2, 3, 4, (byte)'W', (byte)'A', (byte)'V', (byte)'E']));

    [Fact]
    public void Gif_IsRefused() =>
        Assert.Null(ImageFormat.DetectExtension(Padded((byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a')));

    [Fact]
    public void PlainText_IsRefused() =>
        Assert.Null(ImageFormat.DetectExtension(Padded("<?php echo"u8.ToArray())));

    [Fact]
    public void EmptyOrTooShortHeader_IsRefused()
    {
        Assert.Null(ImageFormat.DetectExtension([]));
        Assert.Null(ImageFormat.DetectExtension([0xFF, 0xD8]));
    }

    [Fact]
    public async Task DetectAsync_ReadsTheHeader_ThenRewindsTheStream()
    {
        var bytes = Padded(0xFF, 0xD8, 0xFF, 0xE0).Concat(new byte[100]).ToArray();
        using var stream = new MemoryStream(bytes);

        var extension = await ImageFormat.DetectAsync(stream, bytes.Length, CancellationToken.None);

        Assert.Equal(".jpg", extension);
        Assert.Equal(0, stream.Position); // ready to be saved from the first byte
    }

    [Fact]
    public async Task DetectAsync_OnAFileShorterThanTheHeader_DoesNotThrow()
    {
        using var stream = new MemoryStream([0x41, 0x42]);

        Assert.Null(await ImageFormat.DetectAsync(stream, 2, CancellationToken.None));
    }
}
