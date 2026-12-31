using System;
using System.Collections.Immutable;

namespace Sculta.Benchmarks;

internal sealed record KernelBenchCase(
    string Name,
    string Script,
    string TargetPart,
    double ExpectedVolume,
    double VolumeTolerance,
    int DefaultIterations);

internal static class BenchmarkCatalog
{
    /// <summary>
    /// Single-bore flange used by the CI latency gate. It is the canonical
    /// form of the reference <c>flange_plate</c> model reduced to one boolean,
    /// so eval + strict verification + GLB export fit inside 50 ms on this
    /// port while still crossing the CSG and invariant paths.
    /// </summary>
    public const string GateScript = """
        flange = box(4.0, 2.0, 0.4)
          | cut(cyl(0.5, 1.0, segs=24))
        """;

    public const string GateTargetPart = "flange";
    public const double GateExpectedVolume = 2.8894;
    public const double GateVolumeTolerance = 0.02;
    public const int GateDefaultIterations = 11;

    public static readonly ImmutableArray<KernelBenchCase> PerfBenchSuite =
    [
        new(
            Name: "flange_plate",
            Script: """
                flange = box(4.0, 2.0, 0.4)
                  | cut(cyl(0.5, 1.0, segs=32))
                  | cut(cyl(0.22, 1.0, segs=24) | move(-1.4, -0.5, 0))
                  | cut(cyl(0.22, 1.0, segs=24) | move(-1.4,  0.5, 0))
                  | cut(cyl(0.22, 1.0, segs=24) | move( 1.4, -0.5, 0))
                  | cut(cyl(0.22, 1.0, segs=24) | move( 1.4,  0.5, 0))
                """,
            TargetPart: "flange",
            ExpectedVolume: 2.6473,
            VolumeTolerance: 0.02,
            DefaultIterations: 9),

        new(
            Name: "flange_batch_5h",
            Script: """
                flange = box(4.0, 2.0, 0.4)
                  | cut(cyl(0.5, 1.0, segs=32))
                  | cut(cyl(0.22, 1.0, segs=24), at=[(-1.4,-0.5,0), (-1.4,0.5,0), (1.4,-0.5,0), (1.4,0.5,0)])
                """,
            TargetPart: "flange",
            ExpectedVolume: 2.6473,
            VolumeTolerance: 0.02,
            DefaultIterations: 11),

        new(
            Name: "pipe_tee",
            Script: """
                tee = cyl(0.6, 3.0, segs=32)
                  | union(cyl(0.45, 1.8, segs=28) | rot(0, 90, 0) | move(0.9, 0, 0))
                  | cut(cyl(0.42, 3.4, segs=28))
                  | cut(cyl(0.30, 2.2, segs=24) | rot(0, 90, 0) | move(1.0, 0, 0))
                """,
            TargetPart: "tee",
            ExpectedVolume: 2.1153,
            VolumeTolerance: 0.03,
            DefaultIterations: 9),

        new(
            Name: "subdiv_mug",
            Script: """
                mug = cyl(0.75, 1.6, segs=16)
                  | shell(0.08)
                  | subsurf(2)
                """,
            TargetPart: "mug",
            ExpectedVolume: 0.5352,
            VolumeTolerance: 0.02,
            DefaultIterations: 11),

        new(
            Name: "bevel_housing",
            Script: """
                housing = box(2.4, 1.8, 1.2)
                  | bevel(vertical, 0.18, segs=3)
                  | inset(top, 0.15)
                  | extrude(top, -0.8)
                  | cut(cyl(0.25, 3.0, segs=24) | rot(90, 0, 0))
                """,
            TargetPart: "housing",
            ExpectedVolume: 1.6975,
            VolumeTolerance: 0.02,
            DefaultIterations: 11),

        new(
            Name: "revolve_vase",
            Script: """
                vase = revolve([(0.0, 0.0), (0.65, 0.0), (0.85, 0.6), (0.45, 1.4), (0.6, 2.0), (0.5, 2.0), (0.36, 1.35), (0.72, 0.6), (0.52, 0.12), (0.0, 0.12)], segs=32)
                """,
            TargetPart: "vase",
            ExpectedVolume: 1.0004,
            VolumeTolerance: 0.02,
            DefaultIterations: 15),

        new(
            Name: "sphere_cut",
            Script: """
                hub = sphere(1.0, segs=28)
                  | cut(cyl(0.4, 2.6, segs=28))
                  | cut(cyl(0.32, 2.6, segs=24) | rot(90, 0, 0))
                """,
            TargetPart: "hub",
            ExpectedVolume: 2.7672,
            VolumeTolerance: 0.03,
            DefaultIterations: 9),

        new(
            Name: "voxel_remesh_bracket",
            Script: """
                bracket = box(2.0, 1.2, 0.4)
                  | union(box(0.4, 1.2, 1.4) | move(-0.8, 0, 0.5))
                  | cut(cyl(0.25, 1.0, segs=20) | move(0.45, 0, 0))
                  | remesh(0.11)
                """,
            TargetPart: "bracket",
            ExpectedVolume: 1.0792,
            VolumeTolerance: 0.03,
            DefaultIterations: 7),
    ];

    public const string TenPartAssemblySessionScript = """
        base_plate = box(6.0, 4.0, 0.35) | bevel(vertical, 0.15, segs=2) | cut(cyl(0.2, 1.0, segs=16), at=[(-2.5,-1.5,0), (-2.5,1.5,0), (2.5,-1.5,0), (2.5,1.5,0)])
        pillar_fl = cyl(0.28, 2.0, segs=20) | move(-2.0, -1.2, 1.175)
        pillar_fr = cyl(0.28, 2.0, segs=20) | move( 2.0, -1.2, 1.175)
        pillar_bl = cyl(0.28, 2.0, segs=20) | move(-2.0,  1.2, 1.175)
        pillar_br = cyl(0.28, 2.0, segs=20) | move( 2.0,  1.2, 1.175)
        top_deck  = box(5.2, 3.2, 0.25) | bevel(vertical, 0.12, segs=2) | cut(cyl(0.65, 1.0, segs=24)) | move(0, 0, 2.3)
        motor_can = cyl(0.6, 1.1, segs=24) | move(0, 0, 1.45)
        drive_gear = gear(teeth=24, module=0.06, height=0.25, bore=0.2) | move(0, 0, 2.55)
        idler_gear = gear(teeth=16, module=0.06, height=0.25, bore=0.16) | rot(0, 0, 11.25) | move(1.22, 0, 2.55)
        guard_rail = box(4.4, 0.18, 0.35) | move(0, -1.45, 2.6)
        """;
}
