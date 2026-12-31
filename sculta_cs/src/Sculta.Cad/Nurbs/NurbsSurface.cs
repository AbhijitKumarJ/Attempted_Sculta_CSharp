using System;
using System.Collections.Generic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Cad.Nurbs;

/// <summary>Tessellation controls for <see cref="NurbsSurface.Tessellate"/>.</summary>
public readonly record struct NurbsTessOptions(int USegs = 24, int VSegs = 24, uint OpId = 1)
{
    public static NurbsTessOptions Default => new(24, 24, 1);
}

/// <summary>
/// Pure-C# rational tensor-product NURBS surface evaluator and tessellator.
/// Supports clamped/unclamped B-spline and rational NURBS patches
/// (<c>B_SPLINE_SURFACE_WITH_KNOTS</c>), exact first partial derivatives via
/// Cox-de Boor Algorithm A2.3, Coons patches, and deterministic quad-grid tessellation.
/// Port of <c>sculta-cad/src/nurbs.rs</c>.
/// </summary>
public sealed class NurbsSurface
{
    public int DegreeU { get; }
    public int DegreeV { get; }
    public double[] KnotsU { get; }
    public double[] KnotsV { get; }
    public Vec3[][] CtrlPts { get; }
    public double[][] Weights { get; }

    public NurbsSurface(
        int degreeU,
        int degreeV,
        double[] knotsU,
        double[] knotsV,
        Vec3[][] ctrlPts,
        double[][]? weights = null)
    {
        ArgumentNullException.ThrowIfNull(knotsU);
        ArgumentNullException.ThrowIfNull(knotsV);
        ArgumentNullException.ThrowIfNull(ctrlPts);

        int nu = ctrlPts.Length;
        if (nu < 2)
        {
            throw CadException.Nurbs("NURBS surface requires at least 2 control rows in U");
        }

        int nv = ctrlPts[0].Length;
        if (nv < 2)
        {
            throw CadException.Nurbs("NURBS control net must be rectangular with at least 2 columns in V");
        }

        for (int i = 0; i < nu; i++)
        {
            if (ctrlPts[i] is null || ctrlPts[i].Length != nv)
            {
                throw CadException.Nurbs("NURBS control net must be rectangular with at least 2 columns in V");
            }
        }

        if (degreeU <= 0 || degreeU >= nu || degreeV <= 0 || degreeV >= nv)
        {
            throw CadException.Nurbs($"invalid NURBS degrees ({degreeU}, {degreeV}) for control net {nu}x{nv}");
        }

        if (knotsU.Length != nu + degreeU + 1)
        {
            throw CadException.Nurbs($"knots_u length {knotsU.Length} != nu ({nu}) + degree_u ({degreeU}) + 1");
        }

        if (knotsV.Length != nv + degreeV + 1)
        {
            throw CadException.Nurbs($"knots_v length {knotsV.Length} != nv ({nv}) + degree_v ({degreeV}) + 1");
        }

        if (!IsNonDecreasingFinite(knotsU) || !IsNonDecreasingFinite(knotsV))
        {
            throw CadException.Nurbs("NURBS knot vectors must be finite and non-decreasing");
        }

        double[][] resolvedWeights;
        if (weights is not null)
        {
            if (weights.Length != nu)
            {
                throw CadException.Nurbs("NURBS weight grid dimensions must match control net");
            }

            for (int i = 0; i < nu; i++)
            {
                if (weights[i] is null || weights[i].Length != nv)
                {
                    throw CadException.Nurbs("NURBS weight grid dimensions must match control net");
                }

                for (int j = 0; j < nv; j++)
                {
                    if (!double.IsFinite(weights[i][j]) || weights[i][j] <= 0.0)
                    {
                        throw CadException.Nurbs("NURBS weights must be finite and strictly positive");
                    }
                }
            }

            resolvedWeights = weights;
        }
        else
        {
            resolvedWeights = new double[nu][];
            for (int i = 0; i < nu; i++)
            {
                resolvedWeights[i] = new double[nv];
                Array.Fill(resolvedWeights[i], 1.0);
            }
        }

        DegreeU = degreeU;
        DegreeV = degreeV;
        KnotsU = knotsU;
        KnotsV = knotsV;
        CtrlPts = ctrlPts;
        Weights = resolvedWeights;
    }

