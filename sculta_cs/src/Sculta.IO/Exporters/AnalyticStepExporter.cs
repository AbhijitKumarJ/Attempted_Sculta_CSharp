using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.IO.Exporters;

/// <summary>
/// Pure-C# analytic B-Rep STEP (ISO 10303-21 AP214) exporter that lifts
/// watertight meshes carrying <see cref="AnalyticSurface"/> tags into
/// <c>MANIFOLD_SOLID_BREP</c> solids with exact <c>PLANE</c>,
/// <c>CYLINDRICAL_SURFACE</c>, <c>CONICAL_SURFACE</c>, <c>SPHERICAL_SURFACE</c>,
/// and <c>TOROIDAL_SURFACE</c> faces plus <c>LINE</c>/<c>CIRCLE</c>/
/// <c>ELLIPSE</c>/<c>B_SPLINE_CURVE_WITH_KNOTS</c> edges.
/// Falls back seamlessly to <see cref="StepExporter"/>'s faceted B-Rep when a
/// mesh is untagged, open, non-manifold, or fails lifting verification.
/// Port of <c>sculta-core/src/step_brep.rs</c>.
/// </summary>
public static class AnalyticStepExporter
{
    public static byte[] ExportBytes(PolyMesh mesh, LengthUnit unit = LengthUnit.Meter)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
        {
            throw new InvalidOperationException("Cannot export empty mesh to STEP.");
        }

