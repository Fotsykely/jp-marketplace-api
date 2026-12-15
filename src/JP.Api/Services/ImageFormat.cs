namespace JP.Api.Services;

/// <summary>
/// Recognises an uploaded image from its first bytes (its "magic bytes"). The file name and the
/// Content-Type come from the client, so they are never trusted: this is what decides.
/// Shared by item photos and shop logos / banners so they all get the same check.
/// </summary>
public static class ImageFormat
{
    /// <summary>The longest signature we look at is WebP's: 12 bytes.</summary>
    public const int HeaderLength = 12;

    /// <summary>".jpg", ".png" or ".webp" for these header bytes; null for anything else.</summary>
    public static string? DetectExtension(byte[] header) => header switch
    {
        [0xFF, 0xD8, 0xFF, ..] => ".jpg",
        [0x89, 0x50, 0x4E, 0x47, ..] => ".png",
        [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P'] => ".webp",
        _ => null
    };

    /// <summary>Reads the header of <paramref name="content"/>, then rewinds it so it can be saved from the start.</summary>
    /// <param name="length">Size of the content in bytes (a file shorter than the header is read in full).</param>
    public static async Task<string?> DetectAsync(Stream content, long length, CancellationToken ct)
    {
        var header = new byte[HeaderLength];
        await content.ReadExactlyAsync(header, 0, (int)Math.Min(header.Length, length), ct);
        content.Position = 0;
        return DetectExtension(header);
    }
}
