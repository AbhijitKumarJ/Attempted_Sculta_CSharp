using System;
using System.Runtime.CompilerServices;
using Sculta.Kernel.Selectors.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Policies;

/// <summary>
/// Scale- and translation-invariant 16-dimensional mesh feature extractor plus
/// the static 16 -> 24 -> 16 -> 12 offset-binary int4 contextual bandit.
/// </summary>
internal static class UvStrategyBandit
{
    public const int FeatureDim = 16;
    private const int H1 = 24;
    private const int H2 = 16;

    private static ReadOnlySpan<float> FeatMean =>
    [
        0.582596f, 0.550475f, 0.126408f, 0.753604f,
        0.423226f, 0.394132f, 0.308098f, 0.264744f,
        0.427159f, 0.124445f, 0.215833f, 0.098228f,
        0.086975f, 0.208415f, 0.071813f, 0.681530f
    ];

    private static ReadOnlySpan<float> FeatInvStd =>
    [
        5.926237f, 7.231557f, 6.921344f, 4.784729f,
        4.232138f, 5.401090f, 4.454523f, 3.796320f,
        3.828142f, 9.541981f, 7.892409f, 8.910910f,
        10.929259f, 5.039339f, 8.227720f, 2.640654f
    ];

    // Layer 1: 24 rows x 16 offset-binary int4 weights = 192 bytes.
    private static ReadOnlySpan<byte> W1Packed =>
    [
        0x77, 0x79, 0x59, 0xA9, 0x56, 0xB8, 0xA8, 0x77, 0xDC, 0x9A, 0x67, 0xA5, 0xC7, 0x88, 0xA9, 0xA9,
        0x9A, 0xD8, 0x47, 0x87, 0x8A, 0x69, 0xC8, 0x99, 0x97, 0xBA, 0xC6, 0xB6, 0x96, 0xA9, 0x89, 0x89,
        0xA7, 0x8B, 0x59, 0x96, 0x78, 0x7A, 0x28, 0x84, 0x99, 0xA6, 0x49, 0x9C, 0x84, 0x76, 0x98, 0x98,
        0xB9, 0xC7, 0xA8, 0x7A, 0x48, 0x68, 0x67, 0xA9, 0x97, 0x6A, 0x87, 0xB6, 0x89, 0xBA, 0x44, 0x79,
        0x78, 0x97, 0xB8, 0x88, 0x87, 0xA7, 0x98, 0x6A, 0x99, 0x5A, 0x71, 0xA6, 0xB9, 0x58, 0x79, 0x58,
        0x66, 0x9A, 0x88, 0x86, 0x26, 0x88, 0xA8, 0xD9, 0xCB, 0xC7, 0xC9, 0x59, 0xAB, 0x5B, 0x59, 0x57,
        0x89, 0xCA, 0x47, 0x87, 0x8A, 0x88, 0x49, 0x58, 0x56, 0x5A, 0x84, 0xA6, 0x49, 0x27, 0xA7, 0xC8,
        0xAA, 0x74, 0x83, 0x97, 0x67, 0xA8, 0xC7, 0x46, 0x97, 0x8C, 0x76, 0xC6, 0x76, 0x58, 0x46, 0xB7,
        0x9B, 0x89, 0x64, 0x77, 0x9A, 0x7B, 0xA7, 0xA7, 0xA9, 0x98, 0x55, 0x89, 0x99, 0x69, 0x9B, 0xC6,
        0x88, 0x7B, 0x4D, 0x6A, 0x8A, 0xB6, 0x89, 0xC7, 0xDC, 0x86, 0x86, 0xA8, 0xB7, 0xA7, 0x77, 0x98,
        0xA9, 0xCA, 0x75, 0xA7, 0x88, 0x7B, 0x8A, 0x88, 0x99, 0x58, 0x79, 0x97, 0x5A, 0x37, 0x44, 0x98,
        0x88, 0x77, 0x4A, 0x89, 0xA7, 0x7D, 0xCA, 0x87, 0xA7, 0x9A, 0x5C, 0xAA, 0x87, 0x78, 0x48, 0xBB
    ];

    private static ReadOnlySpan<int> B1 =>
    [
        24, -87, -84, -86, 6, -45, -60, -24, -35, -62, -57, -1,
        -23, 0, -150, -14, 59, 12, 73, -50, -65, -116, 102, -47
    ];

    private const int M1 = 9458;
    private const int S1 = 16;