    public static NurbsSurface FromStepKnots(
        int degreeU,
        int degreeV,
        IReadOnlyList<int> multsU,
        IReadOnlyList<double> uniqueKnotsU,
        IReadOnlyList<int> multsV,
        IReadOnlyList<double> uniqueKnotsV,
        Vec3[][] ctrlPts,
        double[][]? weights = null)
    {
        double[] ku = ExpandStepKnots(multsU, uniqueKnotsU);
        double[] kv = ExpandStepKnots(multsV, uniqueKnotsV);
        return new NurbsSurface(degreeU, degreeV, ku, kv, ctrlPts, weights);
    }

    public static NurbsSurface ClampedUniform(
        int degreeU,
        int degreeV,
        Vec3[][] ctrlPts,
        double[][]? weights = null)
    {
        ArgumentNullException.ThrowIfNull(ctrlPts);
        int nu = ctrlPts.Length;
        int nv = nu > 0 && ctrlPts[0] is not null ? ctrlPts[0].Length : 0;
        if (nu < 2 || nv < 2)
        {
            throw CadException.Nurbs("control net must be at least 2x2");
        }

        int du = Math.Clamp(degreeU, 1, nu - 1);
        int dv = Math.Clamp(degreeV, 1, nv - 1);
        double[] ku = UniformClampedKnots(nu, du);
        double[] kv = UniformClampedKnots(nv, dv);
        return new NurbsSurface(du, dv, ku, kv, ctrlPts, weights);
    }

    public static NurbsSurface BilinearPatch(Vec3 p00, Vec3 p10, Vec3 p01, Vec3 p11) =>
        ClampedUniform(1, 1, [[p00, p01], [p10, p11]]);

    public static NurbsSurface CoonsPatch(
        IReadOnlyList<Vec3> u0Curve,
        IReadOnlyList<Vec3> u1Curve,
        IReadOnlyList<Vec3> v0Curve,
        IReadOnlyList<Vec3> v1Curve)
    {
        ArgumentNullException.ThrowIfNull(u0Curve);
        ArgumentNullException.ThrowIfNull(u1Curve);
        ArgumentNullException.ThrowIfNull(v0Curve);
        ArgumentNullException.ThrowIfNull(v1Curve);

        int nv = u0Curve.Count;
        int nu = v0Curve.Count;
        if (nv < 2 || u1Curve.Count != nv || nu < 2 || v1Curve.Count != nu)
        {
            throw CadException.Nurbs("Coons patch opposing boundary curves must have matching lengths >= 2");
        }

        Vec3 p00 = u0Curve[0];
        Vec3 p01 = u0Curve[nv - 1];
        Vec3 p10 = u1Curve[0];
        Vec3 p11 = u1Curve[nv - 1];

        var net = new Vec3[nu][];
        for (int i = 0; i < nu; i++)
        {
            double u = (double)i / (nu - 1);
            net[i] = new Vec3[nv];
            for (int j = 0; j < nv; j++)
            {
                double v = (double)j / (nv - 1);
                Vec3 lc = u0Curve[j] * (1.0 - u) + u1Curve[j] * u;
                Vec3 ld = v0Curve[i] * (1.0 - v) + v1Curve[i] * v;
                Vec3 b = p00 * ((1.0 - u) * (1.0 - v))
                    + p10 * (u * (1.0 - v))
                    + p01 * ((1.0 - u) * v)
                    + p11 * (u * v);
                net[i][j] = lc + ld - b;
            }
        }

        int du = Math.Min(nu - 1, 3);
        int dv = Math.Min(nv - 1, 3);
        return ClampedUniform(du, dv, net);
    }

    public ((double Min, double Max) U, (double Min, double Max) V) Domain()
    {
        double u0 = KnotsU[DegreeU];
        double u1 = KnotsU[CtrlPts.Length];
        double v0 = KnotsV[DegreeV];
        double v1 = KnotsV[CtrlPts[0].Length];
        return ((u0, u1), (v0, v1));
    }

