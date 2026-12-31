using System.Collections.Immutable;
using Sculta.Addons.Print.Dfm;
using Sculta.Addons.Print.Loading;
using Sculta.Primitives.Topology;

namespace Sculta.Addons.Print.Orient;

public sealed record OrientCandidate(
    int Index,
    string Source,
    double[] DownDirection,
    double ZYawDeg,
    double[] RotationDeg,
    double[][] RotationMatrix,
    double Score,
    bool PrintableFast,
    bool BuildVolumeOk,
    bool BedAdhesionOk,
    int CriticalCount,
    int WarningCount,
    int FloatingIslandCount,
    int UnsupportedCeilingCount,
    double OverhangAreaMm2,
    double SupportVolumeProxyMm3,
    double BedContactAreaMm2,
    double HeightToWidthRatio,
    double ZHeightMm,
    int AmsSwapCount,
    double PurgeMassG);

public sealed record OrientResult(
    PolyMesh Mesh,
    DfmReport Report,
    OrientCandidate Best,
    bool RotatedFromInput,
    int CandidatesEvaluated,
    ImmutableArray<OrientCandidate> Candidates);

public sealed record MultiPartOrientResult(
    LoadedGeometry OrientedGeometry,
    DfmReport Report,
    OrientCandidate Best,
    bool RotatedFromInput,
    int CandidatesEvaluated,
    ImmutableArray<OrientCandidate> Candidates);
