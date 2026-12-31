using System;
using System.Collections.Generic;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Cad.Workplanes;

public sealed record Workplane(
    string Name,
    string SourcePart,
    Vec3 Origin,
    Vec3 Normal,
    Vec3 XAxis,
    Vec3 YAxis,
    IReadOnlyList<int> FaceIndices,
    double Area)
{
    public Vec3 LocalToWorld(double u, double v, double w = 0.0) =>
        Origin + (XAxis * u) + (YAxis * v) + (Normal * w);

    public Vec3 WorldToLocal(Vec3 p)
    {
        Vec3 d = p - Origin;
        return new Vec3(d.Dot(XAxis), d.Dot(YAxis), d.Dot(Normal));
    }

    public PolyMesh PlaceMeshOnPlane(PolyMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        Vec3 MapPt(Vec3 p) => Origin + (XAxis * p.X) + (YAxis * p.Y) + (Normal * p.Z);
        Vec3 MapDir(Vec3 d) => ((XAxis * d.X) + (YAxis * d.Y) + (Normal * d.Z)).Normalized();

        var builder = new PolyMeshBuilder(mesh.Vertices.Length, mesh.Faces.Length)
        {
            SmoothAngleDeg = mesh.SmoothAngleDeg,
            WeightedNormals = mesh.WeightedNormals,
        };
        foreach (var m in mesh.Materials) builder.AddMaterial(m);
        foreach (Vec3 v in mesh.Vertices) builder.AddVertex(MapPt(v));
        foreach (Face f in mesh.Faces)
        {
            builder.AddFace(f.VertexIndices.AsSpan(), f.OpId, materialId: f.MaterialId, uvs: f.Uvs, colors: f.Colors);
        }

        foreach (AnalyticSurface s in mesh.Surfaces)
        {
            builder.AddSurface(s with { Origin = MapPt(s.Origin), Axis = MapDir(s.Axis), RefDir = MapDir(s.RefDir) });
        }

        return builder.Build();
    }
}

public sealed record PersistentFaceRef(string PartName, Vec3 ExpectedNormal, Vec3 ExpectedCentroid, double Area);

/// <summary>
/// Face-attached local workplanes and persistent topological reference re-resolution across rebuilds
/// (upstream <c>sculta-cad/src/workplane.rs</c>).
/// </summary>
public static class WorkplaneService
{
    public static Workplane AttachToFacePatch(
        string name,
        string sourcePart,
        PolyMesh mesh,
        Vec3 direction,
        Vec3? preferredX = null)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        Vec3 target = direction.Normalized();
        if (target.LengthSquared < 1e-12) throw CadException.InvalidOption("Workplane direction must be non-zero.");

        int bestFace = -1;
        double bestDot = -2.0;
        double bestDist = double.NegativeInfinity;

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            Face f = mesh.Faces[fi];
            Vec3 n = ComputeFaceNormal(mesh, f);
            double dot = n.Dot(target);
            if (dot < 0.99) continue;
            Vec3 c = ComputeFaceCentroid(mesh, f);
            double dist = c.Dot(target);
            if (dot > bestDot + 1e-6 || (Math.Abs(dot - bestDot) <= 1e-6 && dist > bestDist))
            {
                bestDot = dot;
                bestDist = dist;
                bestFace = fi;
            }
        }

        if (bestFace < 0)
        {
            throw CadException.InvalidGeometry($"No planar face patch aligned with direction ({target.X:F2}, {target.Y:F2}, {target.Z:F2}) on '{sourcePart}'.");
        }

        Face seed = mesh.Faces[bestFace];
        Vec3 patchNormal = ComputeFaceNormal(mesh, seed);
        double planeD = patchNormal.Dot(ComputeFaceCentroid(mesh, seed));

        var patchFaces = new List<int>();
        Vec3 centroidSum = Vec3.Zero;
        double totalArea = 0.0;

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            Face f = mesh.Faces[fi];
            Vec3 n = ComputeFaceNormal(mesh, f);
            if (n.Dot(patchNormal) < 0.999) continue;
            Vec3 c = ComputeFaceCentroid(mesh, f);
            if (Math.Abs(patchNormal.Dot(c) - planeD) > 1e-4) continue;
            double area = ComputeFaceArea(mesh, f);
            patchFaces.Add(fi);
            centroidSum += c * area;
            totalArea += area;
        }

        Vec3 origin = totalArea > 1e-12 ? centroidSum * (1.0 / totalArea) : ComputeFaceCentroid(mesh, seed);
        Vec3 xAxis = AnalyticSurface.OrthoRefDir(patchNormal, preferredX);
        Vec3 yAxis = patchNormal.Cross(xAxis).Normalized();
        return new Workplane(name, sourcePart, origin, patchNormal, xAxis, yAxis, patchFaces, totalArea);
    }

    public static PersistentFaceRef CaptureReference(Workplane wp) =>
        new(wp.SourcePart, wp.Normal, wp.Origin, wp.Area);

    public static Workplane ResolveReference(string name, PolyMesh rebuiltMesh, PersistentFaceRef faceRef)
    {
        Workplane wp = AttachToFacePatch(name, faceRef.PartName, rebuiltMesh, faceRef.ExpectedNormal);
        return wp;
    }

    private static Vec3 ComputeFaceNormal(PolyMesh mesh, Face f)
    {
        Vec3 sum = Vec3.Zero;
        for (int i = 1; i + 1 < f.VertexCount; i++)
        {
            Vec3 a = mesh.Vertices[f.VertexIndices[0]];
            Vec3 b = mesh.Vertices[f.VertexIndices[i]];
            Vec3 c = mesh.Vertices[f.VertexIndices[i + 1]];
            sum += (b - a).Cross(c - a);
        }

        return sum.Normalized();
    }

    private static Vec3 ComputeFaceCentroid(PolyMesh mesh, Face f)
    {
        Vec3 sum = Vec3.Zero;
        foreach (int vi in f.VertexIndices) sum += mesh.Vertices[vi];
        return sum * (1.0 / f.VertexCount);
    }

    private static double ComputeFaceArea(PolyMesh mesh, Face f)
    {
        double area = 0.0;
        for (int i = 1; i + 1 < f.VertexCount; i++)
        {
            Vec3 a = mesh.Vertices[f.VertexIndices[0]];
            Vec3 b = mesh.Vertices[f.VertexIndices[i]];
            Vec3 c = mesh.Vertices[f.VertexIndices[i + 1]];
            area += 0.5 * (b - a).Cross(c - a).Length;
        }

        return area;
    }
}
