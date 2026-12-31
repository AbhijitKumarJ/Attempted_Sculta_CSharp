using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.IO.Importers;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.IO.Convert;

/// <summary>
/// Pure-C# MagicaVoxel (.vox v150) reader and Z-ray parity voxelizer writer (upstream <c>formats/vox.rs</c>).
/// </summary>
internal static class VoxFormat
{
    private static readonly (int Dx, int Dy, int Dz, Vec3 C0, Vec3 C1, Vec3 C2, Vec3 C3)[] CubeFaces =
    [
        ( 1,  0,  0, new(1, 0, 0), new(1, 1, 0), new(1, 1, 1), new(1, 0, 1)),
        (-1,  0,  0, new(0, 1, 0), new(0, 0, 0), new(0, 0, 1), new(0, 1, 1)),
        ( 0,  1,  0, new(1, 1, 0), new(0, 1, 0), new(0, 1, 1), new(1, 1, 1)),
        ( 0, -1,  0, new(0, 0, 0), new(1, 0, 0), new(1, 0, 1), new(0, 0, 1)),
        ( 0,  0,  1, new(0, 0, 1), new(1, 0, 1), new(1, 1, 1), new(0, 1, 1)),
        ( 0,  0, -1, new(0, 1, 0), new(1, 1, 0), new(1, 0, 0), new(0, 0, 0)),
    ];

    public static List<(string Name, PolyMesh Mesh)> ImportParts(ReadOnlySpan<byte> data)
    {
        ImportLimits.ValidateByteLength(data.Length, "VOX");
        if (data.Length < 20 || data[0] != (byte)'V' || data[1] != (byte)'O' || data[2] != (byte)'X' || data[3] != (byte)' ')
        {
            throw new FormatException("VOX: invalid header (expected 'VOX ').");
        }

        var models = new List<List<(int X, int Y, int Z, byte ColorIdx)>>();
        uint[] palette = BuildDefaultPalette();
        ParseChunks(data, 8, data.Length, models, palette, 0);

        var parts = new List<(string Name, PolyMesh Mesh)>();
        int totalFaces = 0;

        for (int mi = 0; mi < models.Count; mi++)
        {
            List<(int X, int Y, int Z, byte ColorIdx)> voxList = models[mi];
            if (voxList.Count == 0) continue;

            var occupied = new HashSet<(int X, int Y, int Z)>(voxList.Count);
            foreach (var (x, y, z, _) in voxList)
            {
                occupied.Add((x, y, z));
            }

            var builder = new PolyMeshBuilder();
            var weld = new Dictionary<(int X, int Y, int Z), int>(voxList.Count * 2);

            int GetOrAddVert(int vx, int vy, int vz)
            {
                var key = (vx, vy, vz);
                if (weld.TryGetValue(key, out int existing)) return existing;
                int id = builder.AddVertex(new Vec3(vx, vy, vz));
                weld[key] = id;
                return id;
            }

            foreach (var (x, y, z, ci) in voxList)
            {
                uint rgba = palette[ci];
                float r = (rgba & 0xFF) / 255f;
                float g = ((rgba >> 8) & 0xFF) / 255f;
                float b = ((rgba >> 16) & 0xFF) / 255f;
                float a = ((rgba >> 24) & 0xFF) / 255f;
                var color = new ColorRgba(r, g, b, a);
                ImmutableArray<ColorRgba> faceColors = [color, color, color, color];

                foreach (var (dx, dy, dz, c0, c1, c2, c3) in CubeFaces)
                {
                    if (occupied.Contains((x + dx, y + dy, z + dz))) continue;
                    if (totalFaces >= ImportLimits.MaxImportFaces)
                    {
                        throw new InvalidOperationException($"VOX: exceeds max face budget ({ImportLimits.MaxImportFaces}).");
                    }

                    int i0 = GetOrAddVert(x + (int)c0.X, y + (int)c0.Y, z + (int)c0.Z);
                    int i1 = GetOrAddVert(x + (int)c1.X, y + (int)c1.Y, z + (int)c1.Z);
                    int i2 = GetOrAddVert(x + (int)c2.X, y + (int)c2.Y, z + (int)c2.Z);
                    int i3 = GetOrAddVert(x + (int)c3.X, y + (int)c3.Y, z + (int)c3.Z);
                    builder.AddFace([i0, i1, i2, i3], 0, colors: faceColors);
                    totalFaces++;
                }
            }

            if (builder.FaceCount > 0)
            {
                parts.Add(($"vox_{mi + 1}", builder.Build()));
            }
        }

        if (parts.Count == 0)
        {
            throw new FormatException("VOX: file contained no voxels.");
        }

        return parts;
    }

