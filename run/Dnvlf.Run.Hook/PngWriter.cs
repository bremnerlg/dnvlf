using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Dnvlf.Run.Hook;

/// <summary>
/// Writes 8-bit RGBA PNG files (PNG specification, ISO/IEC 15948): LibreWPF's bitmap encoders write BMP only,
/// and PNG is the image format other Linux apps take from the clipboard.
/// </summary>
internal static class PngWriter
{
    /// <summary>The PNG file signature.</summary>
    private static readonly byte[] Signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <summary>IHDR bit depth: 8 bits per sample.</summary>
    private const byte BitDepth = 8;

    /// <summary>IHDR colour type: truecolour with alpha.</summary>
    private const byte ColourTypeRgba = 6;

    /// <summary>Bytes per RGBA pixel.</summary>
    private const int BytesPerPixel = 4;

    /// <summary>Filter type byte that starts each row: none.</summary>
    private const byte FilterNone = 0;

    /// <summary>Length of the IHDR data.</summary>
    private const int HeaderLength = 13;

    /// <summary>CRC-32 polynomial of PNG (reversed form).</summary>
    private const uint CrcPolynomial = 0xEDB88320;

    /// <summary>CRC-32 of every byte value.</summary>
    private static readonly uint[] CrcTable = CreateCrcTable();

    /// <summary>A PNG file of the pixels.</summary>
    /// <param name="bgra">Rows of straight-alpha BGRA pixels, top first.</param>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    /// <param name="stride">Bytes from the start of one row to the next.</param>
    public static byte[] Write(byte[] bgra, int width, int height, int stride)
    {
        using MemoryStream file = new MemoryStream();
        file.Write(Signature);
        byte[] header = new byte[HeaderLength];
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0), width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = BitDepth;
        header[9] = ColourTypeRgba;
        WriteChunk(file, "IHDR", header);

        using MemoryStream compressed = new MemoryStream();
        using (ZLibStream zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] row = new byte[1 + width * BytesPerPixel];
            row[0] = FilterNone;
            for (int y = 0; y < height; y++)
            {
                int source = y * stride;
                for (int x = 0; x < width; x++, source += BytesPerPixel)
                {
                    int target = 1 + x * BytesPerPixel;
                    row[target] = bgra[source + 2];
                    row[target + 1] = bgra[source + 1];
                    row[target + 2] = bgra[source];
                    row[target + 3] = bgra[source + 3];
                }
                zlib.Write(row);
            }
        }
        WriteChunk(file, "IDAT", compressed.ToArray());
        WriteChunk(file, "IEND", Array.Empty<byte>());
        return file.ToArray();
    }

    /// <summary>Writes a chunk: length, type, data and the CRC of type and data.</summary>
    private static void WriteChunk(Stream file, string type, byte[] data)
    {
        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        file.Write(number);
        file.Write(typeBytes);
        file.Write(data);
        uint crc = Crc(Crc(uint.MaxValue, typeBytes), data) ^ uint.MaxValue;
        BinaryPrimitives.WriteUInt32BigEndian(number, crc);
        file.Write(number);
    }

    /// <summary>Continues a CRC-32 over the bytes.</summary>
    private static uint Crc(uint crc, byte[] bytes)
    {
        foreach (byte value in bytes)
        {
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }
        return crc;
    }

    /// <summary>The CRC-32 table of the PNG specification.</summary>
    private static uint[] CreateCrcTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < table.Length; n++)
        {
            uint c = n;
            for (int bit = 0; bit < 8; bit++)
            {
                c = (c & 1) != 0 ? CrcPolynomial ^ (c >> 1) : c >> 1;
            }
            table[n] = c;
        }
        return table;
    }
}
