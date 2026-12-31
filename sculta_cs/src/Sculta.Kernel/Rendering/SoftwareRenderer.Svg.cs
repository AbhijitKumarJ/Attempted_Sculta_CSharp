using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Sculta.Kernel.Rendering.Internal;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.Kernel.Rendering;

public sealed partial class SoftwareRenderer
{
    // CA1822 is suppressed because these are partial implementations of the
    // ISoftwareRenderer instance contract; making them static would break it.
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Instance implementation of the ISoftwareRenderer contract.")]
    public partial string RenderBlueprintSvg(PolyMesh mesh, string title, LengthUnit unit) =>
        SvgBlueprintDrafter.Draft(mesh, title, unit);

    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Instance implementation of the ISoftwareRenderer contract.")]
    public partial string RenderSceneBlueprintSvg(IReadOnlyList<PolyMesh> parts, string title, LengthUnit unit) =>
        SvgBlueprintDrafter.DraftScene(parts, title, unit);
}
