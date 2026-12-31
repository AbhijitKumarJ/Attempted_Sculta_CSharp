using System.Collections.Immutable;
using Sculta.Primitives.Selectors;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Selectors;

public interface ISelectorResolver
{
    ImmutableArray<int> SelectFaces(PolyMesh mesh, FaceSelector selector);

    ImmutableArray<ResolvedEdge> SelectEdges(PolyMesh mesh, EdgeSelector selector);
}