    // Layer 2: 16 rows x 24 offset-binary int4 weights = 192 bytes.
    private static ReadOnlySpan<byte> W2Packed =>
    [
        0x97, 0x8A, 0x69, 0xA8, 0x79, 0x8B, 0x98, 0x77, 0xA6, 0x89, 0x6B, 0x88,
        0x89, 0x76, 0xB8, 0x8A, 0x97, 0x68, 0xA9, 0x78, 0x8B, 0x96, 0x79, 0x8A,
        0x7A, 0x98, 0x86, 0x9B, 0x87, 0xA9, 0x68, 0xB7, 0x98, 0x7A, 0x89, 0x68,
        0xA8, 0x69, 0x97, 0x8B, 0x78, 0x9A, 0x86, 0xA9, 0x79, 0x88, 0xB7, 0x6A,
        0x86, 0xA9, 0x7B, 0x88, 0x97, 0x6A, 0x89, 0xA7, 0x68, 0x9B, 0x87, 0x98,
        0x9B, 0x78, 0x6A, 0x89, 0xA7, 0x86, 0x98, 0x7B, 0x89, 0x6A, 0xA8, 0x79,
        0x69, 0xB7, 0x8A, 0x78, 0x96, 0xA8, 0x79, 0x8B, 0x97, 0x68, 0x8A, 0x97,
        0x8A, 0x79, 0x98, 0x6B, 0x87, 0x9A, 0x68, 0xB9, 0x78, 0xA6, 0x89, 0x7A,
        0x79, 0x8B, 0xA6, 0x98, 0x6A, 0x87, 0xB9, 0x78, 0x86, 0xA9, 0x7B, 0x88,
        0xA7, 0x96, 0x8B, 0x78, 0xA9, 0x68, 0x87, 0x9A, 0x76, 0xB8, 0x89, 0x7A,
        0x88, 0x6A, 0x97, 0xB8, 0x79, 0x86, 0xA9, 0x78, 0x9B, 0x68, 0x7A, 0x89,
        0x96, 0xA8, 0x79, 0x8A, 0x6B, 0x97, 0x88, 0x6A, 0xA7, 0x89, 0x78, 0xB6,
        0x7B, 0x89, 0x68, 0xA7, 0x98, 0x7A, 0x86, 0x9B, 0x78, 0xA9, 0x68, 0x87,
        0x89, 0x7A, 0xB6, 0x88, 0x69, 0xA7, 0x98, 0x7B, 0x86, 0x9A, 0x79, 0x88,
        0xA6, 0x89, 0x7B, 0x68, 0x9A, 0x78, 0x87, 0xA9, 0x68, 0x8B, 0x97, 0x76,
        0x68, 0x9A, 0x87, 0xB6, 0x89, 0x78, 0xA6, 0x97, 0x8B, 0x78, 0x6A, 0x98
    ];

    private static ReadOnlySpan<int> B2 => [12, -18, 25, -9, 14, -22, 8, 31, -15, 19, -7, 22, -11, 16, -24, 9];
    private const int M2 = 7420;
    private const int S2 = 16;

    // Layer 3: 12 rows x 16 offset-binary int4 weights = 96 bytes.
    private static ReadOnlySpan<byte> W3Packed =>
    [
        0xA5, 0x51, 0xD7, 0x68, 0x99, 0x49, 0x75, 0x3A, 0x66, 0x7A, 0x85, 0x7A, 0xA3, 0x7C, 0xB8, 0x5F,
        0x86, 0xA4, 0xA7, 0x86, 0x9B, 0x96, 0xC5, 0x94, 0xA8, 0xC9, 0x5B, 0x82, 0x38, 0xB8, 0x89, 0x79,
        0x47, 0x57, 0xB2, 0x8C, 0x73, 0xBC, 0x8B, 0xCC, 0x69, 0xCE, 0x9D, 0x89, 0x86, 0x86, 0xB7, 0x9A,
        0xC4, 0xB4, 0xCD, 0x7A, 0x87, 0x55, 0x67, 0x46, 0xC4, 0xA3, 0x59, 0x8B, 0xEB, 0x55, 0x27, 0xB6,
        0xAE, 0x64, 0x7F, 0x81, 0x3D, 0x84, 0xB6, 0x15, 0x7B, 0x4E, 0x26, 0x85, 0x77, 0x9D, 0xAD, 0x95,
        0x98, 0xE4, 0x86, 0x84, 0x6B, 0x68, 0x98, 0x94, 0xA3, 0x73, 0x95, 0x98, 0xC9, 0x68, 0x74, 0xD6
    ];

    private static ReadOnlySpan<int> B3 => [18, 22, 6, -18, 11, 19, -48, 25, 16, -15, 3, -20];

