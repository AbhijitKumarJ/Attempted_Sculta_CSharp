using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Sculta.IO.Internal;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.IO.Importers;

public static class GlbImporter
{
    private const uint GlbMagic = 0x46546C67u;  // "glTF"
    private const uint GlbVersion = 2u;
    private const uint ChunkJson = 0x4E4F534Au; // "JSON"
    private const uint ChunkBin = 0x004E4942u;  // "BIN\0"

    private const int ComponentUnsignedByte = 5121;
    private const int ComponentUnsignedShort = 5123;
    private const int ComponentUnsignedInt = 5125;
    private const int ComponentFloat = 5126;

    public static PolyMesh ImportBytes(ReadOnlySpan<byte> data, MeshImportOptions? options = null)
    {
        MeshImportOptions opts = options ?? MeshImportOptions.Default;
        ImportLimits.ValidateByteLength(data.Length, "GLB");

        if (data.Length < 20)
        {
            throw new InvalidDataException("GLB file is too short to contain a valid header.");
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(data[0..4]);
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data[4..8]);
        uint declaredLen = BinaryPrimitives.ReadUInt32LittleEndian(data[8..12]);

        if (magic != GlbMagic)
        {
            throw new InvalidDataException("Invalid GLB magic header (expected 'glTF').");
        }

        if (version != GlbVersion)
        {
            throw new InvalidDataException($"Unsupported GLB version {version} (expected 2).");
        }

        if (declaredLen < 20 || declaredLen > (uint)data.Length)
        {
            throw new InvalidDataException($"Invalid GLB declared length {declaredLen} for {data.Length}-byte buffer.");
        }

        // Parse JSON and BIN chunks
        ReadOnlySpan<byte> jsonChunk = default;
        ReadOnlySpan<byte> binChunk = default;
        int offset = 12;

        while (offset + 8 <= (int)declaredLen)
        {
            uint chunkLen = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
            uint chunkType = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4));
            offset += 8;

            if (chunkLen > (uint)(declaredLen - offset))
            {
                throw new InvalidDataException("GLB chunk length extends past end of file.");
            }

            ReadOnlySpan<byte> slice = data.Slice(offset, (int)chunkLen);
            if (chunkType == ChunkJson && jsonChunk.IsEmpty)
            {
                jsonChunk = slice;
            }
            else if (chunkType == ChunkBin && binChunk.IsEmpty)
            {
                binChunk = slice;
            }

