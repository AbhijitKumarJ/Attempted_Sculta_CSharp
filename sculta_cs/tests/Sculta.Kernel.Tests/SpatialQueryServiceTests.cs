using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Spatial;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class SpatialQueryServiceTests
{
    private readonly PrimitiveFactory _factory = new();
    private readonly SpatialQueryService _spatial = new();

    [Fact]
    public void Disjoint_Boxes_Report_Exact_Gap_And_Closest_Points()
    {
        PolyMesh first = _factory.CreateBox(1, 2, 3);
        PolyMesh second = first.Translate(new Vec3(3, 0, 0));

        ClearanceReport report = _spatial.ComputeClearance(first, second);

        Assert.False(report.Intersecting);
        Assert.Equal(2.0, report.MinDistance, 9);
        Assert.Equal(0.5, report.ClosestA.X, 9);
        Assert.Equal(2.5, report.ClosestB.X, 9);
        MeshTestData.AssertClose(2.0, report.ClosestB.X - report.ClosestA.X);
    }

    [Fact]
    public void Tangent_Boxes_Report_Zero_Clearance_And_Surface_Contact()
    {
        PolyMesh first = _factory.CreateBox(1, 2, 3);
        PolyMesh second = first.Translate(new Vec3(1, 0, 0));

        ClearanceReport report = _spatial.ComputeClearance(first, second);

        // Clearance treats "surfaces meet" as intersecting at zero distance; the
        // assembly contact graph disambiguates flush mating from penetration.
        Assert.True(report.Intersecting);
        Assert.Equal(0.0, report.MinDistance, 12);
    }

    [Fact]
    public void Near_Gap_Boxes_Report_Millimetric_Clearance()
    {
        PolyMesh first = _factory.CreateBox(1, 2, 3);
        PolyMesh second = first.Translate(new Vec3(1.002, 0, 0));

        ClearanceReport report = _spatial.ComputeClearance(first, second);

        Assert.False(report.Intersecting);
        MeshTestData.AssertClose(0.002, report.MinDistance, relativeTolerance: 1e-6);
    }

    [Fact]
    public void Overlapping_Boxes_Report_Intersection_At_Zero_Distance()
    {
        PolyMesh first = _factory.CreateBox(1, 2, 3);
        PolyMesh second = first.Translate(new Vec3(0.5, 0, 0));

        ClearanceReport report = _spatial.ComputeClearance(first, second);

        Assert.True(report.Intersecting);
        Assert.Equal(0.0, report.MinDistance, 12);
    }

    [Fact]
    public void Fully_Contained_Solid_Is_Detected_As_Intersecting()
    {
        PolyMesh outer = _factory.CreateBox(10, 10, 10);
        PolyMesh inner = _factory.CreateBox(1, 1, 1).Translate(new Vec3(1, 1, 1));

        ClearanceReport report = _spatial.ComputeClearance(outer, inner);

        Assert.True(report.Intersecting);
        Assert.Equal(0.0, report.MinDistance, 12);
    }

    [Fact]
    public void Disjoint_Spheres_Report_Exact_Surface_Distance()
    {
        PolyMesh first = _factory.CreateSphere(1, 24, 16);
        PolyMesh second = first.Translate(new Vec3(3, 0, 0));

        ClearanceReport report = _spatial.ComputeClearance(first, second);

        Assert.False(report.Intersecting);

        // The faceted sphere is inscribed, so the true pole gap is one radius
        // short of the analytic 1.0 and the tolerance is set accordingly.
        MeshTestData.AssertClose(1.0, report.MinDistance, relativeTolerance: 1e-2);
    }

    [Fact]
    public void Empty_Mesh_Produces_Infinite_Clearance()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);

        ClearanceReport report = _spatial.ComputeClearance(box, PolyMesh.Empty);

        Assert.False(report.Intersecting);
        Assert.True(double.IsPositiveInfinity(report.MinDistance));
        Assert.Equal(Vec3.Zero, report.ClosestA);
        Assert.Equal(Vec3.Zero, report.ClosestB);
    }

    [Fact]
    public void Box_Section_At_Midheight_Is_Single_Rectangle()
    {
        PolyMesh box = _factory.CreateBox(1, 2, 3);

        SectionReport report = _spatial.SliceSectionZ(box, 0.0);

        Assert.Equal(1, report.Loops);
        Assert.Equal(2.0, report.Area, 9);
        Assert.Equal(6.0, report.Perimeter, 9);
        Assert.Equal(-0.5, report.MinX, 9);
        Assert.Equal(-1.0, report.MinY, 9);
        Assert.Equal(0.5, report.MaxX, 9);
        Assert.Equal(1.0, report.MaxY, 9);
    }

    [Fact]
    public void Box_Section_Outside_Solid_Is_Empty()
    {
        PolyMesh box = _factory.CreateBox(1, 2, 3);

        SectionReport report = _spatial.SliceSectionZ(box, 2.0);

        Assert.Equal(0, report.Loops);
        Assert.Equal(0.0, report.Area);
        Assert.Equal(0.0, report.Perimeter);
        Assert.Equal(0.0, report.MinX);
        Assert.Equal(0.0, report.MaxX);
    }

    [Fact]
    public void Cylinder_Section_Approximates_Circle()
    {
        PolyMesh cylinder = _factory.CreateCylinder(1, 2, 64);

        SectionReport report = _spatial.SliceSectionZ(cylinder, 0.0);

        Assert.Equal(1, report.Loops);
        MeshTestData.AssertClose(System.Math.PI, report.Area, relativeTolerance: 5e-3);
        MeshTestData.AssertClose(2.0 * System.Math.PI, report.Perimeter, relativeTolerance: 5e-3);
    }

    [Fact]
    public void Torus_Section_Is_Annulus_With_Net_Area()
    {
        PolyMesh torus = _factory.CreateTorus(2.0, 0.5, 64, 32);

        SectionReport report = _spatial.SliceSectionZ(torus, 0.0);

        Assert.Equal(2, report.Loops);
        MeshTestData.AssertClose(System.Math.PI * 4.0, report.Area, relativeTolerance: 5e-3);
        Assert.True(report.Perimeter > 0.0);
    }

    [Fact]
    public void Section_Slicing_Is_Deterministic()
    {
        PolyMesh sphere = _factory.CreateSphere(1, 24, 16);

        SectionReport first = _spatial.SliceSectionZ(sphere, 0.25);
        SectionReport second = new SpatialQueryService().SliceSectionZ(sphere, 0.25);

        Assert.Equal(first, second);
    }

    [Fact]
    public void Contact_Graph_Classifies_All_Four_States()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);
        var parts = new List<(string Name, PolyMesh Mesh)>
        {
            ("flush-left", box),
            ("flush-right", box.Translate(new Vec3(1, 0, 0))),
            ("near", box.Translate(new Vec3(1.002, 1, 0))),
            ("overlap", box.Translate(new Vec3(0.5, 0.5, 0.5))),
            ("far", box.Translate(new Vec3(10, 0, 0)))
        };

        ImmutableArray<PartContact> contacts = _spatial.BuildAssemblyContactGraph(parts);

        Assert.Equal(10, contacts.Length);
        Assert.Equal(ContactKind.FlushContact, FindContact(contacts, "flush-left", "flush-right").Kind);
        Assert.Equal(ContactKind.NearGap, FindContact(contacts, "flush-left", "near").Kind);
        Assert.Equal(ContactKind.Intersecting, FindContact(contacts, "flush-left", "overlap").Kind);
        Assert.Equal(ContactKind.Disjoint, FindContact(contacts, "flush-left", "far").Kind);
    }

    [Fact]
    public void Contact_Graph_With_Fewer_Than_Two_Parts_Is_Empty()
    {
        var parts = new List<(string Name, PolyMesh Mesh)>
        {
            ("only", _factory.CreateBox(1, 1, 1))
        };

        Assert.True(_spatial.BuildAssemblyContactGraph(parts).IsEmpty);
        Assert.True(_spatial.BuildAssemblyContactGraph([]).IsEmpty);
    }

    [Fact]
    public void Contact_Graph_Preserves_Input_Order_And_Is_Deterministic()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);
        var parts = new List<(string Name, PolyMesh Mesh)>
        {
            ("a", box),
            ("b", box.Translate(new Vec3(1, 0, 0))),
            ("c", box.Translate(new Vec3(10, 0, 0)))
        };

        ImmutableArray<PartContact> first = _spatial.BuildAssemblyContactGraph(parts);
        ImmutableArray<PartContact> second = new SpatialQueryService().BuildAssemblyContactGraph(parts);

        Assert.Equal(first, second);
        Assert.Equal(("a", "b"), (first[0].PartA, first[0].PartB));
        Assert.Equal(("a", "c"), (first[1].PartA, first[1].PartB));
        Assert.Equal(("b", "c"), (first[2].PartA, first[2].PartB));
    }

    [Fact]
    public void Null_Arguments_Are_Rejected()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);

        Assert.Throws<ArgumentNullException>(() => _spatial.ComputeClearance(null!, box));
        Assert.Throws<ArgumentNullException>(() => _spatial.ComputeClearance(box, null!));
        Assert.Throws<ArgumentNullException>(() => _spatial.SliceSectionZ(null!, 0.0));
        Assert.Throws<ArgumentNullException>(() => _spatial.BuildAssemblyContactGraph(null!));
    }

    private static PartContact FindContact(
        ImmutableArray<PartContact> contacts,
        string first,
        string second)
    {
        for (int i = 0; i < contacts.Length; i++)
        {
            PartContact contact = contacts[i];
            if ((contact.PartA == first && contact.PartB == second) ||
                (contact.PartA == second && contact.PartB == first))
            {
                return contact;
            }
        }

        throw new InvalidOperationException($"No contact entry for {first} and {second}.");
    }
}
