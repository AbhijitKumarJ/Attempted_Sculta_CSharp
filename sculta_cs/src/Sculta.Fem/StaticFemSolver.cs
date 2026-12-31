using System;
using System.Collections.Generic;
using System.Globalization;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Fem;

public sealed class FemException(string message) : Exception(message);

public sealed record FemMaterial(
    string Id,
    string Name,
    double YoungsModulusMpa,
    double PoissonsRatio,
    double YieldStrengthMpa,
    double DensityKgM3);

public enum BoundaryPlane : byte
{
    MinX = 0,
    MaxX,
    MinY,
    MaxY,
    MinZ,
    MaxZ,
}

public sealed record FemOptions(
    string Material,
    BoundaryPlane Fixed,
    BoundaryPlane LoadFace,
    Vec3 ForceN,
    int MaxGridCells = 20,
    int MinGridCells = 2,
    double ScaleToMm = 1.0,
    double TargetSafetyFactor = 2.0);

public sealed record FemReport(
    string Material,
    int GridX,
    int GridY,
    int GridZ,
    int ActiveElements,
    int ActiveNodes,
    int DofCount,
    int PcgIterations,
    double RelativeResidual,
    double MaxDisplacementMm,
    Vec3 MaxDisplacementXyzMm,
    double MaxVonMisesMpa,
    double YieldStrengthMpa,
    double SafetyFactor,
    double TargetSafetyFactor,
    bool Pass,
    string Summary);

/// <summary>
/// Opt-in pure-C# static linear-elastic 3D FEM stress &amp; deflection sanity checker
/// using regular H8 voxel elements, 2x2x2 Gauss quadrature, and matrix-free Jacobi-PCG
/// (upstream <c>sculta-fem</c>).
/// </summary>
public static class StaticFemSolver
{
    public static readonly FemMaterial[] Materials =
    [
        new("alu6061", "Aluminum 6061-T6", 68_900.0, 0.33, 276.0, 2700.0),
        new("steel1018", "Mild Steel 1018", 205_000.0, 0.29, 370.0, 7870.0),
        new("steel304", "Stainless Steel 304", 193_000.0, 0.29, 215.0, 8000.0),
        new("ti6al4v", "Titanium Ti-6Al-4V", 113_800.0, 0.342, 880.0, 4430.0),
        new("pla", "PLA (3D Printed)", 3_500.0, 0.36, 50.0, 1240.0),
        new("petg", "PETG (3D Printed)", 2_100.0, 0.38, 45.0, 1270.0),
        new("abs", "ABS", 2_300.0, 0.35, 40.0, 1040.0),
        new("nylon", "Nylon PA12", 2_700.0, 0.39, 60.0, 1140.0),
        new("delrin", "Acetal (Delrin / POM)", 3_100.0, 0.35, 68.0, 1410.0),
    ];

    private static readonly (double Sx, double Sy, double Sz)[] HexSigns =
    [
        (-1, -1, -1), ( 1, -1, -1), ( 1,  1, -1), (-1,  1, -1),
        (-1, -1,  1), ( 1, -1,  1), ( 1,  1,  1), (-1,  1,  1),
    ];

    public static FemMaterial LookupMaterial(string id)
    {
        string key = (id ?? string.Empty).Trim().ToLowerInvariant();
        foreach (FemMaterial m in Materials)
        {
            if (m.Id == key) return m;
        }

        throw new FemException($"Unknown FEM material '{id}'.");
    }

    public static FemReport Solve(PolyMesh mesh, FemOptions opts)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(opts);
        if (mesh.Faces.Length == 0) throw new FemException("Mesh has no faces.");
        if (opts.Fixed == opts.LoadFace) throw new FemException("Fixed support face and load face must be different.");
        if (!double.IsFinite(opts.ScaleToMm) || opts.ScaleToMm <= 1e-9) throw new FemException("scale_to_mm must be > 0.");
        if (opts.ForceN.Length < 1e-12) throw new FemException("Applied force cannot be zero.");

        FemMaterial mat = LookupMaterial(opts.Material);
        Aabb bb = mesh.Bounds;
        if (!bb.IsValid) throw new FemException("Mesh has invalid bounding box.");

        double s = opts.ScaleToMm;
        Vec3 minP = bb.Min * s;
        Vec3 sz = bb.Size * s;
        double maxDim = Math.Max(sz.X, Math.Max(sz.Y, sz.Z));
        if (maxDim < 1e-6) throw new FemException("Degenerate zero-size mesh.");

