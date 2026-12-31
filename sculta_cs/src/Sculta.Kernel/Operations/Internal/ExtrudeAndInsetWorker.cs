using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Selectors;
using Sculta.Primitives.Math;
using Sculta.Primitives.Selectors;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Operations.Internal;

/// <summary>
/// Outward patch extrusion, inward pocket cutting through a watertight prism
/// tool, and uniform per-edge face inset preserving materials and lineage.
/// </summary>
internal static class ExtrudeAndInsetWorker
{
    public static PolyMesh Extrude(
        PolyMesh mesh,
        FaceSelector selector,
        double distance,
        Vec3? direction,
        uint opId,
        ISelectorResolver selectors,
        IBooleanEngine booleanEngine)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(selector);

        if (!double.IsFinite(distance))
        {
            throw new ArgumentOutOfRangeException(
                nameof(distance),
                string.Create(CultureInfo.InvariantCulture, $"extrude: distance must be finite (got {distance})."));
        }

        ImmutableArray<int> selectedFaces = selectors.SelectFaces(mesh, selector);
        if (selectedFaces.IsEmpty)
        {
            throw new InvalidOperationException("extrude: face selector matched 0 faces.");
        }

        Vec3 avgNormal;
        if (direction.HasValue)
        {
            avgNormal = direction.Value.Normalized();
        }
        else
        {
            Vec3 sum = Vec3.Zero;
            for (int i = 0; i < selectedFaces.Length; i++)
            {
                sum += mesh.ComputeFaceNormal(selectedFaces[i]);
            }

            avgNormal = sum.Normalized();
        }

        if (avgNormal.LengthSquared < 1e-12)
        {
            throw new InvalidOperationException("extrude: selected faces have zero average normal.");
        }

        if (System.Math.Abs(distance) <= 1e-12)
        {
            return mesh;
        }

        Vec3 offset = avgNormal * distance;
        if (distance < 0.0)
        {
            return ExtrudeInwardPocket(mesh, selectedFaces, offset, distance, opId, booleanEngine);
        }

        var isSelected = new bool[mesh.Faces.Length];
        for (int i = 0; i < selectedFaces.Length; i++)
        {
            isSelected[selectedFaces[i]] = true;
        }

        var patchEdges = new List<(ulong Directed, int U, int V, ushort MaterialId)>(selectedFaces.Length * 4);
        for (int i = 0; i < selectedFaces.Length; i++)
        {
            Face f = mesh.Faces[selectedFaces[i]];
            int vc = f.VertexCount;
            for (int k = 0; k < vc; k++)
            {
                int u = f.VertexIndices[k];
                int v = f.VertexIndices[(k + 1) % vc];
                patchEdges.Add((EdgeKey.DirectedPacked(u, v), u, v, f.MaterialId));
            }
        }

        patchEdges.Sort(static (a, b) => a.Directed.CompareTo(b.Directed));

        var boundaryWalls = new List<(int U, int V, ushort MaterialId)>();
        int idx = 0;
        while (idx < patchEdges.Count)
        {
            ulong curBase = EdgeKey.UndirectedBase(patchEdges[idx].Directed);
            int runEnd = idx + 1;
            while (runEnd < patchEdges.Count && EdgeKey.UndirectedBase(patchEdges[runEnd].Directed) == curBase)
            {
                runEnd++;
            }

            if (runEnd - idx == 1)
            {
                boundaryWalls.Add((patchEdges[idx].U, patchEdges[idx].V, patchEdges[idx].MaterialId));
            }

            idx = runEnd;
        }

        PolyMeshBuilder builder = PolyMeshBuilder.FromTemplate(mesh);
        for (int i = 0; i < mesh.Vertices.Length; i++)
        {
            builder.AddVertex(mesh.Vertices[i]);
        }

        var extrudedVertMap = new int[mesh.Vertices.Length];
        Array.Fill(extrudedVertMap, -1);
        for (int i = 0; i < selectedFaces.Length; i++)
        {
            var fv = mesh.Faces[selectedFaces[i]].VertexIndices;
            for (int k = 0; k < fv.Length; k++)
            {
                extrudedVertMap[fv[k]] = -2;
            }
        }

        for (int vi = 0; vi < extrudedVertMap.Length; vi++)
        {
            if (extrudedVertMap[vi] == -2)
            {
                extrudedVertMap[vi] = builder.AddVertex(mesh.Vertices[vi] + offset);
            }
        }

