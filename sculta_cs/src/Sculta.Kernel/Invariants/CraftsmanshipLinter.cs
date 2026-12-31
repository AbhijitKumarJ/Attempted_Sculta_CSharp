using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Sculta.Kernel.Spatial;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Invariants;

/// <summary>
/// Zero-ML Layer A linter: watertightness, degenerate-face fraction,
/// thin-wall proxy, extreme aspect ratio, raw primitives, and the pairwise
/// assembly contact graph.
/// </summary>
public sealed class CraftsmanshipLinter : ICraftsmanshipLinter
{
    private readonly ISpatialQueryService _spatial;

    public CraftsmanshipLinter(ISpatialQueryService spatial)
    {
        _spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
    }

    public LintReport Lint(
        IReadOnlyList<(string Name, PolyMesh Mesh, MeshInvariants Invariants)> parts,
        LintOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(parts);
        LintOptions effectiveOptions = options ?? new LintOptions();
        var findings = ImmutableArray.CreateBuilder<LintFinding>();
        var meshPairs = new List<(string Name, PolyMesh Mesh)>(parts.Count);

        for (int i = 0; i < parts.Count; i++)
        {
            (string name, PolyMesh mesh, MeshInvariants invariants) = parts[i];
            meshPairs.Add((name, mesh));

            if (!invariants.Watertight ||
                invariants.NonManifoldEdges > 0 ||
                invariants.NonManifoldVerts > 0 ||
                invariants.BoundaryEdges > 0)
            {
                findings.Add(new LintFinding(
                    LintSeverity.Warn,
                    "INVALID_SOLID",
                    name,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"non-manifold/open solid (WT={invariants.Watertight}, CW={invariants.ConsistentWinding}, NM={invariants.NonManifoldEdges}, NMV={invariants.NonManifoldVerts}, B={invariants.BoundaryEdges})")));
            }

            if (invariants.Faces > 0 &&
                ((double)invariants.DegenerateFaces / invariants.Faces) > effectiveOptions.DegenerateFaceFraction)
            {
                findings.Add(new LintFinding(
                    LintSeverity.Warn,
                    "DEGENERATE_FACES",
                    name,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{invariants.DegenerateFaces}/{invariants.Faces} micro-sliver faces ({(100.0 * invariants.DegenerateFaces / invariants.Faces):F2}% > {100.0 * effectiveOptions.DegenerateFaceFraction:F2}%)")));
            }

            double bboxDiagonal = invariants.Size.Length == 3
                ? Math.Sqrt(
                    invariants.Size[0] * invariants.Size[0] +
                    invariants.Size[1] * invariants.Size[1] +
                    invariants.Size[2] * invariants.Size[2])
                : 0.0;

            if (invariants.SurfaceArea > 1e-12 && invariants.Volume > 0.0 && bboxDiagonal > 1e-12)
            {
                // Characteristic thickness proxy t ~= 2 * V / A, normalised by
                // the bounding-box diagonal so the threshold is scale-free.
                double wallProxy = (2.0 * invariants.Volume) / invariants.SurfaceArea / bboxDiagonal;
                if (wallProxy < effectiveOptions.ThinWallProxyThreshold)
                {
                    findings.Add(new LintFinding(
                        LintSeverity.Warn,
                        "THIN_WALL",
                        name,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"paper-thin geometry (wall_proxy={wallProxy:F4} < {effectiveOptions.ThinWallProxyThreshold:F4})")));
                }
            }

            if (invariants.Size.Length == 3)
            {
                double minDimension = System.Math.Min(
                    invariants.Size[0],
                    System.Math.Min(invariants.Size[1], invariants.Size[2]));
                double maxDimension = System.Math.Max(
                    invariants.Size[0],
                    System.Math.Max(invariants.Size[1], invariants.Size[2]));
                double midDimension = invariants.Size[0] + invariants.Size[1] + invariants.Size[2]
                    - minDimension - maxDimension;
                bool isSheet = midDimension >= 3.0 * minDimension;
                double limit = isSheet ? effectiveOptions.SheetAspectRatio : effectiveOptions.ExtremeAspectRatio;
                double aspect = maxDimension / minDimension;
                if (minDimension > 1e-12 && aspect > limit)
                {
                    findings.Add(new LintFinding(
                        LintSeverity.Warn,
                        "EXTREME_ASPECT",
                        name,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"extreme aspect ratio ({aspect:F1}:1 > {limit:F1}:1)")));
                }
            }

            if (effectiveOptions.IncludeRawBox && invariants.Verts == 8 && invariants.Faces == 6)
            {
                findings.Add(new LintFinding(
                    LintSeverity.Info,
                    "RAW_BOX",
                    name,
                    "un-beveled raw 6-face CAD box (consider bevel() or feature detail)"));
            }
        }

        ImmutableArray<PartContact> contacts = _spatial.BuildAssemblyContactGraph(meshPairs);
        for (int i = 0; i < contacts.Length; i++)
        {
            PartContact contact = contacts[i];
            if (contact.Kind == ContactKind.Intersecting)
            {
                findings.Add(new LintFinding(
                    LintSeverity.Warn,
                    "PART_INTERSECTION",
                    $"{contact.PartA}<->{contact.PartB}",
                    "parts volumetrically interpenetrate (add clearance or boolean-union)"));
            }
            else if (contact.Kind == ContactKind.NearGap)
            {
                findings.Add(new LintFinding(
                    LintSeverity.Warn,
                    "GRAZING_GAP",
                    $"{contact.PartA}<->{contact.PartB}",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"unintended micro-gap (min_dist={contact.MinDistance:F5}); seat flush with on()/align() or widen clearance")));
            }
        }

        ImmutableArray<LintFinding> builtFindings = findings.ToImmutable();
        bool clean = builtFindings.IsEmpty;
        string text = FormatLintText(clean, builtFindings, contacts);

        return new LintReport(clean, builtFindings, contacts, text);
    }

    private static string FormatLintText(
        bool clean,
        ImmutableArray<LintFinding> findings,
        ImmutableArray<PartContact> contacts)
    {
        var builder = new StringBuilder();
        builder.Append(clean ? "LINT clean" : $"LINT findings={findings.Length}");

        for (int i = 0; i < findings.Length; i++)
        {
            LintFinding finding = findings[i];
            builder.Append('\n')
                .Append(finding.Severity == LintSeverity.Warn ? "WARN" : "INFO")
                .Append(' ')
                .Append(finding.Code)
                .Append(" [")
                .Append(finding.Part)
                .Append("]: ")
                .Append(finding.Message);
        }

        for (int i = 0; i < contacts.Length; i++)
        {
            PartContact contact = contacts[i];
            if (contact.Kind == ContactKind.Disjoint)
            {
                continue;
            }

            string tag = contact.Kind switch
            {
                ContactKind.Intersecting => "INTERSECTING",
                ContactKind.FlushContact => "CONTACT",
                ContactKind.NearGap => "NEAR_GAP",
                _ => "DISJOINT"
            };
            builder.Append('\n')
                .Append(string.Create(
                    CultureInfo.InvariantCulture,
                    $"CONTACT {contact.PartA} <-> {contact.PartB}: {tag} (d={contact.MinDistance:G4})"));
        }

        return builder.ToString();
    }
}