    public Vec3 EvalPoint(double u, double v) => EvalPointAndPartials(u, v).Point;

    public (Vec3 Point, Vec3 Du, Vec3 Dv) EvalPointAndPartials(double u, double v)
    {
        var dom = Domain();
        double uc = Math.Clamp(u, dom.U.Min, dom.U.Max);
        double vc = Math.Clamp(v, dom.V.Min, dom.V.Max);

        int nu = CtrlPts.Length;
        int nv = CtrlPts[0].Length;
        int spanU = FindKnotSpan(nu, DegreeU, uc, KnotsU);
        int spanV = FindKnotSpan(nv, DegreeV, vc, KnotsV);

        (double[] bu, double[] dbu) = BasisAndFirstDeriv(spanU, uc, DegreeU, KnotsU);
        (double[] bv, double[] dbv) = BasisAndFirstDeriv(spanV, vc, DegreeV, KnotsV);

        Vec3 a = Vec3.Zero;
        Vec3 au = Vec3.Zero;
        Vec3 av = Vec3.Zero;
        double w = 0.0;
        double wu = 0.0;
        double wv = 0.0;

        for (int iu = 0; iu <= DegreeU; iu++)
        {
            int ci = spanU - DegreeU + iu;
            for (int iv = 0; iv <= DegreeV; iv++)
            {
                int cj = spanV - DegreeV + iv;
                double wt = Weights[ci][cj];
                Vec3 p = CtrlPts[ci][cj];
                double bUv = bu[iu] * bv[iv] * wt;
                double duV = dbu[iu] * bv[iv] * wt;
                double uDv = bu[iu] * dbv[iv] * wt;
                a += p * bUv;
                au += p * duV;
                av += p * uDv;
                w += bUv;
                wu += duV;
                wv += uDv;
            }
        }

        double invW = Math.Abs(w) > 1e-15 ? 1.0 / w : 1.0;
        Vec3 s = a * invW;
        Vec3 su = (au - s * wu) * invW;
        Vec3 sv = (av - s * wv) * invW;
        return (s, su, sv);
    }

    public (Vec3 Point, Vec3 Normal) EvalPointAndNormal(double u, double v)
    {
        (Vec3 p, Vec3 su, Vec3 sv) = EvalPointAndPartials(u, v);
        Vec3 n = su.Cross(sv);
        Vec3 unitN = n.LengthSquared > 1e-24 ? n.Normalized() : Vec3.UnitZ;
        return (p, unitN);
    }

    public PolyMesh Tessellate(NurbsTessOptions opts)
    {
        int uSegs = Math.Clamp(opts.USegs, 2, 256);
        int vSegs = Math.Clamp(opts.VSegs, 2, 256);
        var dom = Domain();

        var builder = new PolyMeshBuilder((uSegs + 1) * (vSegs + 1), uSegs * vSegs);
        var grid = new int[uSegs + 1][];
        for (int i = 0; i <= uSegs; i++)
        {
            double u = dom.U.Min + (dom.U.Max - dom.U.Min) * ((double)i / uSegs);
            grid[i] = new int[vSegs + 1];
            for (int j = 0; j <= vSegs; j++)
            {
                double v = dom.V.Min + (dom.V.Max - dom.V.Min) * ((double)j / vSegs);
                Vec3 p = EvalPoint(u, v);
                if (!p.IsFinite)
                {
                    throw CadException.Nurbs("non-finite point encountered during NURBS tessellation");
                }

                grid[i][j] = builder.AddVertex(p);
            }
        }

        Span<int> quad = stackalloc int[4];
        for (int i = 0; i < uSegs; i++)
        {
            for (int j = 0; j < vSegs; j++)
            {
                quad[0] = grid[i][j];
                quad[1] = grid[i + 1][j];
                quad[2] = grid[i + 1][j + 1];
                quad[3] = grid[i][j + 1];
                builder.AddFace(quad, opts.OpId, "nurbs");
            }
        }

        return builder.Build();
    }

