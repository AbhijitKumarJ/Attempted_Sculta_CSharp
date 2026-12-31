using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Selectors;
using Sculta.Kernel.Selectors.Internal;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.Kernel.Rendering.Internal;

/// <summary>
/// Drafts a self-contained 1200x900 engineering drawing with third-angle
/// orthographic views, a shaded isometric panel, unit-aware dimensions, and an
/// ISO-style title block.
/// </summary>
internal static class SvgBlueprintDrafter
{
    private const double SheetW = 1200.0;
    private const double SheetH = 900.0;
    private const double Margin = 24.0;
    private const double TitleBlockH = 92.0;
    private const string EngineVersion = "0.6.0";

    private static readonly MeshInvariantsVerifier s_verifier = new();

    private readonly record struct OrthoCam(Vec3 Right, Vec3 Up, Vec3 Forward)
    {
        public static OrthoCam FromDirection(Vec3 viewDir, Vec3 worldUp)
        {
            Vec3 fwd = viewDir.Normalized();
            Vec3 right = fwd.Cross(worldUp).Normalized();
            if (right.LengthSquared < 1e-12)
            {
                right = fwd.Cross(Vec3.UnitY).Normalized();
            }

            Vec3 up = right.Cross(fwd).Normalized();
            return new OrthoCam(right, up, fwd);
        }
    }

    private readonly record struct DraftEdge(Vec3 A, Vec3 B, Vec3 NormalA, Vec3 NormalB, bool IsBoundary, double DihedralDeg);

    private readonly record struct IsoTri(Vec3 A, Vec3 B, Vec3 C, Vec3 Normal, double Depth, byte ShadeR, byte ShadeG, byte ShadeB);