    public static byte[] Export(PolyMesh mesh, int maxAxis = 32)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
        {
            throw new InvalidOperationException("VOX: cannot export empty mesh.");
        }

        Aabb bb = mesh.Bounds;
        if (!bb.IsValid)
        {
            throw new InvalidOperationException("VOX: cannot voxelize mesh with invalid bounds.");
        }

        Vec3 size = bb.Size;
        double longest = System.Math.Max(size.X, System.Math.Max(size.Y, size.Z));
        if (longest <= 1e-12 || !double.IsFinite(longest))
        {
            throw new InvalidOperationException("VOX: cannot voxelize degenerate zero-size mesh.");
        }

        int res = System.Math.Clamp(maxAxis, 4, 128);
        double step = longest / res;
        int nx = System.Math.Clamp((int)System.Math.Ceiling(size.X / step), 1, res);
        int ny = System.Math.Clamp((int)System.Math.Ceiling(size.Y / step), 1, res);
        int nz = System.Math.Clamp((int)System.Math.Ceiling(size.Z / step), 1, res);

        uint[] palette = BuildDefaultPalette();
        int palUsed = 0;
        var palMap = new Dictionary<uint, byte>();
        uint fallbackRgba = PackRgba(200, 200, 200, 255);

        var tris = new List<(Vec3 A, Vec3 B, Vec3 C, byte Ci)>(mesh.Faces.Length * 2);
        foreach (Face f in mesh.Faces)
        {
            uint rgba = FaceRgbaU32(mesh, f, fallbackRgba);
            byte ci = AllocPaletteIdx(rgba, palette, ref palUsed, palMap);
            for (int i = 1; i + 1 < f.VertexCount; i++)
            {
                tris.Add((
                    mesh.Vertices[f.VertexIndices[0]],
                    mesh.Vertices[f.VertexIndices[i]],
                    mesh.Vertices[f.VertexIndices[i + 1]],
                    ci));
            }
        }

        var voxels = new List<(byte X, byte Y, byte Z, byte Ci)>();
        var hits = new List<(double Z, byte Ci)>(16);

        for (int ix = 0; ix < nx; ix++)
        {
            double px = bb.Min.X + ((ix + 0.5) * step) + (1.37e-7 * step);
            for (int iy = 0; iy < ny; iy++)
            {
                double py = bb.Min.Y + ((iy + 0.5) * step) + (2.11e-7 * step);
                hits.Clear();
                foreach (var (a, b, c, ci) in tris)
                {
                    double minX = System.Math.Min(a.X, System.Math.Min(b.X, c.X));
                    double maxX = System.Math.Max(a.X, System.Math.Max(b.X, c.X));
                    if (px < minX || px > maxX) continue;
                    double minY = System.Math.Min(a.Y, System.Math.Min(b.Y, c.Y));
                    double maxY = System.Math.Max(a.Y, System.Math.Max(b.Y, c.Y));
                    if (py < minY || py > maxY) continue;
                    if (TryRayTriZHit(px, py, a, b, c, out double zh))
                    {
                        hits.Add((zh, ci));
                    }
                }

                hits.Sort(static (l, r) => l.Z.CompareTo(r.Z));
                for (int iz = 0; iz < nz; iz++)
                {
                    double pz = bb.Min.Z + ((iz + 0.5) * step);
                    int below = 0;
                    while (below < hits.Count && hits[below].Z < pz) below++;
                    if ((below & 1) == 1)
                    {
                        byte ci = below < hits.Count &&
                                  System.Math.Abs(hits[below].Z - pz) < System.Math.Abs(pz - hits[below - 1].Z)
                            ? hits[below].Ci
                            : hits[below - 1].Ci;
                        voxels.Add(((byte)ix, (byte)iy, (byte)iz, ci));
                    }
                }
            }
        }

