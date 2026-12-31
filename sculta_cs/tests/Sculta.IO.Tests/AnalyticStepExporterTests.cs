using System.Text;
using Sculta.IO.Exporters;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Primitives;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;
using Xunit;

namespace Sculta.IO.Tests;

public sealed class AnalyticStepExporterTests
{
    private readonly PrimitiveFactory _primitives = new();

    [Fact]
    public void ExportBytes_LiftsBoxCylinderConeSphereTorusToAnalyticBRep()
    {
        PolyMesh box = _primitives.CreateBox(2, 3, 4);
        string boxStep = Encoding.ASCII.GetString(AnalyticStepExporter.ExportBytes(box, LengthUnit.Millimeter));
        Assert.Contains("MANIFOLD_SOLID_BREP", boxStep);
        Assert.Contains("PLANE", boxStep);
        Assert.Contains("LINE", boxStep);
        Assert.Contains(".MILLI.,.METRE.", boxStep);

        PolyMesh cyl = _primitives.CreateCylinder(1.0, 3.0, segments: 32);
        string cylStep = Encoding.ASCII.GetString(AnalyticStepExporter.ExportBytes(cyl));
        Assert.Contains("CYLINDRICAL_SURFACE", cylStep);
        Assert.Contains("CIRCLE", cylStep);

        PolyMesh cone = _primitives.CreateCone(2.0, 1.0, 3.0, segments: 32);
        string coneStep = Encoding.ASCII.GetString(AnalyticStepExporter.ExportBytes(cone));
        Assert.Contains("CONICAL_SURFACE", coneStep);
        Assert.Contains("CIRCLE", coneStep);

        PolyMesh sphere = _primitives.CreateSphere(1.5, segments: 24, rings: 12);
        string sphereStep = Encoding.ASCII.GetString(AnalyticStepExporter.ExportBytes(sphere));
        Assert.Contains("SPHERICAL_SURFACE", sphereStep);
        Assert.Contains("VERTEX_LOOP", sphereStep);

        PolyMesh torus = _primitives.CreateTorus(2.0, 0.5, majorSegments: 24, minorSegments: 16);
        string torusStep = Encoding.ASCII.GetString(AnalyticStepExporter.ExportBytes(torus));
        Assert.Contains("TOROIDAL_SURFACE", torusStep);
    }

    [Fact]
    public void ExportBytes_PreservesAnalyticSurfacesThroughBooleanCut()
    {
        var engine = new CsgBooleanEngine(new MeshInvariantsVerifier());
        PolyMesh box = _primitives.CreateBox(4, 2, 0.4);
        PolyMesh hole = _primitives.CreateCylinder(0.5, 1.0, segments: 32);
        PolyMesh drilled = engine.Apply(box, hole, BoolOp.Difference);

        string step = Encoding.ASCII.GetString(AnalyticStepExporter.ExportBytes(drilled));
        Assert.Contains("MANIFOLD_SOLID_BREP", step);
        Assert.Contains("PLANE", step);
        Assert.Contains("CYLINDRICAL_SURFACE", step);
        Assert.Contains("CIRCLE", step);
    }

    [Fact]
    public void ExportBytes_FallsBackToFacetedBRepWhenUntagged()
    {
        // Coarse hex cylinder (segs=6 < 16) is not tagged as curved analytic;
        // an untagged mesh built directly falls back to FACETED_BREP.
        var b = new PolyMeshBuilder();
        int v0 = b.AddVertex(new(0, 0, 0));
        int v1 = b.AddVertex(new(1, 0, 0));
        int v2 = b.AddVertex(new(0, 1, 0));
        int v3 = b.AddVertex(new(0, 0, 1));
        b.AddFace([v0, v2, v1], 0);
        b.AddFace([v0, v1, v3], 0);
        b.AddFace([v1, v2, v3], 0);
        b.AddFace([v2, v0, v3], 0);
        PolyMesh tet = b.Build();

        string step = Encoding.ASCII.GetString(AnalyticStepExporter.ExportBytes(tet));
        Assert.Contains("FACETED_BREP", step);
    }
}
