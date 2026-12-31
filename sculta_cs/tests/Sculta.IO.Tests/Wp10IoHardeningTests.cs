using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Sculta.IO.Exporters;
using Sculta.IO.Importers;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Operations;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Selectors;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Rendering;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.IO.Tests;

public sealed class Wp10IoHardeningTests
{
    [Fact]
    public void ObjImporter_HandlesInlineCommentsAndContinuations()
    {
        byte[] commentObj = Encoding.UTF8.GetBytes(
            "# triangle\nv 0 0 0\nv 1 0 0 # right\nv 0 1 0\nf -3 -2 -1 # face\n");
        PolyMesh m1 = ObjImporter.ImportBytes(commentObj);
        Assert.Equal(3, m1.Vertices.Length);
        Assert.Single(m1.Faces);

        byte[] contObj = Encoding.UTF8.GetBytes(
            "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0 # corner \\\n" +
            "f -4 -3 \\\r\n -2 \\\r\n -1 # quad\n");
        PolyMesh m2 = ObjImporter.ImportBytes(contObj);
        Assert.Single(m2.Faces);
        Assert.Equal(4, m2.Faces[0].VertexCount);

        byte[] splitVert = Encoding.UTF8.GetBytes(
            "v 0 0 \\\n0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
        PolyMesh m3 = ObjImporter.ImportBytes(splitVert);
        Assert.Equal(3, m3.Vertices.Length);

        byte[] dangling = Encoding.UTF8.GetBytes(
            "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3 \\\n");
        Assert.Throws<InvalidDataException>(() => ObjImporter.ImportBytes(dangling));
    }

    [Fact]
    public void StlImporter_EnforcesStrictAsciiFacetStateMachine()
    {
        byte[] badJoin = Encoding.UTF8.GetBytes(
            "solid demo\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 1 0 0\nendloop\nendfacet\n" +
            "facet normal 0 0 1\nouter loop\nvertex 0 1 0\nendloop\nendfacet\nendsolid demo");
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => StlImporter.ImportBytes(badJoin));
        Assert.Equal("ASCII STL facet must contain three vertices", ex.Message);

        byte[] degen = Encoding.UTF8.GetBytes(
            "solid demo\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 0 0 0\nvertex 1 0 0\nendloop\nendfacet\n" +
            "facet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 1 0 0\nvertex 0 1 0\nendloop\nendfacet\nendsolid demo");
        Assert.Single(StlImporter.ImportBytes(degen).Faces);

        byte[] mixed = Encoding.UTF8.GetBytes(
            "solid tile\nFACET normal 0 0 1\nouter loop\nVertex 0 0 0\nvertex 1 0 0\nVERTEX 0 1 0\nendloop\nendfacet\n" +
            "facet normal 0 0 1\nouter loop\nvertex 1 0 0\nvertex 1 1 0\nvertex 0 1 0\nendloop\nENDFACET\nendsolid tile");
        PolyMesh welded = StlImporter.ImportBytes(mixed);
        Assert.Equal(2, welded.Faces.Length);
        Assert.Equal(4, welded.Vertices.Length);

        const string valid = "facet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 1 0 0\nvertex 0 1 0\nendloop\nendfacet\n";
        foreach (string tail in new[]
        {
            "endfacet",
            "vertex 1 2 3",
            "facet normal 0 0 1\nfacet normal 0 0 1",
            "facet normal 0 0 1\nvertex 0 0 0\nendsolid tile",
            "facet normal 0 0 1\nvertex 0 0 0\nvertex 1 0 0\nvertex 0 1 0",
            "facet normal 0 0 1\nvertex 0 0 0\nvertex 1 0 0\nvertex 0 1 0\nvertex 1 1 1\nendfacet",
        })
        {
            byte[] bad = Encoding.UTF8.GetBytes($"solid tile\n{valid}{tail}");
            InvalidDataException err = Assert.Throws<InvalidDataException>(() => StlImporter.ImportBytes(bad));
            Assert.Contains("facet", err.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void GlbExporter_EmitsVertexColorsTangentsPivotAndDecalAnchors()
    {
        var ops = new MeshOperationService(new SelectorResolver(), new CsgBooleanEngine(new MeshInvariantsVerifier()));
        PolyMesh box = new PrimitiveFactory().CreateBox(2.0, 2.0, 2.0).Translate(new Vec3(1.0, 2.0, 3.0));
        box = ops.VColor(box, new VColorParams(Color: new ColorRgba(0.2f, 0.5f, 0.8f, 1.0f)));
        box = ops.Tangents(box, TangentMode.Radial(new Vec3(1.0, 2.0, 3.0), Vec3.UnitZ));
        box = ops.AddDecalAnchor(box, DecalAnchor.Create("badge", new Vec3(1, 2, 4), Vec3.UnitZ, Vec3.UnitY, new Vec3(0.4, 0.2, 0.05)));
        box = ops.SetPivot(box, Pivot.Base);

        byte[] glb = GlbExporter.ExportBytes(box, yup: true);
        int jsonLen = BitConverter.ToInt32(glb, 12);
        using JsonDocument doc = JsonDocument.Parse(new ReadOnlyMemory<byte>(glb, 20, jsonLen));
        JsonElement root = doc.RootElement;

        JsonElement attrs = root.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes");
        Assert.True(attrs.TryGetProperty("COLOR_0", out _));
        Assert.True(attrs.TryGetProperty("TANGENT", out _));

        JsonElement anchors = root.GetProperty("meshes")[0].GetProperty("extras").GetProperty("decal_anchors");
        Assert.Equal(1, anchors.GetArrayLength());
        Assert.Equal("badge", anchors[0].GetProperty("name").GetString());

        // Pivot.Base resolves to (1, 2, 2) in Z-up -> (1, 2, -2) in glTF Y-up.
        JsonElement trans = root.GetProperty("nodes")[0].GetProperty("translation");
        Assert.Equal(1.0, trans[0].GetDouble(), precision: 6);
        Assert.Equal(2.0, trans[1].GetDouble(), precision: 6);
        Assert.Equal(-2.0, trans[2].GetDouble(), precision: 6);
    }
}