        ulong nextLineage = mesh.NextLineage;

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            if (!isSelected[fi])
            {
                builder.AddRawFace(mesh.Faces[fi]);
            }
        }

        for (int i = 0; i < selectedFaces.Length; i++)
        {
            Face f = mesh.Faces[selectedFaces[i]];
            var capVerts = ImmutableArray.CreateBuilder<int>(f.VertexCount);
            for (int k = 0; k < f.VertexCount; k++)
            {
                capVerts.Add(extrudedVertMap[f.VertexIndices[k]]);
            }

            builder.AddRawFace(new Face(
                capVerts.MoveToImmutable(),
                new LineageId(nextLineage++),
                opId,
                f.MaterialId,
                MeshBuilderHelpers.AppendTag(f.Tags, "cap")));
        }

        for (int i = 0; i < boundaryWalls.Count; i++)
        {
            (int u, int v, ushort matId) = boundaryWalls[i];
            int eu = extrudedVertMap[u];
            int ev = extrudedVertMap[v];
            builder.AddRawFace(new Face(
                [u, v, ev, eu],
                new LineageId(nextLineage++),
                opId,
                matId,
                ["side", "wall"]));
        }

        return builder.Build();
    }

    private static PolyMesh ExtrudeInwardPocket(
        PolyMesh mesh,
        ImmutableArray<int> selectedFaces,
        Vec3 offset,
        double distance,
        uint opId,
        IBooleanEngine booleanEngine)
    {
        Vec3 entryNudge = -offset.Normalized() * System.Math.Max(1e-5, System.Math.Abs(distance) * 1e-3);

        var toolBuilder = new PolyMeshBuilder(selectedFaces.Length * 8, selectedFaces.Length * 4);
        var topMap = new int[mesh.Vertices.Length];
        var botMap = new int[mesh.Vertices.Length];
        Array.Fill(topMap, -1);
        Array.Fill(botMap, -1);

        var patchEdges = new List<(ulong Directed, int U, int V)>(selectedFaces.Length * 4);
        for (int i = 0; i < selectedFaces.Length; i++)
        {
            var fv = mesh.Faces[selectedFaces[i]].VertexIndices;
            for (int k = 0; k < fv.Length; k++)
            {
                int u = fv[k];
                int v = fv[(k + 1) % fv.Length];
                topMap[u] = -2;
                patchEdges.Add((EdgeKey.DirectedPacked(u, v), u, v));
            }
        }

        for (int vi = 0; vi < topMap.Length; vi++)
        {
            if (topMap[vi] == -2)
            {
                topMap[vi] = toolBuilder.AddVertex(mesh.Vertices[vi] + entryNudge);
                botMap[vi] = toolBuilder.AddVertex(mesh.Vertices[vi] + offset);
            }
        }

        for (int i = 0; i < selectedFaces.Length; i++)
        {
            var fv = mesh.Faces[selectedFaces[i]].VertexIndices;
            var up = new int[fv.Length];
            var down = new int[fv.Length];
            for (int k = 0; k < fv.Length; k++)
            {
                up[k] = topMap[fv[k]];
                down[k] = botMap[fv[fv.Length - 1 - k]];
            }

            toolBuilder.AddFace(up, opId, "wall");
            toolBuilder.AddFace(down, opId, "cap");
        }

        patchEdges.Sort(static (a, b) => a.Directed.CompareTo(b.Directed));
        int idx = 0;
        while (idx < patchEdges.Count)
        {
            ulong curBase = EdgeKey.UndirectedBase(patchEdges[idx].Directed);
            int runEnd = idx + 1;
            while (runEnd < patchEdges.Count && EdgeKey.UndirectedBase(patchEdges[runEnd].Directed) == curBase)
            {
                runEnd++;
            }

            if (runEnd - idx == 1)
            {
                int u = patchEdges[idx].U;
                int v = patchEdges[idx].V;
                toolBuilder.AddFace([topMap[v], topMap[u], botMap[u], botMap[v]], opId, "wall");
            }

            idx = runEnd;
        }

        PolyMesh tool = MeshBuilderHelpers.EnsureOutwardWinding(toolBuilder.Build());
        if (MeshBuilderHelpers.ComputeSignedVolume(tool) < 1e-15)
        {
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"extrude: inward distance {distance:G6} sweeps no volume."));
        }

        PolyMesh result = booleanEngine.Apply(mesh, tool, BoolOp.Difference, opId);
        if (result.IsEmpty)
        {
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"extrude: inward distance {distance:G6} pushes through the entire solid."));
        }

        return result;
    }

    public static PolyMesh Inset(
        PolyMesh mesh,
        FaceSelector selector,
        double amount,
        double depth,
        uint opId,
        ISelectorResolver selectors)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(selector);

        if (!double.IsFinite(amount) || amount <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(amount),
                string.Create(CultureInfo.InvariantCulture, $"inset: amount must be finite and > 0 (got {amount})."));
        }

        if (!double.IsFinite(depth))
        {
            throw new ArgumentOutOfRangeException(nameof(depth), "inset: depth must be finite.");
        }

        ImmutableArray<int> selected = selectors.SelectFaces(mesh, selector);
        if (selected.IsEmpty)
        {
            throw new InvalidOperationException("inset: face selector matched 0 faces.");
        }

        var isSelected = new bool[mesh.Faces.Length];
        for (int i = 0; i < selected.Length; i++)
        {
            isSelected[selected[i]] = true;
        }

        PolyMeshBuilder builder = PolyMeshBuilder.FromTemplate(mesh);
        for (int i = 0; i < mesh.Vertices.Length; i++)
        {
            builder.AddVertex(mesh.Vertices[i]);
        }

        ulong nextLineage = mesh.NextLineage;

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            Face f = mesh.Faces[fi];
            if (!isSelected[fi])
            {
                builder.AddRawFace(f);
                continue;
            }

            Vec3 normal = mesh.ComputeFaceNormal(fi);
            if (normal.LengthSquared < 1e-12)
            {
                throw new InvalidOperationException($"inset: selected face {fi} is degenerate.");
            }

            Vec3 origin = mesh.ComputeFaceCentroid(fi);
            Vec3 axisU = (System.Math.Abs(normal.Z) < 0.9 ? Vec3.UnitZ.Cross(normal) : Vec3.UnitX.Cross(normal)).Normalized();
            Vec3 axisV = normal.Cross(axisU).Normalized();

            int n = f.VertexCount;
            var poly2d = new (double X, double Y)[n];
            for (int k = 0; k < n; k++)
            {
                Vec3 rel = mesh.Vertices[f.VertexIndices[k]] - origin;
                poly2d[k] = (rel.Dot(axisU), rel.Dot(axisV));
            }

            double maxSafe = MeshBuilderHelpers.MaxSafePolygonInset(poly2d);
            if (amount >= maxSafe)
            {
                throw new InvalidOperationException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"inset: amount {amount:G6} exceeds safe inradius ({maxSafe:G6}) for face {fi}."));
            }

            (double X, double Y)[] inset2d = MeshBuilderHelpers.InsetCcwPolygon(poly2d, amount);
            if (MeshBuilderHelpers.ComputePolygonArea2D(inset2d) <= 1e-12)
            {
                throw new InvalidOperationException($"inset: amount {amount} inverted or collapsed face {fi}.");
            }

            var innerIdx = ImmutableArray.CreateBuilder<int>(n);
            Vec3 depthOffset = normal * depth;
            for (int k = 0; k < n; k++)
            {
                Vec3 worldPos = origin + (axisU * inset2d[k].X) + (axisV * inset2d[k].Y) + depthOffset;
                innerIdx.Add(builder.AddVertex(worldPos));
            }

            ImmutableArray<int> innerVerts = innerIdx.MoveToImmutable();

            for (int k = 0; k < n; k++)
            {
                int nk = (k + 1) % n;
                builder.AddRawFace(new Face(
                    [f.VertexIndices[k], f.VertexIndices[nk], innerVerts[nk], innerVerts[k]],
                    new LineageId(nextLineage++),
                    opId,
                    f.MaterialId,
                    MeshBuilderHelpers.AppendTag(f.Tags, "inset_border")));
            }

            builder.AddRawFace(new Face(
                innerVerts,
                new LineageId(nextLineage++),
                opId,
                f.MaterialId,
                MeshBuilderHelpers.AppendTag(f.Tags, "inset")));
        }

        return builder.Build();
    }
}
