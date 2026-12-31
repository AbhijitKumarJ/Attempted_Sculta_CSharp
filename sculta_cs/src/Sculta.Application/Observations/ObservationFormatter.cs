using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sculta.Application.State;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.Application.Observations;

/// <summary>
/// Compact ~100-token observation protocol: delta-first part lines, silent
/// staleness when artifacts are current, one-part drill-down, and Levenshtein
/// "error scent" suggestions for typos.
/// </summary>
public static class ObservationFormatter
{
    public static Observation FormatScene(
        SceneSnapshot snapshot,
        ulong revision,
        SceneSyncStatus sync,
        double elapsedMs,
        IReadOnlyDictionary<string, MeshInvariants>? previousInvariants,
        IReadOnlyList<string> queryNotes,
        IReadOnlyList<string> evalWarnings,
        bool booleanApproximate = false)
    {
        var invMap = new SortedDictionary<string, MeshInvariants>(StringComparer.Ordinal);
        bool allHealthy = true;

        foreach (KeyValuePair<string, CachedPart> kv in snapshot.Parts)
        {
            invMap[kv.Key] = kv.Value.Invariants;
            if (!IsHealthy(kv.Value.Invariants))
            {
                allHealthy = false;
            }
        }

        string status = allHealthy ? "OK" : "ERR";
        string unitSuffix = snapshot.Unit == LengthUnit.Meter
            ? string.Empty
            : $" unit={snapshot.Unit.ShortCode}";

        var sb = new StringBuilder(512);
        sb.Append(string.Create(CultureInfo.InvariantCulture,
            $"{status} [{elapsedMs:F1}ms] parts={snapshot.Parts.Count}{unitSuffix}\n"));

        var diffSb = new StringBuilder(128);
        bool compressUnchanged = previousInvariants is not null && snapshot.Parts.Count > 2;
        var unchangedHealthy = new List<string>();

        foreach (KeyValuePair<string, CachedPart> kv in snapshot.Parts)
        {
            string name = kv.Key;
            CachedPart part = kv.Value;
            MeshInvariants cur = part.Invariants;

            MeshInvariants? prev = null;
            bool existedBefore = previousInvariants is not null &&
                                 previousInvariants.TryGetValue(name, out prev);
            bool unchanged = existedBefore && prev is not null && InvariantsEqual(prev, cur);

            if (compressUnchanged && unchanged && IsHealthy(cur))
            {
                unchangedHealthy.Add(name);
                continue;
            }

            AppendPartLine(sb, name, part.Mesh, cur, snapshot.PartGroups.GetValueOrDefault(name));

            if (previousInvariants is not null)
            {
                if (!existedBefore)
                {
                    AppendDiffToken(diffSb, $"+{name}");
                }
                else if (!unchanged && previousInvariants.TryGetValue(name, out MeshInvariants? p))
                {
                    double dv = cur.Volume - p.Volume;
                    AppendDiffToken(diffSb, string.Create(CultureInfo.InvariantCulture,
                        $"~{name}(dV={dv:+0.###;-0.###;0})"));
                }
            }
        }

        if (previousInvariants is not null)
        {
            foreach (string oldName in previousInvariants.Keys)
            {
                if (!snapshot.Parts.ContainsKey(oldName))
                {
                    AppendDiffToken(diffSb, $"-{oldName}");
                }
            }
        }

        if (unchangedHealthy.Count > 0)
        {
            sb.Append(string.Create(CultureInfo.InvariantCulture,
                $"unchanged({unchangedHealthy.Count}): {string.Join(", ", unchangedHealthy)} (all WT=ok)\n"));
        }

        if (snapshot.Instances.Count > 0)
        {
            int totalInst = 0;
            foreach (KeyValuePair<string, System.Collections.Immutable.ImmutableArray<SceneInstance>> kv in snapshot.Instances)
            {
                totalInst += kv.Value.Length;
            }

            sb.Append(string.Create(CultureInfo.InvariantCulture,
                $"instances: {totalInst} across {snapshot.Instances.Count} prototype(s)\n"));
        }

        for (int i = 0; i < queryNotes.Count; i++)
        {
            sb.Append("query: ");
            sb.Append(queryNotes[i]);
            sb.Append('\n');
        }

        var warningsCopy = new List<string>(evalWarnings.Count);
        for (int i = 0; i < evalWarnings.Count; i++)
        {
            warningsCopy.Add(evalWarnings[i]);
            sb.Append("warn: ");
            sb.Append(evalWarnings[i]);
            sb.Append('\n');
        }

        if (!string.IsNullOrEmpty(sync.Text))
        {
            sb.Append(sync.Text);
            sb.Append('\n');
        }

        string diffText = diffSb.ToString();
        string fullText = sb.ToString().TrimEnd('\n');

        return new Observation(
            Ok: allHealthy,
            ElapsedMs: Math.Round(elapsedMs, 2),
            Revision: revision,
            Parts: invMap,
            Diff: diffText,
            Warnings: warningsCopy,
            Text: fullText,
            BooleanApproximate: booleanApproximate);
    }

