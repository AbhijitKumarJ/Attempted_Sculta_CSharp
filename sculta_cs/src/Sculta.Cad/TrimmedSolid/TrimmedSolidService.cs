using System;
using System.Collections.Generic;
using Sculta.Kernel.Sketch;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Cad.TrimmedSolid;

public sealed record TrimmedPlanarFaceSpec(
    IReadOnlyList<Pt2> OuterLoop,
    IReadOnlyList<IReadOnlyList<Pt2>>? HoleLoops = null,
    double Thickness = 1.0);

/// <summary>
/// Pure-C# trimmed planar solid builder supporting outer + hole loops via <see cref="Sketch2D.ExtrudeRegion"/>
/// (upstream <c>sculta-cad/src/trimmed_solid.rs</c>).
/// </summary>
public static class TrimmedSolidService
{
    public static PolyMesh ExtrudeTrimmedLoop(TrimmedPlanarFaceSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.OuterLoop.Count < 3)
        {
            throw CadException.InvalidGeometry("Trimmed face outer loop must have at least 3 vertices.");
        }

        if (!double.IsFinite(spec.Thickness) || spec.Thickness <= 1e-9)
        {
            throw CadException.InvalidOption("Trimmed solid thickness must be finite and positive.");
        }

        var loops = new List<IReadOnlyList<Pt2>> { spec.OuterLoop };
        if (spec.HoleLoops is not null)
        {
            foreach (var hole in spec.HoleLoops)
            {
                if (hole.Count >= 3) loops.Add(hole);
            }
        }

        return Sketch2D.ExtrudeRegion(loops, 0.0, spec.Thickness);
    }
}
