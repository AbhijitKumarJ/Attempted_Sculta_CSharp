using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Sculta.Kernel.Codecs;

/// <summary>
/// Pure-managed binary codecs used by importers, exporters, and the universal converter
/// (RFC 4648 Base64, CRC-32, and minimal bounded ZIP archive extraction).
/// </summary>
public static class BinaryCodecs
{
    private const string Base64Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

    /// <summary>Encodes bytes as standard RFC 4648 Base64 with '=' padding.</summary>
    public static string Base64Encode(ReadOnlySpan<byte> input)
    {
        if (input.IsEmpty)
        {
            return string.Empty;
        }

        int cap = checked(((input.Length + 2) / 3) * 4);
        var sb = new StringBuilder(cap);
        int i = 0;
        while (i + 3 <= input.Length)
        {
            uint n = ((uint)input[i] << 16) | ((uint)input[i + 1] << 8) | input[i + 2];
            sb.Append(Base64Alphabet[(int)((n >> 18) & 0x3F)]);
            sb.Append(Base64Alphabet[(int)((n >> 12) & 0x3F)]);
            sb.Append(Base64Alphabet[(int)((n >> 6) & 0x3F)]);
            sb.Append(Base64Alphabet[(int)(n & 0x3F)]);
            i += 3;
        }

        int rem = input.Length - i;
        if (rem == 1)
        {
            uint n = (uint)input[i] << 16;
            sb.Append(Base64Alphabet[(int)((n >> 18) & 0x3F)]);
            sb.Append(Base64Alphabet[(int)((n >> 12) & 0x3F)]);
            sb.Append("==");
        }
        else if (rem == 2)
        {
            uint n = ((uint)input[i] << 16) | ((uint)input[i + 1] << 8);
            sb.Append(Base64Alphabet[(int)((n >> 18) & 0x3F)]);
            sb.Append(Base64Alphabet[(int)((n >> 12) & 0x3F)]);
            sb.Append(Base64Alphabet[(int)((n >> 6) & 0x3F)]);
            sb.Append('=');
        }

        return sb.ToString();
    }

    /// <summary>
    /// Decodes standard or URL-safe Base64 text (skipping ASCII whitespace) up to <paramref name="maxOutput"/> bytes.
    /// </summary>
    public static byte[] Base64Decode(ReadOnlySpan<char> input, int maxOutput)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxOutput);

        var output = new List<byte>(System.Math.Min((input.Length / 4) * 3, maxOutput));
        Span<byte> quad = stackalloc byte[4];
        int qlen = 0;
        bool sawPad = false;

        foreach (char c in input)
        {
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                continue;
            }

            if (c == '=')
            {
                sawPad = true;
                quad[qlen++] = 0xFF;
            }
            else
            {
                if (sawPad)
                {
                    throw new FormatException("invalid base64: data after padding");
                }

                byte val = c switch
                {
                    >= 'A' and <= 'Z' => (byte)(c - 'A'),
                    >= 'a' and <= 'z' => (byte)(c - 'a' + 26),
                    >= '0' and <= '9' => (byte)(c - '0' + 52),
                    '+' or '-' => 62,
                    '/' or '_' => 63,
                    _ => throw new FormatException($"invalid base64 character '0x{(int)c:X2}'"),
                };
                quad[qlen++] = val;
            }

            if (qlen == 4)
            {
                EmitQuad(quad, output, maxOutput);
                qlen = 0;
            }
        }

        if (qlen == 2 && !sawPad)
        {
            quad[2] = 0xFF;
            quad[3] = 0xFF;
            EmitQuad(quad, output, maxOutput);
        }
        else if (qlen == 3 && !sawPad)
        {
            quad[3] = 0xFF;
            EmitQuad(quad, output, maxOutput);
        }
        else if (qlen != 0)
        {
            throw new FormatException("invalid base64: truncated final quantum");
        }

        return output.ToArray();
    }

    private static void EmitQuad(ReadOnlySpan<byte> q, List<byte> output, int maxOutput)
    {
        if (q[0] == 0xFF || q[1] == 0xFF)
        {
            throw new FormatException("invalid base64: unexpected padding");
        }

        uint n = ((uint)q[0] << 18) | ((uint)q[1] << 12);
        AddByte(output, (byte)((n >> 16) & 0xFF), maxOutput);

        if (q[2] != 0xFF)
        {
            n |= (uint)q[2] << 6;
            AddByte(output, (byte)((n >> 8) & 0xFF), maxOutput);
            if (q[3] != 0xFF)
            {
                n |= q[3];
                AddByte(output, (byte)(n & 0xFF), maxOutput);
            }
        }
        else if (q[3] != 0xFF)
        {
            throw new FormatException("invalid base64: non-trailing padding");
        }
    }

    private static void AddByte(List<byte> output, byte b, int maxOutput)
    {
        if (output.Count >= maxOutput)
        {
            throw new InvalidDataException($"base64 output exceeds limit of {maxOutput} bytes");
        }

        output.Add(b);
    }

    /// <summary>
    /// Reads entries from a ZIP archive (Stored and DEFLATE) with per-entry and total expansion caps.
    /// </summary>
    public static SortedDictionary<string, byte[]> ReadZipEntries(
        byte[] zipBytes,
        int maxTotalBytes = 64 * 1024 * 1024,
        int maxEntries = 256)
    {
        var result = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        using var ms = new MemoryStream(zipBytes, writable: false);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);

        if (archive.Entries.Count > maxEntries)
        {
            throw new InvalidDataException($"zip archive has {archive.Entries.Count} entries (limit {maxEntries})");
        }

        long total = 0;
        var buf = new byte[16384];
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/'))
            {
                continue;
            }

            using Stream entryStream = entry.Open();
            using var entryOut = new MemoryStream();
            int read;
            while ((read = entryStream.Read(buf, 0, buf.Length)) > 0)
            {
                total += read;
                if (total > maxTotalBytes)
                {
                    throw new InvalidDataException($"zip archive expands past limit of {maxTotalBytes} bytes");
                }

                entryOut.Write(buf, 0, read);
            }

            result[entry.FullName] = entryOut.ToArray();
        }

        return result;
    }
}
