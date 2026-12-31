using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Cad.Nurbs;
using Sculta.Kernel.Invariants;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.Cad.StepImport;

/// <summary>RGB color extracted from STEP AP214 <c>COLOUR_RGB</c> / <c>STYLED_ITEM</c>.</summary>
public sealed record StepColor(string Name, double[] Rgb);

/// <summary>One node in the STEP <c>PRODUCT</c> / <c>NEXT_ASSEMBLY_USAGE_OCCURRENCE</c> tree.</summary>
public sealed record StepAssemblyNode(string Parent, string Child, string InstanceName);

/// <summary>Summary of one <c>MANIFOLD_SOLID_BREP</c> solid in a STEP file.</summary>
public sealed record StepSolidSummary(
    string Name,
    int FaceCount,
    SortedDictionary<string, int> Surfaces,
    SortedDictionary<string, int> Curves,
    StepColor? Color);

/// <summary>Complete structural summary returned by <see cref="StepImporter.InspectBytes"/>.</summary>
public sealed record StepDocumentSummary(
    string Schema,
    string Unit,
    int EntityCount,
    ImmutableArray<string> Products,
    ImmutableArray<StepAssemblyNode> Assembly,
    ImmutableArray<StepColor> Colors,
    ImmutableArray<StepSolidSummary> Solids,
    SortedDictionary<string, int> TotalSurfaces,
    SortedDictionary<string, int> TotalCurves);

/// <summary>Result of <see cref="StepImporter.ImportBytes"/>: a Sculta scene plus STEP metadata and defects.</summary>
public sealed record StepImportedScene(
    StepDocumentSummary Summary,
    ModelingScene Scene,
    SortedDictionary<string, int> SkippedFaces,
    ImmutableArray<string> OpenParts)
{
    public bool IsWatertight => SkippedFaces.Count == 0 && OpenParts.Length == 0;

    public string? DefectSummary()
    {
        var notes = new List<string>(2);
        if (SkippedFaces.Count > 0)
        {
            int total = 0;
            var kinds = new List<string>(SkippedFaces.Count);
            foreach (KeyValuePair<string, int> kv in SkippedFaces)
            {
                total += kv.Value;
                kinds.Add(string.Create(CultureInfo.InvariantCulture, $"{kv.Key}={kv.Value}"));
            }

            notes.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{total} face(s) not tessellated ({string.Join(", ", kinds)})"));
        }

        if (OpenParts.Length > 0)
        {
            notes.Add($"non-watertight part(s): {string.Join(", ", OpenParts)}");
        }

        return notes.Count > 0 ? string.Join("; ", notes) : null;
    }
}

/// <summary>
/// Pure-C# ISO 10303-21 STEP AP203/AP214/AP242 parser, inspector, and analytic importer.
/// Preserves <see cref="AnalyticSurface"/> provenance on tessellated faces.
/// Port of <c>sculta-cad/src/step_import.rs</c>.
/// </summary>
public static class StepImporter
{
    private static readonly MeshInvariantsVerifier Verifier = new();
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static StepDocumentSummary InspectBytes(ReadOnlySpan<byte> bytes)
    {
        string text = DecodeUtf8(bytes);
        ParsedStep doc = ParsedStep.Parse(text);
        return doc.Summarize();
    }

    public static StepImportedScene ImportBytes(ReadOnlySpan<byte> bytes)
    {
        string text = DecodeUtf8(bytes);
        ParsedStep doc = ParsedStep.Parse(text);
        StepDocumentSummary summary = doc.Summarize();
        var skippedFaces = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var openParts = new List<string>();
        ModelingScene scene = doc.BuildScene(skippedFaces, openParts);
        return new StepImportedScene(summary, scene, skippedFaces, ImmutableArray.CreateRange(openParts));
    }