        int maxCells = Math.Clamp(opts.MaxGridCells, 4, 48);
        int minCells = Math.Clamp(opts.MinGridCells, 2, 8);
        int nx = Math.Max(minCells, (int)Math.Round((sz.X / maxDim) * maxCells));
        int ny = Math.Max(minCells, (int)Math.Round((sz.Y / maxDim) * maxCells));
        int nz = Math.Max(minCells, (int)Math.Round((sz.Z / maxDim) * maxCells));
        double hx = sz.X / nx, hy = sz.Y / ny, hz = sz.Z / nz;

        var tris = new List<(Vec3 A, Vec3 B, Vec3 C)>(mesh.Faces.Length * 2);
        foreach (Face f in mesh.Faces)
        {
            if (f.VertexCount < 3) continue;
            Vec3 v0 = mesh.Vertices[f.VertexIndices[0]] * s;
            for (int k = 1; k + 1 < f.VertexCount; k++)
            {
                tris.Add((v0, mesh.Vertices[f.VertexIndices[k]] * s, mesh.Vertices[f.VertexIndices[k + 1]] * s));
            }
        }

        var nodeMap = new Dictionary<(int X, int Y, int Z), int>();
        var nodeGridPos = new List<(int X, int Y, int Z)>();
        var elements = new List<int[]>();

        int GetNode(int ix, int iy, int iz)
        {
            var key = (ix, iy, iz);
            if (nodeMap.TryGetValue(key, out int id)) return id;
            id = nodeGridPos.Count;
            nodeMap[key] = id;
            nodeGridPos.Add(key);
            return id;
        }

        for (int ix = 0; ix < nx; ix++)
        {
            double cx = minP.X + ((ix + 0.5) * hx);
            for (int iy = 0; iy < ny; iy++)
            {
                double cy = minP.Y + ((iy + 0.5) * hy);
                for (int iz = 0; iz < nz; iz++)
                {
                    double cz = minP.Z + ((iz + 0.5) * hz);
                    if (PointInsideTris(new Vec3(cx, cy, cz), tris))
                    {
                        elements.Add([
                            GetNode(ix, iy, iz),
                            GetNode(ix + 1, iy, iz),
                            GetNode(ix + 1, iy + 1, iz),
                            GetNode(ix, iy + 1, iz),
                            GetNode(ix, iy, iz + 1),
                            GetNode(ix + 1, iy, iz + 1),
                            GetNode(ix + 1, iy + 1, iz + 1),
                            GetNode(ix, iy + 1, iz + 1),
                        ]);
                    }
                }
            }
        }

        if (elements.Count == 0)
            throw new FemException("Voxelization produced 0 solid elements (mesh may be open or too thin for grid).");

        int nNodes = nodeGridPos.Count;
        int nDof = nNodes * 3;
        bool OnPlane((int X, int Y, int Z) pos, BoundaryPlane plane) => plane switch
        {
            BoundaryPlane.MinX => pos.X == 0,
            BoundaryPlane.MaxX => pos.X == nx,
            BoundaryPlane.MinY => pos.Y == 0,
            BoundaryPlane.MaxY => pos.Y == ny,
            BoundaryPlane.MinZ => pos.Z == 0,
            BoundaryPlane.MaxZ => pos.Z == nz,
            _ => false,
        };

        bool[] fixedDof = new bool[nDof];
        int fixedNodes = 0;
        var loadNodes = new List<int>();
        for (int nid = 0; nid < nNodes; nid++)
        {
            var pos = nodeGridPos[nid];
            if (OnPlane(pos, opts.Fixed))
            {
                fixedDof[3 * nid] = fixedDof[(3 * nid) + 1] = fixedDof[(3 * nid) + 2] = true;
                fixedNodes++;
            }
            if (OnPlane(pos, opts.LoadFace)) loadNodes.Add(nid);
        }

        if (fixedNodes == 0) throw new FemException("No active nodes found on fixed boundary plane.");
        if (loadNodes.Count == 0) throw new FemException("No active nodes found on loaded boundary plane.");

        double[] fVec = new double[nDof];
        double nLoad = loadNodes.Count;
        foreach (int nid in loadNodes)
        {
            if (!fixedDof[3 * nid])
            {
                fVec[3 * nid] += opts.ForceN.X / nLoad;
                fVec[(3 * nid) + 1] += opts.ForceN.Y / nLoad;
                fVec[(3 * nid) + 2] += opts.ForceN.Z / nLoad;
            }
        }

        double[,] dMat = ConstitutiveD(mat.YoungsModulusMpa, mat.PoissonsRatio);
        double[,] ke = HexElementStiffness(hx, hy, hz, dMat);

        double[] diag = new double[nDof];
        foreach (int[] el in elements)
        {
            for (int a = 0; a < 8; a++)
            {
                int bg = 3 * el[a], bl = 3 * a;
                diag[bg] += ke[bl, bl];
                diag[bg + 1] += ke[bl + 1, bl + 1];
                diag[bg + 2] += ke[bl + 2, bl + 2];
            }
        }

