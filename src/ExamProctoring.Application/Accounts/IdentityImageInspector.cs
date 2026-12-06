using System.Buffers.Binary;

namespace ExamProctoring.Application.Accounts;

// Recognises an identity document photo by its content, never by the file name or the client's Content-Type. Only JPEG,
// PNG and WebP are accepted, and the file's structure must be complete (header and end marker), so a renamed or truncated
// file, an executable or a script is refused.
public static class IdentityImageInspector
{
    public const long MaxBytes = 5 * 1024 * 1024;
    public const int MinBytes = 64;

    public const string Jpeg = "image/jpeg";
    public const string Png = "image/png";
    public const string WebP = "image/webp";

    // The detected content type, or null when the content is not a complete JPEG, PNG or WebP image.
    public static string? Detect(ReadOnlySpan<byte> content)
    {
        if (content.Length < MinBytes)
            return null;
        if (IsPng(content))
            return Png;
        if (IsJpeg(content))
            return Jpeg;
        if (IsWebP(content))
            return WebP;
        return null;
    }

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static bool IsPng(ReadOnlySpan<byte> c)
    {
        if (!c[..8].SequenceEqual(PngSignature))
            return false;

        // The first chunk is IHDR (13 bytes) with a non-zero width and height; the last chunk is IEND.
        var length = BinaryPrimitives.ReadUInt32BigEndian(c[8..12]);
        if (length != 13 || !c[12..16].SequenceEqual("IHDR"u8))
            return false;
        var width = BinaryPrimitives.ReadUInt32BigEndian(c[16..20]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(c[20..24]);
        if (width == 0 || height == 0)
            return false;

        return c[^12..^8].SequenceEqual(new byte[] { 0, 0, 0, 0 }) && c[^8..^4].SequenceEqual("IEND"u8);
    }

    private static bool IsJpeg(ReadOnlySpan<byte> c)
    {
        // Start of image FF D8 FF, and an end-of-image marker FF D9 at the end (trailing zero padding is tolerated).
        if (c[0] != 0xFF || c[1] != 0xD8 || c[2] != 0xFF)
            return false;

        var end = c.Length;
        while (end > 2 && c[end - 1] == 0x00 && c.Length - end < 1024)
            end--;
        return end >= 4 && c[end - 2] == 0xFF && c[end - 1] == 0xD9;
    }

    private static bool IsWebP(ReadOnlySpan<byte> c)
    {
        if (!c[..4].SequenceEqual("RIFF"u8) || !c[8..12].SequenceEqual("WEBP"u8))
            return false;

        // The RIFF size covers the rest of the file exactly (an odd size is padded by one byte).
        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(c[4..8]);
        var expected = (long)riffSize + 8;
        if (expected != c.Length && expected + 1 != c.Length)
            return false;

        var chunk = c[12..16];
        return chunk.SequenceEqual("VP8 "u8) || chunk.SequenceEqual("VP8L"u8) || chunk.SequenceEqual("VP8X"u8);
    }
}