    private static string DecodeUtf8(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw CadException.StepParse($"STEP input is not valid UTF-8: {ex.Message}", ex);
        }
    }

    private readonly record struct RawEntity(string Kind, string Args);
    private readonly record struct ParsedAdvancedFace(List<(int BoundId, bool IsOuter)> Bounds, int SurfId, bool SameSense);
    private readonly record struct ConicFrame(Vec3 Center, Vec3 XAx, Vec3 YAx, double Ra, double Rb);
    private readonly record struct StepBand(SurfaceRef SurfaceRef, ushort MatId, uint OpId, string Tag);

    private sealed class ParsedStep
    {
        public string Schema { get; }
        public LengthUnit Unit { get; }
        public SortedDictionary<int, RawEntity> Entities { get; }

        private ParsedStep(string schema, LengthUnit unit, SortedDictionary<int, RawEntity> entities)
        {
            Schema = schema;
            Unit = unit;
            Entities = entities;
        }

        public static ParsedStep Parse(string text)
        {
            string stripped = StripStepComments(text);
            int dataIdx = stripped.IndexOf("DATA;", StringComparison.Ordinal);
            if (!stripped.Contains("ISO-10303-21", StringComparison.Ordinal) || dataIdx < 0)
            {
                throw CadException.StepParse("missing ISO-10303-21 header or DATA section");
            }

            string schema = ExtractHeaderSchema(stripped) ?? "UNKNOWN";
            string dataBody = stripped[(dataIdx + 5)..];
            int endIdx = dataBody.IndexOf("ENDSEC;", StringComparison.Ordinal);
            string dataSection = endIdx >= 0 ? dataBody[..endIdx] : dataBody;

            var entities = new SortedDictionary<int, RawEntity>();
            foreach (string stmt in SplitStepStatements(dataSection))
            {
                string trimmed = stmt.Trim();
                if (!trimmed.StartsWith('#'))
                {
                    continue;
                }

                int eq = trimmed.IndexOf('=');
                if (eq <= 1)
                {
                    continue;
                }

                if (!int.TryParse(trimmed[1..eq].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int id))
                {
                    continue;
                }

                string rhs = trimmed[(eq + 1)..].Trim();
                if (rhs.StartsWith('('))
                {
                    entities[id] = new RawEntity("COMPLEX", rhs);
                }
                else
                {
                    int open = rhs.IndexOf('(');
                    if (open >= 0)
                    {
                        string kind = rhs[..open].Trim().ToUpperInvariant();
                        string args = rhs[(open + 1)..].Trim();
                        if (args.EndsWith(')'))
                        {
                            args = args[..^1];
                        }

                        entities[id] = new RawEntity(kind, args);
                    }
                }
            }

            if (entities.Count == 0)
            {
                throw CadException.StepParse("no entities found in DATA section");
            }

            LengthUnit unit = DetectStepUnit(entities);
            return new ParsedStep(schema, unit, entities);
        }

        public StepDocumentSummary Summarize()
        {
            var products = ImmutableArray.CreateBuilder<string>();
            var prodById = new SortedDictionary<int, string>();
            var pdfToProd = new SortedDictionary<int, int>();
            var pdToProd = new SortedDictionary<int, int>();

            foreach (KeyValuePair<int, RawEntity> kv in Entities)
            {
                if (string.Equals(kv.Value.Kind, "PRODUCT", StringComparison.Ordinal))
                {
                    List<string> parts = SplitTopLevel(kv.Value.Args);
                    string name = parts.Count > 0 ? UnquoteStep(parts[0]) : string.Empty;
                    if (string.IsNullOrEmpty(name))
                    {
                        name = string.Create(CultureInfo.InvariantCulture, $"product_{kv.Key}");
                    }

                    prodById[kv.Key] = name;
                    products.Add(name);
                }
            }

            foreach (KeyValuePair<int, RawEntity> kv in Entities)
            {
                if (kv.Value.Kind is "PRODUCT_DEFINITION_FORMATION" or "PRODUCT_DEFINITION_FORMATION_WITH_SPECIFIED_SOURCE")
                {
                    List<string> parts = SplitTopLevel(kv.Value.Args);
                    if (parts.Count > 2 && TryParseRef(parts[2], out int pid))
                    {
                        pdfToProd[kv.Key] = pid;
                    }
                }
            }

            foreach (KeyValuePair<int, RawEntity> kv in Entities)
            {
                if (string.Equals(kv.Value.Kind, "PRODUCT_DEFINITION", StringComparison.Ordinal))
                {
                    List<string> parts = SplitTopLevel(kv.Value.Args);
                    if (parts.Count > 2 && TryParseRef(parts[2], out int pdfId) && pdfToProd.TryGetValue(pdfId, out int pid))
                    {
                        pdToProd[kv.Key] = pid;
                    }
                }
            }

            var assembly = ImmutableArray.CreateBuilder<StepAssemblyNode>();
            foreach (RawEntity ent in Entities.Values)
            {
                if (string.Equals(ent.Kind, "NEXT_ASSEMBLY_USAGE_OCCURRENCE", StringComparison.Ordinal))
                {
                    List<string> parts = SplitTopLevel(ent.Args);
                    string inst = parts.Count > 1 ? UnquoteStep(parts[1]) : (parts.Count > 0 ? UnquoteStep(parts[0]) : string.Empty);
                    string parentName = parts.Count > 3 && TryParseRef(parts[3], out int ppd) && pdToProd.TryGetValue(ppd, out int ppid) && prodById.TryGetValue(ppid, out string? pn)
                        ? pn
                        : string.Empty;
                    string childName = parts.Count > 4 && TryParseRef(parts[4], out int cpd) && pdToProd.TryGetValue(cpd, out int cpid) && prodById.TryGetValue(cpid, out string? cn)
                        ? cn
                        : string.Empty;
                    assembly.Add(new StepAssemblyNode(parentName, childName, inst));
                }
            }

            SortedDictionary<int, StepColor> itemColors = ExtractItemColors();
            var uniqueColors = new List<StepColor>();
            foreach (StepColor c in itemColors.Values)
            {
                bool dup = false;
                for (int i = 0; i < uniqueColors.Count; i++)
                {
                    StepColor u = uniqueColors[i];
                    if (string.Equals(u.Name, c.Name, StringComparison.Ordinal) &&
                        Math.Abs(u.Rgb[0] - c.Rgb[0]) < 1e-4 &&
                        Math.Abs(u.Rgb[1] - c.Rgb[1]) < 1e-4 &&
                        Math.Abs(u.Rgb[2] - c.Rgb[2]) < 1e-4)
                    {
                        dup = true;
                        break;
                    }
                }

                if (!dup)
                {
                    uniqueColors.Add(c);
                }
            }

            var solids = ImmutableArray.CreateBuilder<StepSolidSummary>();
            var totalSurfaces = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var totalCurves = new SortedDictionary<string, int>(StringComparer.Ordinal);

            foreach (KeyValuePair<int, RawEntity> kv in Entities)
            {
                if (!string.Equals(kv.Value.Kind, "MANIFOLD_SOLID_BREP", StringComparison.Ordinal))
                {
                    continue;
                }

                List<string> parts = SplitTopLevel(kv.Value.Args);
                string name = parts.Count > 0 ? UnquoteStep(parts[0]) : string.Empty;
                if (string.IsNullOrEmpty(name))
                {
                    name = string.Create(CultureInfo.InvariantCulture, $"solid_{kv.Key}");
                }

                if (parts.Count <= 1 || !TryParseRef(parts[1], out int shellId))
                {
                    continue;
                }

                List<int> faceIds = ShellFaces(shellId);
                var surfs = new SortedDictionary<string, int>(StringComparer.Ordinal);
                var curves = new SortedDictionary<string, int>(StringComparer.Ordinal);
                var seenEdges = new HashSet<int>();

                foreach (int fid in faceIds)
                {
                    if (ParseAdvancedFace(fid) is ParsedAdvancedFace af)
                    {
                        string sname = SurfaceKindName(af.SurfId);
                        Increment(surfs, sname);
                        Increment(totalSurfaces, sname);
                        foreach ((int bid, _) in af.Bounds)
                        {
                            foreach ((int ecId, _) in BoundEdges(bid))
                            {
                                if (seenEdges.Add(ecId) && ParseEdgeCurve(ecId) is (_, _, int cid))
                                {
                                    string cname = CurveKindName(cid);
                                    Increment(curves, cname);
                                    Increment(totalCurves, cname);
                                }
                            }
                        }
                    }
                }

                itemColors.TryGetValue(kv.Key, out StepColor? color);
                if (color is null && faceIds.Count > 0)
                {
                    itemColors.TryGetValue(faceIds[0], out color);
                }

                solids.Add(new StepSolidSummary(name, faceIds.Count, surfs, curves, color));
            }

            return new StepDocumentSummary(
                Schema,
                Unit.ShortCode,
                Entities.Count,
                products.ToImmutable(),
                assembly.ToImmutable(),
                ImmutableArray.CreateRange(uniqueColors),
                solids.ToImmutable(),
                totalSurfaces,
                totalCurves);
        }

        public ModelingScene BuildScene(SortedDictionary<string, int> skippedFaces, List<string> openParts)
        {
            SortedDictionary<int, StepColor> itemColors = ExtractItemColors();
            var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = false });
            scene.Unit = Unit;

            int added = 0;
            foreach (KeyValuePair<int, RawEntity> kv in Entities)
            {
                if (!string.Equals(kv.Value.Kind, "MANIFOLD_SOLID_BREP", StringComparison.Ordinal))
                {
                    continue;
                }

                List<string> parts = SplitTopLevel(kv.Value.Args);
                string name = parts.Count > 0 ? UnquoteStep(parts[0]) : string.Empty;
                if (string.IsNullOrEmpty(name))
                {
                    name = string.Create(CultureInfo.InvariantCulture, $"solid_{kv.Key}");
                }

                if (scene.TryGetPart(name, out _))
                {
                    name = string.Create(CultureInfo.InvariantCulture, $"{name}_{kv.Key}");
                }

                if (parts.Count <= 1 || !TryParseRef(parts[1], out int shellId))
                {
                    openParts.Add(name);
                    continue;
                }

                PolyMesh mesh = TessellateSolid(kv.Key, shellId, itemColors, skippedFaces);
                if (mesh.Faces.Length == 0)
                {
                    openParts.Add(name);
                    continue;
                }

                scene.PutPart(name, mesh);
                MeshInvariants inv = Verifier.Compute(mesh);
                if (!inv.PassesStrictGate)
                {
                    openParts.Add(name);
                }

                added++;
            }

            if (added == 0)
            {
                foreach (KeyValuePair<int, RawEntity> kv in Entities)
                {
                    if (string.Equals(kv.Value.Kind, "B_SPLINE_SURFACE_WITH_KNOTS", StringComparison.Ordinal) ||
                        (string.Equals(kv.Value.Kind, "COMPLEX", StringComparison.Ordinal) &&
                         kv.Value.Args.Contains("B_SPLINE_SURFACE_WITH_KNOTS", StringComparison.Ordinal)))
                    {
                        NurbsSurface? nurbs = ParseNurbsSurface(kv.Key);
                        if (nurbs is not null)
                        {
                            PolyMesh mesh = nurbs.Tessellate(NurbsTessOptions.Default);
                            scene.PutPart(string.Create(CultureInfo.InvariantCulture, $"nurbs_{kv.Key}"), mesh);
                            added++;
                        }
                    }
                }
            }

            if (added == 0)
            {
                throw CadException.StepParse("STEP file contained no importable solids or surfaces");
            }

            return scene;
        }

        private PolyMesh TessellateSolid(
            int msbId,
            int shellId,
            SortedDictionary<int, StepColor> itemColors,
            SortedDictionary<string, int> skippedFaces)
        {
            var builder = new PolyMeshBuilder();
            var matCache = new Dictionary<string, ushort>(StringComparer.Ordinal);

            ushort GetMat(StepColor? col)
            {
                if (col is null)
                {
                    return 0;
                }

                string key = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{col.Name}:{col.Rgb[0]:F4},{col.Rgb[1]:F4},{col.Rgb[2]:F4}");
                if (matCache.TryGetValue(key, out ushort existing))
                {
                    return existing;
                }

                ushort id = builder.AddMaterial(new MaterialDescriptor
                {
                    Name = string.IsNullOrEmpty(col.Name)
                        ? string.Create(CultureInfo.InvariantCulture, $"step_mat_{matCache.Count}")
                        : col.Name,
                    Color = new ColorRgba((float)col.Rgb[0], (float)col.Rgb[1], (float)col.Rgb[2], 1.0f),
                    Metallic = 0.25f,
                    Roughness = 0.45f,
                });
                matCache[key] = id;
                return id;
            }

            itemColors.TryGetValue(msbId, out StepColor? solidColor);
            if (solidColor is not null)
            {
                _ = GetMat(solidColor);
            }

            List<int> faceIds = ShellFaces(shellId);
            for (int fiIdx = 0; fiIdx < faceIds.Count; fiIdx++)
            {
                int fid = faceIds[fiIdx];
                if (ParseAdvancedFace(fid) is not ParsedAdvancedFace af)
                {
                    string kind = Entities.TryGetValue(fid, out RawEntity raw) ? raw.Kind : "Unknown";
                    Increment(skippedFaces, kind);
                    continue;
                }

                int facesBefore = builder.FaceCount;
                itemColors.TryGetValue(fid, out StepColor? faceColor);
                ushort matId = GetMat(faceColor ?? solidColor);
                uint opId = (uint)fiIdx + 1;

                AnalyticSurface? surf = ParseAnalyticSurface(af.SurfId);
                if (surf is not null)
                {
                    uint sId = builder.AddSurface(surf);
                    var sr = new SurfaceRef(sId, af.SameSense);
                    List<(List<Vec3> Pts, bool IsOuter)> loops = CollectFaceLoops(af.Bounds);

                    switch (surf.Kind)
                    {
                        case AnalyticSurfaceKind.Plane:
                        {
                            Vec3 effN = af.SameSense ? surf.Axis : -surf.Axis;
                            TessellatePlanarFace(builder, surf.Origin, effN, loops, sr, matId, opId);
                            break;
                        }
                        case AnalyticSurfaceKind.Cylinder:
                            TessellateCylinderFace(
                                builder,
                                surf.Origin,
                                surf.Axis,
                                surf.Radius,
                                loops,
                                new StepBand(sr, matId, opId, "step_cyl"));
                            break;
                        case AnalyticSurfaceKind.Cone:
                            TessellateConeFace(
                                builder,
                                surf.Origin,
                                surf.Axis,
                                surf.BaseRadius,
                                surf.SemiAngle,
                                loops,
                                new StepBand(sr, matId, opId, "step_cone"));
                            break;
                        case AnalyticSurfaceKind.Sphere:
                            TessellateSphereFace(
                                builder,
                                surf.Origin,
                                surf.Axis,
                                surf.RefDir,
                                surf.Radius,
                                loops,
                                new StepBand(sr, matId, opId, "step_sphere"));
                            break;
                        case AnalyticSurfaceKind.Torus:
                            TessellateTorusFace(
                                builder,
                                surf.Origin,
                                surf.Axis,
                                surf.RefDir,
                                surf.MajorRadius,
                                surf.MinorRadius,
                                af.SameSense,
                                loops,
                                sr,
                                matId,
                                opId);
                            break;
                    }
                }
                else
                {
                    NurbsSurface? nurbs = ParseNurbsSurface(af.SurfId);
                    if (nurbs is not null)
                    {
                        PolyMesh patch = nurbs.Tessellate(new NurbsTessOptions(16, 16, opId));
                        int vOff = builder.VertexCount;
                        foreach (Vec3 v in patch.Vertices)
                        {
                            builder.AddVertex(v);
                        }

                        var idxBuf = new List<int>(4);
                        foreach (Face pf in patch.Faces)
                        {
                            idxBuf.Clear();
                            for (int k = 0; k < pf.VertexIndices.Length; k++)
                            {
                                idxBuf.Add(pf.VertexIndices[k] + vOff);
                            }

                            if (!af.SameSense)
                            {
                                idxBuf.Reverse();
                            }

                            builder.AddFace(idxBuf.ToArray(), opId, "nurbs", matId);
                        }
                    }
                }

                if (builder.FaceCount == facesBefore)
                {
                    Increment(skippedFaces, SurfaceKindName(af.SurfId));
                }
            }

            PolyMesh built = builder.Build();
            if (built.Vertices.Length == 0)
            {
                return built;
            }

            double diag = built.Bounds.Size.Length;
            double weldEps = Math.Clamp(diag * 1e-6, 1e-9, 1e-4);
            return WeldAndClean(built, weldEps);
        }

        private SortedDictionary<int, StepColor> ExtractItemColors()
        {
            var colourRgb = new SortedDictionary<int, StepColor>();
            foreach (KeyValuePair<int, RawEntity> kv in Entities)
            {
                if (!string.Equals(kv.Value.Kind, "COLOUR_RGB", StringComparison.Ordinal))
                {
                    continue;
                }

                List<string> parts = SplitTopLevel(kv.Value.Args);
                if (parts.Count >= 4 &&
                    TryParseDouble(parts[1], out double r) &&
                    TryParseDouble(parts[2], out double g) &&
                    TryParseDouble(parts[3], out double b))
                {
                    colourRgb[kv.Key] = new StepColor(
                        UnquoteStep(parts[0]),
                        [Math.Clamp(r, 0.0, 1.0), Math.Clamp(g, 0.0, 1.0), Math.Clamp(b, 0.0, 1.0)]);
                }
            }

            var psaColor = new SortedDictionary<int, StepColor>();
            foreach (KeyValuePair<int, RawEntity> kv in Entities)
            {
                if (string.Equals(kv.Value.Kind, "PRESENTATION_STYLE_ASSIGNMENT", StringComparison.Ordinal))
                {
                    StepColor? col = FindColorRecursive(kv.Key, colourRgb, 0);
                    if (col is not null)
                    {
                        psaColor[kv.Key] = col;
                    }
                }
            }

            var output = new SortedDictionary<int, StepColor>();
            foreach (RawEntity ent in Entities.Values)
            {
                if (!string.Equals(ent.Kind, "STYLED_ITEM", StringComparison.Ordinal))
                {
                    continue;
                }

                List<string> parts = SplitTopLevel(ent.Args);
                if (parts.Count < 3 || !TryParseRef(parts[2], out int targetId))
                {
                    continue;
                }

                foreach (int sr in ParseRefList(parts[1]))
                {
                    if (!psaColor.TryGetValue(sr, out StepColor? col))
                    {
                        col = FindColorRecursive(sr, colourRgb, 0);
                    }

                    if (col is not null)
                    {
                        output[targetId] = col;
                        break;
                    }
                }
            }

            return output;
        }

        private StepColor? FindColorRecursive(int id, SortedDictionary<int, StepColor> colours, int depth)
        {
            if (depth > 8)
            {
                return null;
            }

            if (colours.TryGetValue(id, out StepColor? c))
            {
                return c;
            }

            if (!Entities.TryGetValue(id, out RawEntity ent))
            {
                return null;
            }

            foreach (int child in ExtractAllRefs(ent.Args))
            {
                StepColor? found = FindColorRecursive(child, colours, depth + 1);
                if (found is not null)
                {
                    return found;
                }
            }

            return null;
        }

        private List<int> ShellFaces(int shellId)
        {
            if (!Entities.TryGetValue(shellId, out RawEntity ent))
            {
                return [];
            }

            List<string> parts = SplitTopLevel(ent.Args);
            return parts.Count > 1 ? ParseRefList(parts[1]) : [];
        }

        private ParsedAdvancedFace? ParseAdvancedFace(int fid)
        {
            if (!Entities.TryGetValue(fid, out RawEntity ent) ||
                !string.Equals(ent.Kind, "ADVANCED_FACE", StringComparison.Ordinal))
            {
                return null;
            }

            List<string> parts = SplitTopLevel(ent.Args);
            if (parts.Count < 4 || !TryParseRef(parts[2], out int surfId))
            {
                return null;
            }

            List<int> boundRefs = ParseRefList(parts[1]);
            var bounds = new List<(int, bool)>(boundRefs.Count);
            foreach (int bid in boundRefs)
            {
                bool isOuter = Entities.TryGetValue(bid, out RawEntity bent) &&
                               string.Equals(bent.Kind, "FACE_OUTER_BOUND", StringComparison.Ordinal);
                bounds.Add((bid, isOuter));
            }

            bool sameSense = ParseBool(parts[3]) ?? true;
            return new ParsedAdvancedFace(bounds, surfId, sameSense);
        }

        private List<(int EdgeCurveId, bool SameSense)> BoundEdges(int boundId)
        {
            if (!Entities.TryGetValue(boundId, out RawEntity bent))
            {
                return [];
            }

            List<string> bparts = SplitTopLevel(bent.Args);
            if (bparts.Count <= 1 || !TryParseRef(bparts[1], out int loopId))
            {
                return [];
            }

            bool boundSense = bparts.Count > 2 ? (ParseBool(bparts[2]) ?? true) : true;
            if (!Entities.TryGetValue(loopId, out RawEntity lent) ||
                !string.Equals(lent.Kind, "EDGE_LOOP", StringComparison.Ordinal))
            {
                return [];
            }

            List<string> lparts = SplitTopLevel(lent.Args);
            List<int> oeRefs = lparts.Count > 1 ? ParseRefList(lparts[1]) : [];
            var edges = new List<(int, bool)>(oeRefs.Count);
            foreach (int oeId in oeRefs)
            {
                if (Entities.TryGetValue(oeId, out RawEntity oent) &&
                    string.Equals(oent.Kind, "ORIENTED_EDGE", StringComparison.Ordinal))
                {
                    List<string> op = SplitTopLevel(oent.Args);
                    if (op.Count > 3 && TryParseRef(op[3], out int ecId))
                    {
                        bool ss = op.Count > 4 ? (ParseBool(op[4]) ?? true) : true;
                        edges.Add((ecId, ss == boundSense));
                    }
                }
            }

            if (!boundSense)
            {
                edges.Reverse();
            }

            return edges;
        }

        private (int Vp0, int Vp1, int CurveId)? ParseEdgeCurve(int ecId)
        {
            if (!Entities.TryGetValue(ecId, out RawEntity ent) ||
                !string.Equals(ent.Kind, "EDGE_CURVE", StringComparison.Ordinal))
            {
                return null;
            }

            List<string> parts = SplitTopLevel(ent.Args);
            if (parts.Count < 4)
            {
                return null;
            }

            if (TryParseRef(parts[1], out int vp0) &&
                TryParseRef(parts[2], out int vp1) &&
                TryParseRef(parts[3], out int cid))
            {
                return (vp0, vp1, cid);
            }

            return null;
        }

        private List<(List<Vec3> Pts, bool IsOuter)> CollectFaceLoops(List<(int BoundId, bool IsOuter)> bounds)
        {
            var output = new List<(List<Vec3>, bool)>(bounds.Count);
            foreach ((int bid, bool isOuter) in bounds)
            {
                var pts = new List<Vec3>();
                foreach ((int ecId, bool ss) in BoundEdges(bid))
                {
                    foreach (Vec3 p in SampleEdgeCurve(ecId, ss))
                    {
                        if (pts.Count == 0 || (p - pts[^1]).Length > 1e-7)
                        {
                            pts.Add(p);
                        }
                    }
                }

                if (pts.Count >= 2 && (pts[0] - pts[^1]).Length <= 1e-7)
                {
                    pts.RemoveAt(pts.Count - 1);
                }

                if (pts.Count >= 3)
                {
                    output.Add((pts, isOuter));
                }
            }

            return output;
        }

        private List<Vec3> SampleEdgeCurve(int ecId, bool sameSense)
        {
            if (ParseEdgeCurve(ecId) is not (int vp0, int vp1, int cid))
            {
                return [];
            }

            Vec3? p0 = VertexPoint(vp0);
            Vec3? p1 = VertexPoint(vp1);
            if (p0 is null || p1 is null)
            {
                return [];
            }

            Vec3 start = sameSense ? p0.Value : p1.Value;
            Vec3 end = sameSense ? p1.Value : p0.Value;

            if (!Entities.TryGetValue(cid, out RawEntity cent))
            {
                return [start, end];
            }

            switch (cent.Kind)
            {
                case "LINE":
                    return [start, end];
                case "CIRCLE":
                {
                    List<string> parts = SplitTopLevel(cent.Args);
                    if (parts.Count < 3 ||
                        !TryParseRef(parts[1], out int axId) ||
                        !TryParseDouble(parts[2], out double r) ||
                        TryAxis2(axId) is not (Vec3 c, Vec3 z, Vec3 x))
                    {
                        return [start, end];
                    }

                    Vec3 y = z.Cross(x).Normalized();
                    return SampleConicArc(new ConicFrame(c, x, y, r, r), start, end, sameSense, 24);
                }
                case "ELLIPSE":
                {
                    List<string> parts = SplitTopLevel(cent.Args);
                    if (parts.Count < 4 ||
                        !TryParseRef(parts[1], out int axId) ||
                        !TryParseDouble(parts[2], out double a) ||
                        !TryParseDouble(parts[3], out double b) ||
                        TryAxis2(axId) is not (Vec3 c, Vec3 z, Vec3 x))
                    {
                        return [start, end];
                    }

                    Vec3 y = z.Cross(x).Normalized();
                    return SampleConicArc(new ConicFrame(c, x, y, a, b), start, end, sameSense, 24);
                }
                case "B_SPLINE_CURVE_WITH_KNOTS":
                {
                    List<string> parts = SplitTopLevel(cent.Args);
                    List<int> ctrlRefs = parts.Count > 2 ? ParseRefList(parts[2]) : [];
                    var pts = new List<Vec3>(ctrlRefs.Count);
                    foreach (int pid in ctrlRefs)
                    {
                        Vec3? cp = CartesianPoint(pid);
                        if (cp is not null)
                        {
                            pts.Add(cp.Value);
                        }
                    }

                    if (!sameSense)
                    {
                        pts.Reverse();
                    }

                    return pts.Count >= 2 ? pts : [start, end];
                }
                default:
                    return [start, end];
            }
        }

        private string SurfaceKindName(int surfId)
        {
            if (!Entities.TryGetValue(surfId, out RawEntity ent))
            {
                return "Unknown";
            }

            if (string.Equals(ent.Kind, "COMPLEX", StringComparison.Ordinal) &&
                ent.Args.Contains("B_SPLINE_SURFACE", StringComparison.Ordinal))
            {
                return "BSplineSurface";
            }

            return ent.Kind switch
            {
                "PLANE" => "Plane",
                "CYLINDRICAL_SURFACE" => "Cylinder",
                "CONICAL_SURFACE" => "Cone",
                "SPHERICAL_SURFACE" => "Sphere",
                "TOROIDAL_SURFACE" => "Torus",
                "B_SPLINE_SURFACE_WITH_KNOTS" => "BSplineSurface",
                _ => ent.Kind,
            };
        }

        private string CurveKindName(int cid)
        {
            if (!Entities.TryGetValue(cid, out RawEntity ent))
            {
                return "Unknown";
            }

            return ent.Kind switch
            {
                "LINE" => "Line",
                "CIRCLE" => "Circle",
                "ELLIPSE" => "Ellipse",
                "B_SPLINE_CURVE_WITH_KNOTS" => "BSpline",
                _ => ent.Kind,
            };
        }

        private AnalyticSurface? ParseAnalyticSurface(int id)
        {
            if (!Entities.TryGetValue(id, out RawEntity ent))
            {
                return null;
            }

            List<string> parts = SplitTopLevel(ent.Args);
            if (parts.Count < 2 || !TryParseRef(parts[1], out int axId))
            {
                return null;
            }

            if (TryAxis2(axId) is not (Vec3 origin, Vec3 axis, Vec3 refDir))
            {
                return null;
            }

            return ent.Kind switch
            {
                "PLANE" => new AnalyticSurface(AnalyticSurfaceKind.Plane, origin, axis, refDir, 0.0, 0.0),
                "CYLINDRICAL_SURFACE" when parts.Count > 2 && TryParseDouble(parts[2], out double r) =>
                    new AnalyticSurface(AnalyticSurfaceKind.Cylinder, origin, axis, refDir, r, 0.0),
                "CONICAL_SURFACE" when parts.Count > 3 &&
                    TryParseDouble(parts[2], out double br) &&
                    TryParseDouble(parts[3], out double sa) =>
                    new AnalyticSurface(AnalyticSurfaceKind.Cone, origin, axis, refDir, br, sa),
                "SPHERICAL_SURFACE" when parts.Count > 2 && TryParseDouble(parts[2], out double sr) =>
                    new AnalyticSurface(AnalyticSurfaceKind.Sphere, origin, axis, refDir, sr, 0.0),
                "TOROIDAL_SURFACE" when parts.Count > 3 &&
                    TryParseDouble(parts[2], out double maj) &&
                    TryParseDouble(parts[3], out double min) =>
                    new AnalyticSurface(AnalyticSurfaceKind.Torus, origin, axis, refDir, maj, min),
                _ => null,
            };
        }

        private NurbsSurface? ParseNurbsSurface(int id)
        {
            if (!Entities.TryGetValue(id, out RawEntity ent) ||
                !string.Equals(ent.Kind, "B_SPLINE_SURFACE_WITH_KNOTS", StringComparison.Ordinal))
            {
                return null;
            }

            List<string> parts = SplitTopLevel(ent.Args);
            if (parts.Count < 12)
            {
                return null;
            }

            if (!int.TryParse(parts[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int degU) ||
                !int.TryParse(parts[2].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int degV))
            {
                return null;
            }

            List<List<int>> rows = ParseNestedRefLists(parts[3]);
            var ctrlPts = new Vec3[rows.Count][];
            for (int i = 0; i < rows.Count; i++)
            {
                var pts = new List<Vec3>(rows[i].Count);
                foreach (int pid in rows[i])
                {
                    Vec3? cp = CartesianPoint(pid);
                    if (cp is not null)
                    {
                        pts.Add(cp.Value);
                    }
                }

                if (pts.Count == 0)
                {
                    return null;
                }

                ctrlPts[i] = pts.ToArray();
            }

            List<int> multsU = ParseIntList(parts[8]);
            List<int> multsV = ParseIntList(parts[9]);
            List<double> knotsU = ParseDoubleList(parts[10]);
            List<double> knotsV = ParseDoubleList(parts[11]);
            try
            {
                return NurbsSurface.FromStepKnots(degU, degV, multsU, knotsU, multsV, knotsV, ctrlPts);
            }
            catch (CadException)
            {
                return null;
            }
        }

        private Vec3? CartesianPoint(int id)
        {
            if (!Entities.TryGetValue(id, out RawEntity ent) ||
                !string.Equals(ent.Kind, "CARTESIAN_POINT", StringComparison.Ordinal))
            {
                return null;
            }

            List<string> parts = SplitTopLevel(ent.Args);
            if (parts.Count < 2)
            {
                return null;
            }

            List<double> coords = ParseDoubleList(parts[1]);
            return coords.Count >= 3 ? new Vec3(coords[0], coords[1], coords[2]) : null;
        }

        private Vec3? Direction(int id)
        {
            if (!Entities.TryGetValue(id, out RawEntity ent) ||
                !string.Equals(ent.Kind, "DIRECTION", StringComparison.Ordinal))
            {
                return null;
            }

            List<string> parts = SplitTopLevel(ent.Args);
            if (parts.Count < 2)
            {
                return null;
            }

            List<double> coords = ParseDoubleList(parts[1]);
            if (coords.Count < 3)
            {
                return null;
            }

            var v = new Vec3(coords[0], coords[1], coords[2]);
            return v.LengthSquared > 1e-24 ? v.Normalized() : null;
        }

        private Vec3? VertexPoint(int id)
        {
            if (!Entities.TryGetValue(id, out RawEntity ent) ||
                !string.Equals(ent.Kind, "VERTEX_POINT", StringComparison.Ordinal))
            {
                return null;
            }

            List<string> parts = SplitTopLevel(ent.Args);
            if (parts.Count < 2 || !TryParseRef(parts[1], out int ptId))
            {
                return null;
            }

            return CartesianPoint(ptId);
        }

        private (Vec3 Origin, Vec3 Z, Vec3 X)? TryAxis2(int id)
        {
            if (!Entities.TryGetValue(id, out RawEntity ent) ||
                !string.Equals(ent.Kind, "AXIS2_PLACEMENT_3D", StringComparison.Ordinal))
            {
                return null;
            }

            List<string> parts = SplitTopLevel(ent.Args);
            if (parts.Count < 2 || !TryParseRef(parts[1], out int originId))
            {
                return null;
            }

            Vec3? origin = CartesianPoint(originId);
            if (origin is null)
            {
                return null;
            }

            Vec3 z = parts.Count > 2 && TryParseRef(parts[2], out int zId)
                ? (Direction(zId) ?? Vec3.UnitZ)
                : Vec3.UnitZ;
            Vec3 xRaw = parts.Count > 3 && TryParseRef(parts[3], out int xId)
                ? (Direction(xId) ?? (Math.Abs(z.X) < 0.9 ? Vec3.UnitX : Vec3.UnitY))
                : (Math.Abs(z.X) < 0.9 ? Vec3.UnitX : Vec3.UnitY);

            Vec3 ortho = xRaw - z * xRaw.Dot(z);
            Vec3 x = ortho.LengthSquared > 1e-20
                ? ortho.Normalized()
                : z.Cross(Math.Abs(z.X) < 0.9 ? Vec3.UnitX : Vec3.UnitY).Normalized();

            return (origin.Value, z, x);
        }
    }

    private static List<Vec3> SampleConicArc(
        ConicFrame frame,
        Vec3 start,
        Vec3 end,
        bool sameSense,
        int segs)
    {
        double Ang(Vec3 p)
        {
            Vec3 d = p - frame.Center;
            return Math.Atan2(d.Dot(frame.YAx) / Math.Max(frame.Rb, 1e-12), d.Dot(frame.XAx) / Math.Max(frame.Ra, 1e-12));
        }

        double a0 = Ang(start);
        bool closed = (start - end).Length <= 1e-6 * Math.Max(Math.Max(frame.Ra, frame.Rb), 1.0);
        double sweep;
        if (closed)
        {
            sweep = sameSense ? Math.Tau : -Math.Tau;
        }
        else
        {
            double da = Ang(end) - a0;
            if (sameSense)
            {
                while (da <= 0.0) da += Math.Tau;
            }
            else
            {
                while (da >= 0.0) da -= Math.Tau;
            }

            sweep = da;
        }

        int steps = Math.Clamp((int)Math.Ceiling(Math.Abs(sweep) / Math.Tau * segs), 4, 64);
        var pts = new List<Vec3>(steps + 1);
        for (int i = 0; i <= steps; i++)
        {
            double a = a0 + sweep * ((double)i / steps);
            (double sa, double ca) = Math.SinCos(a);
            pts.Add(frame.Center + frame.XAx * (frame.Ra * ca) + frame.YAx * (frame.Rb * sa));
        }

        return pts;
    }

    private static void AddTaggedFace(
        PolyMeshBuilder builder,
        ReadOnlySpan<int> indices,
        SurfaceRef sr,
        ushort matId,
        uint opId,
        string tag)
    {
        int fi = builder.FaceCount;
        builder.AddFace(indices, opId, tag, matId);
        builder.SetFaceSurface(fi, sr);
    }

    private static void TessellatePlanarFace(
        PolyMeshBuilder builder,
        Vec3 origin,
        Vec3 normal,
        List<(List<Vec3> Pts, bool IsOuter)> loops,
        SurfaceRef sr,
        ushort matId,
        uint opId)
    {
        if (loops.Count == 0)
        {
            return;
        }

        Vec3 fb = Math.Abs(normal.X) < 0.9 ? Vec3.UnitX : Vec3.UnitY;
        Vec3 u = normal.Cross(fb).Normalized();
        Vec3 v = normal.Cross(u).Normalized();
        (double X, double Y) Proj(Vec3 p) => ((p - origin).Dot(u), (p - origin).Dot(v));

        int outerIdx = 0;
        for (int i = 0; i < loops.Count; i++)
        {
            if (loops[i].IsOuter)
            {
                outerIdx = i;
                break;
            }
        }

        var outer3d = new List<Vec3>(loops[outerIdx].Pts);
        var outer2d = new List<(double X, double Y)>(outer3d.Count);
        foreach (Vec3 p in outer3d) outer2d.Add(Proj(p));

        if (SignedArea2D(outer2d) < 0.0)
        {
            outer2d.Reverse();
            outer3d.Reverse();
        }

        var outerVids = new List<int>(outer3d.Count);
        foreach (Vec3 p in outer3d) outerVids.Add(builder.AddVertex(p));

        Span<int> tri = stackalloc int[3];
        if (loops.Count == 1)
        {
            foreach ((int a, int b, int c) in EarClipSimple(outer2d, outerVids))
            {
                tri[0] = a;
                tri[1] = b;
                tri[2] = c;
                AddTaggedFace(builder, tri, sr, matId, opId, "step_plane");
            }

            return;
        }

        List<(double X, double Y)> stitched2d = outer2d;
        List<int> stitchedV = outerVids;
        var holes = new List<(List<(double X, double Y)> H2, List<int> Hv, double MaxX)>();
        for (int li = 0; li < loops.Count; li++)
        {
            if (li == outerIdx)
            {
                continue;
            }

            var h3 = new List<Vec3>(loops[li].Pts);
            var h2 = new List<(double X, double Y)>(h3.Count);
            foreach (Vec3 p in h3) h2.Add(Proj(p));
            if (SignedArea2D(h2) > 0.0)
            {
                h2.Reverse();
                h3.Reverse();
            }

            var hv = new List<int>(h3.Count);
            double maxX = double.NegativeInfinity;
            for (int k = 0; k < h3.Count; k++)
            {
                hv.Add(builder.AddVertex(h3[k]));
                if (h2[k].X > maxX) maxX = h2[k].X;
            }

            holes.Add((h2, hv, maxX));
        }

        holes.Sort((a, b) => b.MaxX.CompareTo(a.MaxX));

        foreach ((List<(double X, double Y)> h2, List<int> hv, _) in holes)
        {
            int hStart = 0;
            double bestHx = double.NegativeInfinity;
            for (int k = 0; k < h2.Count; k++)
            {
                if (h2[k].X > bestHx)
                {
                    bestHx = h2[k].X;
                    hStart = k;
                }
            }

            var hp = h2[hStart];
            int bestOi = 0;
            double bestDist = double.PositiveInfinity;
            for (int k = 0; k < stitched2d.Count; k++)
            {
                double d = Hypot(stitched2d[k].X - hp.X, stitched2d[k].Y - hp.Y);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestOi = k;
                }
            }

            var next2d = new List<(double X, double Y)>(stitched2d.Count + h2.Count + 2);
            var nextV = new List<int>(stitchedV.Count + hv.Count + 2);
            for (int k = 0; k <= bestOi; k++)
            {
                next2d.Add(stitched2d[k]);
                nextV.Add(stitchedV[k]);
            }

            for (int k = 0; k <= h2.Count; k++)
            {
                int idx = (hStart + k) % h2.Count;
                next2d.Add(h2[idx]);
                nextV.Add(hv[idx]);
            }

            next2d.Add(stitched2d[bestOi]);
            nextV.Add(stitchedV[bestOi]);
            for (int k = bestOi + 1; k < stitched2d.Count; k++)
            {
                next2d.Add(stitched2d[k]);
                nextV.Add(stitchedV[k]);
            }

            stitched2d = next2d;
            stitchedV = nextV;
        }

        foreach ((int a, int b, int c) in EarClipSimple(stitched2d, stitchedV))
        {
            tri[0] = a;
            tri[1] = b;
            tri[2] = c;
            AddTaggedFace(builder, tri, sr, matId, opId, "step_plane");
        }
    }

    private static List<(double Angle, Vec3 Pt)>? OrderedRim(List<Vec3> points, Vec3 origin, Vec3 axis)
    {
        if (points.Count < 3)
        {
            return null;
        }

        Vec3 u = axis.Cross(Math.Abs(axis.X) < 0.9 ? Vec3.UnitX : Vec3.UnitY).Normalized();
        Vec3 v = axis.Cross(u);
        var rim = new List<(double Angle, Vec3 Pt)>(points.Count);
        int start = 0;
        double minAngle = double.PositiveInfinity;
        for (int i = 0; i < points.Count; i++)
        {
            Vec3 d = points[i] - origin;
            double ang = Math.Atan2(d.Dot(v), d.Dot(u));
            rim.Add((ang, points[i]));
            if (ang < minAngle)
            {
                minAngle = ang;
                start = i;
            }
        }

        if (start > 0)
        {
            var rotated = new List<(double Angle, Vec3 Pt)>(rim.Count);
            for (int i = 0; i < rim.Count; i++)
            {
                rotated.Add(rim[(start + i) % rim.Count]);
            }

            rim = rotated;
        }

        if (rim[1].Angle > rim[^1].Angle)
        {
            rim.Reverse(1, rim.Count - 1);
        }

        for (int i = 0; i < rim.Count; i++)
        {
            double next = i + 1 == rim.Count ? rim[0].Angle + Math.Tau : rim[i + 1].Angle;
            if (!(next > rim[i].Angle && next - rim[i].Angle < Math.PI))
            {
                return null;
            }
        }

        return rim;
    }

    private static Vec3 RimCenter(List<Vec3> points)
    {
        Vec3 sum = Vec3.Zero;
        double length = 0.0;
        for (int i = 0; i < points.Count; i++)
        {
            Vec3 a = points[i];
            Vec3 b = points[(i + 1) % points.Count];
            double edge = (b - a).Length;
            sum += (a + b) * (0.5 * edge);
            length += edge;
        }

        return length > 0.0 ? sum / length : points[0];
    }

    private static void BandFace(PolyMeshBuilder builder, StepBand band, ReadOnlySpan<int> indices)
    {
        if (band.SurfaceRef.SameSense)
        {
            AddTaggedFace(builder, indices, band.SurfaceRef, band.MatId, band.OpId, band.Tag);
            return;
        }

        Span<int> rev = stackalloc int[indices.Length];
        for (int i = 0; i < indices.Length; i++)
        {
            rev[i] = indices[indices.Length - 1 - i];
        }

        AddTaggedFace(builder, rev, band.SurfaceRef, band.MatId, band.OpId, band.Tag);
    }

    private static List<(double Angle, int Vid)> AddRim(PolyMeshBuilder builder, List<(double Angle, Vec3 Pt)> rim)
    {
        var output = new List<(double, int)>(rim.Count);
        foreach ((double a, Vec3 p) in rim)
        {
            output.Add((a, builder.AddVertex(p)));
        }

        return output;
    }

    private static void StitchBands(
        PolyMeshBuilder builder,
        StepBand band,
        List<(double Angle, int Vid)> lower,
        List<(double Angle, int Vid)> upper)
    {
        int l = lower[^1].Vid;
        int h = upper[^1].Vid;
        int i = 0;
        int j = 0;
        Span<int> quad = stackalloc int[4];
        Span<int> tri = stackalloc int[3];
        while (i < lower.Count || j < upper.Count)
        {
            double lo = i < lower.Count ? lower[i].Angle : double.PositiveInfinity;
            double hi = j < upper.Count ? upper[j].Angle : double.PositiveInfinity;
            if (Math.Abs(lo - hi) < 1e-7)
            {
                quad[0] = l;
                quad[1] = lower[i].Vid;
                quad[2] = upper[j].Vid;
                quad[3] = h;
                BandFace(builder, band, quad);
                l = lower[i].Vid;
                h = upper[j].Vid;
                i++;
                j++;
            }
            else if (lo < hi)
            {
                tri[0] = l;
                tri[1] = lower[i].Vid;
                tri[2] = h;
                BandFace(builder, band, tri);
                l = lower[i].Vid;
                i++;
            }
            else
            {
                tri[0] = l;
                tri[1] = upper[j].Vid;
                tri[2] = h;
                BandFace(builder, band, tri);
                h = upper[j].Vid;
                j++;
            }
        }
    }

    private static bool TryBridge(
        PolyMeshBuilder builder,
        StepBand band,
        List<(List<Vec3> Pts, bool IsOuter)> loops,
        Vec3 origin,
        Vec3 axis)
    {
        if (loops.Count != 2)
        {
            return false;
        }

        List<Vec3> a = loops[0].Pts;
        List<Vec3> b = loops[1].Pts;
        double dz = (RimCenter(b) - RimCenter(a)).Dot(axis);
        if (Math.Abs(dz) <= 1e-9)
        {
            return false;
        }

        List<Vec3> bottom = dz > 0.0 ? a : b;
        List<Vec3> top = dz > 0.0 ? b : a;
        List<(double Angle, Vec3 Pt)>? lowerRim = OrderedRim(bottom, origin, axis);
        List<(double Angle, Vec3 Pt)>? upperRim = OrderedRim(top, origin, axis);
        if (lowerRim is null || upperRim is null)
        {
            return false;
        }

        StitchBands(builder, band, AddRim(builder, lowerRim), AddRim(builder, upperRim));
        return true;
    }

    private static bool TrySphereZone(
        PolyMeshBuilder builder,
        StepBand band,
        List<(List<Vec3> Pts, bool IsOuter)> loops,
        Vec3 center,
        double radius)
    {
        if (loops.Count != 2)
        {
            return false;
        }

        List<Vec3> a = loops[0].Pts;
        List<Vec3> b = loops[1].Pts;
        Vec3 ca = RimCenter(a);
        Vec3 cb = RimCenter(b);
        Vec3 diff = cb - ca;
        if (diff.LengthSquared <= 1e-24)
        {
            return false;
        }

        Vec3 axis = diff.Normalized();
        Vec3 origin = (ca + cb) * 0.5;
        Vec3 offset = origin - center;
        double radiusSqRemaining = radius * radius - offset.LengthSquared;
        if (radiusSqRemaining <= 0.0)
        {
            return false;
        }

        List<(double Angle, Vec3 Pt)>? lower = OrderedRim(a, origin, axis);
        List<(double Angle, Vec3 Pt)>? upper = OrderedRim(b, origin, axis);
        if (lower is null || upper is null)
        {
            return false;
        }

        foreach (Vec3 p in a)
        {
            if ((p - origin).Dot(axis) >= 0.0) return false;
        }

        foreach (Vec3 p in b)
        {
            if ((p - origin).Dot(axis) <= 0.0) return false;
        }

        List<(double Angle, int Vid)> Row(List<(double Angle, Vec3 Pt)> rim, double t)
        {
            var r = new List<(double, int)>(rim.Count);
            foreach ((double angle, Vec3 p) in rim)
            {
                Vec3 d = p - origin;
                double z = d.Dot(axis);
                Vec3 radial = d - axis * z;
                (double sin, double cos) = Math.SinCos(Math.Atan2(z, radial.Length) * t);
                Vec3 ray = radial.Normalized() * cos + axis * sin;
                double h = offset.Dot(ray);
                r.Add((angle, builder.AddVertex(origin + ray * (Math.Sqrt(h * h + radiusSqRemaining) - h))));
            }

            return r;
        }

        const int Steps = 6;
        List<(double Angle, int Vid)> prev = AddRim(builder, lower);
        for (int i = 1 - Steps; i < Steps; i++)
        {
            List<(double Angle, int Vid)> next = Row(i <= 0 ? lower : upper, Math.Abs(i) / (double)Steps);
            StitchBands(builder, band, prev, next);
            prev = next;
        }

        StitchBands(builder, band, prev, AddRim(builder, upper));
        return true;
    }

    private static void TessellateCylinderFace(
        PolyMeshBuilder builder,
        Vec3 origin,
        Vec3 axis,
        double radius,
        List<(List<Vec3> Pts, bool IsOuter)> loops,
        StepBand band)
    {
        Vec3 ax = axis.Normalized();
        if (TryBridge(builder, band, loops, origin, ax))
        {
            return;
        }

        var allPts = new List<Vec3>();
        foreach ((List<Vec3> lp, _) in loops) allPts.AddRange(lp);
        if (allPts.Count == 0)
        {
            return;
        }

        Vec3 u = ax.Cross(Math.Abs(ax.X) < 0.9 ? Vec3.UnitX : Vec3.UnitY).Normalized();
        Vec3 v = ax.Cross(u).Normalized();
        double zMin = double.PositiveInfinity;
        double zMax = double.NegativeInfinity;
        var angles = new List<double>(allPts.Count);
        foreach (Vec3 p in allPts)
        {
            Vec3 d = p - origin;
            double z = d.Dot(ax);
            if (z < zMin) zMin = z;
            if (z > zMax) zMax = z;
            angles.Add(Math.Atan2(d.Dot(v), d.Dot(u)));
        }

        if (zMax - zMin <= 1e-9)
        {
            return;
        }

        (double aStart, double sweep, bool isFull) = AngularSpan(angles);
        int segs = Math.Clamp((int)Math.Ceiling(sweep / Math.Tau * 24.0), 6, 32);
        int count = isFull ? segs : segs + 1;
        var ring0 = new int[count];
        var ring1 = new int[count];
        for (int i = 0; i < count; i++)
        {
            double a = aStart + sweep * ((double)i / segs);
            (double sa, double ca) = Math.SinCos(a);
            Vec3 rad = u * (radius * ca) + v * (radius * sa);
            ring0[i] = builder.AddVertex(origin + ax * zMin + rad);
            ring1[i] = builder.AddVertex(origin + ax * zMax + rad);
        }

        Span<int> quad = stackalloc int[4];
        for (int i = 0; i < segs; i++)
        {
            int ni = isFull ? (i + 1) % segs : i + 1;
            quad[0] = ring0[i];
            quad[1] = ring0[ni];
            quad[2] = ring1[ni];
            quad[3] = ring1[i];
            BandFace(builder, band, quad);
        }
    }

    private static void TessellateConeFace(
        PolyMeshBuilder builder,
        Vec3 origin,
        Vec3 axis,
        double baseRadius,
        double semiAngle,
        List<(List<Vec3> Pts, bool IsOuter)> loops,
        StepBand band)
    {
        Vec3 ax = axis.Normalized();
        if (TryBridge(builder, band, loops, origin, ax))
        {
            return;
        }

        var allPts = new List<Vec3>();
        foreach ((List<Vec3> lp, _) in loops) allPts.AddRange(lp);
        if (allPts.Count == 0)
        {
            return;
        }

        Vec3 u = ax.Cross(Math.Abs(ax.X) < 0.9 ? Vec3.UnitX : Vec3.UnitY).Normalized();
        Vec3 v = ax.Cross(u).Normalized();
        double tanA = Math.Tan(semiAngle);
        double zMin = double.PositiveInfinity;
        double zMax = double.NegativeInfinity;
        foreach (Vec3 p in allPts)
        {
            double z = (p - origin).Dot(ax);
            if (z < zMin) zMin = z;
            if (z > zMax) zMax = z;
        }

        if (zMax - zMin <= 1e-6 && Math.Abs(tanA) > 1e-9)
        {
            double zApex = -baseRadius / tanA;
            if (loops.Count == 1)
            {
                List<(double Angle, Vec3 Pt)>? rim = OrderedRim(loops[0].Pts, origin, ax);
                if (rim is not null)
                {
                    if (zApex < zMin)
                    {
                        rim.Reverse();
                    }

                    int tip = builder.AddVertex(origin + ax * zApex);
                    int start = builder.VertexCount;
                    foreach ((_, Vec3 p) in rim)
                    {
                        builder.AddVertex(p);
                    }

                    Span<int> tri = stackalloc int[3];
                    for (int i = 0; i < rim.Count; i++)
                    {
                        tri[0] = start + i;
                        tri[1] = start + ((i + 1) % rim.Count);
                        tri[2] = tip;
                        BandFace(builder, band, tri);
                    }

                    return;
                }
            }

            zMin = Math.Min(zMin, zApex);
            zMax = Math.Max(zMax, zApex);
        }

        if (zMax - zMin <= 1e-9)
        {
            return;
        }

        double r0 = Math.Max(0.0, baseRadius + zMin * tanA);
        double r1 = Math.Max(0.0, baseRadius + zMax * tanA);
        const int Segs = 24;
        var ring0 = new int[Segs];
        var ring1 = new int[Segs];
        for (int i = 0; i < Segs; i++)
        {
            double a = Math.Tau * ((double)i / Segs);
            (double sa, double ca) = Math.SinCos(a);
            ring0[i] = builder.AddVertex(origin + ax * zMin + u * (r0 * ca) + v * (r0 * sa));
            ring1[i] = builder.AddVertex(origin + ax * zMax + u * (r1 * ca) + v * (r1 * sa));
        }

        Span<int> quad = stackalloc int[4];
        for (int i = 0; i < Segs; i++)
        {
            int ni = (i + 1) % Segs;
            quad[0] = ring0[i];
            quad[1] = ring0[ni];
            quad[2] = ring1[ni];
            quad[3] = ring1[i];
            BandFace(builder, band, quad);
        }
    }

    private static void TessellateSphereFace(
        PolyMeshBuilder builder,
        Vec3 center,
        Vec3 axis,
        Vec3 refDir,
        double radius,
        List<(List<Vec3> Pts, bool IsOuter)> loops,
        StepBand band)
    {
        if (TrySphereZone(builder, band, loops, center, radius))
        {
            return;
        }

        Vec3 z = axis.Normalized();
        Vec3 x = (refDir - z * refDir.Dot(z)).Normalized();
        Vec3 y = z.Cross(x).Normalized();
        double latMin = -Math.PI * 0.5;
        double latMax = Math.PI * 0.5;

        if (loops.Count > 0 && loops[0].Pts.Count > 0)
        {
            List<Vec3> lp = loops[0].Pts;
            double avgZ = 0.0;
            foreach (Vec3 p in lp) avgZ += (p - center).Dot(z);
            avgZ /= lp.Count;
            if (Math.Abs(avgZ) < 1e-4 * radius)
            {
                double sweep = 0.0;
                for (int i = 0; i + 1 < lp.Count; i++)
                {
                    sweep += (lp[i] - center).Cross(lp[i + 1] - center).Dot(z);
                }

                if ((sweep >= 0.0) == band.SurfaceRef.SameSense)
                {
                    latMin = 0.0;
                }
                else
                {
                    latMax = 0.0;
                }
            }
        }

        const int USegs = 24;
        const int VSegs = 8;
        var rings = new int[VSegs + 1][];
        for (int j = 0; j <= VSegs; j++)
        {
            double phi = latMin + (latMax - latMin) * ((double)j / VSegs);
            (double sp, double cp) = Math.SinCos(phi);
            rings[j] = new int[USegs];
            for (int i = 0; i < USegs; i++)
            {
                double theta = Math.Tau * ((double)i / USegs);
                (double st, double ct) = Math.SinCos(theta);
                Vec3 p = center + (x * (cp * ct) + y * (cp * st) + z * sp) * radius;
                rings[j][i] = builder.AddVertex(p);
            }
        }

        Span<int> quad = stackalloc int[4];
        for (int j = 0; j < VSegs; j++)
        {
            for (int i = 0; i < USegs; i++)
            {
                int ni = (i + 1) % USegs;
                quad[0] = rings[j][i];
                quad[1] = rings[j][ni];
                quad[2] = rings[j + 1][ni];
                quad[3] = rings[j + 1][i];
                BandFace(builder, band, quad);
            }
        }
    }

    private static void TessellateTorusFace(
        PolyMeshBuilder builder,
        Vec3 center,
        Vec3 axis,
        Vec3 refDir,
        double majorR,
        double minorR,
        bool sameSense,
        List<(List<Vec3> Pts, bool IsOuter)> loops,
        SurfaceRef sr,
        ushort matId,
        uint opId)
    {
        Vec3 z = axis.Normalized();
        Vec3 x = (refDir - z * refDir.Dot(z)).Normalized();
        Vec3 y = z.Cross(x).Normalized();

        var uAngles = new List<double>();
        var vAngles = new List<double>();
        foreach ((List<Vec3> lp, _) in loops)
        {
            foreach (Vec3 p in lp)
            {
                Vec3 d = p - center;
                double dx = d.Dot(x);
                double dy = d.Dot(y);
                uAngles.Add(Math.Atan2(dy, dx));
                vAngles.Add(Math.Atan2(d.Dot(z), Hypot(dx, dy) - majorR));
            }
        }

        (double uStart, double uSweep, bool uFull) = AngularSpan(uAngles);
        (double vStart, double vSweep, bool vFull) = AngularSpan(vAngles);
        int uSegs = Math.Clamp((int)Math.Round(uSweep / Math.Tau * 24.0), 4, 32);
        int vSegs = Math.Clamp((int)Math.Round(vSweep / Math.Tau * 16.0), 4, 32);
        int uCnt = uFull ? uSegs : uSegs + 1;
        int vCnt = vFull ? vSegs : vSegs + 1;

        var rings = new int[uCnt][];
        for (int i = 0; i < uCnt; i++)
        {
            double u = uStart + uSweep * ((double)i / uSegs);
            (double su, double cu) = Math.SinCos(u);
            Vec3 rad = x * cu + y * su;
            Vec3 rc = center + rad * majorR;
            rings[i] = new int[vCnt];
            for (int j = 0; j < vCnt; j++)
            {
                double v = vStart + vSweep * ((double)j / vSegs);
                (double sv, double cv) = Math.SinCos(v);
                rings[i][j] = builder.AddVertex(rc + rad * (minorR * cv) + z * (minorR * sv));
            }
        }

        Span<int> quad = stackalloc int[4];
        for (int i = 0; i < uSegs; i++)
        {
            int ni = uFull ? (i + 1) % uSegs : i + 1;
            for (int j = 0; j < vSegs; j++)
            {
                int nj = vFull ? (j + 1) % vSegs : j + 1;
                if (sameSense)
                {
                    quad[0] = rings[i][j];
                    quad[1] = rings[ni][j];
                    quad[2] = rings[ni][nj];
                    quad[3] = rings[i][nj];
                }
                else
                {
                    quad[0] = rings[i][j];
                    quad[1] = rings[i][nj];
                    quad[2] = rings[ni][nj];
                    quad[3] = rings[ni][j];
                }

                AddTaggedFace(builder, quad, sr, matId, opId, "step_torus");
            }
        }
    }

    private static (double Start, double Sweep, bool IsFull) AngularSpan(List<double> angles)
    {
        if (angles.Count < 2)
        {
            return (0.0, Math.Tau, true);
        }

        var sorted = new List<double>(angles);
        sorted.Sort();
        double maxGap = 0.0;
        int maxI = 0;
        for (int i = 0; i < sorted.Count; i++)
        {
            double gap = i + 1 < sorted.Count
                ? sorted[i + 1] - sorted[i]
                : Math.Tau + sorted[0] - sorted[i];
            if (gap > maxGap)
            {
                maxGap = gap;
                maxI = i;
            }
        }

        if (maxGap < 0.7)
        {
            return (0.0, Math.Tau, true);
        }

        double start = sorted[(maxI + 1) % sorted.Count];
        double sweep = Math.Max(0.05, Math.Tau - maxGap);
        return (start, sweep, false);
    }

    private static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);

    private static double SignedArea2D(List<(double X, double Y)> pts)
    {
        int n = pts.Count;
        double a = 0.0;
        for (int i = 0; i < n; i++)
        {
            (double x0, double y0) = pts[i];
            (double x1, double y1) = pts[(i + 1) % n];
            a += x0 * y1 - x1 * y0;
        }

        return 0.5 * a;
    }

    private static double Cross2D((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    private static List<(int A, int B, int C)> EarClipSimple(List<(double X, double Y)> poly, List<int> vids)
    {
        var rem = new List<int>(poly.Count);
        for (int i = 0; i < poly.Count; i++) rem.Add(i);

        var tris = new List<(int, int, int)>(Math.Max(0, poly.Count - 2));
        int guard = poly.Count * poly.Count + 16;
        while (rem.Count > 3 && guard > 0)
        {
            guard--;
            int m = rem.Count;
            bool clipped = false;
            for (int i = 0; i < m; i++)
            {
                int ip = rem[(i + m - 1) % m];
                int ic = rem[i];
                int inx = rem[(i + 1) % m];
                var a = poly[ip];
                var b = poly[ic];
                var c = poly[inx];
                if (Cross2D(a, b, c) <= 1e-11)
                {
                    continue;
                }

                bool anyIn = false;
                for (int r = 0; r < m; r++)
                {
                    int k = rem[r];
                    if (k == ip || k == ic || k == inx) continue;
                    var p = poly[k];
                    if ((Math.Abs(p.X - a.X) < 1e-9 && Math.Abs(p.Y - a.Y) < 1e-9) ||
                        (Math.Abs(p.X - b.X) < 1e-9 && Math.Abs(p.Y - b.Y) < 1e-9) ||
                        (Math.Abs(p.X - c.X) < 1e-9 && Math.Abs(p.Y - c.Y) < 1e-9))
                    {
                        continue;
                    }

                    if (Cross2D(a, b, p) >= -1e-10 &&
                        Cross2D(b, c, p) >= -1e-10 &&
                        Cross2D(c, a, p) >= -1e-10)
                    {
                        anyIn = true;
                        break;
                    }
                }

                if (!anyIn)
                {
                    if (vids[ip] != vids[ic] && vids[ic] != vids[inx] && vids[inx] != vids[ip])
                    {
                        tris.Add((vids[ip], vids[ic], vids[inx]));
                    }

                    rem.RemoveAt(i);
                    clipped = true;
                    break;
                }
            }

            if (!clipped)
            {
                int bestI = 0;
                double bestArea = double.NegativeInfinity;
                for (int i = 0; i < m; i++)
                {
                    double ai = Cross2D(poly[rem[(i + m - 1) % m]], poly[rem[i]], poly[rem[(i + 1) % m]]);
                    if (ai > bestArea)
                    {
                        bestArea = ai;
                        bestI = i;
                    }
                }

                int ip = rem[(bestI + m - 1) % m];
                int ic = rem[bestI];
                int inx = rem[(bestI + 1) % m];
                if (vids[ip] != vids[ic] && vids[ic] != vids[inx] && vids[inx] != vids[ip])
                {
                    tris.Add((vids[ip], vids[ic], vids[inx]));
                }

                rem.RemoveAt(bestI);
            }
        }

        if (rem.Count == 3)
        {
            int a = vids[rem[0]];
            int b = vids[rem[1]];
            int c = vids[rem[2]];
            if (a != b && b != c && c != a)
            {
                tris.Add((a, b, c));
            }
        }

        return tris;
    }

    private static PolyMesh WeldAndClean(PolyMesh mesh, double eps)
    {
        double invEps = eps > 0.0 ? 1.0 / eps : 1e6;
        var cleanBuilder = new PolyMeshBuilder(mesh.Vertices.Length, mesh.Faces.Length);
        foreach (MaterialDescriptor mat in mesh.Materials) cleanBuilder.AddMaterial(mat);
        foreach (AnalyticSurface surf in mesh.Surfaces) cleanBuilder.AddSurface(surf);

        var cellBuckets = new Dictionary<(long, long, long), List<int>>(mesh.Vertices.Length);
        var exactVerts = new List<Vec3>(mesh.Vertices.Length);
        var exactRemap = new int[mesh.Vertices.Length];
        double epsSq = eps * eps;

        for (int i = 0; i < mesh.Vertices.Length; i++)
        {
            Vec3 v = mesh.Vertices[i];
            long kx = (long)Math.Floor(v.X * invEps);
            long ky = (long)Math.Floor(v.Y * invEps);
            long kz = (long)Math.Floor(v.Z * invEps);

            int found = -1;
            double bestD2 = epsSq;
            for (long dx = -1; dx <= 1; dx++)
            {
                for (long dy = -1; dy <= 1; dy++)
                {
                    for (long dz = -1; dz <= 1; dz++)
                    {
                        if (!cellBuckets.TryGetValue((kx + dx, ky + dy, kz + dz), out List<int>? bucket))
                        {
                            continue;
                        }

                        for (int b = 0; b < bucket.Count; b++)
                        {
                            int cand = bucket[b];
                            double d2 = (exactVerts[cand] - v).LengthSquared;
                            if (d2 <= bestD2)
                            {
                                bestD2 = d2;
                                found = cand;
                            }
                        }
                    }
                }
            }

            if (found < 0)
            {
                found = exactVerts.Count;
                exactVerts.Add(v);
                cleanBuilder.AddVertex(v);
                var key = (kx, ky, kz);
                if (!cellBuckets.TryGetValue(key, out List<int>? list))
                {
                    list = new List<int>(2);
                    cellBuckets[key] = list;
                }

                list.Add(found);
            }

            exactRemap[i] = found;
        }

        var dedup = new List<int>(8);
        for (int f = 0; f < mesh.Faces.Length; f++)
        {
            Face face = mesh.Faces[f];
            dedup.Clear();
            for (int k = 0; k < face.VertexIndices.Length; k++)
            {
                int rv = exactRemap[face.VertexIndices[k]];
                if (dedup.Count == 0 || dedup[^1] != rv)
                {
                    dedup.Add(rv);
                }
            }

            while (dedup.Count >= 2 && dedup[0] == dedup[^1])
            {
                dedup.RemoveAt(dedup.Count - 1);
            }

            if (dedup.Count < 3)
            {
                continue;
            }

            bool hasDup = false;
            for (int a = 0; a < dedup.Count && !hasDup; a++)
            {
                for (int b = a + 1; b < dedup.Count; b++)
                {
                    if (dedup[a] == dedup[b])
                    {
                        hasDup = true;
                        break;
                    }
                }
            }

            if (hasDup)
            {
                continue;
            }

            int fi = cleanBuilder.FaceCount;
            cleanBuilder.AddFaceWithTags(
                ImmutableArray.CreateRange(dedup),
                face.OpId,
                face.Tags,
                face.MaterialId,
                face.Lineage);
            if (face.Surface.HasValue)
            {
                cleanBuilder.SetFaceSurface(fi, face.Surface);
            }
        }

        return cleanBuilder.Build();
    }

    private static string StripStepComments(string input)
    {
        var sb = new StringBuilder(input.Length);
        bool inStr = false;
        int i = 0;
        while (i < input.Length)
        {
            if (!inStr && i + 1 < input.Length && input[i] == '/' && input[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < input.Length && !(input[i] == '*' && input[i + 1] == '/'))
                {
                    i++;
                }

                i = Math.Min(i + 2, input.Length);
                continue;
            }

            char ch = input[i];
            if (ch == '\'')
            {
                inStr = !inStr;
            }

            sb.Append(ch);
            i++;
        }

        return sb.ToString();
    }

    private static List<string> SplitStepStatements(string data)
    {
        var output = new List<string>();
        int start = 0;
        bool inStr = false;
        for (int i = 0; i < data.Length; i++)
        {
            char ch = data[i];
            if (ch == '\'')
            {
                inStr = !inStr;
            }
            else if (ch == ';' && !inStr)
            {
                output.Add(data[start..i]);
                start = i + 1;
            }
        }

        return output;
    }

    private static List<string> SplitTopLevel(string args)
    {
        var output = new List<string>();
        int depth = 0;
        bool inStr = false;
        int start = 0;
        for (int i = 0; i < args.Length; i++)
        {
            char ch = args[i];
            if (ch == '\'')
            {
                inStr = !inStr;
            }
            else if (!inStr)
            {
                if (ch == '(')
                {
                    depth++;
                }
                else if (ch == ')')
                {
                    if (depth > 0) depth--;
                }
                else if (ch == ',' && depth == 0)
                {
                    output.Add(args[start..i].Trim());
                    start = i + 1;
                }
            }
        }

        if (start <= args.Length)
        {
            string tail = args[start..].Trim();
            if (tail.Length > 0)
            {
                output.Add(tail);
            }
        }

        return output;
    }

    private static string? ExtractHeaderSchema(string s)
    {
        int idx = s.IndexOf("FILE_SCHEMA", StringComparison.Ordinal);
        if (idx < 0) return null;
        int q1 = s.IndexOf('\'', idx);
        if (q1 < 0) return null;
        int q2 = s.IndexOf('\'', q1 + 1);
        return q2 > q1 ? s[(q1 + 1)..q2] : null;
    }

    private static LengthUnit DetectStepUnit(SortedDictionary<int, RawEntity> entities)
    {
        foreach (RawEntity ent in entities.Values)
        {
            string upper = ent.Args.ToUpperInvariant();
            if (upper.Contains("CONVERSION_BASED_UNIT", StringComparison.Ordinal) &&
                upper.Contains("'INCH'", StringComparison.Ordinal))
            {
                return LengthUnit.Inch;
            }

            if (upper.Contains("CONVERSION_BASED_UNIT", StringComparison.Ordinal) &&
                upper.Contains("'FOOT'", StringComparison.Ordinal))
            {
                return LengthUnit.Foot;
            }

            if (upper.Contains("LENGTH_UNIT", StringComparison.Ordinal) &&
                upper.Contains("SI_UNIT", StringComparison.Ordinal))
            {
                if (upper.Contains(".MILLI.", StringComparison.Ordinal)) return LengthUnit.Millimeter;
                if (upper.Contains(".CENTI.", StringComparison.Ordinal)) return LengthUnit.Centimeter;
                if (upper.Contains(".MICRO.", StringComparison.Ordinal)) return LengthUnit.Micrometer;
                return LengthUnit.Meter;
            }
        }

        return LengthUnit.Meter;
    }

    private static string UnquoteStep(string s)
    {
        string t = s.Trim();
        if (t.Length >= 2 && t[0] == '\'' && t[^1] == '\'')
        {
            return t[1..^1].Replace("''", "'", StringComparison.Ordinal);
        }

        return t;
    }

    private static bool TryParseRef(string s, out int id)
    {
        string t = s.Trim();
        if (t.Length > 1 && t[0] == '#')
        {
            return int.TryParse(t.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out id);
        }

        id = 0;
        return false;
    }

    private static bool? ParseBool(string s) => s.Trim().ToUpperInvariant() switch
    {
        ".T." => true,
        ".F." => false,
        _ => null,
    };

    private static bool TryParseDouble(string s, out double value) =>
        double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static string StripOuterParens(string s)
    {
        string t = s.Trim();
        return t.Length >= 2 && t[0] == '(' && t[^1] == ')' ? t[1..^1] : t;
    }

    private static List<int> ParseRefList(string s)
    {
        string inner = StripOuterParens(s);
        var output = new List<int>();
        foreach (string part in inner.Split(','))
        {
            if (TryParseRef(part, out int id)) output.Add(id);
        }

        return output;
    }

    private static List<List<int>> ParseNestedRefLists(string s)
    {
        string inner = StripOuterParens(s);
        var output = new List<List<int>>();
        foreach (string part in SplitTopLevel(inner))
        {
            output.Add(ParseRefList(part));
        }

        return output;
    }

    private static List<double> ParseDoubleList(string s)
    {
        string inner = StripOuterParens(s);
        var output = new List<double>();
        foreach (string part in inner.Split(','))
        {
            if (TryParseDouble(part, out double v)) output.Add(v);
        }

        return output;
    }

    private static List<int> ParseIntList(string s)
    {
        string inner = StripOuterParens(s);
        var output = new List<int>();
        foreach (string part in inner.Split(','))
        {
            if (int.TryParse(part.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
            {
                output.Add(v);
            }
        }

        return output;
    }

    private static List<int> ExtractAllRefs(string s)
    {
        var output = new List<int>();
        int i = 0;
        while (i < s.Length)
        {
            if (s[i] == '#')
            {
                int start = i + 1;
                int end = start;
                while (end < s.Length && char.IsAsciiDigit(s[end])) end++;
                if (end > start &&
                    int.TryParse(s.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out int id))
                {
                    output.Add(id);
                }

                i = end;
            }
            else
            {
                i++;
            }
        }

        return output;
    }

    private static void Increment(SortedDictionary<string, int> dict, string key) =>
        dict[key] = dict.TryGetValue(key, out int prev) ? prev + 1 : 1;
}
