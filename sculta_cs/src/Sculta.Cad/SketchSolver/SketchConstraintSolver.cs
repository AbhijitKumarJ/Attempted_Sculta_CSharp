using System;
using System.Collections.Generic;

namespace Sculta.Cad.SketchSolver;

public sealed record EntityRef(string Entity, string? Anchor = null);

public enum SketchEntityKind : byte
{
    Point = 0,
    Circle = 1,
    Rect = 2,
}

public sealed record SketchEntity(
    string Id,
    SketchEntityKind Kind,
    double X,
    double Y,
    double ROrW = 0.0,
    double H = 0.0,
    bool FixedPrimary = false,
    bool FixedSecondary = false)
{
    public static SketchEntity Point(string id, double x, double y, bool isFixed = false) =>
        new(id, SketchEntityKind.Point, x, y, FixedPrimary: isFixed);

    public static SketchEntity Circle(string id, double x, double y, double r, bool fixedCenter = false, bool fixedRadius = false) =>
        new(id, SketchEntityKind.Circle, x, y, r, FixedPrimary: fixedCenter, FixedSecondary: fixedRadius);

    public static SketchEntity Rect(string id, double cx, double cy, double w, double h, bool fixedCenter = false, bool fixedSize = false) =>
        new(id, SketchEntityKind.Rect, cx, cy, w, h, FixedPrimary: fixedCenter, FixedSecondary: fixedSize);
}

public enum SketchConstraintKind : byte
{
    FixX = 0,
    FixY,
    Horizontal,
    Vertical,
    CoincidentX,
    CoincidentY,
    Distance,
    DistanceX,
    DistanceY,
    Radius,
    EqualRadius,
    Tangent,
}

public sealed record SketchConstraint(
    string Name,
    SketchConstraintKind Kind,
    EntityRef A,
    EntityRef? B = null,
    double Value = 0.0,
    bool Driving = true);

public sealed record SketchSolveResult(
    bool Converged,
    int Iterations,
    double MaxResidual,
    int FreeVariables,
    int ConstraintRank,
    int DegreesOfFreedom,
    IReadOnlyList<string> ConflictingConstraints,
    IReadOnlyList<SketchEntity> Entities,
    SortedDictionary<string, double> ReferenceMeasurements);

/// <summary>
/// Pure-C# 2D parametric sketch constraint solver using damped Gauss-Newton with
/// Gaussian-elimination Jacobian rank for exact DOF counting (upstream <c>sculta-cad/src/sketch_solver.rs</c>).
/// </summary>
public static class SketchConstraintSolver
{
    public static SketchSolveResult Solve(
        IReadOnlyList<SketchEntity> entities,
        IReadOnlyList<SketchConstraint> constraints,
        int maxIterations = 80,
        double tol = 1e-8)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(constraints);

        // Map free scalar variables deterministically
        var entityIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var state = new List<double>();
        var xIdx = new int[entities.Count];
        var yIdx = new int[entities.Count];
        var rOrWIdx = new int[entities.Count];
        var hIdx = new int[entities.Count];
        var baseX = new double[entities.Count];
        var baseY = new double[entities.Count];
        var baseRW = new double[entities.Count];
        var baseH = new double[entities.Count];

        for (int i = 0; i < entities.Count; i++)
        {
            SketchEntity e = entities[i];
            entityIndex[e.Id] = i;
            baseX[i] = e.X; baseY[i] = e.Y; baseRW[i] = e.ROrW; baseH[i] = e.H;

            xIdx[i] = e.FixedPrimary ? -1 : state.Count;
            if (!e.FixedPrimary) state.Add(e.X);
            yIdx[i] = e.FixedPrimary ? -1 : state.Count;
            if (!e.FixedPrimary) state.Add(e.Y);

            if (e.Kind == SketchEntityKind.Circle)
            {
                rOrWIdx[i] = e.FixedSecondary ? -1 : state.Count;
                if (!e.FixedSecondary) state.Add(e.ROrW);
                hIdx[i] = -1;
            }
            else if (e.Kind == SketchEntityKind.Rect)
            {
                rOrWIdx[i] = e.FixedSecondary ? -1 : state.Count;
                if (!e.FixedSecondary) state.Add(e.ROrW);
                hIdx[i] = e.FixedSecondary ? -1 : state.Count;
                if (!e.FixedSecondary) state.Add(e.H);
            }
            else
            {
                rOrWIdx[i] = -1;
                hIdx[i] = -1;
            }
        }