        if (voxels.Count == 0)
        {
            var seen = new HashSet<(byte, byte, byte)>();
            foreach (var (a, b, c, ci) in tris)
            {
                Vec3 centroid = (a + b + c) * (1.0 / 3.0);
                ReadOnlySpan<Vec3> samples = [a, b, c, centroid];
                foreach (Vec3 p in samples)
                {
                    byte ix = (byte)System.Math.Clamp((int)System.Math.Floor((p.X - bb.Min.X) / step), 0, nx - 1);
                    byte iy = (byte)System.Math.Clamp((int)System.Math.Floor((p.Y - bb.Min.Y) / step), 0, ny - 1);
                    byte iz = (byte)System.Math.Clamp((int)System.Math.Floor((p.Z - bb.Min.Z) / step), 0, nz - 1);
                    if (seen.Add((ix, iy, iz)))
                    {
                        voxels.Add((ix, iy, iz, ci));
                    }
                }
            }
        }

        int xyziContentLen = 4 + (voxels.Count * 4);
        int childrenLen = (12 + 12) + (12 + xyziContentLen) + (12 + 1024);
        byte[] output = new byte[20 + childrenLen];
        Span<byte> buf = output;

        // RIFF VOX 150 + MAIN header
        buf[0] = (byte)'V'; buf[1] = (byte)'O'; buf[2] = (byte)'X'; buf[3] = (byte)' ';
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(4, 4), 150u);
        buf[8] = (byte)'M'; buf[9] = (byte)'A'; buf[10] = (byte)'I'; buf[11] = (byte)'N';
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(12, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(16, 4), (uint)childrenLen);
        int pos = 20;

        // SIZE
        WriteChunkHeader(buf, ref pos, "SIZE", 12u, 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(pos, 4), (uint)nx); pos += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(pos, 4), (uint)ny); pos += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(pos, 4), (uint)nz); pos += 4;

        // XYZI
        WriteChunkHeader(buf, ref pos, "XYZI", (uint)xyziContentLen, 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(pos, 4), (uint)voxels.Count); pos += 4;
        foreach (var (x, y, z, ci) in voxels)
        {
            buf[pos++] = x;
            buf[pos++] = y;
            buf[pos++] = z;
            buf[pos++] = ci;
        }

        // RGBA (256 entries, slot 0 is palette index 1)
        WriteChunkHeader(buf, ref pos, "RGBA", 1024u, 0u);
        for (int i = 1; i < 256; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(pos, 4), palette[i]);
            pos += 4;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(pos, 4), 0u);

        return output;
    }

    private static void WriteChunkHeader(Span<byte> buf, ref int pos, string id, uint contentSz, uint childrenSz)
    {
        for (int i = 0; i < 4; i++) buf[pos++] = (byte)id[i];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(pos, 4), contentSz); pos += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(pos, 4), childrenSz); pos += 4;
    }

    private static void ParseChunks(
        ReadOnlySpan<byte> bytes,
        int start,
        int end,
        List<List<(int X, int Y, int Z, byte ColorIdx)>> models,
        uint[] palette,
        int depth)
    {
        if (depth > 16) throw new FormatException("VOX: chunk nesting too deep.");
        int cur = start;
        while (cur + 12 <= end)
        {
            ReadOnlySpan<byte> id = bytes.Slice(cur, 4);
            uint contentSz = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(cur + 4, 4));
            uint childrenSz = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(cur + 8, 4));
            int contentStart = cur + 12;
            long contentEndLong = contentStart + (long)contentSz;
            long childEndLong = contentEndLong + childrenSz;
            if (contentEndLong > end || childEndLong > end)
            {
                throw new FormatException("VOX: truncated chunk bounds.");
            }

            int contentEnd = (int)contentEndLong;
            int childEnd = (int)childEndLong;

            if (id.SequenceEqual("XYZI"u8))
            {
                if (contentSz < 4) throw new FormatException("VOX: truncated XYZI chunk.");
                uint n = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(contentStart, 4));
                if (n > (uint)(ImportLimits.MaxImportFaces / 2) || contentStart + 4L + (n * 4L) > contentEnd)
                {
                    throw new FormatException("VOX: XYZI voxel count out of bounds.");
                }

                var vox = new List<(int, int, int, byte)>((int)n);
                for (int i = 0; i < (int)n; i++)
                {
                    int o = contentStart + 4 + (i * 4);
                    vox.Add((bytes[o], bytes[o + 1], bytes[o + 2], bytes[o + 3]));
                }
                models.Add(vox);
            }
            else if (id.SequenceEqual("RGBA"u8) && contentSz >= 1024)
            {
                for (int i = 0; i < 255; i++)
                {
                    palette[i + 1] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(contentStart + (i * 4), 4));
                }
            }

            if (childrenSz > 0)
            {
                ParseChunks(bytes, contentEnd, childEnd, models, palette, depth + 1);
            }
            cur = childEnd;
        }
    }

    private static bool TryRayTriZHit(double px, double py, Vec3 a, Vec3 b, Vec3 c, out double zHit)
    {
        double ax = a.X - px, ay = a.Y - py;
        double bx = b.X - px, by = b.Y - py;
        double cx = c.X - px, cy = c.Y - py;
        double u = (bx * cy) - (by * cx);
        double v = (cx * ay) - (cy * ax);
        double w = (ax * by) - (ay * bx);
        double denom = u + v + w;
        if (System.Math.Abs(denom) < 1e-12)
        {
            zHit = 0.0;
            return false;
        }

        double inv = 1.0 / denom;
        double bu = u * inv, bv = v * inv, bw = w * inv;
        if (bu >= -1e-9 && bv >= -1e-9 && bw >= -1e-9)
        {
            zHit = (bu * a.Z) + (bv * b.Z) + (bw * c.Z);
            return true;
        }

        zHit = 0.0;
        return false;
    }

    private static uint FaceRgbaU32(PolyMesh mesh, Face f, uint fallback)
    {
        if (!f.Colors.IsDefaultOrEmpty)
        {
            float sr = 0f, sg = 0f, sb = 0f, sa = 0f;
            foreach (ColorRgba c in f.Colors)
            {
                sr += c.R; sg += c.G; sb += c.B; sa += c.A;
            }
            float inv = 1f / f.Colors.Length;
            return PackRgba(ToByte(sr * inv), ToByte(sg * inv), ToByte(sb * inv), ToByte(sa * inv));
        }

        if (f.MaterialId < mesh.Materials.Length)
        {
            ColorRgba c = mesh.Materials[f.MaterialId].Color;
            return PackRgba(ToByte(c.R), ToByte(c.G), ToByte(c.B), ToByte(c.A));
        }

        return fallback;
    }

    private static byte AllocPaletteIdx(uint rgba, uint[] pal, ref int used, Dictionary<uint, byte> map)
    {
        if (map.TryGetValue(rgba, out byte existing)) return existing;
        if (used < 255)
        {
            used++;
            byte idx = (byte)used;
            pal[used] = rgba;
            map[rgba] = idx;
            return idx;
        }

        byte bestIdx = 1;
        long bestDist = long.MaxValue;
        int r = (int)(rgba & 0xFF);
        int g = (int)((rgba >> 8) & 0xFF);
        int b = (int)((rgba >> 16) & 0xFF);
        for (int i = 1; i < 256; i++)
        {
            uint p = pal[i];
            long dr = (int)(p & 0xFF) - r;
            long dg = (int)((p >> 8) & 0xFF) - g;
            long db = (int)((p >> 16) & 0xFF) - b;
            long dist = (dr * dr) + (dg * dg) + (db * db);
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIdx = (byte)i;
            }
        }

        return bestIdx;
    }

    private static uint[] BuildDefaultPalette()
    {
        uint[] pal = new uint[256];
        pal[0] = 0u;
        int idx = 1;
        for (int r = 5; r >= 0; r--)
        {
            for (int g = 5; g >= 0; g--)
            {
                for (int b = 5; b >= 0; b--)
                {
                    if (idx < 217)
                    {
                        pal[idx++] = PackRgba((byte)(r * 51), (byte)(g * 51), (byte)(b * 51), 255);
                    }
                }
            }
        }

        for (int i = 217; i < 256; i++)
        {
            byte gray = (byte)(((i - 217) * 255) / 38);
            pal[i] = PackRgba(gray, gray, gray, 255);
        }

        return pal;
    }

    private static byte ToByte(float v) => (byte)System.Math.Round(System.Math.Clamp(v, 0f, 1f) * 255f);

    private static uint PackRgba(byte r, byte g, byte b, byte a) =>
        r | ((uint)g << 8) | ((uint)b << 16) | ((uint)a << 24);
}