        return ExportSceneBytes([("sculta_solid", mesh)], unit);
    }

    public static byte[] ExportSceneBytes(
        IReadOnlyList<(string Name, PolyMesh Mesh)> parts,
        LengthUnit unit = LengthUnit.Meter)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0)
        {
            throw new InvalidOperationException("Cannot export empty scene to STEP.");
        }

        // Attempt analytic lifting for every part; if none lift, fall back cleanly to faceted STEP.
        var staged = new List<(string Name, PolyMesh Mesh, string Body, int EndId)>(parts.Count);
        var sb = new StringBuilder(4096);
        sb.Append("ISO-10303-21;\n");
        sb.Append("HEADER;\n");
        sb.Append("FILE_DESCRIPTION(('Sculta analytic B-Rep'),'2;1');\n");
        sb.Append("FILE_NAME('sculta.step','2026-01-01T00:00:00',('sculta'),('sculta'),'sculta-io 0.6.0','sculta','');\n");
        sb.Append("FILE_SCHEMA(('AUTOMOTIVE_DESIGN { 1 0 10303 214 1 1 1 1 }'));\n");
        sb.Append("ENDSEC;\n");
        sb.Append("DATA;\n");

        int nextId = 1;
        int Emit(string entity)
        {
            int id = nextId++;
            sb.Append('#');
            sb.Append(id.ToString(CultureInfo.InvariantCulture));
            sb.Append('=');
            sb.Append(entity);
            sb.Append(";\n");
            return id;
        }

        int appCtx = Emit("APPLICATION_CONTEXT('automotive design')");
        Emit(string.Create(CultureInfo.InvariantCulture,
            $"APPLICATION_PROTOCOL_DEFINITION('international standard','automotive_design',2000,#{appCtx})"));
        int prodCtx = Emit(string.Create(CultureInfo.InvariantCulture,
            $"PRODUCT_CONTEXT('',#{appCtx},'mechanical')"));
        int prod = Emit(string.Create(CultureInfo.InvariantCulture,
            $"PRODUCT('sculta_model','sculta_model','',(#{prodCtx}))"));
        int pdf = Emit(string.Create(CultureInfo.InvariantCulture,
            $"PRODUCT_DEFINITION_FORMATION('1','',#{prod})"));
        int pdc = Emit(string.Create(CultureInfo.InvariantCulture,
            $"PRODUCT_DEFINITION_CONTEXT('part definition',#{appCtx},'design')"));
        int pd = Emit(string.Create(CultureInfo.InvariantCulture,
            $"PRODUCT_DEFINITION('design','',#{pdf},#{pdc})"));
        int pds = Emit(string.Create(CultureInfo.InvariantCulture,
            $"PRODUCT_DEFINITION_SHAPE('','',#{pd})"));

        int lengthUnitId = EmitLengthUnit(unit, Emit);
        int angleUnitId = Emit("( NAMED_UNIT(*) PLANE_ANGLE_UNIT() SI_UNIT($,.RADIAN.) )");
        int solidAngleUnitId = Emit("( NAMED_UNIT(*) SI_UNIT($,.STERADIAN.) SOLID_ANGLE_UNIT() )");
        double accuracy = 1e-6 / unit.MetersPerUnit;
        int uncertaintyId = Emit(string.Create(CultureInfo.InvariantCulture,
            $"UNCERTAINTY_MEASURE_WITH_UNIT(LENGTH_MEASURE({accuracy:E6}),#{lengthUnitId},'distance_accuracy_value','confusion accuracy')"));
        int geomCtxId = Emit(string.Create(CultureInfo.InvariantCulture,
            $"( GEOMETRIC_REPRESENTATION_CONTEXT(3) GLOBAL_UNCERTAINTY_ASSIGNED_CONTEXT((#{uncertaintyId})) GLOBAL_UNIT_ASSIGNED_CONTEXT((#{lengthUnitId},#{angleUnitId},#{solidAngleUnitId})) REPRESENTATION_CONTEXT('Context3D','3D Context') )"));

        int originPt = Emit("CARTESIAN_POINT('',(0.,0.,0.))");
        int dirZ = Emit("DIRECTION('',(0.,0.,1.))");
        int dirX = Emit("DIRECTION('',(1.,0.,0.))");
        int axisPlacement = Emit(string.Create(CultureInfo.InvariantCulture,
            $"AXIS2_PLACEMENT_3D('',#{originPt},#{dirZ},#{dirX})"));

        var solidIds = new List<int>(parts.Count);
        bool anyAnalytic = false;
        for (int pi = 0; pi < parts.Count; pi++)
        {
            (string rawName, PolyMesh mesh) = parts[pi];
            if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
            {
                continue;
            }

            string solidName = EscapeStepString(string.IsNullOrWhiteSpace(rawName) ? $"solid_{pi}" : rawName);
            if (TryAppendAnalyticSolid(mesh, solidName, sb, ref nextId, out int msbId))
            {
                solidIds.Add(msbId);
                anyAnalytic = true;
            }
            else
            {
                _ = staged;
                return StepExporter.ExportFacetedSceneBytes(parts, unit);
            }
        }

        if (!anyAnalytic || solidIds.Count == 0)
        {
            return StepExporter.ExportFacetedSceneBytes(parts, unit);
        }

        var repItems = new StringBuilder(solidIds.Count * 8 + 16);
        repItems.Append('#');
        repItems.Append(axisPlacement.ToString(CultureInfo.InvariantCulture));
        for (int i = 0; i < solidIds.Count; i++)
        {
            repItems.Append(",#");
            repItems.Append(solidIds[i].ToString(CultureInfo.InvariantCulture));
        }

        int shapeRep = Emit($"ADVANCED_BREP_SHAPE_REPRESENTATION('sculta_model',({repItems}),#{geomCtxId})");
        Emit(string.Create(CultureInfo.InvariantCulture,
            $"SHAPE_DEFINITION_REPRESENTATION(#{pds},#{shapeRep})"));

        sb.Append("ENDSEC;\n");
        sb.Append("END-ISO-10303-21;\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    internal static bool TryAppendAnalyticSolid(
        PolyMesh mesh,
        string solidName,
        StringBuilder output,
        ref int nextId,
        out int msbId)
    {
        msbId = -1;
        if (mesh.Vertices.IsDefaultOrEmpty || mesh.Faces.IsDefaultOrEmpty || mesh.Surfaces.IsDefaultOrEmpty)
        {
            return false;
        }

        bool anyTagged = false;
        for (int f = 0; f < mesh.Faces.Length; f++)
        {
            if (mesh.Faces[f].Surface.HasValue)
            {
                anyTagged = true;
                break;
            }
        }

        if (!anyTagged || !mesh.Bounds.IsValid)
        {
            return false;
        }

        double charLen = System.Math.Max(mesh.Bounds.Size.Length, 1.0);
        double mergeTol = 1e-6 * charLen;

        // 1. Canonicalize equivalent oriented surfaces.
        var canonSurfs = new List<AnalyticSurface>();
        var canonMap = new SortedDictionary<(uint Id, bool Sense), SurfaceRef>();
        SurfaceRef? Canonicalize(SurfaceRef sr)
        {
            if (canonMap.TryGetValue((sr.Id, sr.SameSense), out SurfaceRef cached))
            {
                return cached;
            }

            if (sr.Id >= mesh.Surfaces.Length)
            {
                return null;
            }

            AnalyticSurface s = mesh.Surfaces[(int)sr.Id];
            if (!s.IsValid)
            {
                return null;
            }

            for (int idx = 0; idx < canonSurfs.Count; idx++)
            {
                AnalyticSurface existing = canonSurfs[idx];
                if (s.Kind == AnalyticSurfaceKind.Plane &&
                    existing.SameOrientedPlane(true, s, sr.SameSense, mergeTol))
                {
                    var mapped = new SurfaceRef((uint)idx, true);
                    canonMap[(sr.Id, sr.SameSense)] = mapped;
                    return mapped;
                }

                if (existing.SameOrientedQuadric(true, s, true, mergeTol))
                {
                    var mapped = new SurfaceRef((uint)idx, sr.SameSense);
                    canonMap[(sr.Id, sr.SameSense)] = mapped;
                    return mapped;
                }
            }

            AnalyticSurface stored = s;
            bool sense = sr.SameSense;
            if (s.Kind == AnalyticSurfaceKind.Plane && !sr.SameSense)
            {
                Vec3 n = -s.Axis;
                stored = s with { Axis = n, RefDir = AnalyticSurface.OrthoRefDir(n, s.RefDir) };
                sense = true;
            }

            uint newId = (uint)canonSurfs.Count;
            canonSurfs.Add(stored);
            var created = new SurfaceRef(newId, sense);
            canonMap[(sr.Id, sr.SameSense)] = created;
            return created;
        }

        // 2. Triangulate & validate against canonical surface.
        var tris = new List<(int A, int B, int C, SurfaceRef? Surf)>(mesh.Faces.Length * 2);
        bool anyValidAnalytic = false;
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            SurfaceRef? canonSr = mesh.Faces[fi].Surface is SurfaceRef sr ? Canonicalize(sr) : null;
            (int A, int B, int C)[] ftris = mesh.TriangulateFace(fi);
            for (int ti = 0; ti < ftris.Length; ti++)
            {
                (int a, int b, int c) = ftris[ti];
                if (a == b || b == c || c == a)
                {
                    continue;
                }

                SurfaceRef? validated = canonSr;
                if (validated is SurfaceRef vsr)
                {
                    AnalyticSurface s = canonSurfs[(int)vsr.Id];
                    (double maxIn, double maxOut) = SurfaceValidationTol(s, charLen);
                    double da = s.SignedDistance(mesh.Vertices[a]);
                    double db = s.SignedDistance(mesh.Vertices[b]);
                    double dc = s.SignedDistance(mesh.Vertices[c]);
                    if (da < -maxIn || da > maxOut || db < -maxIn || db > maxOut || dc < -maxIn || dc > maxOut)
                    {
                        validated = null;
                    }
                    else
                    {
                        anyValidAnalytic = true;
                    }
                }

                tris.Add((a, b, c, validated));
            }
        }

        if (!anyValidAnalytic || tris.Count < 4)
        {
            return false;
        }

        // 3. Build manifold half-edge table; require closed, strictly manifold input.
        var heTri = new SortedDictionary<ulong, int>();
        for (int ti = 0; ti < tris.Count; ti++)
        {
            var (a, b, c, _) = tris[ti];
            if (!TryInsertHe(heTri, a, b, ti) ||
                !TryInsertHe(heTri, b, c, ti) ||
                !TryInsertHe(heTri, c, a, ti))
            {
                return false;
            }
        }

        foreach (KeyValuePair<ulong, int> kv in heTri)
        {
            int u = (int)(kv.Key >> 32);
            int v = (int)(kv.Key & 0xFFFF_FFFFUL);
            if (!heTri.ContainsKey(PackDir(v, u)))
            {
                return false;
            }
        }

        // 4. Cluster connected manifold triangles sharing one canonical surface.
        var triRegion = new int[tris.Count];
        Array.Fill(triRegion, -1);
        var regions = new List<(SurfaceRef? Surf, List<int> Tris)>();
        var queue = new Queue<int>();

        Span<ulong> twins = stackalloc ulong[3];
        for (int start = 0; start < tris.Count; start++)
        {
            if (triRegion[start] >= 0)
            {
                continue;
            }

            int regId = regions.Count;
            SurfaceRef? surf = tris[start].Surf;
            if (!surf.HasValue)
            {
                triRegion[start] = regId;
                regions.Add((null, [start]));
                continue;
            }

            triRegion[start] = regId;
            queue.Enqueue(start);
            var rTris = new List<int>();
            while (queue.Count > 0)
            {
                int ti = queue.Dequeue();
                rTris.Add(ti);
                var (ta, tb, tc, _) = tris[ti];
                twins[0] = PackDir(tb, ta);
                twins[1] = PackDir(tc, tb);
                twins[2] = PackDir(ta, tc);
                for (int k = 0; k < 3; k++)
                {
                    int nbr = heTri[twins[k]];
                    if (triRegion[nbr] < 0 && tris[nbr].Surf == surf)
                    {
                        triRegion[nbr] = regId;
                        queue.Enqueue(nbr);
                    }
                }
            }

            regions.Add((surf, rTris));
        }

        var stage = new StringBuilder(mesh.Vertices.Length * 80 + regions.Count * 512);
        var writer = new Writer(stage, nextId);

        // Special case: closed periodic Sphere or Torus with zero boundary edges.
        if (regions.Count == 1 && regions[0].Surf is SurfaceRef onlySr)
        {
            AnalyticSurface onlySurf = canonSurfs[(int)onlySr.Id];
            if (onlySurf.Kind == AnalyticSurfaceKind.Sphere)
            {
                int afId = EmitFullSphereFace(writer, onlySurf, onlySr.SameSense);
                int shId = writer.Emit($"CLOSED_SHELL('',(#{afId}))");
                msbId = writer.Emit($"MANIFOLD_SOLID_BREP('{solidName}',#{shId})");
                output.Append(stage);
                nextId = writer.NextId;
                return true;
            }

            if (onlySurf.Kind == AnalyticSurfaceKind.Torus)
            {
                int afId = EmitFullTorusFace(writer, onlySurf, onlySr.SameSense);
                int shId = writer.Emit($"CLOSED_SHELL('',(#{afId}))");
                msbId = writer.Emit($"MANIFOLD_SOLID_BREP('{solidName}',#{shId})");
                output.Append(stage);
                nextId = writer.NextId;
                return true;
            }

            return false;
        }

        // 5. Extract boundary half-edges between distinct regions.
        var boundaryHe = new SortedDictionary<ulong, (int LeftReg, int RightReg)>();
        var regionOutgoing = new SortedDictionary<int, SortedDictionary<int, List<int>>>();
        var vertRegions = new SortedSet<int>[mesh.Vertices.Length];
        for (int v = 0; v < vertRegions.Length; v++)
        {
            vertRegions[v] = new SortedSet<int>();
        }

        foreach (KeyValuePair<ulong, int> kv in heTri)
        {
            int u = (int)(kv.Key >> 32);
            int v = (int)(kv.Key & 0xFFFF_FFFFUL);
            int left = triRegion[kv.Value];
            int right = triRegion[heTri[PackDir(v, u)]];
            if (left == right)
            {
                continue;
            }

            boundaryHe[kv.Key] = (left, right);
            vertRegions[u].Add(left);
            vertRegions[u].Add(right);
            vertRegions[v].Add(left);
            vertRegions[v].Add(right);

            if (!regionOutgoing.TryGetValue(left, out SortedDictionary<int, List<int>>? outMap))
            {
                outMap = new SortedDictionary<int, List<int>>();
                regionOutgoing[left] = outMap;
            }

            if (!outMap.TryGetValue(u, out List<int>? dsts))
            {
                dsts = [];
                outMap[u] = dsts;
            }

            dsts.Add(v);
        }

        // 6. Snap corner vertices shared by >= 3 analytic surfaces via 3x3 Newton-Raphson.
        var snappedVerts = new Vec3[mesh.Vertices.Length];
        for (int v = 0; v < mesh.Vertices.Length; v++)
        {
            Vec3 pos = mesh.Vertices[v];
            if (vertRegions[v].Count >= 3)
            {
                var surfs = new List<AnalyticSurface>(3);
                foreach (int rId in vertRegions[v])
                {
                    if (regions[rId].Surf is SurfaceRef rsr)
                    {
                        surfs.Add(canonSurfs[(int)rsr.Id]);
                        if (surfs.Count == 3)
                        {
                            break;
                        }
                    }
                }

                if (surfs.Count == 3 &&
                    AnalyticSolvers.Snap3Surfaces(surfs[0], surfs[1], surfs[2], pos, 0.05 * charLen) is Vec3 snapped)
                {
                    pos = snapped;
                }
            }

            snappedVerts[v] = pos;
        }

        // 7. Trace maximal boundary chains per region pair & deduplicate undirected B-Rep edges.
        var usedHe = new SortedSet<ulong>();
        var edges = new List<BRepEdge>();
        var edgeLookup = new SortedDictionary<(int A, int B, int RegA, int RegB), int>();
        var vpCache = new SortedDictionary<int, (int CpId, int VpId)>();

        (int CpId, int VpId) GetVertex(int vi)
        {
            if (!vpCache.TryGetValue(vi, out (int, int) entry))
            {
                int cp = writer.Point(snappedVerts[vi]);
                int vp = writer.Emit(string.Create(CultureInfo.InvariantCulture, $"VERTEX_POINT('',#{cp})"));
                entry = (cp, vp);
                vpCache[vi] = entry;
            }

            return entry;
        }

        var regionLoops = new List<List<(int EdgeIdx, bool SameSense)>[ ]>(regions.Count);
        _ = regionLoops;
        var loopsByRegion = new List<List<(int EdgeIdx, bool SameSense)>>[regions.Count];
        for (int r = 0; r < regions.Count; r++)
        {
            loopsByRegion[r] = [];
        }

        foreach (KeyValuePair<ulong, (int LeftReg, int RightReg)> kv in boundaryHe)
        {
            if (usedHe.Contains(kv.Key))
            {
                continue;
            }

            int u0 = (int)(kv.Key >> 32);
            int v0 = (int)(kv.Key & 0xFFFF_FFFFUL);
            int left = kv.Value.LeftReg;
            int right = kv.Value.RightReg;

            // Only start a chain from a corner (or close loop) so chains are maximal.
            var chain = new List<int> { u0, v0 };
            usedHe.Add(kv.Key);
            int cur = v0;
            int guard = 0;
            while (cur != u0 && guard++ < boundaryHe.Count + 4)
            {
                if (!regionOutgoing.TryGetValue(left, out SortedDictionary<int, List<int>>? outMap) ||
                    !outMap.TryGetValue(cur, out List<int>? dsts))
                {
                    break;
                }

                // Prefer continuing along the same neighbor region pair while not a corner.
                int nextV = -1;
                if (vertRegions[cur].Count <= 2)
                {
                    for (int k = 0; k < dsts.Count; k++)
                    {
                        ulong candHe = PackDir(cur, dsts[k]);
                        if (!usedHe.Contains(candHe) &&
                            boundaryHe.TryGetValue(candHe, out var pair) &&
                            pair.RightReg == right)
                        {
                            nextV = dsts[k];
                            break;
                        }
                    }
                }

                if (nextV < 0)
                {
                    break;
                }

                usedHe.Add(PackDir(cur, nextV));
                chain.Add(nextV);
                cur = nextV;
            }

            bool isClosed = chain[^1] == chain[0];
            int regLo = System.Math.Min(left, right);
            int regHi = System.Math.Max(left, right);
            var lookupKey = (
                System.Math.Min(chain[0], chain[^1]),
                System.Math.Max(chain[0], chain[^1]),
                regLo,
                regHi);

            if (!isClosed && edgeLookup.TryGetValue(lookupKey, out int existingEdge))
            {
                BRepEdge ex = edges[existingEdge];
                if (ex.Verts.Count == chain.Count &&
                    ex.Verts[0] == chain[^1] &&
                    ex.Verts[^1] == chain[0])
                {
                    // Twin half-edge was already recorded on both regions with opposite sense.
                    continue;
                }
            }

            int ecId = EmitEdgeCurve(writer, chain, isClosed, regions[left].Surf, regions[right].Surf, canonSurfs, snappedVerts, GetVertex, charLen);
            int edgeIdx = edges.Count;
            edges.Add(new BRepEdge(chain, isClosed, left, right, ecId));
            if (!isClosed)
            {
                edgeLookup[lookupKey] = edgeIdx;
            }

            // Record directed edge on left region (+sense) and opposite on right region (-sense).
            AddOrExtendLoop(loopsByRegion[left], edges, edgeIdx, true);
            AddOrExtendLoop(loopsByRegion[right], edges, edgeIdx, false);
        }

        // 8. Build ADVANCED_FACE per region with properly ordered closed EDGE_LOOPs.
        var afIds = new List<int>(regions.Count);
        for (int r = 0; r < regions.Count; r++)
        {
            var (surfOpt, rTris) = regions[r];
            AnalyticSurface surf;
            bool faceSameSense;
            if (surfOpt is SurfaceRef sr)
            {
                surf = canonSurfs[(int)sr.Id];
                faceSameSense = sr.SameSense;
            }
            else
            {
                var (ta, tb, tc, _) = tris[rTris[0]];
                Vec3 n = (snappedVerts[tb] - snappedVerts[ta]).Cross(snappedVerts[tc] - snappedVerts[ta]).Normalized();
                surf = AnalyticSurface.Plane(snappedVerts[ta], n);
                faceSameSense = true;
            }

            List<List<(int EdgeIdx, bool SameSense)>> rawLoops = loopsByRegion[r];
            if (rawLoops.Count == 0)
            {
                return false;
            }

            // Merge open edge segments belonging to region r into closed loops.
            List<List<(int EdgeIdx, bool SameSense)>> closedLoops = ChainRegionEdges(rawLoops, edges);
            if (closedLoops.Count == 0)
            {
                return false;
            }

            int surfId = writer.Surface(surf);
            var boundIds = new List<int>(closedLoops.Count);
            for (int li = 0; li < closedLoops.Count; li++)
            {
                var loop = closedLoops[li];
                var oeIds = new List<int>(loop.Count);
                for (int ei = 0; ei < loop.Count; ei++)
                {
                    var (eIdx, ss) = loop[ei];
                    oeIds.Add(writer.OrientedEdge(edges[eIdx].EdgeCurveId, ss));
                }

                int elId = writer.EdgeLoop(oeIds);
                boundIds.Add(writer.FaceBound(elId, outer: li == 0));
            }

            afIds.Add(writer.AdvancedFace(boundIds, surfId, faceSameSense));
        }

        var shellRefs = new StringBuilder(afIds.Count * 8);
        for (int i = 0; i < afIds.Count; i++)
        {
            if (i > 0) shellRefs.Append(',');
            shellRefs.Append('#');
            shellRefs.Append(afIds[i].ToString(CultureInfo.InvariantCulture));
        }

        int shellId = writer.Emit($"CLOSED_SHELL('',({shellRefs}))");
        msbId = writer.Emit($"MANIFOLD_SOLID_BREP('{solidName}',#{shellId})");
        output.Append(stage);
        nextId = writer.NextId;
        return true;
    }

    private static int EmitEdgeCurve(
        Writer writer,
        List<int> chain,
        bool isClosed,
        SurfaceRef? leftSr,
        SurfaceRef? rightSr,
        List<AnalyticSurface> canonSurfs,
        Vec3[] snappedVerts,
        Func<int, (int CpId, int VpId)> getVertex,
        double charLen)
    {
        var (cpStart, vpStart) = getVertex(chain[0]);
        var (_, vpEnd) = isClosed ? (cpStart, vpStart) : getVertex(chain[^1]);

        AnalyticSurface? sa = leftSr is SurfaceRef lsr ? canonSurfs[(int)lsr.Id] : null;
        AnalyticSurface? sb = rightSr is SurfaceRef rsr ? canonSurfs[(int)rsr.Id] : null;

        int curveId = -1;

        // Plane ∩ Cylinder (or reverse): exact CIRCLE when axis ∥ plane normal, ELLIPSE when oblique.
        if (sa is not null && sb is not null)
        {
            if ((sa.Kind == AnalyticSurfaceKind.Plane && sb.Kind == AnalyticSurfaceKind.Cylinder) ||
                (sa.Kind == AnalyticSurfaceKind.Cylinder && sb.Kind == AnalyticSurfaceKind.Plane))
            {
                AnalyticSurface pl = sa.Kind == AnalyticSurfaceKind.Plane ? sa : sb;
                AnalyticSurface cyl = sa.Kind == AnalyticSurfaceKind.Cylinder ? sa : sb;
                double dot = System.Math.Abs(pl.Axis.Dot(cyl.Axis));
                if (dot > 1.0 - 1e-6)
                {
                    double t = (pl.Origin - cyl.Origin).Dot(pl.Axis) / pl.Axis.Dot(cyl.Axis);
                    Vec3 center = cyl.Origin + (cyl.Axis * t);
                    curveId = writer.Circle(center, pl.Axis, AnalyticSurface.OrthoRefDir(pl.Axis, snappedVerts[chain[0]] - center), cyl.Radius);
                }
                else if (dot > 1e-6)
                {
                    double t = (pl.Origin - cyl.Origin).Dot(pl.Axis) / pl.Axis.Dot(cyl.Axis);
                    Vec3 center = cyl.Origin + (cyl.Axis * t);
                    Vec3 minorDir = pl.Axis.Cross(cyl.Axis).Normalized();
                    Vec3 majorDir = minorDir.Cross(pl.Axis).Normalized();
                    curveId = writer.Ellipse(center, pl.Axis, majorDir, cyl.Radius / dot, cyl.Radius);
                }
            }
            else if ((sa.Kind == AnalyticSurfaceKind.Plane && sb.Kind == AnalyticSurfaceKind.Cone) ||
                     (sa.Kind == AnalyticSurfaceKind.Cone && sb.Kind == AnalyticSurfaceKind.Plane))
            {
                AnalyticSurface pl = sa.Kind == AnalyticSurfaceKind.Plane ? sa : sb;
                AnalyticSurface cone = sa.Kind == AnalyticSurfaceKind.Cone ? sa : sb;
                if (System.Math.Abs(pl.Axis.Dot(cone.Axis)) > 1.0 - 1e-6)
                {
                    double z = (pl.Origin - cone.Origin).Dot(cone.Axis);
                    double r = cone.BaseRadius + (z * System.Math.Tan(cone.SemiAngle));
                    if (r > 1e-9)
                    {
                        Vec3 center = cone.Origin + (cone.Axis * z);
                        curveId = writer.Circle(center, pl.Axis, AnalyticSurface.OrthoRefDir(pl.Axis, snappedVerts[chain[0]] - center), r);
                    }
                }
            }
        }

        if (curveId < 0)
        {
            // Check collinear straight line.
            if (!isClosed && IsCollinear(chain, snappedVerts, 1e-6 * charLen))
            {
                curveId = writer.Line(cpStart, snappedVerts[chain[0]], snappedVerts[chain[^1]]);
            }
            else
            {
                // General fallback: degree-3 B_SPLINE_CURVE_WITH_KNOTS through chain vertices.
                var pts = new Vec3[chain.Count];
                for (int i = 0; i < chain.Count; i++)
                {
                    pts[i] = snappedVerts[chain[i]];
                }

                curveId = writer.BSplinePolyline(pts, isClosed);
            }
        }

        return writer.Emit(string.Create(CultureInfo.InvariantCulture,
            $"EDGE_CURVE('',#{vpStart},#{vpEnd},#{curveId},.T.)"));
    }

    private static bool IsCollinear(List<int> chain, Vec3[] verts, double tol)
    {
        if (chain.Count <= 2)
        {
            return true;
        }

        Vec3 a = verts[chain[0]];
        Vec3 ab = verts[chain[^1]] - a;
        double len = ab.Length;
        if (len < 1e-12)
        {
            return false;
        }

        Vec3 dir = ab / len;
        for (int i = 1; i < chain.Count - 1; i++)
        {
            Vec3 d = verts[chain[i]] - a;
            double perp = (d - (dir * d.Dot(dir))).Length;
            if (perp > tol)
            {
                return false;
            }
        }

        return true;
    }

    private static int EmitFullSphereFace(Writer writer, AnalyticSurface s, bool sameSense)
    {
        int surfId = writer.Surface(s);
        var (_, vpNorth) = writer.VertexPoint(s.Origin + (s.Axis * s.Radius));
        var (_, vpSouth) = writer.VertexPoint(s.Origin - (s.Axis * s.Radius));
        int vlN = writer.Emit($"VERTEX_LOOP('',#{vpNorth})");
        int vlS = writer.Emit($"VERTEX_LOOP('',#{vpSouth})");
        int bN = writer.FaceBound(vlN, outer: true);
        int bS = writer.FaceBound(vlS, outer: false);
        return writer.AdvancedFace([bN, bS], surfId, sameSense);
    }

    private static int EmitFullTorusFace(Writer writer, AnalyticSurface s, bool sameSense)
    {
        int surfId = writer.Surface(s);
        Vec3 seamOrigin = s.Origin + (s.RefDir * (s.MajorRadius + s.MinorRadius));
        var (_, vp) = writer.VertexPoint(seamOrigin);
        int majCircle = writer.Circle(s.Origin, s.Axis, s.RefDir, s.MajorRadius + s.MinorRadius);
        int ec = writer.Emit($"EDGE_CURVE('',#{vp},#{vp},#{majCircle},.T.)");
        int oe = writer.OrientedEdge(ec, true);
        int el = writer.EdgeLoop([oe]);
        int bound = writer.FaceBound(el, outer: true);
        return writer.AdvancedFace([bound], surfId, sameSense);
    }

    private static void AddOrExtendLoop(
        List<List<(int EdgeIdx, bool SameSense)>> regionLoops,
        List<BRepEdge> edges,
        int edgeIdx,
        bool sameSense)
    {
        _ = edges;
        regionLoops.Add([(edgeIdx, sameSense)]);
    }

    private static List<List<(int EdgeIdx, bool SameSense)>> ChainRegionEdges(
        List<List<(int EdgeIdx, bool SameSense)>> singleEdges,
        List<BRepEdge> edges)
    {
        var used = new bool[singleEdges.Count];
        var loops = new List<List<(int EdgeIdx, bool SameSense)>>();

        for (int i = 0; i < singleEdges.Count; i++)
        {
            if (used[i])
            {
                continue;
            }

            used[i] = true;
            (int eIdx, bool ss) = singleEdges[i][0];
            var loop = new List<(int EdgeIdx, bool SameSense)> { (eIdx, ss) };
            BRepEdge firstEdge = edges[eIdx];
            if (firstEdge.IsClosed)
            {
                loops.Add(loop);
                continue;
            }

            int startV = ss ? firstEdge.Verts[0] : firstEdge.Verts[^1];
            int curV = ss ? firstEdge.Verts[^1] : firstEdge.Verts[0];
            int guard = 0;
            while (curV != startV && guard++ < singleEdges.Count + 2)
            {
                bool found = false;
                for (int j = 0; j < singleEdges.Count; j++)
                {
                    if (used[j])
                    {
                        continue;
                    }

                    (int je, bool jss) = singleEdges[j][0];
                    BRepEdge jeObj = edges[je];
                    if (jeObj.IsClosed)
                    {
                        continue;
                    }

                    int jStart = jss ? jeObj.Verts[0] : jeObj.Verts[^1];
                    if (jStart == curV)
                    {
                        used[j] = true;
                        loop.Add((je, jss));
                        curV = jss ? jeObj.Verts[^1] : jeObj.Verts[0];
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    break;
                }
            }

            loops.Add(loop);
        }

        return loops;
    }

    private static (double MaxIn, double MaxOut) SurfaceValidationTol(AnalyticSurface s, double charLen)
    {
        double baseTol = 1e-4 * charLen;
        return s.Kind switch
        {
            AnalyticSurfaceKind.Plane => (baseTol, baseTol),
            AnalyticSurfaceKind.Cylinder or AnalyticSurfaceKind.Sphere => (System.Math.Max(baseTol, 0.036 * s.Radius), baseTol),
            AnalyticSurfaceKind.Cone => (System.Math.Max(baseTol, 0.036 * System.Math.Max(s.BaseRadius, charLen * 0.25 * System.Math.Sin(s.SemiAngle))), baseTol),
            AnalyticSurfaceKind.Torus => (System.Math.Max(baseTol, 0.036 * (s.MajorRadius + s.MinorRadius)), baseTol),
            _ => (baseTol, baseTol),
        };
    }

    private static bool TryInsertHe(SortedDictionary<ulong, int> map, int u, int v, int ti)
    {
        ulong key = PackDir(u, v);
        if (map.ContainsKey(key))
        {
            return false;
        }

        map[key] = ti;
        return true;
    }

    private static ulong PackDir(int u, int v) => ((ulong)(uint)u << 32) | (uint)v;

    private static int EmitLengthUnit(LengthUnit unit, Func<string, int> emit) =>
        unit switch
        {
            LengthUnit.Micrometer => emit("( LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT(.MICRO.,.METRE.) )"),
            LengthUnit.Millimeter => emit("( LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT(.MILLI.,.METRE.) )"),
            LengthUnit.Centimeter => emit("( LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT(.CENTI.,.METRE.) )"),
            LengthUnit.Meter => emit("( LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT($,.METRE.) )"),
            LengthUnit.Inch => EmitConversionLengthUnit("INCH", 25.4, emit),
            LengthUnit.Foot => EmitConversionLengthUnit("FOOT", 304.8, emit),
            _ => emit("( LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT($,.METRE.) )"),
        };

    private static int EmitConversionLengthUnit(string name, double millimeters, Func<string, int> emit)
    {
        int mmUnit = emit("( LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT(.MILLI.,.METRE.) )");
        int measure = emit(string.Create(CultureInfo.InvariantCulture,
            $"LENGTH_MEASURE_WITH_UNIT(LENGTH_MEASURE({millimeters:R}),#{mmUnit})"));
        int dimExp = emit("DIMENSIONAL_EXPONENTS(1.0,0.0,0.0,0.0,0.0,0.0,0.0)");
        return emit(string.Create(CultureInfo.InvariantCulture,
            $"( CONVERSION_BASED_UNIT('{name}',#{measure}) LENGTH_UNIT() NAMED_UNIT(#{dimExp}) )"));
    }

    private static string EscapeStepString(string s) => s.Replace("'", "''", StringComparison.Ordinal);

    private sealed record BRepEdge(List<int> Verts, bool IsClosed, int RegA, int RegB, int EdgeCurveId);

    private sealed class Writer(StringBuilder sb, int startId)
    {
        public int NextId { get; private set; } = startId;

        public int Emit(string entity)
        {
            int id = NextId++;
            sb.Append('#');
            sb.Append(id.ToString(CultureInfo.InvariantCulture));
            sb.Append('=');
            sb.Append(entity);
            sb.Append(";\n");
            return id;
        }

        public int Point(Vec3 p) => Emit(string.Create(
            CultureInfo.InvariantCulture,
            $"CARTESIAN_POINT('',({CleanZero(p.X):F8},{CleanZero(p.Y):F8},{CleanZero(p.Z):F8}))"));

        public int Direction(Vec3 d)
        {
            Vec3 u = d.LengthSquared > 1e-24 ? d.Normalized() : Vec3.UnitX;
            return Emit(string.Create(
                CultureInfo.InvariantCulture,
                $"DIRECTION('',({CleanZero(u.X):F8},{CleanZero(u.Y):F8},{CleanZero(u.Z):F8}))"));
        }

        public int Axis2(Vec3 origin, Vec3 axis, Vec3 refDir)
        {
            Vec3 a = axis.LengthSquared > 1e-24 ? axis.Normalized() : Vec3.UnitZ;
            Vec3 r = AnalyticSurface.OrthoRefDir(a, refDir);
            int pId = Point(origin);
            int aId = Direction(a);
            int rId = Direction(r);
            return Emit(string.Create(CultureInfo.InvariantCulture, $"AXIS2_PLACEMENT_3D('',#{pId},#{aId},#{rId})"));
        }

        public (int CpId, int VpId) VertexPoint(Vec3 p)
        {
            int cpId = Point(p);
            int vpId = Emit(string.Create(CultureInfo.InvariantCulture, $"VERTEX_POINT('',#{cpId})"));
            return (cpId, vpId);
        }

        public int Surface(AnalyticSurface s)
        {
            int ax = Axis2(s.Origin, s.Axis, s.RefDir);
            return s.Kind switch
            {
                AnalyticSurfaceKind.Plane => Emit(string.Create(CultureInfo.InvariantCulture, $"PLANE('',#{ax})")),
                AnalyticSurfaceKind.Cylinder => Emit(string.Create(CultureInfo.InvariantCulture, $"CYLINDRICAL_SURFACE('',#{ax},{s.Radius:F10})")),
                AnalyticSurfaceKind.Cone => Emit(string.Create(CultureInfo.InvariantCulture, $"CONICAL_SURFACE('',#{ax},{s.BaseRadius:F10},{s.SemiAngle:F10})")),
                AnalyticSurfaceKind.Sphere => Emit(string.Create(CultureInfo.InvariantCulture, $"SPHERICAL_SURFACE('',#{ax},{s.Radius:F10})")),
                AnalyticSurfaceKind.Torus => Emit(string.Create(CultureInfo.InvariantCulture, $"TOROIDAL_SURFACE('',#{ax},{s.MajorRadius:F10},{s.MinorRadius:F10})")),
                _ => throw new InvalidOperationException("Unsupported analytic surface kind."),
            };
        }

        public int Line(int cpStart, Vec3 pStart, Vec3 pEnd)
        {
            int dirId = Direction(pEnd - pStart);
            int vecId = Emit(string.Create(CultureInfo.InvariantCulture, $"VECTOR('',#{dirId},1.0)"));
            return Emit(string.Create(CultureInfo.InvariantCulture, $"LINE('',#{cpStart},#{vecId})"));
        }

        public int Circle(Vec3 center, Vec3 axis, Vec3 refDir, double radius)
        {
            int ax = Axis2(center, axis, refDir);
            return Emit(string.Create(CultureInfo.InvariantCulture, $"CIRCLE('',#{ax},{radius:F10})"));
        }

        public int Ellipse(Vec3 center, Vec3 axis, Vec3 majorDir, double semiMajor, double semiMinor)
        {
            int ax = Axis2(center, axis, majorDir);
            return Emit(string.Create(CultureInfo.InvariantCulture, $"ELLIPSE('',#{ax},{semiMajor:F10},{semiMinor:F10})"));
        }

        public int BSplinePolyline(Vec3[] pts, bool closed)
        {
            // Repeat endpoints if fewer than 4 points so cubic degree=3 is always valid.
            var ctrl = new List<Vec3>(System.Math.Max(pts.Length, 4));
            ctrl.AddRange(pts);
            while (ctrl.Count < 4)
            {
                ctrl.Insert(ctrl.Count - 1, Vec3.Lerp(ctrl[0], ctrl[^1], 0.5));
            }

            var cpList = new StringBuilder();
            for (int i = 0; i < ctrl.Count; i++)
            {
                if (i > 0) cpList.Append(',');
                cpList.Append('#');
                cpList.Append(Point(ctrl[i]).ToString(CultureInfo.InvariantCulture));
            }

            int n = ctrl.Count;
            int interior = n - 4;
            var mults = new StringBuilder();
            var knots = new StringBuilder();
            mults.Append('4');
            knots.Append("0.0");
            for (int i = 1; i <= interior; i++)
            {
                mults.Append(",1");
                knots.Append(',');
                knots.Append((i / (double)(interior + 1)).ToString("F10", CultureInfo.InvariantCulture));
            }

            mults.Append(",4");
            knots.Append(",1.0");
            string flag = closed ? ".T." : ".F.";
            return Emit($"B_SPLINE_CURVE_WITH_KNOTS('',3,({cpList}),.UNSPECIFIED.,{flag},.F.,({mults}),({knots}),.UNSPECIFIED.)");
        }

        public int OrientedEdge(int ecId, bool sameSense) =>
            Emit(string.Create(CultureInfo.InvariantCulture, $"ORIENTED_EDGE('',*,*,#{ecId},{(sameSense ? ".T." : ".F.")})"));

        public int EdgeLoop(List<int> oeIds)
        {
            var list = new StringBuilder();
            for (int i = 0; i < oeIds.Count; i++)
            {
                if (i > 0) list.Append(',');
                list.Append('#');
                list.Append(oeIds[i].ToString(CultureInfo.InvariantCulture));
            }

            return Emit($"EDGE_LOOP('',({list}))");
        }

        public int FaceBound(int loopId, bool outer) =>
            Emit(string.Create(CultureInfo.InvariantCulture, $"{(outer ? "FACE_OUTER_BOUND" : "FACE_BOUND")}('',#{loopId},.T.)"));

        public int AdvancedFace(List<int> boundIds, int surfId, bool sameSense)
        {
            var list = new StringBuilder();
            for (int i = 0; i < boundIds.Count; i++)
            {
                if (i > 0) list.Append(',');
                list.Append('#');
                list.Append(boundIds[i].ToString(CultureInfo.InvariantCulture));
            }

            return Emit($"ADVANCED_FACE('',({list}),#{surfId},{(sameSense ? ".T." : ".F.")})");
        }

        private static double CleanZero(double x) => System.Math.Abs(x) < 1e-13 ? 0.0 : x;
    }
}
