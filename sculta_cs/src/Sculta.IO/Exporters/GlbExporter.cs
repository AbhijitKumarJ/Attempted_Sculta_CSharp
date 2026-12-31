using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Sculta.IO.Internal;
using Sculta.Kernel.Policies;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.IO.Exporters;

public static class GlbExporter
{
    private const uint GlbMagic = 0x46546C67u;      // "glTF"
    private const uint GlbVersion = 2u;
    private const uint ChunkJson = 0x4E4F534Au;     // "JSON"
    private const uint ChunkBin = 0x004E4942u;      // "BIN\0"
    private const int ArrayBufferTarget = 34962;
    private const int ElementArrayBufferTarget = 34963;
    private const int ComponentFloat = 5126;
    private const int ComponentUnsignedInt = 5125;

    public static byte[] ExportBytes(
        PolyMesh mesh,
        bool yup = true,
        LengthUnit unit = LengthUnit.Meter,
        bool booleanApproximate = false)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
        {
            throw new InvalidOperationException("Cannot export empty mesh to GLB.");
        }

        var node = new SceneExportNode("part", mesh);
        var opts = new GlbSceneOptions(
            Yup: yup,
            AllowGpuInstancing: false,
            PreserveNodeNames: true,
            Deduplicate: false,
            BooleanApproximate: booleanApproximate);
        return ExportSceneBytes([node], unit, opts);
    }

    public static byte[] ExportSceneBytes(
        IReadOnlyList<SceneExportNode> nodes,
        LengthUnit unit = LengthUnit.Meter,
        GlbSceneOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        GlbSceneOptions opts = options ?? GlbSceneOptions.Default;

        List<DedupPrototype> prototypes = SceneInstancingDeduplicator.Deduplicate(nodes, opts.Deduplicate);
        if (prototypes.Count == 0)
        {
            throw new InvalidOperationException("Cannot export empty scene to GLB.");
        }

        double metersPerUnit = unit.MetersPerUnit;
        using var builder = new GlbArchiveBuilder(opts.Yup, opts.BooleanApproximate);

        // 1. Pack each unique prototype into glTF meshes & binary buffer views
        var protoMeshIndices = new int[prototypes.Count];
        var protoPivots = new Vec3[prototypes.Count];
        for (int p = 0; p < prototypes.Count; p++)
        {
            PolyMesh mesh = prototypes[p].Mesh;
            Sculta.Primitives.Rendering.Pivot? pivotSpec = mesh.RenderMeta.Pivot;
            Vec3 pivotOffset = pivotSpec is not null && pivotSpec.Kind != Sculta.Primitives.Rendering.PivotKind.Origin
                ? pivotSpec.Resolve(mesh.Bounds)
                : Vec3.Zero;
            protoPivots[p] = pivotOffset;

            List<PackedGlbPrimitive> prims = PackPrimitives(mesh, opts.Yup, metersPerUnit, pivotOffset);
            if (prims.Count == 0)
            {
                protoMeshIndices[p] = -1;
                continue;
            }

            protoMeshIndices[p] = builder.AddMesh(
                name: $"mesh_{p}",
                mesh: mesh,
                primitives: prims);
        }

        // 2. Build hierarchical slash-path group tree + policy-routed instance nodes
        var groupNodeMap = new Dictionary<string, int>(StringComparer.Ordinal);
        var rootNodeIndices = new List<int>();

        int EnsureGroupChain(string? groupPath)
        {
            if (string.IsNullOrWhiteSpace(groupPath))
            {
                return -1;
            }

            string[] segments = groupPath.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (segments.Length == 0)
            {
                return -1;
            }

            int parentIdx = -1;
            string acc = string.Empty;
            for (int s = 0; s < segments.Length; s++)
            {
                acc = s == 0 ? segments[s] : $"{acc}/{segments[s]}";
                if (!groupNodeMap.TryGetValue(acc, out int groupIdx))
                {
                    groupIdx = builder.AddEmptyGroupNode(segments[s]);
                    groupNodeMap[acc] = groupIdx;
                    if (parentIdx < 0)
                    {
                        rootNodeIndices.Add(groupIdx);
                    }
                    else
                    {
                        builder.AddChild(parentIdx, groupIdx);
                    }
                }

                parentIdx = groupIdx;
            }

            return parentIdx;
        }

        void AttachNode(int nodeIdx, string? groupPath)
        {
            int parentIdx = EnsureGroupChain(groupPath);
            if (parentIdx < 0)
            {
                rootNodeIndices.Add(nodeIdx);
            }
            else
            {
                builder.AddChild(parentIdx, nodeIdx);
            }
        }

        for (int p = 0; p < prototypes.Count; p++)
        {
            int gltfMeshIdx = protoMeshIndices[p];
            if (gltfMeshIdx < 0)
            {
                continue;
            }

            DedupPrototype proto = prototypes[p];
            List<DedupInstance> instances = proto.Instances;
            Vec3 pivot = protoPivots[p];
            bool hasPivot = pivot.LengthSquared > 1e-18;
            TrsTransform ApplyPivot(in TrsTransform trs) => hasPivot
                ? TrsTransform.Compose(trs, new TrsTransform(pivot, 0.0, 0.0, 0.0, 1.0, new Vec3(1.0, 1.0, 1.0)))
                : trs;

            ScenePackStrategy strategy = SelectPackStrategy(proto, opts);

            if (strategy is ScenePackStrategy.Standalone or ScenePackStrategy.DataInstance)
            {
                for (int i = 0; i < instances.Count; i++)
                {
                    DedupInstance inst = instances[i];
                    TrsTransform gltfTrs = ApplyPivot(inst.Transform).ToGltfSpace(opts.Yup, metersPerUnit);
                    int nodeIdx = builder.AddMeshNode(inst.Name, gltfMeshIdx, gltfTrs);
                    AttachNode(nodeIdx, inst.GroupPath);
                }
            }
            else if (strategy == ScenePackStrategy.GpuInstance)
            {
                string? commonGroup = CommonGroupPath(instances);
                var shifted = hasPivot
                    ? instances.ConvertAll(inst => inst with { Transform = ApplyPivot(inst.Transform) })
                    : instances;
                int nodeIdx = builder.AddGpuInstancedNode(
                    name: $"{instances[0].Name}_inst_{instances.Count}",
                    meshIndex: gltfMeshIdx,
                    instances: shifted,
                    yup: opts.Yup,
                    metersPerUnit: metersPerUnit);
                AttachNode(nodeIdx, commonGroup);
            }
            else // ScenePackStrategy.GpuInstanceSpatialCells
            {
                string? commonGroup = CommonGroupPath(instances);
                List<List<DedupInstance>> cells = SceneInstancingDeduplicator.PartitionSpatialCells(instances);
                for (int c = 0; c < cells.Count; c++)
                {
                    List<DedupInstance> cell = cells[c];
                    if (cell.Count == 1)
                    {
                        TrsTransform gltfTrs = ApplyPivot(cell[0].Transform).ToGltfSpace(opts.Yup, metersPerUnit);
                        int singleIdx = builder.AddMeshNode(cell[0].Name, gltfMeshIdx, gltfTrs);
                        AttachNode(singleIdx, cell[0].GroupPath);
                    }
                    else
                    {
                        var shifted = hasPivot
                            ? cell.ConvertAll(inst => inst with { Transform = ApplyPivot(inst.Transform) })
                            : cell;
                        int cellIdx = builder.AddGpuInstancedNode(
                            name: $"{instances[0].Name}_cell{c}_{cell.Count}",
                            meshIndex: gltfMeshIdx,
                            instances: shifted,
                            yup: opts.Yup,
                            metersPerUnit: metersPerUnit);
                        AttachNode(cellIdx, commonGroup);
                    }
                }
            }
        }

        if (rootNodeIndices.Count == 0)
        {
            throw new InvalidOperationException("Scene had no non-empty geometry to export to GLB.");
        }

        return builder.FinalizeGlb(rootNodeIndices);
    }

    private static ScenePackStrategy SelectPackStrategy(DedupPrototype proto, GlbSceneOptions opts)
    {
        int n = proto.Instances.Count;
        if (n <= 1)
        {
            return ScenePackStrategy.Standalone;
        }

        string? firstGroup = proto.Instances[0].GroupPath;
        int sameGroupCount = 0;
        bool hasNonUniformScale = false;
        for (int i = 0; i < n; i++)
        {
            if (string.Equals(proto.Instances[i].GroupPath, firstGroup, StringComparison.Ordinal))
            {
                sameGroupCount++;
            }

            if (proto.Instances[i].Transform.HasNonUniformScale)
            {
                hasNonUniformScale = true;
            }
        }

        var features = new ClusterPackFeatures(
            InstanceCount: n,
            FacesPerInstance: proto.Mesh.Faces.Length,
            SpatialSpreadRatio: SceneInstancingDeduplicator.ComputeSpatialSpreadRatio(proto),
            SameGroupFraction: (double)sameGroupCount / n,
            AllowGpuInstancing: opts.AllowGpuInstancing,
            PreserveNodeNames: opts.PreserveNodeNames,
            HasNonUniformScale: hasNonUniformScale);

        return ScenePackPolicy.Choose(in features);
    }

    private static string? CommonGroupPath(List<DedupInstance> instances)
    {
        string? g = instances[0].GroupPath;
        for (int i = 1; i < instances.Count; i++)
        {
            if (!string.Equals(instances[i].GroupPath, g, StringComparison.Ordinal))
            {
                return null;
            }
        }

        return g;
    }

    private static List<PackedGlbPrimitive> PackPrimitives(PolyMesh mesh, bool yup, double scale, Vec3 pivotOffset)
    {
        // Group face indices deterministically by material slot
        var facesByMat = new SortedDictionary<int, List<int>>();
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            int matId = mesh.Faces[fi].MaterialId;
            if (!facesByMat.TryGetValue(matId, out List<int>? list))
            {
                list = [];
                facesByMat[matId] = list;
            }

            list.Add(fi);
        }

        // Sculta stores one explicit normal per face; exporters use flat shading.
        var faceNormals = new Vec3[mesh.Faces.Length];
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            faceNormals[fi] = mesh.ComputeFaceNormal(fi);
        }

        double posQuant = 1e6 / Math.Clamp(scale, 1e-12, 1.0);
        bool hasUvs = MeshIoQueries.HasUvs(mesh);
        bool hasColors = false;
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            if (mesh.Faces[fi].HasColors)
            {
                hasColors = true;
                break;
            }
        }

        Sculta.Primitives.Rendering.TangentMode? tangentMode = mesh.RenderMeta.Tangents;
        bool hasTangents = tangentMode is not null;
        var result = new List<PackedGlbPrimitive>(facesByMat.Count);

        foreach (KeyValuePair<int, List<int>> kv in facesByMat)
        {
            int matId = kv.Key;
            List<int> faceIndices = kv.Value;

            var positions = new List<float>(faceIndices.Count * 9);
            var normals = new List<float>(faceIndices.Count * 9);
            var uvs = hasUvs ? new List<float>(faceIndices.Count * 6) : null;
            var colors = hasColors ? new List<float>(faceIndices.Count * 12) : null;
            var tangents = hasTangents ? new List<float>(faceIndices.Count * 12) : null;
            var indices = new List<uint>(faceIndices.Count * 3);
            var weldMap = new Dictionary<WeldVertexKey, uint>();

            float minX = float.PositiveInfinity, minY = float.PositiveInfinity, minZ = float.PositiveInfinity;
            float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity, maxZ = float.NegativeInfinity;

            for (int idx = 0; idx < faceIndices.Count; idx++)
            {
                int fi = faceIndices[idx];
                Face face = mesh.Faces[fi];
                Vec3 flatN = faceNormals[fi];

                // Build face-local lookup for UVs/colors when present
                var tris = mesh.TriangulateFace(fi);
                for (int ti = 0; ti < tris.Length; ti++)
                {
                    (int a, int b, int c) = tris[ti];
                    Span<int> cornerVerts = [a, b, c];
                    for (int corner = 0; corner < 3; corner++)
                    {
                        int vi = cornerVerts[corner];
                        Vec3 rawP = mesh.Vertices[vi] - pivotOffset;
                        Vec3 scaledP = new(rawP.X * scale, rawP.Y * scale, rawP.Z * scale);

                        Vec3 rawN = flatN;
                        if (rawN.LengthSquared <= 1e-18)
                        {
                            rawN = new Vec3(0.0, 0.0, 1.0);
                        }
                        else
                        {
                            rawN = rawN.Normalized();
                        }

                        float px, py, pz, nx, ny, nz;
                        if (yup)
                        {
                            px = (float)scaledP.X;
                            py = (float)scaledP.Z;
                            pz = (float)(-scaledP.Y);
                            nx = (float)rawN.X;
                            ny = (float)rawN.Z;
                            nz = (float)(-rawN.Y);
                        }
                        else
                        {
                            px = (float)scaledP.X;
                            py = (float)scaledP.Y;
                            pz = (float)scaledP.Z;
                            nx = (float)rawN.X;
                            ny = (float)rawN.Y;
                            nz = (float)rawN.Z;
                        }

                        // Strictly re-normalize float32 normals for glTF-Validator compliance
                        float nLen = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                        if (nLen > 1e-6f)
                        {
                            float inv = 1.0f / nLen;
                            nx *= inv;
                            ny *= inv;
                            nz *= inv;
                        }
                        else
                        {
                            nx = 0.0f;
                            ny = yup ? 1.0f : 0.0f;
                            nz = yup ? 0.0f : 1.0f;
                        }

                        int localSlot = (hasUvs || hasColors) ? face.VertexIndices.IndexOf(vi) : -1;
                        float u = 0.0f;
                        float v = 0.0f;
                        if (hasUvs && face.HasUvs && localSlot >= 0)
                        {
                            u = (float)face.Uvs[localSlot].U;
                            v = (float)face.Uvs[localSlot].V;
                        }

                        float cr = 1.0f, cg = 1.0f, cb = 1.0f, ca = 1.0f;
                        if (hasColors && face.HasColors && localSlot >= 0)
                        {
                            ColorRgba col = face.Colors[localSlot];
                            cr = col.R;
                            cg = col.G;
                            cb = col.B;
                            ca = col.A;
                        }

                        var weldKey = new WeldVertexKey(
                            (long)Math.Round(scaledP.X * posQuant),
                            (long)Math.Round(scaledP.Y * posQuant),
                            (long)Math.Round(scaledP.Z * posQuant),
                            (int)MathF.Round(nx * 1e4f),
                            (int)MathF.Round(ny * 1e4f),
                            (int)MathF.Round(nz * 1e4f),
                            hasUvs ? (int)MathF.Round(u * 1e5f) : 0,
                            hasUvs ? (int)MathF.Round(v * 1e5f) : 0,
                            hasColors ? (int)MathF.Round(cr * 1e3f) : 0,
                            hasColors ? (int)MathF.Round(cg * 1e3f) : 0,
                            hasColors ? (int)MathF.Round(cb * 1e3f) : 0,
                            hasColors ? (int)MathF.Round(ca * 1e3f) : 0);

                        if (!weldMap.TryGetValue(weldKey, out uint vertOutIdx))
                        {
                            vertOutIdx = (uint)(positions.Count / 3);
                            weldMap[weldKey] = vertOutIdx;

                            positions.Add(px);
                            positions.Add(py);
                            positions.Add(pz);

                            normals.Add(nx);
                            normals.Add(ny);
                            normals.Add(nz);

                            uvs?.Add(u);
                            uvs?.Add(v);

                            if (colors is not null)
                            {
                                colors.Add(cr);
                                colors.Add(cg);
                                colors.Add(cb);
                                colors.Add(ca);
                            }

                            if (tangents is not null && tangentMode is not null)
                            {
                                Vec3 tVec;
                                if (tangentMode.Kind == Sculta.Primitives.Rendering.TangentKind.Radial)
                                {
                                    Vec3 rel = mesh.Vertices[vi] - tangentMode.Origin;
                                    tVec = tangentMode.Axis.Cross(rel);
                                }
                                else
                                {
                                    tVec = mesh.Vertices[b] - mesh.Vertices[a];
                                }

                                tVec -= rawN * tVec.Dot(rawN);
                                if (tVec.LengthSquared < 1e-18)
                                {
                                    Vec3 fallback = Math.Abs(rawN.X) < 0.9 ? Vec3.UnitX : Vec3.UnitY;
                                    tVec = fallback.Cross(rawN);
                                }

                                tVec = tVec.Normalized();
                                float tx = (float)tVec.X;
                                float ty = yup ? (float)tVec.Z : (float)tVec.Y;
                                float tz = yup ? (float)(-tVec.Y) : (float)tVec.Z;
                                tangents.Add(tx);
                                tangents.Add(ty);
                                tangents.Add(tz);
                                tangents.Add(1.0f);
                            }

                            if (px < minX) minX = px;
                            if (py < minY) minY = py;
                            if (pz < minZ) minZ = pz;
                            if (px > maxX) maxX = px;
                            if (py > maxY) maxY = py;
                            if (pz > maxZ) maxZ = pz;
                        }

                        indices.Add(vertOutIdx);
                    }
                }
            }

            if (indices.Count > 0)
            {
                result.Add(new PackedGlbPrimitive(
                    MaterialSlot: matId,
                    Positions: positions,
                    Normals: normals,
                    Uvs: uvs,
                    Colors: colors,
                    Tangents: tangents,
                    Indices: indices,
                    Min: (minX, minY, minZ),
                    Max: (maxX, maxY, maxZ)));
            }
        }

        return result;
    }

    private readonly record struct WeldVertexKey(
        long Px, long Py, long Pz,
        int Nx, int Ny, int Nz,
        int U, int V,
        int Cr, int Cg, int Cb, int Ca);

    private sealed record PackedGlbPrimitive(
        int MaterialSlot,
        List<float> Positions,
        List<float> Normals,
        List<float>? Uvs,
        List<float>? Colors,
        List<float>? Tangents,
        List<uint> Indices,
        (float X, float Y, float Z) Min,
        (float X, float Y, float Z) Max);

    private sealed class GlbArchiveBuilder : IDisposable
    {
        private readonly bool _yup;
        private readonly bool _booleanApproximate;
        private readonly MemoryStream _bin = new();
        private readonly List<BufferViewDef> _bufferViews = [];
        private readonly List<AccessorDef> _accessors = [];
        private readonly List<MaterialDescriptor> _materials = [];
        private readonly Dictionary<MaterialKey, int> _materialIndex = [];
        private readonly List<MaterialTexRefs> _materialTextures = [];
        private readonly List<ImageDef> _images = [];
        private readonly List<SamplerDef> _samplers = [];
        private readonly Dictionary<SamplerDef, int> _samplerIndex = [];
        private readonly List<TextureDef> _textures = [];
        private readonly Dictionary<TextureDescriptor, int> _textureIndex = [];
        private readonly List<MeshDef> _meshes = [];
        private readonly List<NodeDef> _nodes = [];
        private readonly SortedSet<string> _usedExtensions = new(StringComparer.Ordinal);

        public GlbArchiveBuilder(bool yup, bool booleanApproximate = false)
        {
            _yup = yup;
            _booleanApproximate = booleanApproximate;
        }

        public void Dispose() => _bin.Dispose();

        public int AddMesh(string name, PolyMesh mesh, List<PackedGlbPrimitive> primitives)
        {
            var gltfPrims = new List<PrimitiveDef>(primitives.Count);

            for (int i = 0; i < primitives.Count; i++)
            {
                PackedGlbPrimitive p = primitives[i];
                int vertCount = p.Positions.Count / 3;

                int posAcc = AppendFloatVec3Accessor(p.Positions, vertCount, ArrayBufferTarget, p.Min, p.Max);
                int normAcc = AppendFloatVec3Accessor(p.Normals, vertCount, ArrayBufferTarget, null, null);
                int? uvAcc = p.Uvs is not null ? AppendFloatVec2Accessor(p.Uvs, vertCount, ArrayBufferTarget) : null;
                int? colorAcc = p.Colors is not null ? AppendFloatVec4Accessor(p.Colors, vertCount, ArrayBufferTarget) : null;
                int? tangentAcc = p.Tangents is not null ? AppendFloatVec4Accessor(p.Tangents, vertCount, ArrayBufferTarget) : null;
                int idxAcc = AppendUintScalarAccessor(p.Indices);

                int? matIdx = null;
                if (mesh.Materials.Length > 0 && p.MaterialSlot >= 0 && p.MaterialSlot < mesh.Materials.Length)
                {
                    matIdx = InternMaterial(mesh.Materials[p.MaterialSlot]);
                }

                gltfPrims.Add(new PrimitiveDef(posAcc, normAcc, uvAcc, colorAcc, tangentAcc, idxAcc, matIdx));
            }

            int meshIdx = _meshes.Count;
            _meshes.Add(new MeshDef(name, gltfPrims, mesh.RenderMeta.DecalAnchors));
            return meshIdx;
        }

        public int AddEmptyGroupNode(string name)
        {
            int idx = _nodes.Count;
            _nodes.Add(new NodeDef(name, MeshIndex: null, Trs: null, Children: [], GpuInstancing: null));
            return idx;
        }

        public void AddChild(int parentIdx, int childIdx) => _nodes[parentIdx].Children.Add(childIdx);

        public int AddMeshNode(string name, int meshIndex, TrsTransform trs)
        {
            int idx = _nodes.Count;
            bool hasTrs = !trs.IsIdentityTranslation || !trs.IsIdentityRotation || !trs.IsIdentityScale;
            _nodes.Add(new NodeDef(name, meshIndex, hasTrs ? trs : null, Children: [], GpuInstancing: null));
            return idx;
        }

        public int AddGpuInstancedNode(
            string name,
            int meshIndex,
            List<DedupInstance> instances,
            bool yup,
            double metersPerUnit)
        {
            _usedExtensions.Add("EXT_mesh_gpu_instancing");

            int count = instances.Count;
            var translations = new List<float>(count * 3);
            var rotations = new List<float>(count * 4);
            var scales = new List<float>(count * 3);

            bool anyRot = false;
            bool anyScale = false;

            float minX = float.PositiveInfinity, minY = float.PositiveInfinity, minZ = float.PositiveInfinity;
            float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity, maxZ = float.NegativeInfinity;

            for (int i = 0; i < count; i++)
            {
                TrsTransform trs = instances[i].Transform.ToGltfSpace(yup, metersPerUnit);
                float tx = (float)trs.Translation.X;
                float ty = (float)trs.Translation.Y;
                float tz = (float)trs.Translation.Z;
                translations.Add(tx);
                translations.Add(ty);
                translations.Add(tz);

                if (tx < minX) minX = tx;
                if (ty < minY) minY = ty;
                if (tz < minZ) minZ = tz;
                if (tx > maxX) maxX = tx;
                if (ty > maxY) maxY = ty;
                if (tz > maxZ) maxZ = tz;

                if (!trs.IsIdentityRotation) anyRot = true;
                rotations.Add((float)trs.Qx);
                rotations.Add((float)trs.Qy);
                rotations.Add((float)trs.Qz);
                rotations.Add((float)trs.Qw);

                if (!trs.IsIdentityScale) anyScale = true;
                scales.Add((float)trs.Scale.X);
                scales.Add((float)trs.Scale.Y);
                scales.Add((float)trs.Scale.Z);
            }

            int transAcc = AppendFloatVec3Accessor(translations, count, target: null, (minX, minY, minZ), (maxX, maxY, maxZ));
            int? rotAcc = anyRot ? AppendFloatVec4Accessor(rotations, count, target: null) : null;
            int? scaleAcc = anyScale ? AppendFloatVec3Accessor(scales, count, target: null, null, null) : null;

            int idx = _nodes.Count;
            _nodes.Add(new NodeDef(
                Name: name,
                MeshIndex: meshIndex,
                Trs: null,
                Children: [],
                GpuInstancing: new GpuInstancingDef(transAcc, rotAcc, scaleAcc)));
            return idx;
        }

        public byte[] FinalizeGlb(IReadOnlyList<int> rootNodeIndices)
        {
            PadStreamTo4(_bin, 0x00);
            byte[] binBytes = _bin.ToArray();

            byte[] jsonBytes;
            using (var jsonStream = new MemoryStream())
            {
                using (var w = new Utf8JsonWriter(jsonStream))
                {
                    WriteGltfJson(w, rootNodeIndices, binBytes.Length);
                }

                PadStreamTo4(jsonStream, 0x20);
                jsonBytes = jsonStream.ToArray();
            }

            uint totalLen = checked(12u + 8u + (uint)jsonBytes.Length + 8u + (uint)binBytes.Length);
            byte[] glb = new byte[totalLen];
            Span<byte> span = glb;

            BinaryPrimitives.WriteUInt32LittleEndian(span[0..4], GlbMagic);
            BinaryPrimitives.WriteUInt32LittleEndian(span[4..8], GlbVersion);
            BinaryPrimitives.WriteUInt32LittleEndian(span[8..12], totalLen);

            BinaryPrimitives.WriteUInt32LittleEndian(span[12..16], (uint)jsonBytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(span[16..20], ChunkJson);
            jsonBytes.CopyTo(span.Slice(20, jsonBytes.Length));

            int binChunkOff = 20 + jsonBytes.Length;
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(binChunkOff, 4), (uint)binBytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(binChunkOff + 4, 4), ChunkBin);
            binBytes.CopyTo(span.Slice(binChunkOff + 8, binBytes.Length));

            return glb;
        }

        private void WriteGltfJson(Utf8JsonWriter w, IReadOnlyList<int> rootNodes, int binByteLength)
        {
            w.WriteStartObject();

            // asset
            w.WriteStartObject("asset");
            w.WriteString("version", "2.0");
            w.WriteString("generator", "sculta-io 0.6.0");
            w.WriteStartObject("extras");
            w.WriteBoolean("sculta_yup", _yup);
            if (_booleanApproximate)
            {
                w.WriteBoolean("boolean_approximate", true);
            }
            w.WriteEndObject();
            w.WriteEndObject();

            if (_usedExtensions.Count > 0)
            {
                w.WriteStartArray("extensionsUsed");
                foreach (string ext in _usedExtensions)
                {
                    w.WriteStringValue(ext);
                }

                w.WriteEndArray();
            }

            // scene / scenes
            w.WriteNumber("scene", 0);
            w.WriteStartArray("scenes");
            w.WriteStartObject();
            w.WriteStartArray("nodes");
            for (int i = 0; i < rootNodes.Count; i++)
            {
                w.WriteNumberValue(rootNodes[i]);
            }

            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();

            // nodes
            w.WriteStartArray("nodes");
            for (int i = 0; i < _nodes.Count; i++)
            {
                NodeDef node = _nodes[i];
                w.WriteStartObject();
                w.WriteString("name", node.Name);

                if (node.MeshIndex is int mi)
                {
                    w.WriteNumber("mesh", mi);
                }

                if (node.Trs is TrsTransform trs)
                {
                    if (!trs.IsIdentityTranslation)
                    {
                        w.WriteStartArray("translation");
                        w.WriteNumberValue(trs.Translation.X);
                        w.WriteNumberValue(trs.Translation.Y);
                        w.WriteNumberValue(trs.Translation.Z);
                        w.WriteEndArray();
                    }

                    if (!trs.IsIdentityRotation)
                    {
                        w.WriteStartArray("rotation");
                        w.WriteNumberValue(trs.Qx);
                        w.WriteNumberValue(trs.Qy);
                        w.WriteNumberValue(trs.Qz);
                        w.WriteNumberValue(trs.Qw);
                        w.WriteEndArray();
                    }

                    if (!trs.IsIdentityScale)
                    {
                        w.WriteStartArray("scale");
                        w.WriteNumberValue(trs.Scale.X);
                        w.WriteNumberValue(trs.Scale.Y);
                        w.WriteNumberValue(trs.Scale.Z);
                        w.WriteEndArray();
                    }
                }

                if (node.Children.Count > 0)
                {
                    w.WriteStartArray("children");
                    for (int c = 0; c < node.Children.Count; c++)
                    {
                        w.WriteNumberValue(node.Children[c]);
                    }

                    w.WriteEndArray();
                }

                if (node.GpuInstancing is GpuInstancingDef gpu)
                {
                    w.WriteStartObject("extensions");
                    w.WriteStartObject("EXT_mesh_gpu_instancing");
                    w.WriteStartObject("attributes");
                    w.WriteNumber("TRANSLATION", gpu.TranslationAccessor);
                    if (gpu.RotationAccessor is int rotAcc)
                    {
                        w.WriteNumber("ROTATION", rotAcc);
                    }

                    if (gpu.ScaleAccessor is int scaleAcc)
                    {
                        w.WriteNumber("SCALE", scaleAcc);
                    }

                    w.WriteEndObject();
                    w.WriteEndObject();
                    w.WriteEndObject();
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();

            // meshes
            w.WriteStartArray("meshes");
            for (int i = 0; i < _meshes.Count; i++)
            {
                MeshDef m = _meshes[i];
                w.WriteStartObject();
                w.WriteString("name", m.Name);
                w.WriteStartArray("primitives");
                for (int p = 0; p < m.Primitives.Count; p++)
                {
                    PrimitiveDef prim = m.Primitives[p];
                    w.WriteStartObject();
                    w.WriteStartObject("attributes");
                    w.WriteNumber("POSITION", prim.PositionAccessor);
                    w.WriteNumber("NORMAL", prim.NormalAccessor);
                    if (prim.UvAccessor is int uvAcc)
                    {
                        w.WriteNumber("TEXCOORD_0", uvAcc);
                    }

                    if (prim.ColorAccessor is int colorAcc)
                    {
                        w.WriteNumber("COLOR_0", colorAcc);
                    }

                    if (prim.TangentAccessor is int tangentAcc)
                    {
                        w.WriteNumber("TANGENT", tangentAcc);
                    }

                    w.WriteEndObject();
                    w.WriteNumber("indices", prim.IndicesAccessor);
                    if (prim.MaterialIndex is int matIdx)
                    {
                        w.WriteNumber("material", matIdx);
                    }

                    w.WriteEndObject();
                }

                w.WriteEndArray();
                if (!m.DecalAnchors.IsDefaultOrEmpty)
                {
                    w.WriteStartObject("extras");
                    w.WriteStartArray("decal_anchors");
                    for (int a = 0; a < m.DecalAnchors.Length; a++)
                    {
                        Sculta.Primitives.Rendering.DecalAnchor da = m.DecalAnchors[a];
                        w.WriteStartObject();
                        w.WriteString("name", da.Name);
                        w.WriteStartArray("origin");
                        w.WriteNumberValue(da.Origin.X);
                        w.WriteNumberValue(da.Origin.Y);
                        w.WriteNumberValue(da.Origin.Z);
                        w.WriteEndArray();
                        w.WriteStartArray("normal");
                        w.WriteNumberValue(da.Normal.X);
                        w.WriteNumberValue(da.Normal.Y);
                        w.WriteNumberValue(da.Normal.Z);
                        w.WriteEndArray();
                        w.WriteStartArray("up");
                        w.WriteNumberValue(da.Up.X);
                        w.WriteNumberValue(da.Up.Y);
                        w.WriteNumberValue(da.Up.Z);
                        w.WriteEndArray();
                        w.WriteStartArray("size");
                        w.WriteNumberValue(da.Size.X);
                        w.WriteNumberValue(da.Size.Y);
                        w.WriteNumberValue(da.Size.Z);
                        w.WriteEndArray();
                        w.WriteEndObject();
                    }

                    w.WriteEndArray();
                    w.WriteEndObject();
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();

            // materials
            if (_materials.Count > 0)
            {
                w.WriteStartArray("materials");
                for (int i = 0; i < _materials.Count; i++)
                {
                    WriteMaterial(w, _materials[i], _materialTextures[i]);
                }

                w.WriteEndArray();
            }

            // textures / images / samplers (emitted only when present so untextured GLBs stay byte-identical)
            if (_textures.Count > 0)
            {
                w.WriteStartArray("textures");
                for (int i = 0; i < _textures.Count; i++)
                {
                    TextureDef tex = _textures[i];
                    w.WriteStartObject();
                    w.WriteNumber("source", tex.ImageIndex);
                    if (tex.SamplerIndex is int si)
                    {
                        w.WriteNumber("sampler", si);
                    }

                    w.WriteEndObject();
                }

                w.WriteEndArray();
            }

            if (_images.Count > 0)
            {
                w.WriteStartArray("images");
                for (int i = 0; i < _images.Count; i++)
                {
                    ImageDef img = _images[i];
                    w.WriteStartObject();
                    if (!string.IsNullOrEmpty(img.Name))
                    {
                        w.WriteString("name", img.Name);
                    }

                    w.WriteString("mimeType", img.MimeType);
                    w.WriteNumber("bufferView", img.BufferView);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            }

            if (_samplers.Count > 0)
            {
                w.WriteStartArray("samplers");
                for (int i = 0; i < _samplers.Count; i++)
                {
                    SamplerDef smp = _samplers[i];
                    w.WriteStartObject();
                    if (smp.MagFilter != 0) w.WriteNumber("magFilter", smp.MagFilter);
                    if (smp.MinFilter != 0) w.WriteNumber("minFilter", smp.MinFilter);
                    if (smp.WrapS != 0) w.WriteNumber("wrapS", smp.WrapS);
                    if (smp.WrapT != 0) w.WriteNumber("wrapT", smp.WrapT);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            }

            // buffers
            w.WriteStartArray("buffers");
            w.WriteStartObject();
            w.WriteNumber("byteLength", binByteLength);
            w.WriteEndObject();
            w.WriteEndArray();

            // bufferViews
            w.WriteStartArray("bufferViews");
            for (int i = 0; i < _bufferViews.Count; i++)
            {
                BufferViewDef bv = _bufferViews[i];
                w.WriteStartObject();
                w.WriteNumber("buffer", 0);
                w.WriteNumber("byteOffset", bv.ByteOffset);
                w.WriteNumber("byteLength", bv.ByteLength);
                if (bv.Target is int tgt)
                {
                    w.WriteNumber("target", tgt);
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();

            // accessors
            w.WriteStartArray("accessors");
            for (int i = 0; i < _accessors.Count; i++)
            {
                AccessorDef acc = _accessors[i];
                w.WriteStartObject();
                w.WriteNumber("bufferView", acc.BufferView);
                w.WriteNumber("componentType", acc.ComponentType);
                w.WriteNumber("count", acc.Count);
                w.WriteString("type", acc.Type);
                if (acc.Min is (float minX, float minY, float minZ) &&
                    acc.Max is (float maxX, float maxY, float maxZ))
                {
                    w.WriteStartArray("min");
                    w.WriteNumberValue(minX);
                    w.WriteNumberValue(minY);
                    w.WriteNumberValue(minZ);
                    w.WriteEndArray();

                    w.WriteStartArray("max");
                    w.WriteNumberValue(maxX);
                    w.WriteNumberValue(maxY);
                    w.WriteNumberValue(maxZ);
                    w.WriteEndArray();
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        private static void WriteMaterial(Utf8JsonWriter w, MaterialDescriptor mat, MaterialTexRefs texRefs)
        {
            (float lr, float lg, float lb, float la) = ColorSpace.SrgbRgbaToLinear(
                mat.Color.R, mat.Color.G, mat.Color.B, mat.Color.A);

            w.WriteStartObject();
            w.WriteString("name", mat.Name);

            w.WriteStartObject("pbrMetallicRoughness");
            w.WriteStartArray("baseColorFactor");
            w.WriteNumberValue(lr);
            w.WriteNumberValue(lg);
            w.WriteNumberValue(lb);
            w.WriteNumberValue(la);
            w.WriteEndArray();
            if (texRefs.BaseColorTextureIndex is int bti)
            {
                w.WriteStartObject("baseColorTexture");
                w.WriteNumber("index", bti);
                w.WriteEndObject();
            }

            w.WriteNumber("metallicFactor", Math.Clamp(mat.Metallic, 0.0f, 1.0f));
            w.WriteNumber("roughnessFactor", Math.Clamp(mat.Roughness, 0.0f, 1.0f));
            w.WriteEndObject();

            if (texRefs.EmissiveTextureIndex is int eti)
            {
                w.WriteStartObject("emissiveTexture");
                w.WriteNumber("index", eti);
                w.WriteEndObject();
            }

            if (mat.IsAlphaBlended)
            {
                w.WriteString("alphaMode", "BLEND");
            }

            if (mat.DoubleSided)
            {
                w.WriteBoolean("doubleSided", true);
            }

            bool emitEmissiveStrength = mat.HasEmissive && MathF.Abs(mat.EmissiveStrength - 1.0f) > 1e-4f;
            float trans = Math.Clamp(mat.Transmission, 0.0f, 1.0f);
            bool emitTransmission = trans > 1e-4f;
            float ior = Math.Clamp(mat.Ior, 1.0f, 3.0f);
            bool emitIor = MathF.Abs(ior - 1.5f) > 1e-4f;

            if (mat.HasEmissive)
            {
                w.WriteStartArray("emissiveFactor");
                w.WriteNumberValue(ColorSpace.SrgbToLinear(mat.Emissive.R));
                w.WriteNumberValue(ColorSpace.SrgbToLinear(mat.Emissive.G));
                w.WriteNumberValue(ColorSpace.SrgbToLinear(mat.Emissive.B));
                w.WriteEndArray();
            }

            if (emitEmissiveStrength || emitTransmission || emitIor)
            {
                w.WriteStartObject("extensions");
                if (emitEmissiveStrength)
                {
                    w.WriteStartObject("KHR_materials_emissive_strength");
                    w.WriteNumber("emissiveStrength", MathF.Max(mat.EmissiveStrength, 0.0f));
                    w.WriteEndObject();
                }

                if (emitTransmission)
                {
                    w.WriteStartObject("KHR_materials_transmission");
                    w.WriteNumber("transmissionFactor", trans);
                    w.WriteEndObject();
                }

                if (emitIor)
                {
                    w.WriteStartObject("KHR_materials_ior");
                    w.WriteNumber("ior", ior);
                    w.WriteEndObject();
                }

                w.WriteEndObject();
            }

            w.WriteEndObject();
        }

        private int InternMaterial(MaterialDescriptor mat)
        {
            var key = MaterialKey.From(mat);
            if (_materialIndex.TryGetValue(key, out int existing))
            {
                return existing;
            }

            if (mat.HasEmissive && MathF.Abs(mat.EmissiveStrength - 1.0f) > 1e-4f)
            {
                _usedExtensions.Add("KHR_materials_emissive_strength");
            }

            if (Math.Clamp(mat.Transmission, 0.0f, 1.0f) > 1e-4f)
            {
                _usedExtensions.Add("KHR_materials_transmission");
            }

            if (MathF.Abs(Math.Clamp(mat.Ior, 1.0f, 3.0f) - 1.5f) > 1e-4f)
            {
                _usedExtensions.Add("KHR_materials_ior");
            }

            int? baseColorTexIdx = mat.BaseColorTexture is not null ? InternTexture(mat.BaseColorTexture) : null;
            int? emissiveTexIdx = mat.EmissiveTexture is not null ? InternTexture(mat.EmissiveTexture) : null;

            int idx = _materials.Count;
            _materials.Add(mat);
            _materialTextures.Add(new MaterialTexRefs(baseColorTexIdx, emissiveTexIdx));
            _materialIndex[key] = idx;
            return idx;
        }

        private int InternTexture(TextureDescriptor tex)
        {
            if (_textureIndex.TryGetValue(tex, out int existing))
            {
                return existing;
            }

            PadStreamTo4(_bin, 0x00);
            int offset = checked((int)_bin.Position);
            _bin.Write(tex.Data.AsSpan());
            int byteLen = tex.Data.Length;
            int bv = _bufferViews.Count;
            _bufferViews.Add(new BufferViewDef(offset, byteLen, Target: null));

            int imgIdx = _images.Count;
            _images.Add(new ImageDef(tex.Name, tex.MimeType, bv));

            int? smpIdx = null;
            if (tex.HasSampler)
            {
                var smp = new SamplerDef(tex.MagFilter, tex.MinFilter, tex.WrapS, tex.WrapT);
                if (!_samplerIndex.TryGetValue(smp, out int s))
                {
                    s = _samplers.Count;
                    _samplers.Add(smp);
                    _samplerIndex[smp] = s;
                }

                smpIdx = s;
            }

            int texIdx = _textures.Count;
            _textures.Add(new TextureDef(imgIdx, smpIdx));
            _textureIndex[tex] = texIdx;
            return texIdx;
        }

        private int AppendFloatVec3Accessor(
            List<float> data,
            int count,
            int? target,
            (float X, float Y, float Z)? min,
            (float X, float Y, float Z)? max)
        {
            int bv = AppendFloatBufferView(data, target);
            int acc = _accessors.Count;
            _accessors.Add(new AccessorDef(bv, ComponentFloat, count, "VEC3", min, max));
            return acc;
        }

        private int AppendFloatVec2Accessor(List<float> data, int count, int? target)
        {
            int bv = AppendFloatBufferView(data, target);
            int acc = _accessors.Count;
            _accessors.Add(new AccessorDef(bv, ComponentFloat, count, "VEC2", null, null));
            return acc;
        }

        private int AppendFloatVec4Accessor(List<float> data, int count, int? target)
        {
            int bv = AppendFloatBufferView(data, target);
            int acc = _accessors.Count;
            _accessors.Add(new AccessorDef(bv, ComponentFloat, count, "VEC4", null, null));
            return acc;
        }

        private int AppendUintScalarAccessor(List<uint> data)
        {
            PadStreamTo4(_bin, 0x00);
            int offset = checked((int)_bin.Position);
            Span<byte> buf = stackalloc byte[4];
            for (int i = 0; i < data.Count; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(buf, data[i]);
                _bin.Write(buf);
            }

            int byteLen = checked((int)_bin.Position - offset);
            int bv = _bufferViews.Count;
            _bufferViews.Add(new BufferViewDef(offset, byteLen, ElementArrayBufferTarget));

            int acc = _accessors.Count;
            _accessors.Add(new AccessorDef(bv, ComponentUnsignedInt, data.Count, "SCALAR", null, null));
            return acc;
        }

        private int AppendFloatBufferView(List<float> data, int? target)
        {
            PadStreamTo4(_bin, 0x00);
            int offset = checked((int)_bin.Position);
            Span<byte> buf = stackalloc byte[4];
            for (int i = 0; i < data.Count; i++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(buf, data[i]);
                _bin.Write(buf);
            }

            int byteLen = checked((int)_bin.Position - offset);
            int bv = _bufferViews.Count;
            _bufferViews.Add(new BufferViewDef(offset, byteLen, target));
            return bv;
        }

        private static void PadStreamTo4(MemoryStream ms, byte padByte)
        {
            while ((ms.Position & 3) != 0)
            {
                ms.WriteByte(padByte);
            }
        }

        private readonly record struct BufferViewDef(int ByteOffset, int ByteLength, int? Target);
        private readonly record struct ImageDef(string Name, string MimeType, int BufferView);
        private readonly record struct SamplerDef(ushort MagFilter, ushort MinFilter, ushort WrapS, ushort WrapT);
        private readonly record struct TextureDef(int ImageIndex, int? SamplerIndex);
        private readonly record struct MaterialTexRefs(int? BaseColorTextureIndex, int? EmissiveTextureIndex);
        private readonly record struct AccessorDef(
            int BufferView,
            int ComponentType,
            int Count,
            string Type,
            (float X, float Y, float Z)? Min,
            (float X, float Y, float Z)? Max);
        private readonly record struct PrimitiveDef(
            int PositionAccessor,
            int NormalAccessor,
            int? UvAccessor,
            int? ColorAccessor,
            int? TangentAccessor,
            int IndicesAccessor,
            int? MaterialIndex);
        private sealed record MeshDef(
            string Name,
            List<PrimitiveDef> Primitives,
            System.Collections.Immutable.ImmutableArray<Sculta.Primitives.Rendering.DecalAnchor> DecalAnchors);
        private readonly record struct GpuInstancingDef(
            int TranslationAccessor,
            int? RotationAccessor,
            int? ScaleAccessor);
        private sealed record NodeDef(
            string Name,
            int? MeshIndex,
            TrsTransform? Trs,
            List<int> Children,
            GpuInstancingDef? GpuInstancing);

        private readonly record struct MaterialKey(
            string Name,
            int R, int G, int B, int A,
            int Metallic, int Roughness,
            int EmR, int EmG, int EmB, int EmStr,
            int Trans, int Ior,
            bool DoubleSided,
            TextureDescriptor? BaseColorTexture,
            TextureDescriptor? EmissiveTexture)
        {
            public static MaterialKey From(MaterialDescriptor m) => new(
                m.Name,
                (int)MathF.Round(m.Color.R * 1e4f),
                (int)MathF.Round(m.Color.G * 1e4f),
                (int)MathF.Round(m.Color.B * 1e4f),
                (int)MathF.Round(m.Color.A * 1e4f),
                (int)MathF.Round(m.Metallic * 1e4f),
                (int)MathF.Round(m.Roughness * 1e4f),
                (int)MathF.Round(m.Emissive.R * 1e4f),
                (int)MathF.Round(m.Emissive.G * 1e4f),
                (int)MathF.Round(m.Emissive.B * 1e4f),
                (int)MathF.Round(m.EmissiveStrength * 1e4f),
                (int)MathF.Round(m.Transmission * 1e4f),
                (int)MathF.Round(m.Ior * 1e4f),
                m.DoubleSided,
                m.BaseColorTexture,
                m.EmissiveTexture);
        }
    }
}