    public static string Draft(PolyMesh mesh, string title, LengthUnit unit)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.IsEmpty)
        {
            throw new InvalidOperationException("cannot draft SVG blueprint for empty mesh.");
        }

        return DraftScene([mesh], title, unit);
    }

    public static string DraftScene(IReadOnlyList<PolyMesh> parts, string title, LengthUnit unit)
    {
        ArgumentNullException.ThrowIfNull(parts);

        var edges = new List<DraftEdge>(512);
        var validMeshes = new List<PolyMesh>(parts.Count);
        Aabb bounds = Aabb.Empty;

        int totalVerts = 0;
        int totalFaces = 0;
        int totalGenus = 0;
        double totalVolume = 0.0;
        bool allWatertight = true;
        int totalNonManifold = 0;

        for (int pi = 0; pi < parts.Count; pi++)
        {
            PolyMesh m = parts[pi];
            if (m is null || m.IsEmpty)
            {
                continue;
            }

            validMeshes.Add(m);
            bounds = bounds.Union(m.Bounds);

            MeshInvariants inv = s_verifier.Compute(m);
            totalVerts += inv.Verts;
            totalFaces += inv.Faces;
            totalGenus += inv.Genus;
            totalVolume += inv.Volume;
            if (!inv.Watertight || inv.NonManifoldEdges > 0)
            {
                allWatertight = false;
            }

            totalNonManifold += inv.NonManifoldEdges;

            ExtractDraftEdges(m, edges);
        }

        if (validMeshes.Count == 0 || !bounds.IsValid)
        {
            throw new InvalidOperationException("cannot draft SVG blueprint for empty scene.");
        }

        Vec3 size = bounds.Size;
        string uCode = unit.ShortCode;

        // Shared orthographic projection scale across Top (XY), Front (XZ), and Right (YZ) panels.
        double panelW = (SheetW - (Margin * 3.0)) * 0.5;
        double panelH = (SheetH - TitleBlockH - (Margin * 3.0)) * 0.5;
        double usableW = panelW - 110.0;
        double usableH = panelH - 96.0;

        double maxOrthoSpanX = System.Math.Max(size.X, size.Y);
        double maxOrthoSpanY = System.Math.Max(size.Y, size.Z);
        double orthoScale = System.Math.Min(
            usableW / System.Math.Max(maxOrthoSpanX, 1e-6),
            usableH / System.Math.Max(maxOrthoSpanY, 1e-6));

        OrthoCam camTop = OrthoCam.FromDirection(new(0.0, 0.0, -1.0), Vec3.UnitY);
        OrthoCam camFront = OrthoCam.FromDirection(new(0.0, 1.0, 0.0), Vec3.UnitZ);
        OrthoCam camRight = OrthoCam.FromDirection(new(-1.0, 0.0, 0.0), Vec3.UnitZ);
        OrthoCam camIso = OrthoCam.FromDirection(new(-1.0, 1.0, -0.82), Vec3.UnitZ);

        // Panel origins: Top-Left (TOP), Top-Right (ISO), Bottom-Left (FRONT), Bottom-Right (RIGHT).
        double leftX = Margin;
        double rightX = (Margin * 2.0) + panelW;
        double topY = Margin;
        double botY = (Margin * 2.0) + panelH;

        var sb = new StringBuilder(32_768);
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1200\" height=\"900\" viewBox=\"0 0 1200 900\">\n");
        sb.Append("<defs>\n");
        sb.Append("  <marker id=\"arr\" viewBox=\"0 0 10 10\" refX=\"9\" refY=\"5\" markerWidth=\"6\" markerHeight=\"6\" orient=\"auto-start-reverse\">\n");
        sb.Append("    <path d=\"M 0 1 L 10 5 L 0 9 z\" fill=\"#2563EB\"/>\n");
        sb.Append("  </marker>\n");
        sb.Append("</defs>\n");

        // Sheet background and outer drafting border.
        sb.Append("<rect width=\"1200\" height=\"900\" fill=\"#FAFBFD\"/>\n");
        sb.Append("<rect x=\"12\" y=\"12\" width=\"1176\" height=\"876\" fill=\"none\" stroke=\"#1E293B\" stroke-width=\"1.6\"/>\n");

        // Panel frames.
        AppendPanelFrame(sb, leftX, topY, panelW, panelH, "TOP VIEW (XY)");
        AppendPanelFrame(sb, rightX, topY, panelW, panelH, "ISOMETRIC (3/4)");
        AppendPanelFrame(sb, leftX, botY, panelW, panelH, "FRONT VIEW (XZ)");
        AppendPanelFrame(sb, rightX, botY, panelW, panelH, "RIGHT VIEW (YZ)");

        // 1. TOP VIEW (XY) plus X and Y dimensions.
        RenderOrthoPanel(
            sb, edges, bounds, camTop, orthoScale,
            leftX, topY, panelW, panelH,
            dimHLabel: FormatDim(size.X, uCode),
            dimVLabel: FormatDim(size.Y, uCode),
            spanU: size.X,
            spanV: size.Y);

        // 2. FRONT VIEW (XZ) plus X and Z dimensions.
        RenderOrthoPanel(
            sb, edges, bounds, camFront, orthoScale,
            leftX, botY, panelW, panelH,
            dimHLabel: FormatDim(size.X, uCode),
            dimVLabel: FormatDim(size.Z, uCode),
            spanU: size.X,
            spanV: size.Z);

        // 3. RIGHT VIEW (YZ) plus Y and Z dimensions.
        RenderOrthoPanel(
            sb, edges, bounds, camRight, orthoScale,
            rightX, botY, panelW, panelH,
            dimHLabel: FormatDim(size.Y, uCode),
            dimVLabel: FormatDim(size.Z, uCode),
            spanU: size.Y,
            spanV: size.Z);

        // 4. ISOMETRIC 3/4 shaded view.
        RenderIsoPanel(sb, validMeshes, edges, bounds, camIso, rightX, topY, panelW, panelH);

        // 5. ISO engineering title block.
        double tbY = SheetH - TitleBlockH - 12.0;
        double tbW = SheetW - 24.0;
        string escTitle = EscapeXml(string.IsNullOrWhiteSpace(title) ? "sculta_part" : title);
        bool watertight = allWatertight && totalNonManifold == 0;
        string wtBadge = watertight ? "WATERTIGHT (NM=0)" : "NON-MANIFOLD";
        string wtColor = watertight ? "#047857" : "#DC2626";

        sb.Append("<g font-family=\"ui-monospace, Menlo, Consolas, monospace\">\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <rect x=\"12\" y=\"{tbY:F1}\" width=\"{tbW:F1}\" height=\"{TitleBlockH:F1}\" fill=\"#F1F5F9\" stroke=\"#1E293B\" stroke-width=\"1.4\"/>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <line x1=\"460\" y1=\"{tbY:F1}\" x2=\"460\" y2=\"{tbY + TitleBlockH:F1}\" stroke=\"#94A3B8\" stroke-width=\"1.0\"/>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <line x1=\"900\" y1=\"{tbY:F1}\" x2=\"900\" y2=\"{tbY + TitleBlockH:F1}\" stroke=\"#94A3B8\" stroke-width=\"1.0\"/>\n");

        // Column 1: part/scene title and engine metadata.
        sb.Append(CultureInfo.InvariantCulture,
            $"  <text x=\"28\" y=\"{tbY + 30:F1}\" font-size=\"18\" font-weight=\"700\" fill=\"#0F172A\">{escTitle}</text>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <text x=\"28\" y=\"{tbY + 54:F1}\" font-size=\"12\" fill=\"#475569\">PROJECTION: THIRD-ANGLE ORTHOGRAPHIC (Z-UP)  |  UNIT: {uCode}</text>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <text x=\"28\" y=\"{tbY + 75:F1}\" font-size=\"11\" fill=\"#64748B\">GENERATED BY SCULTA.NET {EngineVersion}  |  PARTS: {validMeshes.Count}</text>\n");

        // Column 2: exact dimensions and volume.
        sb.Append(CultureInfo.InvariantCulture,
            $"  <text x=\"476\" y=\"{tbY + 32:F1}\" font-size=\"13\" font-weight=\"600\" fill=\"#0F172A\">SIZE: {size.X:F3} x {size.Y:F3} x {size.Z:F3} {uCode}</text>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <text x=\"476\" y=\"{tbY + 56:F1}\" font-size=\"13\" fill=\"#1E293B\">VOL:  {totalVolume:F4} {uCode}^3</text>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <text x=\"476\" y=\"{tbY + 77:F1}\" font-size=\"11\" fill=\"#475569\">BBOX: [{bounds.Min.X:F2}, {bounds.Min.Y:F2}, {bounds.Min.Z:F2}] .. [{bounds.Max.X:F2}, {bounds.Max.Y:F2}, {bounds.Max.Z:F2}]</text>\n");

        // Column 3: topological invariants and watertightness gate.
        sb.Append(CultureInfo.InvariantCulture,
            $"  <text x=\"916\" y=\"{tbY + 32:F1}\" font-size=\"13\" font-weight=\"700\" fill=\"{wtColor}\">{wtBadge}</text>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <text x=\"916\" y=\"{tbY + 56:F1}\" font-size=\"12\" fill=\"#1E293B\">V={totalVerts}  F={totalFaces}  g={totalGenus}</text>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <text x=\"916\" y=\"{tbY + 77:F1}\" font-size=\"11\" fill=\"#64748B\">SHEET 1 / 1  |  1200x900 SVG</text>\n");
        sb.Append("</g>\n");

        sb.Append("</svg>\n");
        return sb.ToString();
    }

    private static void ExtractDraftEdges(PolyMesh mesh, List<DraftEdge> outEdges)
    {
        HalfEdgeAdjacency adj = HalfEdgeAdjacency.Build(mesh);
        ReadOnlySpan<Vec3> faceNormals = adj.FaceNormals;
        ReadOnlySpan<ResolvedEdge> edges = adj.Edges;

        for (int i = 0; i < edges.Length; i++)
        {
            ResolvedEdge e = edges[i];
            Vec3 na = e.FaceA >= 0 ? faceNormals[e.FaceA] : Vec3.Zero;
            Vec3 nb = e.FaceB >= 0 ? faceNormals[e.FaceB] : Vec3.Zero;
            outEdges.Add(new DraftEdge(
                mesh.Vertices[e.VertexA],
                mesh.Vertices[e.VertexB],
                na,
                nb,
                e.IsBoundary,
                e.DihedralDegrees));
        }
    }

    private static void AppendPanelFrame(StringBuilder sb, double x, double y, double w, double h, string label)
    {
        sb.Append(CultureInfo.InvariantCulture,
            $"<rect x=\"{x:F1}\" y=\"{y:F1}\" width=\"{w:F1}\" height=\"{h:F1}\" fill=\"#FFFFFF\" stroke=\"#CBD5E1\" stroke-width=\"1.0\"/>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"<text x=\"{x + 12:F1}\" y=\"{y + 20:F1}\" font-family=\"ui-monospace, Menlo, monospace\" font-size=\"12\" font-weight=\"700\" fill=\"#334155\">{label}</text>\n");
    }

    private static void RenderOrthoPanel(
        StringBuilder sb,
        List<DraftEdge> edges,
        Aabb bounds,
        OrthoCam cam,
        double scale,
        double panelX,
        double panelY,
        double panelW,
        double panelH,
        string dimHLabel,
        string dimVLabel,
        double spanU,
        double spanV)
    {
        ProjectBounds(bounds, cam, out double uMin, out double uMax, out double vMin, out double vMax);
        double uMid = 0.5 * (uMin + uMax);
        double vMid = 0.5 * (vMin + vMax);
        double cx = panelX + (panelW * 0.5) - 10.0;
        double cy = panelY + (panelH * 0.5) + 4.0;

        var visibleBuf = new StringBuilder(4096);
        var hiddenBuf = new StringBuilder(2048);

        for (int i = 0; i < edges.Count; i++)
        {
            DraftEdge e = edges[i];
            double dotA = -e.NormalA.Dot(cam.Forward);
            double dotB = e.IsBoundary ? -1.0 : -e.NormalB.Dot(cam.Forward);

            bool frontA = dotA > 1e-4;
            bool frontB = !e.IsBoundary && dotB > 1e-4;
            bool isSilhouette = !e.IsBoundary && ((dotA > 1e-4 && dotB <= 1e-4) || (dotB > 1e-4 && dotA <= 1e-4));
            bool isFeature = e.IsBoundary || e.DihedralDeg >= 25.0 || isSilhouette;
            if (!isFeature)
            {
                continue;
            }

            double x0 = cx + ((e.A.Dot(cam.Right) - uMid) * scale);
            double y0 = cy - ((e.A.Dot(cam.Up) - vMid) * scale);
            double x1 = cx + ((e.B.Dot(cam.Right) - uMid) * scale);
            double y1 = cy - ((e.B.Dot(cam.Up) - vMid) * scale);

            if (Hypot(x1 - x0, y1 - y0) < 0.25)
            {
                continue;
            }

            if (frontA || frontB || e.IsBoundary)
            {
                visibleBuf.Append(CultureInfo.InvariantCulture, $"M{x0:F2},{y0:F2}L{x1:F2},{y1:F2}");
            }
            else
            {
                hiddenBuf.Append(CultureInfo.InvariantCulture, $"M{x0:F2},{y0:F2}L{x1:F2},{y1:F2}");
            }
        }

        if (hiddenBuf.Length > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<path d=\"{hiddenBuf}\" fill=\"none\" stroke=\"#CBD5E1\" stroke-width=\"0.8\" stroke-dasharray=\"4,3\" stroke-linecap=\"round\"/>\n");
        }

        if (visibleBuf.Length > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<path d=\"{visibleBuf}\" fill=\"none\" stroke=\"#0F172A\" stroke-width=\"1.35\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/>\n");
        }

        // Engineering dimension lines around the projected geometry bounding box.
        double halfW = 0.5 * spanU * scale;
        double halfH = 0.5 * spanV * scale;
        double gx0 = cx - halfW;
        double gx1 = cx + halfW;
        double gy0 = cy - halfH;
        double gy1 = cy + halfH;

        // Horizontal dimension below geometry.
        double dimY = gy1 + 22.0;
        sb.Append("<g font-family=\"ui-monospace, Menlo, monospace\" font-size=\"11\" fill=\"#1D4ED8\">\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <line x1=\"{gx0:F1}\" y1=\"{gy1 + 4:F1}\" x2=\"{gx0:F1}\" y2=\"{dimY + 5:F1}\" stroke=\"#93C5FD\" stroke-width=\"0.9\"/>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <line x1=\"{gx1:F1}\" y1=\"{gy1 + 4:F1}\" x2=\"{gx1:F1}\" y2=\"{dimY + 5:F1}\" stroke=\"#93C5FD\" stroke-width=\"0.9\"/>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <line x1=\"{gx0:F1}\" y1=\"{dimY:F1}\" x2=\"{gx1:F1}\" y2=\"{dimY:F1}\" stroke=\"#2563EB\" stroke-width=\"1.0\" marker-start=\"url(#arr)\" marker-end=\"url(#arr)\"/>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <text x=\"{0.5 * (gx0 + gx1):F1}\" y=\"{dimY + 14:F1}\" text-anchor=\"middle\">{dimHLabel}</text>\n");

        // Vertical dimension to the right of geometry.
        double dimX = gx1 + 24.0;
        sb.Append(CultureInfo.InvariantCulture,
            $"  <line x1=\"{gx1 + 4:F1}\" y1=\"{gy0:F1}\" x2=\"{dimX + 5:F1}\" y2=\"{gy0:F1}\" stroke=\"#93C5FD\" stroke-width=\"0.9\"/>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <line x1=\"{gx1 + 4:F1}\" y1=\"{gy1:F1}\" x2=\"{dimX + 5:F1}\" y2=\"{gy1:F1}\" stroke=\"#93C5FD\" stroke-width=\"0.9\"/>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <line x1=\"{dimX:F1}\" y1=\"{gy0:F1}\" x2=\"{dimX:F1}\" y2=\"{gy1:F1}\" stroke=\"#2563EB\" stroke-width=\"1.0\" marker-start=\"url(#arr)\" marker-end=\"url(#arr)\"/>\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"  <text x=\"{dimX + 8:F1}\" y=\"{0.5 * (gy0 + gy1) + 4:F1}\" text-anchor=\"start\">{dimVLabel}</text>\n");
        sb.Append("</g>\n");
    }

    private static void RenderIsoPanel(
        StringBuilder sb,
        List<PolyMesh> meshes,
        List<DraftEdge> edges,
        Aabb bounds,
        OrthoCam cam,
        double panelX,
        double panelY,
        double panelW,
        double panelH)
    {
        ProjectBounds(bounds, cam, out double uMin, out double uMax, out double vMin, out double vMax);
        double uMid = 0.5 * (uMin + uMax);
        double vMid = 0.5 * (vMin + vMax);
        double scale = System.Math.Min(
            (panelW - 60.0) / System.Math.Max(uMax - uMin, 1e-6),
            (panelH - 60.0) / System.Math.Max(vMax - vMin, 1e-6));

        double cx = panelX + (panelW * 0.5);
        double cy = panelY + (panelH * 0.5) + 8.0;

        Vec3 keyLight = ((cam.Right * -0.45) + (cam.Up * 0.65) - (cam.Forward * 0.75)).Normalized();

        var isoTris = new List<IsoTri>(1024);
        for (int mi = 0; mi < meshes.Count; mi++)
        {
            PolyMesh m = meshes[mi];
            var mats = m.Materials;

            for (int fi = 0; fi < m.Faces.Length; fi++)
            {
                Face f = m.Faces[fi];
                var fv = f.VertexIndices;
                if (fv.Length < 3)
                {
                    continue;
                }

                float br = 0.74f, bg = 0.80f, bb = 0.88f;
                if (!mats.IsDefaultOrEmpty && f.MaterialId < mats.Length)
                {
                    var col = mats[f.MaterialId].Color;
                    br = 0.35f + (0.65f * System.Math.Clamp(col.R, 0f, 1f));
                    bg = 0.35f + (0.65f * System.Math.Clamp(col.G, 0f, 1f));
                    bb = 0.35f + (0.65f * System.Math.Clamp(col.B, 0f, 1f));
                }

                Vec3 v0 = m.Vertices[fv[0]];
                for (int k = 1; k < fv.Length - 1; k++)
                {
                    Vec3 v1 = m.Vertices[fv[k]];
                    Vec3 v2 = m.Vertices[fv[k + 1]];
                    Vec3 n = (v1 - v0).Cross(v2 - v0).Normalized();
                    if (n.LengthSquared < 1e-12)
                    {
                        continue;
                    }

                    // Backface cull for a clean painter's-algorithm isometric fill.
                    if (-n.Dot(cam.Forward) <= 1e-4)
                    {
                        continue;
                    }

                    double depth = ((v0 + v1 + v2) * (1.0 / 3.0)).Dot(cam.Forward);
                    float diff = 0.45f + (0.55f * (float)System.Math.Max(n.Dot(keyLight), 0.0));
                    byte sr = (byte)System.Math.Clamp(MathF.Round(br * diff * 255.0f), 0f, 255f);
                    byte sg = (byte)System.Math.Clamp(MathF.Round(bg * diff * 255.0f), 0f, 255f);
                    byte sbVal = (byte)System.Math.Clamp(MathF.Round(bb * diff * 255.0f), 0f, 255f);

                    isoTris.Add(new IsoTri(v0, v1, v2, n, depth, sr, sg, sbVal));
                }
            }
        }

        // Painter's sort back-to-front (largest forward depth first).
        isoTris.Sort(static (a, b) => b.Depth.CompareTo(a.Depth));

        // Cap vector polygon fills on ultra-dense meshes while keeping full sharp-edge linework.
        int step = isoTris.Count > 6000 ? isoTris.Count / 6000 : 1;
        sb.Append("<g stroke=\"none\">\n");
        for (int i = 0; i < isoTris.Count; i += step)
        {
            IsoTri t = isoTris[i];
            double x0 = cx + ((t.A.Dot(cam.Right) - uMid) * scale);
            double y0 = cy - ((t.A.Dot(cam.Up) - vMid) * scale);
            double x1 = cx + ((t.B.Dot(cam.Right) - uMid) * scale);
            double y1 = cy - ((t.B.Dot(cam.Up) - vMid) * scale);
            double x2 = cx + ((t.C.Dot(cam.Right) - uMid) * scale);
            double y2 = cy - ((t.C.Dot(cam.Up) - vMid) * scale);

            sb.Append(CultureInfo.InvariantCulture,
                $"  <polygon points=\"{x0:F1},{y0:F1} {x1:F1},{y1:F1} {x2:F1},{y2:F1}\" fill=\"rgb({t.ShadeR},{t.ShadeG},{t.ShadeB})\" stroke=\"rgb({t.ShadeR},{t.ShadeG},{t.ShadeB})\" stroke-width=\"0.4\" stroke-linejoin=\"round\"/>\n");
        }

        sb.Append("</g>\n");

        var isoEdges = new StringBuilder(4096);
        for (int i = 0; i < edges.Count; i++)
        {
            DraftEdge e = edges[i];
            double dotA = -e.NormalA.Dot(cam.Forward);
            double dotB = e.IsBoundary ? -1.0 : -e.NormalB.Dot(cam.Forward);
            bool visible = dotA > 1e-4 || (!e.IsBoundary && dotB > 1e-4) || e.IsBoundary;
            if (!visible)
            {
                continue;
            }

            bool isSilhouette = !e.IsBoundary && ((dotA > 1e-4 && dotB <= 1e-4) || (dotB > 1e-4 && dotA <= 1e-4));
            if (!e.IsBoundary && e.DihedralDeg < 25.0 && !isSilhouette)
            {
                continue;
            }

            double x0 = cx + ((e.A.Dot(cam.Right) - uMid) * scale);
            double y0 = cy - ((e.A.Dot(cam.Up) - vMid) * scale);
            double x1 = cx + ((e.B.Dot(cam.Right) - uMid) * scale);
            double y1 = cy - ((e.B.Dot(cam.Up) - vMid) * scale);
            if (Hypot(x1 - x0, y1 - y0) < 0.25)
            {
                continue;
            }

            isoEdges.Append(CultureInfo.InvariantCulture, $"M{x0:F2},{y0:F2}L{x1:F2},{y1:F2}");
        }

        if (isoEdges.Length > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<path d=\"{isoEdges}\" fill=\"none\" stroke=\"#0F172A\" stroke-width=\"1.1\" stroke-linecap=\"round\"/>\n");
        }
    }

    private static void ProjectBounds(
        Aabb bb,
        OrthoCam cam,
        out double uMin,
        out double uMax,
        out double vMin,
        out double vMax)
    {
        uMin = vMin = double.PositiveInfinity;
        uMax = vMax = double.NegativeInfinity;

        for (int corner = 0; corner < 8; corner++)
        {
            Vec3 p = new(
                (corner & 1) == 0 ? bb.Min.X : bb.Max.X,
                (corner & 2) == 0 ? bb.Min.Y : bb.Max.Y,
                (corner & 4) == 0 ? bb.Min.Z : bb.Max.Z);

            double u = p.Dot(cam.Right);
            double v = p.Dot(cam.Up);
            if (u < uMin)
            {
                uMin = u;
            }

            if (u > uMax)
            {
                uMax = u;
            }

            if (v < vMin)
            {
                vMin = v;
            }

            if (v > vMax)
            {
                vMax = v;
            }
        }
    }

    private static string FormatDim(double val, string unitCode) =>
        string.Create(CultureInfo.InvariantCulture, $"{val:F3} {unitCode}");

    private static double Hypot(double x, double y) =>
        System.Math.Sqrt((x * x) + (y * y));

    private static string EscapeXml(string s) =>
        s.Replace("&", "&amp;", StringComparison.Ordinal)
         .Replace("<", "&lt;", StringComparison.Ordinal)
         .Replace(">", "&gt;", StringComparison.Ordinal)
         .Replace("\"", "&quot;", StringComparison.Ordinal);
}
