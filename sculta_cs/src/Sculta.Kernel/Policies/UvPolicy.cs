using System;

namespace Sculta.Kernel.Policies;

/// <summary>
/// One of the twelve UV unwrapping and atlas packing strategy arms embossed in
/// the static contextual bandit table.
/// </summary>
public readonly record struct UvPolicy(
    double SeedDotMin,
    double SplitFillThresh,
    int SplitMinFaces,
    double SplitGainRatio,
    int SplitMaxDepth,
    double WasteFrac,
    double TargetMaxSideMult,
    double StripGainRatio,
    int StripMaxDepth,
    int PermTrials,
    byte PrimarySort,
    byte PrimaryHeuristic,
    bool AbsorbSmall)
{
    public const int ArmCount = 12;

    public static ReadOnlySpan<double> SplitFractions => [0.12, 0.22, 0.35, 0.50, 0.65, 0.78, 0.88];

    public static UvPolicy Baseline => Arms[0];

    public static readonly UvPolicy[] Arms =
    [
        // Arm 0: Exact original baseline
        new(0.2588, 0.8200, 6, 0.9200, 4, 0.0040, 1.15, 0.90, 4, 21, 0, 0, false),
        // Arm 1: Tight-curved balanced
        new(0.5733, 0.8500, 6, 0.9200, 4, 0.0040, 1.15, 0.90, 4, 21, 1, 1, false),
        // Arm 2: Aggressive concave / L-bracket and shell splitter
        new(0.3500, 0.8800, 2, 0.9500, 5, 0.0020, 0.95, 0.92, 4, 24, 1, 0, false),
        // Arm 3: Tight strip slicer + island absorption (twisted bars, pipes, cylinders)
        new(0.4500, 0.8400, 3, 0.9400, 4, 0.0030, 0.78, 0.92, 5, 24, 0, 2, true),
        // Arm 4: High-curvature dome / beveled cylinder / L-bracket
        new(0.7200, 0.8600, 4, 0.9400, 4, 0.0030, 0.90, 0.92, 4, 21, 2, 1, false),
        // Arm 5: Medium-curvature + concave hybrid (beveled enclosures, mugs)
        new(0.5800, 0.8800, 2, 0.9500, 5, 0.0020, 0.82, 0.92, 5, 28, 1, 0, false),
        // Arm 6: Fast compact prismatic + island absorption (clean boxes, twisted bars)
        new(0.2588, 0.7800, 2, 0.9200, 3, 0.0050, 1.25, 0.88, 3, 12, 0, 0, true),
        // Arm 7: Low-drift strip preservation + aggressive length cut (twisted/swept rails)
        new(0.2000, 0.8500, 3, 0.9400, 4, 0.0020, 0.72, 0.93, 5, 24, 5, 2, true),
        // Arm 8: Perforated plate / flange / concave shell specialist
        new(0.5000, 0.9000, 2, 0.9600, 5, 0.0015, 0.88, 0.92, 4, 28, 3, 0, false),
        // Arm 9: Fine curvature + island absorption (spheres, domes, organic)
        new(0.6600, 0.8400, 4, 0.9300, 4, 0.0040, 0.75, 0.91, 4, 18, 1, 4, true),
        // Arm 10: Loose-curvature moderate-split + absorption (smooth ducts, revolved vessels)
        new(0.3800, 0.8600, 3, 0.9400, 4, 0.0025, 0.85, 0.92, 4, 24, 2, 0, true),
        // Arm 11: Conservative low-chart budget (heavy assemblies, clean boxes/mugs)
        new(0.3000, 0.7800, 8, 0.9000, 2, 0.0080, 1.10, 0.88, 3, 10, 1, 1, false)
    ];
}
