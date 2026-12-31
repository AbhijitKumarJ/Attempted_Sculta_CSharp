using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Sculta.IO.Internal;

internal sealed class DeterministicZipWriter
{
    private const ushort FixedDosTime = 0x0000;
    private const ushort FixedDosDate = 0x0021; // 1980-01-01

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    private readonly List<ZipEntry> _entries = [];

    public void AddEntry(string path, string utf8Content) =>
        AddEntry(path, Encoding.UTF8.GetBytes(utf8Content));

    public void AddEntry(string path, byte[] data)
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes(path);
        uint crc = ComputeCrc32(data);
        _entries.Add(new ZipEntry(nameBytes, data, crc));
    }

    public byte[] ToArray()
    {
        int estimatedSize = 22;
        foreach (ZipEntry entry in _entries)
        {
            estimatedSize += 30 + entry.NameBytes.Length + entry.Data.Length;
            estimatedSize += 46 + entry.NameBytes.Length;
        }

        using var ms = new MemoryStream(estimatedSize);
        var localOffsets = new uint[_entries.Count];

        Span<byte> localHeader = stackalloc byte[30];
        for (int i = 0; i < _entries.Count; i++)
        {
            ZipEntry entry = _entries[i];
            localOffsets[i] = checked((uint)ms.Position);

            BinaryPrimitives.WriteUInt32LittleEndian(localHeader[0..4], 0x04034B50u);
            BinaryPrimitives.WriteUInt16LittleEndian(localHeader[4..6], 20);           // version needed: 2.0
            BinaryPrimitives.WriteUInt16LittleEndian(localHeader[6..8], 0x0800);       // UTF-8 filename flag
            BinaryPrimitives.WriteUInt16LittleEndian(localHeader[8..10], 0);           // method: stored
            BinaryPrimitives.WriteUInt16LittleEndian(localHeader[10..12], FixedDosTime);
            BinaryPrimitives.WriteUInt16LittleEndian(localHeader[12..14], FixedDosDate);
            BinaryPrimitives.WriteUInt32LittleEndian(localHeader[14..18], entry.Crc32);
            BinaryPrimitives.WriteUInt32LittleEndian(localHeader[18..22], (uint)entry.Data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(localHeader[22..26], (uint)entry.Data.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(localHeader[26..28], (ushort)entry.NameBytes.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(localHeader[28..30], 0);          // extra length

            ms.Write(localHeader);
            ms.Write(entry.NameBytes);
            ms.Write(entry.Data);
        }

        uint centralDirOffset = checked((uint)ms.Position);
        Span<byte> centralHeader = stackalloc byte[46];
        for (int i = 0; i < _entries.Count; i++)
        {
            ZipEntry entry = _entries[i];

            BinaryPrimitives.WriteUInt32LittleEndian(centralHeader[0..4], 0x02014B50u);
            BinaryPrimitives.WriteUInt16LittleEndian(centralHeader[4..6], 20);         // version made by
            BinaryPrimitives.WriteUInt16LittleEndian(centralHeader[6..8], 20);         // version needed
            BinaryPrimitives.WriteUInt16LittleEndian(centralHeader[8..10], 0x0800);    // UTF-8 flag
            BinaryPrimitives.WriteUInt16LittleEndian(centralHeader[10..12], 0);        // method: stored
            BinaryPrimitives.WriteUInt16LittleEndian(centralHeader[12..14], FixedDosTime);
            BinaryPrimitives.WriteUInt16LittleEndian(centralHeader[14..16], FixedDosDate);
            BinaryPrimitives.WriteUInt32LittleEndian(centralHeader[16..20], entry.Crc32);
            BinaryPrimitives.WriteUInt32LittleEndian(centralHeader[20..24], (uint)entry.Data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(centralHeader[24..28], (uint)entry.Data.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(centralHeader[28..30], (ushort)entry.NameBytes.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(centralHeader[30..32], 0);        // extra length
            BinaryPrimitives.WriteUInt16LittleEndian(centralHeader[32..34], 0);        // comment length
            BinaryPrimitives.WriteUInt16LittleEndian(centralHeader[34..36], 0);        // disk number
            BinaryPrimitives.WriteUInt16LittleEndian(centralHeader[36..38], 0);        // internal attrs
            BinaryPrimitives.WriteUInt32LittleEndian(centralHeader[38..42], 0);        // external attrs
            BinaryPrimitives.WriteUInt32LittleEndian(centralHeader[42..46], localOffsets[i]);

            ms.Write(centralHeader);
            ms.Write(entry.NameBytes);
        }

        uint centralDirSize = checked((uint)ms.Position - centralDirOffset);
        Span<byte> eocd = stackalloc byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[0..4], 0x06054B50u);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[4..6], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[6..8], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[8..10], (ushort)_entries.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[10..12], (ushort)_entries.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[12..16], centralDirSize);
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[16..20], centralDirOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[20..22], 0);
        ms.Write(eocd);

        return ms.ToArray();
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF_FFFFu;
        for (int i = 0; i < data.Length; i++)
        {
            crc = Crc32Table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFF_FFFFu;
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int bit = 0; bit < 8; bit++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[i] = c;
        }

        return table;
    }

    private readonly record struct ZipEntry(byte[] NameBytes, byte[] Data, uint Crc32);
}