        double[] vars = [.. state];
        var driving = new List<SketchConstraint>();
        var reference = new List<SketchConstraint>();
        foreach (SketchConstraint c in constraints)
        {
            if (c.Driving) driving.Add(c);
            else reference.Add(c);
        }

        (double X, double Y) EvalRef(double[] v, EntityRef r)
        {
            int idx = entityIndex[r.Entity];
            SketchEntity e = entities[idx];
            double cx = xIdx[idx] >= 0 ? v[xIdx[idx]] : baseX[idx];
            double cy = yIdx[idx] >= 0 ? v[yIdx[idx]] : baseY[idx];
            if (e.Kind != SketchEntityKind.Rect || string.IsNullOrEmpty(r.Anchor)) return (cx, cy);
            double w = rOrWIdx[idx] >= 0 ? v[rOrWIdx[idx]] : baseRW[idx];
            double h = hIdx[idx] >= 0 ? v[hIdx[idx]] : baseH[idx];
            return r.Anchor.ToLowerInvariant() switch
            {
                "left" => (cx - (w * 0.5), cy),
                "right" => (cx + (w * 0.5), cy),
                "bottom" => (cx, cy - (h * 0.5)),
                "top" => (cx, cy + (h * 0.5)),
                _ => (cx, cy),
            };
        }

        double EvalRadius(double[] v, EntityRef r)
        {
            int idx = entityIndex[r.Entity];
            return rOrWIdx[idx] >= 0 ? v[rOrWIdx[idx]] : baseRW[idx];
        }

        double EvalConstraint(double[] v, SketchConstraint c)
        {
            var (ax, ay) = EvalRef(v, c.A);
            var (bx, by) = c.B is not null ? EvalRef(v, c.B) : (0.0, 0.0);
            return c.Kind switch
            {
                SketchConstraintKind.FixX => ax - c.Value,
                SketchConstraintKind.FixY => ay - c.Value,
                SketchConstraintKind.Horizontal => ay - by,
                SketchConstraintKind.Vertical => ax - bx,
                SketchConstraintKind.CoincidentX => ax - bx,
                SketchConstraintKind.CoincidentY => ay - by,
                SketchConstraintKind.DistanceX => (bx - ax) - c.Value,
                SketchConstraintKind.DistanceY => (by - ay) - c.Value,
                SketchConstraintKind.Distance => Math.Sqrt(((bx - ax) * (bx - ax)) + ((by - ay) * (by - ay))) - c.Value,
                SketchConstraintKind.Radius => EvalRadius(v, c.A) - c.Value,
                SketchConstraintKind.EqualRadius => EvalRadius(v, c.A) - EvalRadius(v, c.B!),
                SketchConstraintKind.Tangent =>
                    Math.Sqrt(((bx - ax) * (bx - ax)) + ((by - ay) * (by - ay))) - (EvalRadius(v, c.A) + EvalRadius(v, c.B!)),
                _ => 0.0,
            };
        }

        int n = vars.Length;
        int m = driving.Count;
        int iters = 0;
        double maxRes = 0.0;
        double[,] jac = new double[m, n];
        double[] res = new double[m];

        const double hDiff = 1e-6;
        for (; iters < maxIterations; iters++)
        {
            maxRes = 0.0;
            for (int r = 0; r < m; r++)
            {
                res[r] = EvalConstraint(vars, driving[r]);
                double a = Math.Abs(res[r]);
                if (a > maxRes) maxRes = a;
            }

            if (m == 0 || n == 0 || maxRes <= tol) break;

            for (int col = 0; col < n; col++)
            {
                double orig = vars[col];
                vars[col] = orig + hDiff;
                for (int r = 0; r < m; r++)
                {
                    jac[r, col] = (EvalConstraint(vars, driving[r]) - res[r]) / hDiff;
                }
                vars[col] = orig;
            }

            // Normal equations (J^T J + lambda I) dx = -J^T r
            double[,] aMat = new double[n, n];
            double[] rhs = new double[n];
            for (int i = 0; i < n; i++)
            {
                aMat[i, i] = 1e-6;
                double g = 0.0;
                for (int r = 0; r < m; r++) g -= jac[r, i] * res[r];
                rhs[i] = g;
                for (int j = i; j < n; j++)
                {
                    double s = 0.0;
                    for (int r = 0; r < m; r++) s += jac[r, i] * jac[r, j];
                    aMat[i, j] += s;
                    if (j != i) aMat[j, i] = aMat[i, j];
                }
            }

            if (!SolveLinear(aMat, rhs, out double[] dx)) break;
            for (int i = 0; i < n; i++) vars[i] += dx[i];
        }

