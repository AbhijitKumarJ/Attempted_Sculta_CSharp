using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace Sculta.Addons.Print.Export;

internal sealed class DeflateZipWriter : IDisposable
{
    private const ushort MethodStored = 0;
    private const ushort MethodDeflate = 8;
    private const ushort FixedDosTime = 0x0000;
    private const ushort FixedDosDate = 0x0021; // 1980-01-01

    private static readonly uint[] Crc32Table = BuildCrc32Table();
    private static readonly (uint Code, int Bits)[] FixedLitLenTable = BuildFixedLitLenTable();
    private static readonly uint[] FixedDist5Table = BuildFixedDist5Table();

    private static readonly int[] LenBase =
    [
        3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31,
        35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258,
    ];

    private static readonly int[] LenExtra =
    [
        0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2,
        3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0,
    ];

    private readonly List<ZipEntryRecord> _entries = [];
    private readonly MemoryStream _stream = new(65_536);

    public void AddUtf8Entry(string path, string content, bool compress = true)
    {
        ArgumentNullException.ThrowIfNull(content);
        byte[] raw = Encoding.UTF8.GetBytes(content);
        AddEntry(path, raw, compress);
    }

    public void AddEntry(string path, byte[] rawData, bool compress = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(rawData);

        byte[] nameBytes = Encoding.UTF8.GetBytes(path.Replace('\\', '/'));
        uint crc = ComputeCrc32(rawData);

        ushort method = MethodStored;
        byte[] payload = rawData;

        if (compress && rawData.Length > 32)
        {
            byte[] deflated = CompressRfc1951(rawData);
            if (deflated.Length < rawData.Length)
            {
                method = MethodDeflate;
                payload = deflated;
            }
        }

        uint localOffset = checked((uint)_stream.Position);

        // Local File Header (30 bytes + name)
        Span<byte> lfh = stackalloc byte[30];
        BinaryPrimitives.WriteUInt32LittleEndian(lfh[0..4], 0x04034B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[4..6], 20); // Version needed (2.0)
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[6..8], 0x0800); // UTF-8 flag
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[8..10], method);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[10..12], FixedDosTime);
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[12..14], FixedDosDate);
        BinaryPrimitives.WriteUInt32LittleEndian(lfh[14..18], crc);
        BinaryPrimitives.WriteUInt32LittleEndian(lfh[18..22], checked((uint)payload.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(lfh[22..26], checked((uint)rawData.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[26..28], checked((ushort)nameBytes.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(lfh[28..30], 0);

        _stream.Write(lfh);
        _stream.Write(nameBytes);
        _stream.Write(payload);

        _entries.Add(new ZipEntryRecord(
            nameBytes,
            method,
            crc,
            checked((uint)payload.Length),
            checked((uint)rawData.Length),
            localOffset));
    }

    public byte[] ToArray()
    {
        uint cdOffset = checked((uint)_stream.Position);
        Span<byte> cdh = stackalloc byte[46];

        foreach (ZipEntryRecord e in _entries)
        {
            cdh.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(cdh[0..4], 0x02014B50u);
            BinaryPrimitives.WriteUInt16LittleEndian(cdh[4..6], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(cdh[6..8], 20);
            BinaryPrimitives.WriteUInt16LittleEndian(cdh[8..10], 0x0800);
            BinaryPrimitives.WriteUInt16LittleEndian(cdh[10..12], e.Method);
            BinaryPrimitives.WriteUInt16LittleEndian(cdh[12..14], FixedDosTime);
            BinaryPrimitives.WriteUInt16LittleEndian(cdh[14..16], FixedDosDate);
            BinaryPrimitives.WriteUInt32LittleEndian(cdh[16..20], e.Crc32);
            BinaryPrimitives.WriteUInt32LittleEndian(cdh[20..24], e.CompressedSize);
            BinaryPrimitives.WriteUInt32LittleEndian(cdh[24..28], e.UncompressedSize);
            BinaryPrimitives.WriteUInt16LittleEndian(cdh[28..30], checked((ushort)e.NameBytes.Length));
            BinaryPrimitives.WriteUInt16LittleEndian(cdh[30..32], 0);
            BinaryPrimitives.WriteUInt16LittleEndian(cdh[32..34], 0);
            BinaryPrimitives.WriteUInt16LittleEndian(cdh[34..36], 0);
            BinaryPrimitives.WriteUInt16LittleEndian(cdh[36..38], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(cdh[38..42], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(cdh[42..46], e.LocalHeaderOffset);

            _stream.Write(cdh);
            _stream.Write(e.NameBytes);
        }

        uint cdSize = checked((uint)_stream.Position - cdOffset);

        // End of Central Directory (22 bytes)
        Span<byte> eocd = stackalloc byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[0..4], 0x06054B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[4..6], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[6..8], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[8..10], checked((ushort)_entries.Count));
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[10..12], checked((ushort)_entries.Count));
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[12..16], cdSize);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[16..20], cdOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[20..22], 0);

        _stream.Write(eocd);
        return _stream.ToArray();
    }

    public void Dispose() => _stream.Dispose();

    /// <summary>
    /// Pure-C# RFC-1951 Deflate encoder (32 KiB LZ77 sliding window, 15-bit hash table,
    /// max chain 64, fixed-Huffman block with automatic stored-block fallback).
    /// </summary>
    internal static byte[] CompressRfc1951(ReadOnlySpan<byte> input)
    {
        const int windowSize = 32_768;
        const int windowMask = windowSize - 1;
        const int hashBits = 15;
        const int hashSize = 1 << hashBits;
        const int hashMask = hashSize - 1;
        const int maxChain = 64;
        const int maxMatch = 258;
        const int minMatch = 3;

        var head = new int[hashSize];
        var prev = new int[windowSize];
        Array.Fill(head, -1);
        Array.Fill(prev, -1);

        var bw = new BitWriter(Math.Max(64, input.Length / 2));

        // BFINAL = 1, BTYPE = 01 (Fixed Huffman)
        bw.WriteBits(1u, 1);
        bw.WriteBits(1u, 2);

        int len = input.Length;
        int pos = 0;

        while (pos < len)
        {
            int bestLen = 0;
            int bestDist = 0;

            if (pos + minMatch <= len)
            {
                int h = Hash3(input[pos], input[pos + 1], input[pos + 2], hashMask);
                int candidate = head[h];
                prev[pos & windowMask] = candidate;
                head[h] = pos;

                int chain = 0;
                int limit = Math.Max(0, pos - windowSize);
                int maxPossible = Math.Min(maxMatch, len - pos);

                while (candidate >= limit && chain++ < maxChain)
                {
                    if (input[candidate + bestLen] == input[pos + bestLen] &&
                        input[candidate] == input[pos] &&
                        input[candidate + 1] == input[pos + 1] &&
                        input[candidate + 2] == input[pos + 2])
                    {
                        int matchLen = 3;
                        while (matchLen < maxPossible && input[candidate + matchLen] == input[pos + matchLen])
                        {
                            matchLen++;
                        }

                        if (matchLen > bestLen)
                        {
                            bestLen = matchLen;
                            bestDist = pos - candidate;
                            if (bestLen == maxPossible)
                            {
                                break;
                            }
                        }
                    }

                    int nextCand = prev[candidate & windowMask];
                    if (nextCand >= candidate)
                    {
                        break;
                    }

                    candidate = nextCand;
                }
            }

            if (bestLen >= minMatch)
            {
                WriteLengthSymbol(ref bw, bestLen);
                WriteDistanceSymbol(ref bw, bestDist);

                // Insert intermediate positions into the hash chain so subsequent matches stay dense.
                int end = Math.Min(pos + bestLen, len - minMatch + 1);
                for (int p = pos + 1; p < end; p++)
                {
                    int h = Hash3(input[p], input[p + 1], input[p + 2], hashMask);
                    prev[p & windowMask] = head[h];
                    head[h] = p;
                }

                pos += bestLen;
            }
            else
            {
                (uint code, int bits) = FixedLitLenTable[input[pos]];
                bw.WriteBits(code, bits);
                pos++;
            }
        }

        // End-of-block symbol (256)
        (uint eobCode, int eobBits) = FixedLitLenTable[256];
        bw.WriteBits(eobCode, eobBits);
        byte[] compressed = bw.Finish();

        // Fallback to RFC-1951 stored blocks if fixed Huffman expanded the input.
        int storedSize = input.Length + ((input.Length + 65_534) / 65_535) * 5;
        if (compressed.Length >= storedSize)
        {
            return EncodeStoredBlocks(input);
        }

        return compressed;
    }

    private static byte[] EncodeStoredBlocks(ReadOnlySpan<byte> input)
    {
        var ms = new MemoryStream(input.Length + 32);
        int offset = 0;

        // Hoisted out of the loop: CA2014 forbids stackalloc inside a loop body.
        Span<byte> hdr = stackalloc byte[4];

        do
        {
            int chunk = Math.Min(65_535, input.Length - offset);
            bool final = (offset + chunk) >= input.Length;
            ms.WriteByte(final ? (byte)0x01 : (byte)0x00);

            ushort len16 = (ushort)chunk;
            ushort nlen16 = (ushort)~len16;
            BinaryPrimitives.WriteUInt16LittleEndian(hdr[0..2], len16);
            BinaryPrimitives.WriteUInt16LittleEndian(hdr[2..4], nlen16);
            ms.Write(hdr);
            if (chunk > 0)
            {
                ms.Write(input.Slice(offset, chunk));
            }

            offset += chunk;
        }
        while (offset < input.Length);

        return ms.ToArray();
    }

    private static void WriteLengthSymbol(ref BitWriter bw, int length)
    {
        int idx = 0;
        if (length == 258)
        {
            idx = 28;
        }
        else
        {
            while (idx + 1 < 28 && LenBase[idx + 1] <= length)
            {
                idx++;
            }
        }

        (uint code, int bits) = FixedLitLenTable[257 + idx];
        bw.WriteBits(code, bits);
        int extraBits = LenExtra[idx];
        if (extraBits > 0)
        {
            bw.WriteBits((uint)(length - LenBase[idx]), extraBits);
        }
    }

    private static void WriteDistanceSymbol(ref BitWriter bw, int dist)
    {
        uint d = (uint)(dist - 1);
        uint sym;
        int extraBits;
        uint rem;

        if (d < 4)
        {
            sym = d;
            extraBits = 0;
            rem = 0;
        }
        else
        {
            int msb = 31 - BitOperations.LeadingZeroCount(d);
            extraBits = msb - 1;
            sym = (uint)((msb << 1) + ((int)(d >> extraBits) & 1));
            rem = d & ((1u << extraBits) - 1u);
        }

        bw.WriteBits(FixedDist5Table[sym], 5);
        if (extraBits > 0)
        {
            bw.WriteBits(rem, extraBits);
        }
    }

    private static int Hash3(byte a, byte b, byte c, int mask)
    {
        uint h = (((uint)a << 10) ^ ((uint)b << 5) ^ c) * 2654435761u;
        return (int)((h >> 17) & (uint)mask);
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF_FFFFu;
        for (int i = 0; i < data.Length; i++)
        {
            crc = Crc32Table[(crc ^ data[i]) & 0xFFu] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? (0xEDB8_8320u ^ (c >> 1)) : (c >> 1);
            }

            table[i] = c;
        }

        return table;
    }

    private static (uint Code, int Bits)[] BuildFixedLitLenTable()
    {
        var table = new (uint Code, int Bits)[288];
        for (int i = 0; i <= 143; i++) table[i] = (ReverseBits((uint)(0x30 + i), 8), 8);
        for (int i = 144; i <= 255; i++) table[i] = (ReverseBits((uint)(0x190 + (i - 144)), 9), 9);
        for (int i = 256; i <= 279; i++) table[i] = (ReverseBits((uint)(i - 256), 7), 7);
        for (int i = 280; i <= 287; i++) table[i] = (ReverseBits((uint)(0xC0 + (i - 280)), 8), 8);
        return table;
    }

    private static uint[] BuildFixedDist5Table()
    {
        var table = new uint[32];
        for (uint i = 0; i < 32; i++)
        {
            table[i] = ReverseBits(i, 5);
        }

        return table;
    }

    private static uint ReverseBits(uint value, int bits)
    {
        uint result = 0;
        for (int i = 0; i < bits; i++)
        {
            result = (result << 1) | ((value >> i) & 1u);
        }

        return result;
    }

    private struct BitWriter
    {
        private byte[] _buf;
        private int _pos;
        private ulong _bitBuf;
        private int _bitCount;

        public BitWriter(int initialCapacity)
        {
            _buf = new byte[Math.Max(64, initialCapacity)];
            _pos = 0;
            _bitBuf = 0;
            _bitCount = 0;
        }

        public void WriteBits(uint value, int count)
        {
            _bitBuf |= ((ulong)value) << _bitCount;
            _bitCount += count;

            if (_bitCount >= 32)
            {
                EnsureCapacity(4);
                BinaryPrimitives.WriteUInt32LittleEndian(_buf.AsSpan(_pos, 4), (uint)_bitBuf);
                _pos += 4;
                _bitBuf >>= 32;
                _bitCount -= 32;
            }
        }

        public byte[] Finish()
        {
            while (_bitCount > 0)
            {
                EnsureCapacity(1);
                _buf[_pos++] = (byte)(_bitBuf & 0xFF);
                _bitBuf >>= 8;
                _bitCount = Math.Max(0, _bitCount - 8);
            }

            return _buf.AsSpan(0, _pos).ToArray();
        }

        private void EnsureCapacity(int needed)
        {
            if (_pos + needed > _buf.Length)
            {
                Array.Resize(ref _buf, Math.Max(_buf.Length * 2, _pos + needed));
            }
        }
    }

    private readonly record struct ZipEntryRecord(
        byte[] NameBytes,
        ushort Method,
        uint Crc32,
        uint CompressedSize,
        uint UncompressedSize,
        uint LocalHeaderOffset);
}