        double[] invDiag = new double[nDof];
        for (int i = 0; i < nDof; i++)
        {
            invDiag[i] = (fixedDof[i] || Math.Abs(diag[i]) < 1e-18) ? 0.0 : 1.0 / diag[i];
        }

        double[] pe = new double[24];
        void MatVec(double[] vec, double[] result)
        {
            Array.Clear(result);
            foreach (int[] el in elements)
            {
                for (int a = 0; a < 8; a++)
                {
                    int g = 3 * el[a];
                    pe[3 * a] = vec[g];
                    pe[(3 * a) + 1] = vec[g + 1];
                    pe[(3 * a) + 2] = vec[g + 2];
                }
                for (int r = 0; r < 24; r++)
                {
                    double sum = 0.0;
                    for (int c = 0; c < 24; c++) sum += ke[r, c] * pe[c];
                    result[(3 * el[r / 3]) + (r % 3)] += sum;
                }
            }
            for (int i = 0; i < nDof; i++)
            {
                if (fixedDof[i]) result[i] = 0.0;
            }
        }

        double[] u = new double[nDof];
        double[] res = (double[])fVec.Clone();
        double[] z = new double[nDof];
        double[] p = new double[nDof];
        double[] ap = new double[nDof];
        double fNormSq = 0.0, rz = 0.0;
        for (int i = 0; i < nDof; i++)
        {
            fNormSq += fVec[i] * fVec[i];
            z[i] = res[i] * invDiag[i];
            p[i] = z[i];
            rz += res[i] * z[i];
        }

        double fNorm = Math.Max(Math.Sqrt(fNormSq), 1e-18);
        int maxIters = Math.Clamp(nDof * 4, 400, 6000);
        int iters = 0;
        double relRes = 1.0;

        for (int it = 1; it <= maxIters; it++)
        {
            iters = it;
            MatVec(p, ap);
            double pap = 0.0;
            for (int i = 0; i < nDof; i++) pap += p[i] * ap[i];
            if (pap <= 1e-24) break;
            double alpha = rz / pap;
            double rSq = 0.0;
            for (int i = 0; i < nDof; i++)
            {
                u[i] += alpha * p[i];
                res[i] -= alpha * ap[i];
                rSq += res[i] * res[i];
            }
            relRes = Math.Sqrt(rSq) / fNorm;
            if (relRes < 1e-7) break;
            double rzNew = 0.0;
            for (int i = 0; i < nDof; i++)
            {
                z[i] = res[i] * invDiag[i];
                rzNew += res[i] * z[i];
            }
            double beta = rzNew / Math.Max(rz, 1e-30);
            for (int i = 0; i < nDof; i++) p[i] = z[i] + (beta * p[i]);
            rz = rzNew;
        }

        double maxDisp = 0.0;
        Vec3 maxDispXyz = Vec3.Zero;
        for (int nid = 0; nid < nNodes; nid++)
        {
            var d = new Vec3(u[3 * nid], u[(3 * nid) + 1], u[(3 * nid) + 2]);
            double mag = d.Length;
            if (mag > maxDisp) { maxDisp = mag; maxDispXyz = d; }
        }

        double[,] bCenter = StrainDispB(0.0, 0.0, 0.0, hx, hy, hz);
        double maxVm = 0.0;
        double[] ue = new double[24];
        double[] strain = new double[6];
        double[] stress = new double[6];

        foreach (int[] el in elements)
        {
            for (int a = 0; a < 8; a++)
            {
                int g = 3 * el[a];
                ue[3 * a] = u[g];
                ue[(3 * a) + 1] = u[g + 1];
                ue[(3 * a) + 2] = u[g + 2];
            }
            for (int r = 0; r < 6; r++)
            {
                double sum = 0.0;
                for (int c = 0; c < 24; c++) sum += bCenter[r, c] * ue[c];
                strain[r] = sum;
            }
            for (int r = 0; r < 6; r++)
            {
                double sum = 0.0;
                for (int c = 0; c < 6; c++) sum += dMat[r, c] * strain[c];
                stress[r] = sum;
            }
            double sx = stress[0], sy = stress[1], szs = stress[2], txy = stress[3], tyz = stress[4], tzx = stress[5];
            double vm = Math.Sqrt(Math.Max(0.0,
                (0.5 * (((sx - sy) * (sx - sy)) + ((sy - szs) * (sy - szs)) + ((szs - sx) * (szs - sx)))) +
                (3.0 * ((txy * txy) + (tyz * tyz) + (tzx * tzx)))));
            if (vm > maxVm) maxVm = vm;
        }