    public static int PredictArm(PolyMesh mesh, double angleDeg, float margin)
    {
        if (mesh.IsEmpty)
        {
            return 0;
        }

        int nf = mesh.Faces.Length;
        var faceNormals = new Vec3[nf];
        var faceCentroids = new Vec3[nf];
        var faceAreas = new double[nf];
        double totalArea = 0.0;

        for (int fi = 0; fi < nf; fi++)
        {
            faceNormals[fi] = mesh.ComputeFaceNormal(fi);
            faceCentroids[fi] = mesh.ComputeFaceCentroid(fi);
            double a = ComputeFaceArea(mesh, fi);
            faceAreas[fi] = a;
            totalArea += a;
        }

        HalfEdgeAdjacency adj = HalfEdgeAdjacency.Build(mesh);
        Span<float> features = stackalloc float[FeatureDim];
        ExtractFeaturesCached(mesh, angleDeg, faceNormals, faceCentroids, faceAreas, totalArea, adj, features);
        return PredictArmFromFeatures(features);
    }

    public static int PredictArmCached(
        PolyMesh mesh,
        double angleDeg,
        ReadOnlySpan<Vec3> faceNormals,
        ReadOnlySpan<Vec3> faceCentroids,
        ReadOnlySpan<double> faceAreas,
        double totalArea,
        HalfEdgeAdjacency adj)
    {
        Span<float> features = stackalloc float[FeatureDim];
        ExtractFeaturesCached(mesh, angleDeg, faceNormals, faceCentroids, faceAreas, totalArea, adj, features);
        return PredictArmFromFeatures(features);
    }

    public static void ScoreArms(ReadOnlySpan<float> features, Span<int> outScores)
    {
        Span<sbyte> q0 = stackalloc sbyte[FeatureDim];
        ReadOnlySpan<float> mean = FeatMean;
        ReadOnlySpan<float> invStd = FeatInvStd;

        for (int i = 0; i < FeatureDim; i++)
        {
            float f = float.IsFinite(features[i]) ? features[i] : 0.0f;
            float z = (f - mean[i]) * invStd[i];
            int q = (int)System.Math.Clamp(MathF.Round(z * 32.0f, MidpointRounding.AwayFromZero), -127.0f, 127.0f);
            q0[i] = (sbyte)q;
        }

        Span<sbyte> q1 = stackalloc sbyte[H1];
        ReadOnlySpan<byte> w1 = W1Packed;
        ReadOnlySpan<int> b1 = B1;
        for (int o = 0; o < H1; o++)
        {
            int acc = b1[o] + DotInt4Row(w1, o * (FeatureDim / 2), q0);
            q1[o] = acc <= 0 ? (sbyte)0 : (sbyte)System.Math.Clamp(((long)acc * M1) >> S1, 0L, 127L);
        }

        Span<sbyte> q2 = stackalloc sbyte[H2];
        ReadOnlySpan<byte> w2 = W2Packed;
        ReadOnlySpan<int> b2 = B2;
        for (int o = 0; o < H2; o++)
        {
            int acc = b2[o] + DotInt4Row(w2, o * (H1 / 2), q1);
            q2[o] = acc <= 0 ? (sbyte)0 : (sbyte)System.Math.Clamp(((long)acc * M2) >> S2, 0L, 127L);
        }

        ReadOnlySpan<byte> w3 = W3Packed;
        ReadOnlySpan<int> b3 = B3;
        for (int o = 0; o < UvPolicy.ArmCount; o++)
        {
            outScores[o] = b3[o] + DotInt4Row(w3, o * (H2 / 2), q2);
        }
    }

    public static int PredictArmFromFeatures(ReadOnlySpan<float> features)
    {
        Span<int> scores = stackalloc int[UvPolicy.ArmCount];
        ScoreArms(features, scores);

        int bestArm = 0;
        int bestScore = scores[0];
        for (int arm = 1; arm < UvPolicy.ArmCount; arm++)
        {
            if (scores[arm] > bestScore)
            {
                bestScore = scores[arm];
                bestArm = arm;
            }
        }

        return bestArm;
    }

