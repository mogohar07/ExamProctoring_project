using System.Buffers.Binary;

namespace ExamProctoring.IntegrationTests.TestSupport;

// Structurally complete image files (headers and end markers), large enough for the inspector's minimum size.
internal static class TestImages
{
    public static byte[] Png(int padding = 64)
    {
        var bytes = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        bytes.AddRange([0, 0, 0, 13]);
        bytes.AddRange("IHDR"u8.ToArray());
        bytes.AddRange([0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0]);
        bytes.AddRange([0, 0, 0, 0]);
        bytes.AddRange(new byte[padding]);
        bytes.AddRange([0, 0, 0, 0]);
        bytes.AddRange("IEND"u8.ToArray());
        bytes.AddRange([0xAE, 0x42, 0x60, 0x82]);
        return [.. bytes];
    }

    public static byte[] Jpeg(int padding = 64) => [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[padding], 0xFF, 0xD9];

    // A JPEG carrying a marker for FakeFaceService (NOFACE, SPOOF, OTHER, DOWN, ...) and a unique id.
    public static byte[] Face(string marker = "FACE") =>
        [0xFF, 0xD8, 0xFF, 0xE0, .. System.Text.Encoding.ASCII.GetBytes($"{marker}:{Guid.NewGuid():N}"), .. new byte[64], 0xFF, 0xD9];

    public static byte[] WebP(int padding = 64)
    {
        var body = new List<byte>();
        body.AddRange("WEBP"u8.ToArray());
        body.AddRange("VP8L"u8.ToArray());
        body.AddRange(new byte[padding]);
        var size = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)body.Count);
        return [.. "RIFF"u8.ToArray(), .. size, .. body];
    }
}
