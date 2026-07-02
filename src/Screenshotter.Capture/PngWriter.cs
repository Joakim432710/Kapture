using System.IO.Compression;
using System.Text;

namespace Screenshotter.Capture;

/// <summary>
/// A small, dependency-free PNG encoder (8-bit RGB) used by the M0 capture spike so the result is
/// directly viewable without depending on the WIC path (which the production Output service in M2
/// will own, including alpha, JPEG/BMP and clipboard streams). Compression uses the BCL
/// <see cref="ZLibStream"/>; only the per-chunk CRC-32 is hand-rolled.
/// </summary>
public static class PngWriter
{
    public static void Save(CapturedFrame frame, string path)
    {
        using FileStream fs = File.Create(path);
        Save(frame.Pixels, frame.Width, frame.Height, fs);
    }

    /// <summary>Encodes a top-down BGRA buffer as an opaque RGB PNG into <paramref name="output"/>.</summary>
    public static void Save(byte[] bgra, int width, int height, Stream output)
    {
        ReadOnlySpan<byte> signature = stackalloc byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        output.Write(signature);

        // IHDR: width, height, bit depth 8, colour type 6 (RGBA), default compression/filter/interlace.
        var ihdr = new byte[13];
        WriteBigEndian(ihdr, 0, width);
        WriteBigEndian(ihdr, 4, height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 6;  // colour type RGBA (preserves transparency for shaped region captures)
        WriteChunk(output, "IHDR", ihdr);

        // Build filtered scanlines (filter type 0 = None), converting BGRA -> RGBA.
        int rowLen = 1 + width * 4;
        var raw = new byte[(long)rowLen * height <= int.MaxValue
            ? rowLen * height
            : throw new InvalidOperationException("Image too large for the spike PNG writer.")];
        for (int y = 0; y < height; y++)
        {
            int dst = y * rowLen;
            raw[dst++] = 0; // filter: None
            int src = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                int p = src + x * 4;
                raw[dst++] = bgra[p + 2]; // R
                raw[dst++] = bgra[p + 1]; // G
                raw[dst++] = bgra[p];     // B
                raw[dst++] = bgra[p + 3]; // A
            }
        }

        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            z.Write(raw, 0, raw.Length);
        WriteChunk(output, "IDAT", compressed.ToArray());

        WriteChunk(output, "IEND", Array.Empty<byte>());
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        var length = new byte[4];
        WriteBigEndian(length, 0, data.Length);
        s.Write(length);

        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);

        uint crc = Crc32(typeBytes, data);
        var crcBytes = new byte[4];
        WriteBigEndian(crcBytes, 0, unchecked((int)crc));
        s.Write(crcBytes);
    }

    private static void WriteBigEndian(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint Crc32(byte[] a, byte[] b)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte x in a) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        foreach (byte x in b) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