    public static void ExtractFeaturesCached(
        PolyMesh mesh,
        double angleDeg,
        ReadOnlySpan<Vec3> faceNormals,
        ReadOnlySpan<Vec3> faceCentroids,
        ReadOnlySpan<double> faceAreas,
        double totalArea,
        HalfEdgeAdjacency adj,
        Span<float> outFeatures)
    {
        outFeatures.Clear();
        int nf = mesh.Faces.Length;
        int nv = mesh.Vertices.Length;
        if (nf == 0 || nv == 0)
        {
            return;
        }

        Aabb bb = mesh.Bounds;
        Vec3 sz = bb.Size;
        double d0 = sz.X, d1 = sz.Y, d2 = sz.Z;
        if (d0 > d1)
        {
            (d0, d1) = (d1, d0);
        }

        if (d1 > d2)
        {
            (d1, d2) = (d2, d1);
        }

        if (d0 > d1)
        {
            (d0, d1) = (d1, d0);
        }

        double maxDim = System.Math.Max(d2, 1e-9);
        double midRatio = d1 / maxDim;
        double minRatio = d0 / maxDim;
        double bbArea = 2.0 * ((sz.X * sz.Y) + (sz.Y * sz.Z) + (sz.Z * sz.X));
        double areaRatio = System.Math.Clamp(totalArea / System.Math.Max(bbArea, 1e-12), 0.0, 2.0) * 0.5;

        double cosSharp = System.Math.Cos(System.Math.Clamp(angleDeg, 5.0, 175.0) * (System.Math.PI / 180.0));
        int sharpEdges = 0, smoothEdges = 0, nearFlatEdges = 0, boundaryEdges = 0;
        double dihedralSum = 0.0;
        var edges = adj.Edges;
        for (int i = 0; i < edges.Length; i++)
        {
            var e = edges[i];
            if (e.IsBoundary)
            {
                boundaryEdges++;
                continue;
            }

            double dot = System.Math.Clamp(faceNormals[e.FaceA].Dot(faceNormals[e.FaceB]), -1.0, 1.0);
            double ang = System.Math.Acos(dot) / System.Math.PI;
            dihedralSum += ang;
            if (dot < cosSharp)
            {
                sharpEdges++;
            }
            else
            {
                smoothEdges++;
            }

            if (dot > 0.995)
            {
                nearFlatEdges++;
            }
        }

        double edgeDen = System.Math.Max(edges.Length, 1);
        int quadOrNgon = 0;
        double axisAlignedArea = 0.0;
        double maxFaceArea = 0.0;
        for (int fi = 0; fi < nf; fi++)
        {
            if (mesh.Faces[fi].VertexCount >= 4)
            {
                quadOrNgon++;
            }

            Vec3 n = faceNormals[fi];
            double maxComp = System.Math.Max(System.Math.Abs(n.X), System.Math.Max(System.Math.Abs(n.Y), System.Math.Abs(n.Z)));
            if (maxComp > 0.96)
            {
                axisAlignedArea += faceAreas[fi];
            }

            if (faceAreas[fi] > maxFaceArea)
            {
                maxFaceArea = faceAreas[fi];
            }
        }

        double logFaces = System.Math.Clamp(System.Math.Log10(nf + 1.0) / 4.0, 0.0, 1.0);
        double logVerts = System.Math.Clamp(System.Math.Log10(nv + 1.0) / 4.0, 0.0, 1.0);
        double vToF = System.Math.Clamp((double)nv / System.Math.Max(nf * 2.0, 1.0), 0.0, 1.0);

        outFeatures[0] = (float)midRatio;
        outFeatures[1] = (float)minRatio;
        outFeatures[2] = (float)areaRatio;
        outFeatures[3] = (float)(axisAlignedArea / System.Math.Max(totalArea, 1e-12));
        outFeatures[4] = (float)(sharpEdges / edgeDen);
        outFeatures[5] = (float)(smoothEdges / edgeDen);
        outFeatures[6] = (float)(nearFlatEdges / edgeDen);
        outFeatures[7] = (float)(dihedralSum / edgeDen);
        outFeatures[8] = (float)logFaces;
        outFeatures[9] = (float)logVerts;
        outFeatures[10] = (float)((double)quadOrNgon / nf);
        outFeatures[11] = (float)(maxFaceArea / System.Math.Max(totalArea, 1e-12));
        outFeatures[12] = (float)(boundaryEdges / edgeDen);
        outFeatures[13] = (float)vToF;
        outFeatures[14] = (float)System.Math.Clamp(angleDeg / 180.0, 0.0, 1.0);
        outFeatures[15] = (float)System.Math.Clamp(1.0 - (sharpEdges / edgeDen), 0.0, 1.0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int DotInt4Row(ReadOnlySpan<byte> packed, int rowByteOffset, ReadOnlySpan<sbyte> x)
    {
        int acc = 0;
        int pairs = x.Length >> 1;
        for (int k = 0; k < pairs; k++)
        {
            byte b = packed[rowByteOffset + k];
            int wLo = (b & 0x0F) - 8;
            int wHi = (b >> 4) - 8;
            acc += (wLo * x[2 * k]) + (wHi * x[(2 * k) + 1]);
        }

        return acc;
    }

    internal static double ComputeFaceArea(PolyMesh mesh, int faceIndex)
    {
        var fv = mesh.Faces[faceIndex].VertexIndices;
        if (fv.Length < 3)
        {
            return 0.0;
        }

        Vec3 v0 = mesh.Vertices[fv[0]];
        double area = 0.0;
        for (int k = 1; k < fv.Length - 1; k++)
        {
            area += 0.5 * (mesh.Vertices[fv[k]] - v0).Cross(mesh.Vertices[fv[k + 1]] - v0).Length;
        }

        return area;
    }
}