            offset += (int)chunkLen;
        }

        if (jsonChunk.IsEmpty)
        {
            throw new InvalidDataException("GLB archive is missing required JSON chunk.");
        }

        using JsonDocument doc = JsonDocument.Parse(jsonChunk.ToArray());
        JsonElement root = doc.RootElement;

        // Auto-detect Y-up from asset.extras.sculta_yup unless caller explicitly overrode Yup
        bool yup = opts.Yup ?? DetectYupFlag(root);
        double unitScale = 1.0 / opts.TargetUnit.MetersPerUnit;

        List<BufferViewInfo> bufferViews = ParseBufferViews(root, binChunk.Length);
        List<TextureDescriptor?> textures = ParseTextures(root, bufferViews, binChunk);
        List<MaterialDescriptor> materials = ParseMaterials(root, textures, out List<UvTransform> uvTransforms);
        List<AccessorInfo> accessors = ParseAccessors(root, bufferViews.Count);
        List<GltfMeshInfo> meshes = ParseMeshes(root);
        List<GltfNodeInfo> nodes = ParseNodes(root);

        // Determine root node indices to traverse
        List<int> rootNodes = ResolveRootNodes(root, nodes);

        var allVerts = new List<Vec3>();
        var allFaces = new List<ImportedFace>();
        var visiting = new bool[nodes.Count];

        if (rootNodes.Count > 0)
        {
            for (int i = 0; i < rootNodes.Count; i++)
            {
                TraverseNode(
                    nodeIdx: rootNodes[i],
                    parentMatrix: Mat4.Identity,
                    depth: 0,
                    visiting: visiting,
                    nodes: nodes,
                    meshes: meshes,
                    accessors: accessors,
                    bufferViews: bufferViews,
                    binChunk: binChunk,
                    yup: yup,
                    unitScale: unitScale,
                    uvTransforms: uvTransforms,
                    allVerts: allVerts,
                    allFaces: allFaces);
            }
        }
        else
        {
            // Fallback: glTF without explicit scenes/nodes — import all meshes at identity
            for (int mi = 0; mi < meshes.Count; mi++)
            {
                AppendMeshInstance(
                    meshes[mi],
                    Mat4.Identity,
                    accessors,
                    bufferViews,
                    binChunk,
                    yup,
                    unitScale,
                    uvTransforms,
                    allVerts,
                    allFaces);
            }
        }

        return ImportRepairHelper.FinalizeImportedMesh(allVerts, allFaces, materials, opts, "GLB");
    }

    /// <summary>
    /// Imports a GLB scene as separate named parts with slash-separated ancestor
    /// group paths, preserving world transforms, embedded textures, and
    /// <c>KHR_texture_transform</c> UV transforms.
    /// Port of <c>sculta-core/src/import.rs::read_glb_parts_with_groups</c>.
    /// </summary>
    public static IReadOnlyList<(string Name, string GroupPath, PolyMesh Mesh)> ImportSceneParts(
        ReadOnlySpan<byte> data,
        MeshImportOptions? options = null)
    {
        MeshImportOptions opts = options ?? MeshImportOptions.Default;
        ImportLimits.ValidateByteLength(data.Length, "GLB");
        if (data.Length < 20)
        {
            throw new InvalidDataException("GLB file is too short to contain a valid header.");
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(data[0..4]);
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data[4..8]);
        uint declaredLen = BinaryPrimitives.ReadUInt32LittleEndian(data[8..12]);
        if (magic != GlbMagic || version != GlbVersion || declaredLen < 20 || declaredLen > (uint)data.Length)
        {
            throw new InvalidDataException("Invalid GLB header.");
        }

        ReadOnlySpan<byte> jsonChunk = default;
        ReadOnlySpan<byte> binChunk = default;
        int offset = 12;
        while (offset + 8 <= (int)declaredLen)
        {
            uint chunkLen = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
            uint chunkType = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4));
            offset += 8;
            if (chunkLen > (uint)(declaredLen - offset))
            {
                throw new InvalidDataException("GLB chunk length extends past end of file.");
            }

            ReadOnlySpan<byte> slice = data.Slice(offset, (int)chunkLen);
            if (chunkType == ChunkJson && jsonChunk.IsEmpty) jsonChunk = slice;
            else if (chunkType == ChunkBin && binChunk.IsEmpty) binChunk = slice;
            offset += (int)chunkLen;
        }

        if (jsonChunk.IsEmpty)
        {
            throw new InvalidDataException("GLB archive is missing required JSON chunk.");
        }

        using JsonDocument doc = JsonDocument.Parse(jsonChunk.ToArray());
        JsonElement root = doc.RootElement;
        bool yup = opts.Yup ?? DetectYupFlag(root);
        double unitScale = 1.0 / opts.TargetUnit.MetersPerUnit;

        List<BufferViewInfo> bufferViews = ParseBufferViews(root, binChunk.Length);
        List<TextureDescriptor?> textures = ParseTextures(root, bufferViews, binChunk);
        List<MaterialDescriptor> materials = ParseMaterials(root, textures, out List<UvTransform> uvTransforms);
        List<AccessorInfo> accessors = ParseAccessors(root, bufferViews.Count);
        List<GltfMeshInfo> meshes = ParseMeshes(root);
        List<GltfNodeInfo> nodes = ParseNodes(root);
        List<int> rootNodes = ResolveRootNodes(root, nodes);

        var parts = new List<(string Name, string GroupPath, PolyMesh Mesh)>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        var visiting = new bool[nodes.Count];

        void Collect(int nodeIdx, in Mat4 parentMatrix, string groupPath, int depth, ReadOnlySpan<byte> bin)
        {
            if (nodeIdx < 0 || nodeIdx >= nodes.Count || visiting[nodeIdx] || depth > ImportLimits.MaxGltfNodeDepth)
            {
                throw new InvalidDataException($"Invalid or cyclic GLB node hierarchy at node {nodeIdx}.");
            }

            visiting[nodeIdx] = true;
            try
            {
                GltfNodeInfo node = nodes[nodeIdx];
                Mat4 world = Mat4.Multiply(parentMatrix, node.LocalMatrix);
                if (node.MeshIndex is int meshIdx)
                {
                    if (meshIdx < 0 || meshIdx >= meshes.Count)
                    {
                        throw new InvalidDataException($"GLB node {nodeIdx} references out-of-range mesh {meshIdx}.");
                    }

                    var verts = new List<Vec3>();
                    var faces = new List<ImportedFace>();
                    if (node.GpuInstancing is GpuInstancingRef gpu)
                    {
                        AppendGpuInstancedMesh(meshes[meshIdx], world, gpu, accessors, bufferViews, bin, yup, unitScale, uvTransforms, verts, faces);
                    }
                    else
                    {
                        AppendMeshInstance(meshes[meshIdx], world, accessors, bufferViews, bin, yup, unitScale, uvTransforms, verts, faces);
                    }

                    if (faces.Count > 0)
                    {
                        PolyMesh partMesh = ImportRepairHelper.FinalizeImportedMesh(verts, faces, materials, opts, "GLB");
                        string baseName = !string.IsNullOrWhiteSpace(node.Name) ? node.Name : $"part_{parts.Count + 1}";
                        string unique = baseName;
                        int suffix = 2;
                        while (!usedNames.Add(unique))
                        {
                            unique = $"{baseName}_{suffix++}";
                        }

                        parts.Add((unique, groupPath, partMesh));
                    }
                }

                string nextGroup = node.Children.Count > 0 && !string.IsNullOrWhiteSpace(node.Name)
                    ? (groupPath.Length == 0 ? node.Name : $"{groupPath}/{node.Name}")
                    : groupPath;
                for (int c = 0; c < node.Children.Count; c++)
                {
                    Collect(node.Children[c], world, nextGroup, depth + 1, bin);
                }
            }
            finally
            {
                visiting[nodeIdx] = false;
            }
        }

        if (rootNodes.Count > 0)
        {
            for (int i = 0; i < rootNodes.Count; i++)
            {
                Collect(rootNodes[i], Mat4.Identity, string.Empty, 0, binChunk);
            }
        }
        else
        {
            for (int mi = 0; mi < meshes.Count; mi++)
            {
                var verts = new List<Vec3>();
                var faces = new List<ImportedFace>();
                AppendMeshInstance(meshes[mi], Mat4.Identity, accessors, bufferViews, binChunk, yup, unitScale, uvTransforms, verts, faces);
                if (faces.Count > 0)
                {
                    PolyMesh partMesh = ImportRepairHelper.FinalizeImportedMesh(verts, faces, materials, opts, "GLB");
                    parts.Add(($"part_{mi + 1}", string.Empty, partMesh));
                }
            }
        }

        return parts;
    }

    private static bool DetectYupFlag(JsonElement root)
    {
        if (root.TryGetProperty("asset", out JsonElement asset) &&
            asset.TryGetProperty("extras", out JsonElement extras) &&
            extras.TryGetProperty("sculta_yup", out JsonElement flag) &&
            flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return flag.GetBoolean();
        }

        return true; // Standard glTF 2.0 is Y-up
    }

    private static void TraverseNode(
        int nodeIdx,
        in Mat4 parentMatrix,
        int depth,
        bool[] visiting,
        List<GltfNodeInfo> nodes,
        List<GltfMeshInfo> meshes,
        List<AccessorInfo> accessors,
        List<BufferViewInfo> bufferViews,
        ReadOnlySpan<byte> binChunk,
        bool yup,
        double unitScale,
        List<UvTransform> uvTransforms,
        List<Vec3> allVerts,
        List<ImportedFace> allFaces)
    {
        if (nodeIdx < 0 || nodeIdx >= nodes.Count)
        {
            throw new InvalidDataException($"GLB node index {nodeIdx} is out of range (count={nodes.Count}).");
        }

        if (visiting[nodeIdx])
        {
            throw new InvalidDataException($"Cyclic node hierarchy detected in GLB scene graph at node {nodeIdx}.");
        }

        if (depth > ImportLimits.MaxGltfNodeDepth)
        {
            throw new InvalidDataException($"GLB node hierarchy exceeds maximum depth of {ImportLimits.MaxGltfNodeDepth}.");
        }

        visiting[nodeIdx] = true;
        try
        {
            GltfNodeInfo node = nodes[nodeIdx];
            Mat4 world = Mat4.Multiply(parentMatrix, node.LocalMatrix);

            if (node.MeshIndex is int meshIdx)
            {
                if (meshIdx < 0 || meshIdx >= meshes.Count)
                {
                    throw new InvalidDataException($"GLB node {nodeIdx} references out-of-range mesh {meshIdx}.");
                }

                if (node.GpuInstancing is GpuInstancingRef gpu)
                {
                    AppendGpuInstancedMesh(
                        meshes[meshIdx],
                        world,
                        gpu,
                        accessors,
                        bufferViews,
                        binChunk,
                        yup,
                        unitScale,
                        uvTransforms,
                        allVerts,
                        allFaces);
                }
                else
                {
                    AppendMeshInstance(
                        meshes[meshIdx],
                        world,
                        accessors,
                        bufferViews,
                        binChunk,
                        yup,
                        unitScale,
                        uvTransforms,
                        allVerts,
                        allFaces);
                }
            }

            for (int c = 0; c < node.Children.Count; c++)
            {
                TraverseNode(
                    node.Children[c],
                    world,
                    depth + 1,
                    visiting,
                    nodes,
                    meshes,
                    accessors,
                    bufferViews,
                    binChunk,
                    yup,
                    unitScale,
                    uvTransforms,
                    allVerts,
                    allFaces);
            }
        }
        finally
        {
            visiting[nodeIdx] = false;
        }
    }

    private static void AppendGpuInstancedMesh(
        GltfMeshInfo mesh,
        in Mat4 nodeWorld,
        GpuInstancingRef gpu,
        List<AccessorInfo> accessors,
        List<BufferViewInfo> bufferViews,
        ReadOnlySpan<byte> binChunk,
        bool yup,
        double unitScale,
        List<UvTransform> uvTransforms,
        List<Vec3> allVerts,
        List<ImportedFace> allFaces)
    {
        Vec3[]? translations = gpu.TranslationAccessor is int ta
            ? ReadVec3FloatAccessor(ta, accessors, bufferViews, binChunk)
            : null;
        (double X, double Y, double Z, double W)[]? rotations = gpu.RotationAccessor is int ra
            ? ReadVec4FloatAccessor(ra, accessors, bufferViews, binChunk)
            : null;
        Vec3[]? scales = gpu.ScaleAccessor is int sa
            ? ReadVec3FloatAccessor(sa, accessors, bufferViews, binChunk)
            : null;

        int instanceCount = translations?.Length
            ?? rotations?.Length
            ?? scales?.Length
            ?? 0;

        if (instanceCount <= 0)
        {
            return;
        }

        if (translations is not null && translations.Length != instanceCount ||
            rotations is not null && rotations.Length != instanceCount ||
            scales is not null && scales.Length != instanceCount)
        {
            throw new InvalidDataException("EXT_mesh_gpu_instancing attribute accessor counts do not match.");
        }

        for (int i = 0; i < instanceCount; i++)
        {
            Vec3 t = translations is not null ? translations[i] : Vec3.Zero;
            (double qx, double qy, double qz, double qw) = rotations is not null ? rotations[i] : (0.0, 0.0, 0.0, 1.0);
            Vec3 s = scales is not null ? scales[i] : new Vec3(1.0, 1.0, 1.0);

            Mat4 instMat = Mat4.FromTrs(t, qx, qy, qz, qw, s);
            Mat4 combined = Mat4.Multiply(nodeWorld, instMat);
            AppendMeshInstance(mesh, combined, accessors, bufferViews, binChunk, yup, unitScale, uvTransforms, allVerts, allFaces);
        }
    }

    private static void AppendMeshInstance(
        GltfMeshInfo mesh,
        in Mat4 worldMatrix,
        List<AccessorInfo> accessors,
        List<BufferViewInfo> bufferViews,
        ReadOnlySpan<byte> binChunk,
        bool yup,
        double unitScale,
        List<UvTransform> uvTransforms,
        List<Vec3> allVerts,
        List<ImportedFace> allFaces)
    {
        bool flipWinding = worldMatrix.Determinant3x3() < 0.0;

        for (int p = 0; p < mesh.Primitives.Count; p++)
        {
            GltfPrimitiveInfo prim = mesh.Primitives[p];
            if (prim.Mode != 4) // 4 = TRIANGLES
            {
                continue;
            }

            Vec3[] positions = ReadVec3FloatAccessor(prim.PositionAccessor, accessors, bufferViews, binChunk);
            (double U, double V)[]? uvs = prim.UvAccessor is int uvAcc
                ? ReadVec2FloatAccessor(uvAcc, accessors, bufferViews, binChunk)
                : null;

            int[] indices = prim.IndicesAccessor is int idxAcc
                ? ReadIndexAccessor(idxAcc, accessors, bufferViews, binChunk)
                : CreateSequentialIndices(positions.Length);

            int triCount = indices.Length / 3;
            ImportLimits.ValidateFaceCount(allFaces.Count + triCount, "GLB");

            int baseVertOffset = allVerts.Count;
            for (int vi = 0; vi < positions.Length; vi++)
            {
                Vec3 wp = worldMatrix.TransformPoint(positions[vi]);
                if (yup)
                {
                    wp = ImportRepairHelper.ConvertFromYup(wp);
                }

                wp = new Vec3(wp.X * unitScale, wp.Y * unitScale, wp.Z * unitScale);
                allVerts.Add(wp);
            }

            int matId = prim.MaterialIndex ?? 0;
            if (uvs is not null && matId >= 0 && matId < uvTransforms.Count)
            {
                UvTransform xf = uvTransforms[matId];
                if (!xf.IsIdentity)
                {
                    for (int ui = 0; ui < uvs.Length; ui++)
                    {
                        uvs[ui] = xf.Apply(uvs[ui].U, uvs[ui].V);
                    }
                }
            }

            for (int ti = 0; ti < triCount; ti++)
            {
                int i0 = indices[ti * 3];
                int i1 = indices[ti * 3 + 1];
                int i2 = indices[ti * 3 + 2];

                if ((uint)i0 >= (uint)positions.Length ||
                    (uint)i1 >= (uint)positions.Length ||
                    (uint)i2 >= (uint)positions.Length)
                {
                    throw new InvalidDataException("GLB primitive triangle index out of vertex bounds.");
                }

                int[] triVerts = flipWinding
                    ? [baseVertOffset + i0, baseVertOffset + i2, baseVertOffset + i1]
                    : [baseVertOffset + i0, baseVertOffset + i1, baseVertOffset + i2];

                (double U, double V)[]? triUvs = null;
                if (uvs is not null && i0 < uvs.Length && i1 < uvs.Length && i2 < uvs.Length)
                {
                    triUvs = flipWinding
                        ? [uvs[i0], uvs[i2], uvs[i1]]
                        : [uvs[i0], uvs[i1], uvs[i2]];
                }

                allFaces.Add(new ImportedFace(triVerts, matId, SmoothGroup: 0, triUvs));
            }
        }
    }

    private static Vec3[] ReadVec3FloatAccessor(
        int accIdx,
        List<AccessorInfo> accessors,
        List<BufferViewInfo> bufferViews,
        ReadOnlySpan<byte> bin)
    {
        AccessorInfo acc = GetAccessor(accIdx, accessors);
        if (acc.ComponentType != ComponentFloat || !string.Equals(acc.Type, "VEC3", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Expected FLOAT VEC3 accessor at index {accIdx}.");
        }

        BufferViewInfo bv = bufferViews[acc.BufferView];
        int stride = bv.ByteStride ?? 12;
        if (stride < 12)
        {
            throw new InvalidDataException($"Invalid VEC3 byteStride {stride}.");
        }

        int baseOff = checked(bv.ByteOffset + acc.ByteOffset);
        ValidateSpanBounds(baseOff, acc.Count, stride, 12, bin.Length);

        var result = new Vec3[acc.Count];
        for (int i = 0; i < acc.Count; i++)
        {
            int off = baseOff + i * stride;
            float x = BinaryPrimitives.ReadSingleLittleEndian(bin.Slice(off, 4));
            float y = BinaryPrimitives.ReadSingleLittleEndian(bin.Slice(off + 4, 4));
            float z = BinaryPrimitives.ReadSingleLittleEndian(bin.Slice(off + 8, 4));
            result[i] = new Vec3(x, y, z);
        }

        return result;
    }

    private static (double U, double V)[] ReadVec2FloatAccessor(
        int accIdx,
        List<AccessorInfo> accessors,
        List<BufferViewInfo> bufferViews,
        ReadOnlySpan<byte> bin)
    {
        AccessorInfo acc = GetAccessor(accIdx, accessors);
        if (acc.ComponentType != ComponentFloat || !string.Equals(acc.Type, "VEC2", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Expected FLOAT VEC2 accessor at index {accIdx}.");
        }

        BufferViewInfo bv = bufferViews[acc.BufferView];
        int stride = bv.ByteStride ?? 8;
        if (stride < 8)
        {
            throw new InvalidDataException($"Invalid VEC2 byteStride {stride}.");
        }

        int baseOff = checked(bv.ByteOffset + acc.ByteOffset);
        ValidateSpanBounds(baseOff, acc.Count, stride, 8, bin.Length);

        var result = new (double U, double V)[acc.Count];
        for (int i = 0; i < acc.Count; i++)
        {
            int off = baseOff + i * stride;
            float u = BinaryPrimitives.ReadSingleLittleEndian(bin.Slice(off, 4));
            float v = BinaryPrimitives.ReadSingleLittleEndian(bin.Slice(off + 4, 4));
            result[i] = (u, v);
        }

        return result;
    }

    private static (double X, double Y, double Z, double W)[] ReadVec4FloatAccessor(
        int accIdx,
        List<AccessorInfo> accessors,
        List<BufferViewInfo> bufferViews,
        ReadOnlySpan<byte> bin)
    {
        AccessorInfo acc = GetAccessor(accIdx, accessors);
        if (acc.ComponentType != ComponentFloat || !string.Equals(acc.Type, "VEC4", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Expected FLOAT VEC4 accessor at index {accIdx}.");
        }

        BufferViewInfo bv = bufferViews[acc.BufferView];
        int stride = bv.ByteStride ?? 16;
        if (stride < 16)
        {
            throw new InvalidDataException($"Invalid VEC4 byteStride {stride}.");
        }

        int baseOff = checked(bv.ByteOffset + acc.ByteOffset);
        ValidateSpanBounds(baseOff, acc.Count, stride, 16, bin.Length);

        var result = new (double X, double Y, double Z, double W)[acc.Count];
        for (int i = 0; i < acc.Count; i++)
        {
            int off = baseOff + i * stride;
            float x = BinaryPrimitives.ReadSingleLittleEndian(bin.Slice(off, 4));
            float y = BinaryPrimitives.ReadSingleLittleEndian(bin.Slice(off + 4, 4));
            float z = BinaryPrimitives.ReadSingleLittleEndian(bin.Slice(off + 8, 4));
            float w = BinaryPrimitives.ReadSingleLittleEndian(bin.Slice(off + 12, 4));
            result[i] = (x, y, z, w);
        }

        return result;
    }

    private static int[] ReadIndexAccessor(
        int accIdx,
        List<AccessorInfo> accessors,
        List<BufferViewInfo> bufferViews,
        ReadOnlySpan<byte> bin)
    {
        AccessorInfo acc = GetAccessor(accIdx, accessors);
        if (!string.Equals(acc.Type, "SCALAR", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Expected SCALAR index accessor at index {accIdx}.");
        }

        ImportLimits.ValidateFaceCount(acc.Count / 3, "GLB");

        int elemSize = acc.ComponentType switch
        {
            ComponentUnsignedByte => 1,
            ComponentUnsignedShort => 2,
            ComponentUnsignedInt => 4,
            _ => throw new InvalidDataException($"Unsupported GLB index componentType {acc.ComponentType}."),
        };

        BufferViewInfo bv = bufferViews[acc.BufferView];
        int stride = bv.ByteStride ?? elemSize;
        if (stride < elemSize)
        {
            throw new InvalidDataException($"Invalid index byteStride {stride}.");
        }

        int baseOff = checked(bv.ByteOffset + acc.ByteOffset);
        ValidateSpanBounds(baseOff, acc.Count, stride, elemSize, bin.Length);

        var result = new int[acc.Count];
        for (int i = 0; i < acc.Count; i++)
        {
            int off = baseOff + i * stride;
            result[i] = acc.ComponentType switch
            {
                ComponentUnsignedByte => bin[off],
                ComponentUnsignedShort => BinaryPrimitives.ReadUInt16LittleEndian(bin.Slice(off, 2)),
                ComponentUnsignedInt => checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bin.Slice(off, 4))),
                _ => 0,
            };
        }

        return result;
    }

    private static int[] CreateSequentialIndices(int count)
    {
        var indices = new int[count];
        for (int i = 0; i < count; i++)
        {
            indices[i] = i;
        }

        return indices;
    }

    private static AccessorInfo GetAccessor(int idx, List<AccessorInfo> accessors)
    {
        if (idx < 0 || idx >= accessors.Count)
        {
            throw new InvalidDataException($"GLB accessor index {idx} out of range.");
        }

        return accessors[idx];
    }

    private static void ValidateSpanBounds(int baseOffset, int count, int stride, int elemSize, int binLen)
    {
        if (count == 0)
        {
            return;
        }

        long lastEnd = (long)baseOffset + (long)(count - 1) * stride + elemSize;
        if (baseOffset < 0 || lastEnd > binLen)
        {
            throw new InvalidDataException("GLB accessor extends past end of binary buffer.");
        }
    }

    private static List<BufferViewInfo> ParseBufferViews(JsonElement root, int binLen)
    {
        var list = new List<BufferViewInfo>();
        if (!root.TryGetProperty("bufferViews", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (JsonElement el in arr.EnumerateArray())
        {
            int byteOffset = el.TryGetProperty("byteOffset", out JsonElement bo) ? bo.GetInt32() : 0;
            int byteLength = el.GetProperty("byteLength").GetInt32();
            int? byteStride = el.TryGetProperty("byteStride", out JsonElement bs) ? bs.GetInt32() : null;

            if (byteOffset < 0 || byteLength < 0 || (long)byteOffset + byteLength > binLen)
            {
                throw new InvalidDataException("GLB bufferView bounds exceed BIN chunk size.");
            }

            list.Add(new BufferViewInfo(byteOffset, byteLength, byteStride));
        }

        return list;
    }

    private static List<AccessorInfo> ParseAccessors(JsonElement root, int bufferViewCount)
    {
        var list = new List<AccessorInfo>();
        if (!root.TryGetProperty("accessors", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (JsonElement el in arr.EnumerateArray())
        {
            int bv = el.GetProperty("bufferView").GetInt32();
            if (bv < 0 || bv >= bufferViewCount)
            {
                throw new InvalidDataException($"GLB accessor references invalid bufferView {bv}.");
            }

            int byteOffset = el.TryGetProperty("byteOffset", out JsonElement bo) ? bo.GetInt32() : 0;
            int componentType = el.GetProperty("componentType").GetInt32();
            int count = el.GetProperty("count").GetInt32();
            string type = el.GetProperty("type").GetString() ?? string.Empty;

            if (count < 0 || byteOffset < 0)
            {
                throw new InvalidDataException("GLB accessor has negative count or byteOffset.");
            }

            list.Add(new AccessorInfo(bv, byteOffset, componentType, count, type));
        }

        return list;
    }

    private static List<GltfMeshInfo> ParseMeshes(JsonElement root)
    {
        var list = new List<GltfMeshInfo>();
        if (!root.TryGetProperty("meshes", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (JsonElement el in arr.EnumerateArray())
        {
            var prims = new List<GltfPrimitiveInfo>();
            if (el.TryGetProperty("primitives", out JsonElement primArr) && primArr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement pel in primArr.EnumerateArray())
                {
                    if (!pel.TryGetProperty("attributes", out JsonElement attrs) ||
                        !attrs.TryGetProperty("POSITION", out JsonElement posEl))
                    {
                        continue;
                    }

                    int posAcc = posEl.GetInt32();
                    int? uvAcc = attrs.TryGetProperty("TEXCOORD_0", out JsonElement uvEl) ? uvEl.GetInt32() : null;
                    int? idxAcc = pel.TryGetProperty("indices", out JsonElement idxEl) ? idxEl.GetInt32() : null;
                    int? matIdx = pel.TryGetProperty("material", out JsonElement matEl) ? matEl.GetInt32() : null;
                    int mode = pel.TryGetProperty("mode", out JsonElement modeEl) ? modeEl.GetInt32() : 4;

                    prims.Add(new GltfPrimitiveInfo(posAcc, uvAcc, idxAcc, matIdx, mode));
                }
            }

            list.Add(new GltfMeshInfo(prims));
        }

        return list;
    }

    private static List<GltfNodeInfo> ParseNodes(JsonElement root)
    {
        var list = new List<GltfNodeInfo>();
        if (!root.TryGetProperty("nodes", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (JsonElement el in arr.EnumerateArray())
        {
            int? meshIdx = el.TryGetProperty("mesh", out JsonElement mEl) ? mEl.GetInt32() : null;

            var children = new List<int>();
            if (el.TryGetProperty("children", out JsonElement cArr) && cArr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement cel in cArr.EnumerateArray())
                {
                    children.Add(cel.GetInt32());
                }
            }

            Mat4 local;
            if (el.TryGetProperty("matrix", out JsonElement matArr) && matArr.ValueKind == JsonValueKind.Array)
            {
                double[] m = ReadDoubleArray(matArr, 16);
                local = Mat4.FromColumnMajor(m);
            }
            else
            {
                Vec3 t = Vec3.Zero;
                if (el.TryGetProperty("translation", out JsonElement tArr) && tArr.ValueKind == JsonValueKind.Array)
                {
                    double[] tv = ReadDoubleArray(tArr, 3);
                    t = new Vec3(tv[0], tv[1], tv[2]);
                }

                double qx = 0.0, qy = 0.0, qz = 0.0, qw = 1.0;
                if (el.TryGetProperty("rotation", out JsonElement rArr) && rArr.ValueKind == JsonValueKind.Array)
                {
                    double[] rv = ReadDoubleArray(rArr, 4);
                    qx = rv[0]; qy = rv[1]; qz = rv[2]; qw = rv[3];
                }

                Vec3 s = new(1.0, 1.0, 1.0);
                if (el.TryGetProperty("scale", out JsonElement sArr) && sArr.ValueKind == JsonValueKind.Array)
                {
                    double[] sv = ReadDoubleArray(sArr, 3);
                    s = new Vec3(sv[0], sv[1], sv[2]);
                }

                local = Mat4.FromTrs(t, qx, qy, qz, qw, s);
            }

            GpuInstancingRef? gpu = null;
            if (el.TryGetProperty("extensions", out JsonElement exts) &&
                exts.TryGetProperty("EXT_mesh_gpu_instancing", out JsonElement gpuExt) &&
                gpuExt.TryGetProperty("attributes", out JsonElement gpuAttrs))
            {
                int? ta = gpuAttrs.TryGetProperty("TRANSLATION", out JsonElement tEl) ? tEl.GetInt32() : null;
                int? ra = gpuAttrs.TryGetProperty("ROTATION", out JsonElement rEl) ? rEl.GetInt32() : null;
                int? sa = gpuAttrs.TryGetProperty("SCALE", out JsonElement sEl) ? sEl.GetInt32() : null;
                gpu = new GpuInstancingRef(ta, ra, sa);
            }

            string name = el.TryGetProperty("name", out JsonElement nameEl) && nameEl.ValueKind == JsonValueKind.String
                ? nameEl.GetString() ?? string.Empty
                : string.Empty;
            list.Add(new GltfNodeInfo(name, meshIdx, local, children, gpu));
        }

        return list;
    }

    private static List<int> ResolveRootNodes(JsonElement root, List<GltfNodeInfo> nodes)
    {
        var roots = new List<int>();
        if (root.TryGetProperty("scenes", out JsonElement scenes) &&
            scenes.ValueKind == JsonValueKind.Array &&
            scenes.GetArrayLength() > 0)
        {
            int sceneIdx = root.TryGetProperty("scene", out JsonElement sIdxEl) ? sIdxEl.GetInt32() : 0;
            if (sceneIdx >= 0 && sceneIdx < scenes.GetArrayLength())
            {
                JsonElement sc = scenes[sceneIdx];
                if (sc.TryGetProperty("nodes", out JsonElement nArr) && nArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement nEl in nArr.EnumerateArray())
                    {
                        roots.Add(nEl.GetInt32());
                    }
                }
            }
        }
        else if (nodes.Count > 0)
        {
            var isChild = new bool[nodes.Count];
            for (int i = 0; i < nodes.Count; i++)
            {
                foreach (int c in nodes[i].Children)
                {
                    if (c >= 0 && c < nodes.Count)
                    {
                        isChild[c] = true;
                    }
                }
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                if (!isChild[i])
                {
                    roots.Add(i);
                }
            }

            // If every node is a child of some other node, there is a pure cycle: seed node 0 so TraverseNode rejects it
            if (roots.Count == 0)
            {
                roots.Add(0);
            }
        }

        return roots;
    }

    private static List<TextureDescriptor?> ParseTextures(
        JsonElement root,
        List<BufferViewInfo> bufferViews,
        ReadOnlySpan<byte> binChunk)
    {
        var result = new List<TextureDescriptor?>();
        if (!root.TryGetProperty("textures", out JsonElement texArr) || texArr.ValueKind != JsonValueKind.Array ||
            !root.TryGetProperty("images", out JsonElement imgArr) || imgArr.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        JsonElement samplersArr = root.TryGetProperty("samplers", out JsonElement sEl) && sEl.ValueKind == JsonValueKind.Array
            ? sEl
            : default;

        foreach (JsonElement tEl in texArr.EnumerateArray())
        {
            if (!tEl.TryGetProperty("source", out JsonElement srcEl) || srcEl.ValueKind != JsonValueKind.Number)
            {
                result.Add(null);
                continue;
            }

            int srcIdx = srcEl.GetInt32();
            if (srcIdx < 0 || srcIdx >= imgArr.GetArrayLength())
            {
                result.Add(null);
                continue;
            }

            JsonElement img = imgArr[srcIdx];
            if (!img.TryGetProperty("bufferView", out JsonElement bvEl) || bvEl.ValueKind != JsonValueKind.Number ||
                !img.TryGetProperty("mimeType", out JsonElement mimeEl) || mimeEl.ValueKind != JsonValueKind.String)
            {
                result.Add(null);
                continue;
            }

            string mime = mimeEl.GetString() ?? string.Empty;
            if (mime is not ("image/png" or "image/jpeg"))
            {
                result.Add(null);
                continue;
            }

            int bvIdx = bvEl.GetInt32();
            if (bvIdx < 0 || bvIdx >= bufferViews.Count)
            {
                result.Add(null);
                continue;
            }

            BufferViewInfo bv = bufferViews[bvIdx];
            string imgName = img.TryGetProperty("name", out JsonElement nEl) && nEl.ValueKind == JsonValueKind.String
                ? nEl.GetString() ?? string.Empty
                : string.Empty;
            ushort mag = 0, min = 0, wrapS = 0, wrapT = 0;
            if (samplersArr.ValueKind == JsonValueKind.Array &&
                tEl.TryGetProperty("sampler", out JsonElement smpEl) &&
                smpEl.ValueKind == JsonValueKind.Number)
            {
                int smpIdx = smpEl.GetInt32();
                if (smpIdx >= 0 && smpIdx < samplersArr.GetArrayLength())
                {
                    JsonElement smp = samplersArr[smpIdx];
                    if (smp.TryGetProperty("magFilter", out JsonElement mf) && mf.ValueKind == JsonValueKind.Number) mag = (ushort)mf.GetInt32();
                    if (smp.TryGetProperty("minFilter", out JsonElement mn) && mn.ValueKind == JsonValueKind.Number) min = (ushort)mn.GetInt32();
                    if (smp.TryGetProperty("wrapS", out JsonElement ws) && ws.ValueKind == JsonValueKind.Number) wrapS = (ushort)ws.GetInt32();
                    if (smp.TryGetProperty("wrapT", out JsonElement wt) && wt.ValueKind == JsonValueKind.Number) wrapT = (ushort)wt.GetInt32();
                }
            }

            byte[] imgBytes = binChunk.Slice(bv.ByteOffset, bv.ByteLength).ToArray();
            if (imgBytes.Length == 0)
            {
                result.Add(null);
                continue;
            }

            result.Add(new TextureDescriptor(
                imgName,
                mime,
                System.Collections.Immutable.ImmutableArray.Create(imgBytes),
                mag,
                min,
                wrapS,
                wrapT));
        }

        return result;
    }

    private static UvTransform ParseKhrTextureTransform(JsonElement texInfo)
    {
        if (!texInfo.TryGetProperty("extensions", out JsonElement exts) ||
            !exts.TryGetProperty("KHR_texture_transform", out JsonElement xf))
        {
            return UvTransform.Identity;
        }

        double ox = 0.0, oy = 0.0, sx = 1.0, sy = 1.0, rot = 0.0;
        if (xf.TryGetProperty("offset", out JsonElement off) && off.ValueKind == JsonValueKind.Array && off.GetArrayLength() >= 2)
        {
            ox = off[0].GetDouble();
            oy = off[1].GetDouble();
        }

        if (xf.TryGetProperty("scale", out JsonElement sc) && sc.ValueKind == JsonValueKind.Array && sc.GetArrayLength() >= 2)
        {
            sx = sc[0].GetDouble();
            sy = sc[1].GetDouble();
        }

        if (xf.TryGetProperty("rotation", out JsonElement r) && r.ValueKind == JsonValueKind.Number)
        {
            rot = r.GetDouble();
        }

        return new UvTransform(ox, oy, sx, sy, rot);
    }

    private static List<MaterialDescriptor> ParseMaterials(
        JsonElement root,
        List<TextureDescriptor?> textures,
        out List<UvTransform> uvTransforms)
    {
        var list = new List<MaterialDescriptor>();
        uvTransforms = [];
        if (!root.TryGetProperty("materials", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        int idx = 0;
        foreach (JsonElement el in arr.EnumerateArray())
        {
            string name = el.TryGetProperty("name", out JsonElement nEl) && nEl.ValueKind == JsonValueKind.String
                ? nEl.GetString() ?? $"mat_{idx}"
                : $"mat_{idx}";

            float lr = 0.8f, lg = 0.8f, lb = 0.8f, la = 1.0f;
            float metallic = 0.0f;
            float roughness = 0.5f;
            TextureDescriptor? baseColorTex = null;
            TextureDescriptor? emissiveTex = null;
            UvTransform uvXf = UvTransform.Identity;

            if (el.TryGetProperty("pbrMetallicRoughness", out JsonElement pbr))
            {
                if (pbr.TryGetProperty("baseColorFactor", out JsonElement bcf) && bcf.ValueKind == JsonValueKind.Array && bcf.GetArrayLength() >= 3)
                {
                    lr = (float)bcf[0].GetDouble();
                    lg = (float)bcf[1].GetDouble();
                    lb = (float)bcf[2].GetDouble();
                    la = bcf.GetArrayLength() >= 4 ? (float)bcf[3].GetDouble() : 1.0f;
                }

                if (pbr.TryGetProperty("baseColorTexture", out JsonElement bct) && bct.ValueKind == JsonValueKind.Object)
                {
                    if (bct.TryGetProperty("index", out JsonElement ti) && ti.ValueKind == JsonValueKind.Number)
                    {
                        int tIdx = ti.GetInt32();
                        if (tIdx >= 0 && tIdx < textures.Count)
                        {
                            baseColorTex = textures[tIdx];
                        }
                    }

                    uvXf = ParseKhrTextureTransform(bct);
                }

                if (pbr.TryGetProperty("metallicFactor", out JsonElement mf))
                {
                    metallic = (float)mf.GetDouble();
                }

                if (pbr.TryGetProperty("roughnessFactor", out JsonElement rf))
                {
                    roughness = (float)rf.GetDouble();
                }
            }

            if (el.TryGetProperty("emissiveTexture", out JsonElement emt) && emt.ValueKind == JsonValueKind.Object &&
                emt.TryGetProperty("index", out JsonElement eti) && eti.ValueKind == JsonValueKind.Number)
            {
                int etIdx = eti.GetInt32();
                if (etIdx >= 0 && etIdx < textures.Count)
                {
                    emissiveTex = textures[etIdx];
                }
            }

            (float sr, float sg, float sb, float sa) = ColorSpace.LinearRgbaToSrgb(lr, lg, lb, la);

            float emR = 0.0f, emG = 0.0f, emB = 0.0f;
            if (el.TryGetProperty("emissiveFactor", out JsonElement ef) && ef.ValueKind == JsonValueKind.Array && ef.GetArrayLength() >= 3)
            {
                emR = ColorSpace.LinearToSrgb((float)ef[0].GetDouble());
                emG = ColorSpace.LinearToSrgb((float)ef[1].GetDouble());
                emB = ColorSpace.LinearToSrgb((float)ef[2].GetDouble());
            }

            float emStrength = 1.0f;
            float transmission = 0.0f;
            float ior = 1.5f;

            if (el.TryGetProperty("extensions", out JsonElement exts))
            {
                if (exts.TryGetProperty("KHR_materials_emissive_strength", out JsonElement esExt) &&
                    esExt.TryGetProperty("emissiveStrength", out JsonElement esVal))
                {
                    emStrength = (float)esVal.GetDouble();
                }

                if (exts.TryGetProperty("KHR_materials_transmission", out JsonElement trExt) &&
                    trExt.TryGetProperty("transmissionFactor", out JsonElement trVal))
                {
                    transmission = (float)trVal.GetDouble();
                }

                if (exts.TryGetProperty("KHR_materials_ior", out JsonElement iorExt) &&
                    iorExt.TryGetProperty("ior", out JsonElement iorVal))
                {
                    ior = (float)iorVal.GetDouble();
                }
            }

            bool doubleSided = el.TryGetProperty("doubleSided", out JsonElement dsEl) && dsEl.ValueKind == JsonValueKind.True;

            list.Add(new MaterialDescriptor
            {
                Name = name,
                Color = new ColorRgba(sr, sg, sb, sa),
                Metallic = metallic,
                Roughness = roughness,
                Emissive = new ColorRgb(emR, emG, emB),
                EmissiveStrength = emStrength,
                Transmission = transmission,
                Ior = ior,
                DoubleSided = doubleSided,
                BaseColorTexture = baseColorTex,
                EmissiveTexture = emissiveTex,
            });
            uvTransforms.Add(uvXf);
            idx++;
        }

        return list;
    }

    private static double[] ReadDoubleArray(JsonElement arr, int expectedLen)
    {
        if (arr.GetArrayLength() != expectedLen)
        {
            throw new InvalidDataException($"Expected JSON array of length {expectedLen}, got {arr.GetArrayLength()}.");
        }

        var values = new double[expectedLen];
        for (int i = 0; i < expectedLen; i++)
        {
            values[i] = arr[i].GetDouble();
        }

        return values;
    }

    private readonly record struct BufferViewInfo(int ByteOffset, int ByteLength, int? ByteStride);
    private readonly record struct AccessorInfo(int BufferView, int ByteOffset, int ComponentType, int Count, string Type);
    private readonly record struct GltfPrimitiveInfo(int PositionAccessor, int? UvAccessor, int? IndicesAccessor, int? MaterialIndex, int Mode);
    private sealed record GltfMeshInfo(List<GltfPrimitiveInfo> Primitives);
    private readonly record struct GpuInstancingRef(int? TranslationAccessor, int? RotationAccessor, int? ScaleAccessor);
    private readonly record struct UvTransform(double Ox, double Oy, double Sx, double Sy, double Rot)
    {
        public static UvTransform Identity => new(0.0, 0.0, 1.0, 1.0, 0.0);
        public bool IsIdentity => Ox == 0.0 && Oy == 0.0 && Sx == 1.0 && Sy == 1.0 && Rot == 0.0;

        public (double U, double V) Apply(double u, double v)
        {
            double su = u * Sx;
            double sv = v * Sy;
            double c = Math.Cos(Rot);
            double s = Math.Sin(Rot);
            return (c * su + s * sv + Ox, -s * su + c * sv + Oy);
        }
    }

    private sealed record GltfNodeInfo(string Name, int? MeshIndex, Mat4 LocalMatrix, List<int> Children, GpuInstancingRef? GpuInstancing);

    /// <summary>
    /// Row-major 4x4 affine transform matrix for exact double-precision glTF scene graph evaluation.
    /// </summary>
    private readonly struct Mat4
    {
        public readonly double M00, M01, M02, M03;
        public readonly double M10, M11, M12, M13;
        public readonly double M20, M21, M22, M23;
        public readonly double M30, M31, M32, M33;

        public static Mat4 Identity => new(
            1, 0, 0, 0,
            0, 1, 0, 0,
            0, 0, 1, 0,
            0, 0, 0, 1);

        private Mat4(
            double m00, double m01, double m02, double m03,
            double m10, double m11, double m12, double m13,
            double m20, double m21, double m22, double m23,
            double m30, double m31, double m32, double m33)
        {
            M00 = m00; M01 = m01; M02 = m02; M03 = m03;
            M10 = m10; M11 = m11; M12 = m12; M13 = m13;
            M20 = m20; M21 = m21; M22 = m22; M23 = m23;
            M30 = m30; M31 = m31; M32 = m32; M33 = m33;
        }

        public static Mat4 FromColumnMajor(double[] c) => new(
            c[0], c[4], c[8],  c[12],
            c[1], c[5], c[9],  c[13],
            c[2], c[6], c[10], c[14],
            c[3], c[7], c[11], c[15]);

        public static Mat4 FromTrs(Vec3 t, double qx, double qy, double qz, double qw, Vec3 s)
        {
            double len = Math.Sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
            if (len > 1e-15)
            {
                double inv = 1.0 / len;
                qx *= inv; qy *= inv; qz *= inv; qw *= inv;
            }
            else
            {
                qx = 0.0; qy = 0.0; qz = 0.0; qw = 1.0;
            }

            double xx = qx * qx, yy = qy * qy, zz = qz * qz;
            double xy = qx * qy, xz = qx * qz, yz = qy * qz;
            double wx = qw * qx, wy = qw * qy, wz = qw * qz;

            double r00 = 1.0 - 2.0 * (yy + zz);
            double r01 = 2.0 * (xy - wz);
            double r02 = 2.0 * (xz + wy);

            double r10 = 2.0 * (xy + wz);
            double r11 = 1.0 - 2.0 * (xx + zz);
            double r12 = 2.0 * (yz - wx);

            double r20 = 2.0 * (xz - wy);
            double r21 = 2.0 * (yz + wx);
            double r22 = 1.0 - 2.0 * (xx + yy);

            return new Mat4(
                r00 * s.X, r01 * s.Y, r02 * s.Z, t.X,
                r10 * s.X, r11 * s.Y, r12 * s.Z, t.Y,
                r20 * s.X, r21 * s.Y, r22 * s.Z, t.Z,
                0.0,       0.0,       0.0,       1.0);
        }

        public static Mat4 Multiply(in Mat4 a, in Mat4 b) => new(
            a.M00 * b.M00 + a.M01 * b.M10 + a.M02 * b.M20 + a.M03 * b.M30,
            a.M00 * b.M01 + a.M01 * b.M11 + a.M02 * b.M21 + a.M03 * b.M31,
            a.M00 * b.M02 + a.M01 * b.M12 + a.M02 * b.M22 + a.M03 * b.M32,
            a.M00 * b.M03 + a.M01 * b.M13 + a.M02 * b.M23 + a.M03 * b.M33,

            a.M10 * b.M00 + a.M11 * b.M10 + a.M12 * b.M20 + a.M13 * b.M30,
            a.M10 * b.M01 + a.M11 * b.M11 + a.M12 * b.M21 + a.M13 * b.M31,
            a.M10 * b.M02 + a.M11 * b.M12 + a.M12 * b.M22 + a.M13 * b.M32,
            a.M10 * b.M03 + a.M11 * b.M13 + a.M12 * b.M23 + a.M13 * b.M33,

            a.M20 * b.M00 + a.M21 * b.M10 + a.M22 * b.M20 + a.M23 * b.M30,
            a.M20 * b.M01 + a.M21 * b.M11 + a.M22 * b.M21 + a.M23 * b.M31,
            a.M20 * b.M02 + a.M21 * b.M12 + a.M22 * b.M22 + a.M23 * b.M32,
            a.M20 * b.M03 + a.M21 * b.M13 + a.M22 * b.M23 + a.M23 * b.M33,

            a.M30 * b.M00 + a.M31 * b.M10 + a.M32 * b.M20 + a.M33 * b.M30,
            a.M30 * b.M01 + a.M31 * b.M11 + a.M32 * b.M21 + a.M33 * b.M31,
            a.M30 * b.M02 + a.M31 * b.M12 + a.M32 * b.M22 + a.M33 * b.M32,
            a.M30 * b.M03 + a.M31 * b.M13 + a.M32 * b.M23 + a.M33 * b.M33);

        public Vec3 TransformPoint(Vec3 p) => new(
            M00 * p.X + M01 * p.Y + M02 * p.Z + M03,
            M10 * p.X + M11 * p.Y + M12 * p.Z + M13,
            M20 * p.X + M21 * p.Y + M22 * p.Z + M23);

        public double Determinant3x3() =>
            M00 * (M11 * M22 - M12 * M21) -
            M01 * (M10 * M22 - M12 * M20) +
            M02 * (M10 * M21 - M11 * M20);
    }
}