    public static string FormatSinglePart(
        string name,
        CachedPart part,
        string? groupPath,
        LengthUnit unit,
        SceneSyncStatus sync)
    {
        var sb = new StringBuilder(256);
        string unitSuffix = unit == LengthUnit.Meter ? string.Empty : $" unit={unit.ShortCode}";
        string status = IsHealthy(part.Invariants) ? "OK" : "ERR";

        sb.Append(string.Create(CultureInfo.InvariantCulture, $"{status} part={name}{unitSuffix}\n"));
        AppendPartLine(sb, name, part.Mesh, part.Invariants, groupPath);

        if (!string.IsNullOrEmpty(sync.Text))
        {
            sb.Append(sync.Text);
            sb.Append('\n');
        }

        return sb.ToString().TrimEnd('\n');
    }

    public static string FormatSyncLine(
        ulong revision,
        ulong? lastRenderedRev,
        ulong? lastExportedRev,
        bool includeWhenFresh = false)
    {
        bool renderStale = lastRenderedRev is ulong r && r < revision;
        bool exportStale = lastExportedRev is ulong e && e < revision;

        if (!renderStale && !exportStale && !includeWhenFresh)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(64);
        sb.Append(string.Create(CultureInfo.InvariantCulture, $"sync: rev=r{revision}"));

        if (lastRenderedRev is ulong rr)
        {
            sb.Append(renderStale
                ? string.Create(CultureInfo.InvariantCulture, $" render=r{rr}(stale)")
                : string.Create(CultureInfo.InvariantCulture, $" render=r{rr}(fresh)"));
        }

        if (lastExportedRev is ulong er)
        {
            sb.Append(exportStale
                ? string.Create(CultureInfo.InvariantCulture, $" export=r{er}(stale)")
                : string.Create(CultureInfo.InvariantCulture, $" export=r{er}(fresh)"));
        }

        return sb.ToString();
    }

    public static string? SuggestClosest(string query, IEnumerable<string> candidates, int maxDistance = 3)
    {
        string? best = null;
        int bestDist = maxDistance + 1;

        foreach (string candidate in candidates)
        {
            int d = LevenshteinDistance(query, candidate);
            if (d < bestDist)
            {
                bestDist = d;
                best = candidate;
            }
        }

        return best;
    }