        double sf = maxVm > 1e-12 ? mat.YieldStrengthMpa / maxVm : double.PositiveInfinity;
        bool pass = sf >= opts.TargetSafetyFactor;
        string summary = string.Create(CultureInfo.InvariantCulture,
            $"{mat.Name}: max disp={maxDisp:F4} mm, max von Mises={maxVm:F2} MPa (yield {mat.YieldStrengthMpa:F0} MPa), SF={sf:F2} (target {opts.TargetSafetyFactor:F2}) -> {(pass ? "PASS" : "FAIL")}");

        return new FemReport(
            mat.Id, nx, ny, nz, elements.Count, nNodes, nDof, iters, relRes,
            maxDisp, maxDispXyz, maxVm, mat.YieldStrengthMpa, sf, opts.TargetSafetyFactor, pass, summary);
    }

    private static double[,] ConstitutiveD(double eMpa, double nu)
    {
        double lam = eMpa * nu / ((1.0 + nu) * (1.0 - (2.0 * nu)));
        double mu = eMpa / (2.0 * (1.0 + nu));
        double c0 = lam + (2.0 * mu);
        return new double[,]
        {
            { c0, lam, lam, 0, 0, 0 },
            { lam, c0, lam, 0, 0, 0 },
            { lam, lam, c0, 0, 0, 0 },
            { 0, 0, 0, mu, 0, 0 },
            { 0, 0, 0, 0, mu, 0 },
            { 0, 0, 0, 0, 0, mu },
        };
    }

    private static double[,] StrainDispB(double xi, double eta, double zeta, double hx, double hy, double hz)
    {
        double[,] b = new double[6, 24];
        double ix = 2.0 / hx, iy = 2.0 / hy, iz = 2.0 / hz;
        for (int i = 0; i < 8; i++)
        {
            var (sx, sy, sz) = HexSigns[i];
            double dnx = 0.125 * sx * (1.0 + (sy * eta)) * (1.0 + (sz * zeta)) * ix;
            double dny = 0.125 * (1.0 + (sx * xi)) * sy * (1.0 + (sz * zeta)) * iy;
            double dnz = 0.125 * (1.0 + (sx * xi)) * (1.0 + (sy * eta)) * sz * iz;
            int col = 3 * i;
            b[0, col] = dnx;
            b[1, col + 1] = dny;
            b[2, col + 2] = dnz;
            b[3, col] = dny; b[3, col + 1] = dnx;
            b[4, col + 1] = dnz; b[4, col + 2] = dny;
            b[5, col] = dnz; b[5, col + 2] = dnx;
        }
        return b;
    }

    private static double[,] HexElementStiffness(double hx, double hy, double hz, double[,] dMat)
    {
        double[,] ke = new double[24, 24];
        double gp = 1.0 / Math.Sqrt(3.0);
        double[] coords = [-gp, gp];
        double detJ = 0.125 * hx * hy * hz;
        double[,] db = new double[6, 24];

        foreach (double xi in coords)
        {
            foreach (double eta in coords)
            {
                foreach (double zeta in coords)
                {
                    double[,] b = StrainDispB(xi, eta, zeta, hx, hy, hz);
                    for (int r = 0; r < 6; r++)
                    {
                        for (int c = 0; c < 24; c++)
                        {
                            double s = 0.0;
                            for (int k = 0; k < 6; k++) s += dMat[r, k] * b[k, c];
                            db[r, c] = s;
                        }
                    }
                    for (int r = 0; r < 24; r++)
                    {
                        for (int c = r; c < 24; c++)
                        {
                            double s = 0.0;
                            for (int k = 0; k < 6; k++) s += b[k, r] * db[k, c];
                            double v = s * detJ;
                            ke[r, c] += v;
                            if (r != c) ke[c, r] += v;
                        }
                    }
                }
            }
        }

        return ke;
    }

    private static bool PointInsideTris(Vec3 p, List<(Vec3 A, Vec3 B, Vec3 C)> tris)
    {
        Vec3 dir = new Vec3(1.0, 1.317e-4, 2.719e-4).Normalized();
        int hits = 0;
        foreach (var (v0, v1, v2) in tris)
        {
            Vec3 e1 = v1 - v0, e2 = v2 - v0;
            Vec3 h = dir.Cross(e2);
            double a = e1.Dot(h);
            if (Math.Abs(a) < 1e-12) continue;
            double f = 1.0 / a;
            Vec3 s = p - v0;
            double u = f * s.Dot(h);
            if (u < 0.0 || u > 1.0) continue;
            Vec3 q = s.Cross(e1);
            double v = f * dir.Dot(q);
            if (v < 0.0 || u + v > 1.0) continue;
            double t = f * e2.Dot(q);
            if (t > 1e-9) hits++;
        }

        return (hits & 1) == 1;
    }
}