    private static bool IsNonDecreasingFinite(double[] knots)
    {
        for (int i = 0; i < knots.Length; i++)
        {
            if (!double.IsFinite(knots[i]))
            {
                return false;
            }

            if (i > 0 && knots[i] < knots[i - 1])
            {
                return false;
            }
        }

        return true;
    }

    private static double[] ExpandStepKnots(IReadOnlyList<int> mults, IReadOnlyList<double> unique)
    {
        if (mults.Count != unique.Count || mults.Count == 0)
        {
            throw CadException.Nurbs(
                "STEP knot multiplicities and knot values must be non-empty with equal length");
        }

        int total = 0;
        for (int i = 0; i < mults.Count; i++)
        {
            total += Math.Max(0, mults[i]);
        }

        var output = new double[total];
        int pos = 0;
        for (int i = 0; i < mults.Count; i++)
        {
            int m = mults[i];
            double k = unique[i];
            for (int j = 0; j < m; j++)
            {
                output[pos++] = k;
            }
        }

        return output;
    }

    private static double[] UniformClampedKnots(int nCtrl, int degree)
    {
        int m = nCtrl + degree + 1;
        var knots = new double[m];
        int internalCount = m - 2 * (degree + 1);
        double denom = Math.Max(internalCount + 1, 1);
        for (int i = 0; i < m; i++)
        {
            if (i <= degree)
            {
                knots[i] = 0.0;
            }
            else if (i >= m - degree - 1)
            {
                knots[i] = 1.0;
            }
            else
            {
                knots[i] = (i - degree) / denom;
            }
        }

        return knots;
    }

    private static int FindKnotSpan(int nCtrl, int p, double u, double[] knots)
    {
        if (u >= knots[nCtrl])
        {
            return nCtrl - 1;
        }

        if (u <= knots[p])
        {
            return p;
        }

        int lo = p;
        int hi = nCtrl;
        int mid = (lo + hi) / 2;
        while (u < knots[mid] || u >= knots[mid + 1])
        {
            if (u < knots[mid])
            {
                hi = mid;
            }
            else
            {
                lo = mid;
            }

            mid = (lo + hi) / 2;
            if (hi - lo <= 1)
            {
                break;
            }
        }

        return mid;
    }

    /// <summary>
    /// Piegl &amp; Tiller Algorithm A2.3 (orders 0 and 1): non-vanishing basis
    /// functions <c>N_{i-p..i,p}(u)</c> and their first derivatives.
    /// </summary>
    private static (double[] Basis, double[] Deriv) BasisAndFirstDeriv(
        int span,
        double u,
        int p,
        double[] knots)
    {
        var ndu = new double[p + 1][];
        for (int i = 0; i <= p; i++)
        {
            ndu[i] = new double[p + 1];
        }

        var left = new double[p + 1];
        var right = new double[p + 1];
        ndu[0][0] = 1.0;

        for (int j = 1; j <= p; j++)
        {
            left[j] = u - knots[span + 1 - j];
            right[j] = knots[span + j] - u;
            double saved = 0.0;
            for (int r = 0; r < j; r++)
            {
                ndu[j][r] = right[r + 1] + left[j - r];
                double temp = Math.Abs(ndu[j][r]) > 1e-15 ? ndu[r][j - 1] / ndu[j][r] : 0.0;
                ndu[r][j] = saved + right[r + 1] * temp;
                saved = left[j - r] * temp;
            }

            ndu[j][j] = saved;
        }

        var nVals = new double[p + 1];
        var dVals = new double[p + 1];
        for (int j = 0; j <= p; j++)
        {
            nVals[j] = ndu[j][p];
        }

        double pf = p;
        for (int r = 0; r <= p; r++)
        {
            double d = 0.0;
            if (r >= 1)
            {
                double denom = ndu[p][r - 1];
                if (Math.Abs(denom) > 1e-15)
                {
                    d += ndu[r - 1][p - 1] / denom;
                }
            }

            if (r < p)
            {
                double denom = ndu[p][r];
                if (Math.Abs(denom) > 1e-15)
                {
                    d -= ndu[r][p - 1] / denom;
                }
            }

            dVals[r] = pf * d;
        }

        return (nVals, dVals);
    }
}