    private static void AppendPartLine(
        StringBuilder sb,
        string name,
        PolyMesh mesh,
        MeshInvariants inv,
        string? groupPath)
    {
        string wt = inv.Watertight ? "ok" : "OPEN";
        string grp = string.IsNullOrEmpty(groupPath) ? string.Empty : $" [{groupPath}]";

        double minX = Component(inv.BboxMin, 0);
        double minY = Component(inv.BboxMin, 1);
        double minZ = Component(inv.BboxMin, 2);
        double maxX = Component(inv.BboxMax, 0);
        double maxY = Component(inv.BboxMax, 1);
        double maxZ = Component(inv.BboxMax, 2);
        double sx = Component(inv.Size, 0);
        double sy = Component(inv.Size, 1);
        double sz = Component(inv.Size, 2);

        sb.Append(string.Create(CultureInfo.InvariantCulture,
            $"  {name}{grp}: V={inv.Verts} F={inv.Faces} WT={wt} NM={inv.NonManifoldEdges} B={inv.BoundaryEdges} g={inv.Genus} vol={inv.Volume:F4} size=({sx:F3},{sy:F3},{sz:F3}) bbox=[({minX:F3},{minY:F3},{minZ:F3})..({maxX:F3},{maxY:F3},{maxZ:F3})]"));

        string tags = SummarizeFaceTags(mesh);
        if (!string.IsNullOrEmpty(tags))
        {
            sb.Append(" tags={");
            sb.Append(tags);
            sb.Append('}');
        }

        sb.Append('\n');
    }

    private static double Component(double[] values, int index) =>
        values is not null && index < values.Length ? values[index] : 0.0;

    private static string SummarizeFaceTags(PolyMesh mesh)
    {
        if (mesh.Faces.Length == 0)
        {
            return string.Empty;
        }

        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            System.Collections.Immutable.ImmutableArray<string> tags = mesh.Faces[fi].Tags;
            for (int t = 0; t < tags.Length; t++)
            {
                string tag = tags[t];
                counts.TryGetValue(tag, out int c);
                counts[tag] = c + 1;
            }
        }

        if (counts.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(64);
        bool first = true;
        foreach (KeyValuePair<string, int> kv in counts)
        {
            if (!first)
            {
                sb.Append(',');
            }

            first = false;
            sb.Append(kv.Key);
            sb.Append(':');
            sb.Append(kv.Value.ToString(CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    private static bool IsHealthy(MeshInvariants inv) =>
        inv.Watertight &&
        inv.NonManifoldEdges == 0 &&
        inv.NonManifoldVerts == 0 &&
        inv.BoundaryEdges == 0 &&
        inv.ConsistentWinding &&
        inv.NanVerts == 0 &&
        inv.Volume > 1e-12;

    private static bool InvariantsEqual(MeshInvariants a, MeshInvariants b) =>
        a.Verts == b.Verts &&
        a.Faces == b.Faces &&
        a.Watertight == b.Watertight &&
        a.NonManifoldEdges == b.NonManifoldEdges &&
        a.NonManifoldVerts == b.NonManifoldVerts &&
        a.BoundaryEdges == b.BoundaryEdges &&
        a.Genus == b.Genus &&
        Math.Abs(a.Volume - b.Volume) <= 1e-7 &&
        BoundsEqual(a.BboxMin, b.BboxMin) &&
        BoundsEqual(a.BboxMax, b.BboxMax);

    private static bool BoundsEqual(double[] a, double[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (Math.Abs(a[i] - b[i]) > 1e-6)
            {
                return false;
            }
        }

        return true;
    }

    private static void AppendDiffToken(StringBuilder sb, string token)
    {
        if (sb.Length > 0)
        {
            sb.Append(' ');
        }

        sb.Append(token);
    }

    private static int LevenshteinDistance(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (a.Length == 0)
        {
            return b.Length;
        }

        if (b.Length == 0)
        {
            return a.Length;
        }

        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];

        for (int j = 0; j <= b.Length; j++)
        {
            prev[j] = j;
        }

        for (int i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            char ca = char.ToLowerInvariant(a[i - 1]);
            for (int j = 1; j <= b.Length; j++)
            {
                char cb = char.ToLowerInvariant(b[j - 1]);
                int cost = ca == cb ? 0 : 1;
                curr[j] = Math.Min(
                    Math.Min(curr[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);
            }

            (prev, curr) = (curr, prev);
        }

        return prev[b.Length];
    }
}