        // Compute final Jacobian for rank & conflicts
        for (int r = 0; r < m; r++) res[r] = EvalConstraint(vars, driving[r]);
        maxRes = 0.0;
        var conflicts = new List<string>();
        for (int r = 0; r < m; r++)
        {
            double a = Math.Abs(res[r]);
            if (a > maxRes) maxRes = a;
            if (a > Math.Max(tol * 100.0, 1e-4)) conflicts.Add(driving[r].Name);
        }

        for (int col = 0; col < n; col++)
        {
            double orig = vars[col];
            vars[col] = orig + hDiff;
            for (int r = 0; r < m; r++) jac[r, col] = (EvalConstraint(vars, driving[r]) - res[r]) / hDiff;
            vars[col] = orig;
        }

        int rank = ComputeRank(jac, m, n, 1e-6);
        int dof = Math.Max(0, n - rank);

        var solvedEntities = new List<SketchEntity>(entities.Count);
        for (int i = 0; i < entities.Count; i++)
        {
            SketchEntity e = entities[i];
            solvedEntities.Add(e with
            {
                X = xIdx[i] >= 0 ? vars[xIdx[i]] : baseX[i],
                Y = yIdx[i] >= 0 ? vars[yIdx[i]] : baseY[i],
                ROrW = rOrWIdx[i] >= 0 ? vars[rOrWIdx[i]] : baseRW[i],
                H = hIdx[i] >= 0 ? vars[hIdx[i]] : baseH[i],
            });
        }

        var refs = new SortedDictionary<string, double>(StringComparer.Ordinal);
        foreach (SketchConstraint c in reference)
        {
            refs[c.Name] = EvalConstraint(vars, c) + c.Value;
        }

        return new SketchSolveResult(maxRes <= Math.Max(tol * 10.0, 1e-6), iters, maxRes, n, rank, dof, conflicts, solvedEntities, refs);
    }

    private static bool SolveLinear(double[,] a, double[] b, out double[] x)
    {
        int n = b.Length;
        double[,] m = (double[,])a.Clone();
        double[] rhs = (double[])b.Clone();
        x = new double[n];

        for (int k = 0; k < n; k++)
        {
            int piv = k;
            double best = Math.Abs(m[k, k]);
            for (int i = k + 1; i < n; i++)
            {
                double v = Math.Abs(m[i, k]);
                if (v > best) { best = v; piv = i; }
            }

            if (best < 1e-12) return false;
            if (piv != k)
            {
                for (int j = k; j < n; j++) (m[k, j], m[piv, j]) = (m[piv, j], m[k, j]);
                (rhs[k], rhs[piv]) = (rhs[piv], rhs[k]);
            }

            double diag = m[k, k];
            for (int i = k + 1; i < n; i++)
            {
                double f = m[i, k] / diag;
                for (int j = k; j < n; j++) m[i, j] -= f * m[k, j];
                rhs[i] -= f * rhs[k];
            }
        }

        for (int i = n - 1; i >= 0; i--)
        {
            double s = rhs[i];
            for (int j = i + 1; j < n; j++) s -= m[i, j] * x[j];
            x[i] = s / m[i, i];
        }

        return true;
    }

    private static int ComputeRank(double[,] mat, int rows, int cols, double eps)
    {
        if (rows == 0 || cols == 0) return 0;
        double[,] m = (double[,])mat.Clone();
        int rank = 0;
        for (int c = 0; c < cols && rank < rows; c++)
        {
            int piv = rank;
            double best = Math.Abs(m[rank, c]);
            for (int r = rank + 1; r < rows; r++)
            {
                double v = Math.Abs(m[r, c]);
                if (v > best) { best = v; piv = r; }
            }

            if (best < eps) continue;
            if (piv != rank)
            {
                for (int j = c; j < cols; j++) (m[rank, j], m[piv, j]) = (m[piv, j], m[rank, j]);
            }

            double inv = 1.0 / m[rank, c];
            for (int r = rank + 1; r < rows; r++)
            {
                double f = m[r, c] * inv;
                for (int j = c; j < cols; j++) m[r, j] -= f * m[rank, j];
            }
            rank++;
        }

        return rank;
    }
}
