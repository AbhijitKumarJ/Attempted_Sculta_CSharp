using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace Sculta.Kernel.Rendering.Internal;

/// <summary>
/// Zero-dependency, NativeAOT-safe PNG writer using PNG Sub row filtering over
/// BCL <see cref="ZLibStream"/> and IEEE 802.3 CRC-32.
/// </summary>
internal static class PngEncoder
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] EncodeRgb24(int width, int height, ReadOnlySpan<byte> rgb) =>
        EncodeSubFiltered(width, height, bytesPerPixel: 3, colorType: 2, rgb);

    public static byte[] EncodeRgba32(int width, int height, ReadOnlySpan<byte> rgba) =>
        EncodeSubFiltered(width, height, bytesPerPixel: 4, colorType: 6, rgba);

    private static byte[] EncodeSubFiltered(
        int width,
        int height,
        int bytesPerPixel,
        byte colorType,
        ReadOnlySpan<byte> pixels)
    {
        int rowBytes = width * bytesPerPixel;
        if (pixels.Length < rowBytes * height)
        {
            throw new ArgumentException(
                $"Pixel buffer is smaller than width * height * {bytesPerPixel}.",
                nameof(pixels));
        }

        // Compress Sub-filtered scanlines into a single RFC 1950 ZLib stream.
        byte[] idatPayload;
        using (var zlibOut = new MemoryStream((rowBytes * height) / 4))
        {
            using (var zlib = new ZLibStream(zlibOut, CompressionLevel.Fastest, leaveOpen: true))
            {
                byte[] filteredRow = new byte[rowBytes + 1];
                filteredRow[0] = 1; // PNG filter type 1: Sub.

                for (int y = 0; y < height; y++)
                {
                    ReadOnlySpan<byte> src = pixels.Slice(y * rowBytes, rowBytes);
                    for (int k = 0; k < bytesPerPixel; k++)
                    {
                        filteredRow[k + 1] = src[k];
                    }

                    for (int x = bytesPerPixel; x < rowBytes; x++)
                    {
                        filteredRow[x + 1] = unchecked((byte)(src[x] - src[x - bytesPerPixel]));
                    }

                    zlib.Write(filteredRow, 0, filteredRow.Length);
                }
            }

            idatPayload = zlibOut.ToArray();
        }

        using var png = new MemoryStream(idatPayload.Length + 64);
        png.Write(PngSignature, 0, PngSignature.Length);

        // IHDR: width(4), height(4), bitDepth=8, colorType(2=RGB, 6=RGBA), comp=0, filter=0, interlace=0.
        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[0..4], (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[4..8], (uint)height);
        ihdr[8] = 8;
        ihdr[9] = colorType;
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;

        WriteChunk(png, "IHDR"u8, ihdr);
        WriteChunk(png, "IDAT"u8, idatPayload);
        WriteChunk(png, "IEND"u8, ReadOnlySpan<byte>.Empty);

        return png.ToArray();
    }

    private static void WriteChunk(MemoryStream output, ReadOnlySpan<byte> tag, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lenBuf, (uint)data.Length);
        output.Write(lenBuf);
        output.Write(tag);
        if (!data.IsEmpty)
        {
            output.Write(data);
        }

        uint crc = ComputeCrc32(tag, data);
        BinaryPrimitives.WriteUInt32BigEndian(lenBuf, crc);
        output.Write(lenBuf);
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> tag, ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF_FFFFU;
        for (int i = 0; i < tag.Length; i++)
        {
            crc = CrcTable[(crc ^ tag[i]) & 0xFFU] ^ (crc >> 8);
        }

        for (int i = 0; i < data.Length; i++)
        {
            crc = CrcTable[(crc ^ data[i]) & 0xFFU] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1U) != 0 ? (0xEDB8_8320U ^ (c >> 1)) : (c >> 1);
            }

            table[n] = c;
        }

        return table;
    }
}
