using System;
using System.Collections.Generic;
using Sculta.Primitives.Math;

namespace Sculta.Kernel.Boolean.Internal;

/// <summary>
/// Small constrained Delaunay triangulation of one triangle with interior
/// points and segments, used by <see cref="ExactTriangleSplitter"/> to cut a
/// triangle exactly along its intersection segments. Port of upstream
/// <c>sculta-core/src/cdt.rs</c>.
/// </summary>
internal sealed class CdtScratch
{
    public const int None = -1;

    private readonly Stack<int> _regionStack;
    private readonly Queue<(int A, int B)> _constrainQueue;

    public CdtScratch(int pointsCapacity = 64, int trisCapacity = 128)
    {
        Cdt = new ConstrainedDelaunay(pointsCapacity, trisCapacity);
        Pts3 = new List<Vec3>(pointsCapacity);
        Deg = new List<int>(pointsCapacity);
        Label = new List<int>(trisCapacity);
        Rep = new List<(double Area2, int TriIndex)>(16);
        Keep = new List<sbyte>(16);
        _regionStack = new Stack<int>(trisCapacity);
        _constrainQueue = new Queue<(int A, int B)>(32);
    }

    public ConstrainedDelaunay Cdt { get; }
    public List<Vec3> Pts3 { get; }
    public List<int> Deg { get; }
    public List<int> Label { get; }
    public List<(double Area2, int TriIndex)> Rep { get; }

    /// <summary>-1 = discard, 0 = keep as-is, 1 = keep flipped.</summary>
    public List<sbyte> Keep { get; }

    /// <summary>
    /// Labels connected triangle regions separated by <c>fixed</c> edges into
    /// <see cref="Label"/> and returns the number of distinct regions.
    /// </summary>
    public int ComputeRegions()
    {
        int nt = Cdt.Tris.Count;
        Label.Clear();
        for (int i = 0; i < nt; i++)
        {
            Label.Add(None);
        }

        _regionStack.Clear();
        int next = 0;
        for (int s = 0; s < nt; s++)
        {
            if (Label[s] != None)
            {
                continue;
            }

            Label[s] = next;
            _regionStack.Push(s);
            while (_regionStack.Count > 0)
            {
                int t = _regionStack.Pop();
                Int3 nb = Cdt.Neighbors[t];
                Bool3 fx = Cdt.Fixed[t];
                for (int k = 0; k < 3; k++)
                {
                    int n = nb[k];
                    if (n != None && !fx[k] && Label[n] == None)
                    {
                        Label[n] = next;
                        _regionStack.Push(n);
                    }
                }
            }

            next++;
        }

        return next;
    }

    public bool Constrain(int a, int b) =>
        Cdt.ConstrainWithQueue(a, b, _constrainQueue);
}

internal readonly struct Vec2
{
    public readonly double X;
    public readonly double Y;

    public Vec2(double x, double y)
    {
        X = x;
        Y = y;
    }
}

internal struct Int3
{
    public int V0;
    public int V1;
    public int V2;

    public Int3(int v0, int v1, int v2)
    {
        V0 = v0;
        V1 = v1;
        V2 = v2;
    }

    public readonly int this[int index] => index switch
    {
        0 => V0,
        1 => V1,
        _ => V2
    };

    public void Set(int index, int value)
    {
        if (index == 0)
        {
            V0 = value;
        }
        else if (index == 1)
        {
            V1 = value;
        }
        else
        {
            V2 = value;
        }
    }
}

internal struct Bool3
{
    public bool V0;
    public bool V1;
    public bool V2;

    public Bool3(bool v0, bool v1, bool v2)
    {
        V0 = v0;
        V1 = v1;
        V2 = v2;
    }

    public readonly bool this[int index] => index switch
    {
        0 => V0,
        1 => V1,
        _ => V2
    };

    public void Set(int index, bool value)
    {
        if (index == 0)
        {
            V0 = value;
        }
        else if (index == 1)
        {
            V1 = value;
        }
        else
        {
            V2 = value;
        }
    }
}

/// <summary>
/// Counter-clockwise triangles over <see cref="Points"/>; <c>Neighbors[t][i]</c>
/// is the triangle across the edge opposite vertex <c>i</c> of <c>t</c>, and
/// <c>Fixed[t][i]</c> marks that edge as a constraint (or outer boundary).
/// </summary>
internal sealed class ConstrainedDelaunay
{
    private const int None = CdtScratch.None;

    private readonly List<int> _vTri;
    private readonly Stack<(int Tri, int Edge)> _legalizeStack;
    private double _tol;
    private int _last;

    public ConstrainedDelaunay(int pointsCapacity, int trisCapacity)
    {
        Points = new List<Vec2>(pointsCapacity);
        Tris = new List<Int3>(trisCapacity);
        Neighbors = new List<Int3>(trisCapacity);
        Fixed = new List<Bool3>(trisCapacity);
        _vTri = new List<int>(pointsCapacity);
        _legalizeStack = new Stack<(int Tri, int Edge)>(32);
    }

    public List<Vec2> Points { get; }
    public List<Int3> Tris { get; }
    public List<Int3> Neighbors { get; }
    public List<Bool3> Fixed { get; }

    private static double Orient(Vec2 a, Vec2 b, Vec2 c) =>
        ((b.X - a.X) * (c.Y - a.Y)) - ((b.Y - a.Y) * (c.X - a.X));

    private static double InCircle(Vec2 a, Vec2 b, Vec2 c, Vec2 d)
    {
        double adx = a.X - d.X;
        double ady = a.Y - d.Y;
        double bdx = b.X - d.X;
        double bdy = b.Y - d.Y;
        double cdx = c.X - d.X;
        double cdy = c.Y - d.Y;
        double ad = (adx * adx) + (ady * ady);
        double bd = (bdx * bdx) + (bdy * bdy);
        double cd = (cdx * cdx) + (cdy * cdy);
        return (adx * ((bdy * cd) - (bd * cdy)))
            - (ady * ((bdx * cd) - (bd * cdx)))
            + (ad * ((bdx * cdy) - (bdy * cdx)));
    }

    public bool Reset(Vec2 c0, Vec2 c1, Vec2 c2, double tol)
    {
        double o = Orient(c0, c1, c2);
        if (o <= 0.0 || double.IsNaN(o))
        {
            return false;
        }

        Points.Clear();
        Points.Add(c0);
        Points.Add(c1);
        Points.Add(c2);
        Tris.Clear();
        Tris.Add(new Int3(0, 1, 2));
        Neighbors.Clear();
        Neighbors.Add(new Int3(None, None, None));
        Fixed.Clear();
        Fixed.Add(new Bool3(true, true, true));
        _vTri.Clear();
        _vTri.Add(0);
        _vTri.Add(0);
        _vTri.Add(0);
        _legalizeStack.Clear();
        _tol = tol;
        _last = 0;
        return true;
    }

    public bool Insert(Vec2 q, out int vertexIndex)
    {
        vertexIndex = None;
        if (!Locate(q, out int t))
        {
            return false;
        }

        double d0 = EdgeDist(t, 0, q);
        double d1 = EdgeDist(t, 1, q);
        double d2 = EdgeDist(t, 2, q);

        Span<int> on = stackalloc int[3];
        int nOn = 0;
        if (d0 <= _tol)
        {
            on[nOn++] = 0;
        }

        if (d1 <= _tol)
        {
            on[nOn++] = 1;
        }

        if (d2 <= _tol)
        {
            on[nOn++] = 2;
        }

        int v = Points.Count;
        if (nOn == 0)
        {
            Points.Add(q);
            SplitTri(t, v);
            vertexIndex = v;
            return true;
        }

        if (nOn == 1)
        {
            Points.Add(q);
            if (!SplitEdge(t, on[0], v))
            {
                return false;
            }

            vertexIndex = v;
            return true;
        }

        // On two or more edges: snap to the shared corner.
        for (int k = 0; k < 3; k++)
        {
            bool found = false;
            for (int j = 0; j < nOn; j++)
            {
                if (on[j] == k)
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                vertexIndex = Tris[t][k];
                return true;
            }
        }

        return false;
    }

    public bool ConstrainWithQueue(int a, int b, Queue<(int A, int B)> queue)
    {
        if (a == b)
        {
            return true;
        }

        Vec2 pa = Points[a];
        Vec2 pb = Points[b];
        double dx = pb.X - pa.X;
        double dy = pb.Y - pa.Y;
        double lenSq = (dx * dx) + (dy * dy);
        double len = System.Math.Sqrt(lenSq);
        if (len <= _tol)
        {
            return false;
        }

        double tolCross = _tol * len;
        double invLenSq = 1.0 / lenSq;
        double sEps = _tol / len;

        // A vertex lying on the segment splits it at the nearest interior point.
        bool hasOnSeg = false;
        double bestS = 0.0;
        int bestW = None;
        for (int w = 0; w < Points.Count; w++)
        {
            if (w == a || w == b)
            {
                continue;
            }

            Vec2 pw = Points[w];
            if (System.Math.Abs(Orient(pa, pb, pw)) > tolCross)
            {
                continue;
            }

            double s = (((pw.X - pa.X) * dx) + ((pw.Y - pa.Y) * dy)) * invLenSq;
            if (s > sEps && (1.0 - s) > sEps && (!hasOnSeg || s < bestS))
            {
                hasOnSeg = true;
                bestS = s;
                bestW = w;
            }
        }

        if (hasOnSeg)
        {
            return ConstrainWithQueue(a, bestW, queue) && ConstrainWithQueue(bestW, b, queue);
        }

        if (FindEdge(a, b, out int existingT, out int existingK))
        {
            MarkFixed(existingT, existingK);
            return true;
        }

        int? walkResult = CollectCrossingsWalk(a, b, queue);
        if (walkResult == 0)
        {
            return false;
        }

        if (walkResult is null)
        {
            queue.Clear();
            for (int ti = 0; ti < Tris.Count; ti++)
            {
                Int3 tri = Tris[ti];
                Int3 nb = Neighbors[ti];
                Bool3 fx = Fixed[ti];
                for (int k = 0; k < 3; k++)
                {
                    int n = nb[k];
                    if (n != None && n < ti)
                    {
                        continue;
                    }

                    int u = tri[(k + 1) % 3];
                    int v = tri[(k + 2) % 3];
                    if (Crosses(a, b, u, v))
                    {
                        if (fx[k])
                        {
                            return false;
                        }

                        queue.Enqueue((u, v));
                    }
                }
            }
        }

        int stall = 0;
        int cap = 64 * (Tris.Count + 4);
        int steps = 0;
        while (queue.Count > 0)
        {
            (int u, int v) = queue.Dequeue();
            steps++;
            if (steps > cap || stall > queue.Count + 1)
            {
                return false;
            }

            if (!FindEdge(u, v, out int t, out int k))
            {
                return false;
            }

            Int3 tri = Tris[t];
            int n = Neighbors[t][k];
            if (n == None)
            {
                return false;
            }

            int w = tri[k];
            int eb = tri[(k + 1) % 3];
            int ec = tri[(k + 2) % 3];
            Int3 ut = Tris[n];
            int j = FindOppositeCorner(ut, eb, ec);
            if (j < 0)
            {
                return false;
            }

            int d = ut[j];
            Vec2 pw = Points[w];
            Vec2 peb = Points[eb];
            Vec2 pec = Points[ec];
            Vec2 pd = Points[d];
            if (!(Orient(pw, peb, pd) > 0.0 && Orient(pw, pd, pec) > 0.0))
            {
                queue.Enqueue((u, v));
                stall++;
                continue;
            }

            stall = 0;
            if (!Flip(t, k, out _))
            {
                return false;
            }

            if (Crosses(a, b, w, d))
            {
                queue.Enqueue((w, d));
            }
        }

        if (!FindEdge(a, b, out int finalT, out int finalK))
        {
            return false;
        }

        MarkFixed(finalT, finalK);
        return true;
    }

    public double Area2OfCorners() =>
        Orient(Points[0], Points[1], Points[2]);

    public double Area2(int t)
    {
        Int3 tri = Tris[t];
        return Orient(Points[tri.V0], Points[tri.V1], Points[tri.V2]);
    }

    private double EdgeDist(int t, int i, Vec2 q)
    {
        Int3 tri = Tris[t];
        Vec2 a = Points[tri[(i + 1) % 3]];
        Vec2 b = Points[tri[(i + 2) % 3]];
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lenSq = (dx * dx) + (dy * dy);
        if (lenSq <= 0.0)
        {
            return double.NaN;
        }

        return Orient(a, b, q) / System.Math.Sqrt(lenSq);
    }

    private bool? EdgeOutside(int t, int i, Vec2 q)
    {
        Int3 tri = Tris[t];
        Vec2 a = Points[tri[(i + 1) % 3]];
        Vec2 b = Points[tri[(i + 2) % 3]];
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lenSq = (dx * dx) + (dy * dy);
        double o = Orient(a, b, q);
        if (lenSq <= 0.0 || double.IsNaN(o))
        {
            return null;
        }

        if (o >= 0.0)
        {
            return false;
        }

        return (o / System.Math.Sqrt(lenSq)) < -_tol;
    }

    private bool Locate(Vec2 q, out int foundTri)
    {
        int t = System.Math.Min(_last, Tris.Count - 1);
        int maxWalk = (4 * Tris.Count) + 8;
        for (int step = 0; step < maxWalk; step++)
        {
            bool walked = false;
            for (int i = 0; i < 3; i++)
            {
                bool? outside = EdgeOutside(t, i, q);
                if (outside is null)
                {
                    foundTri = None;
                    return false;
                }

                if (outside.Value)
                {
                    int n = Neighbors[t][i];
                    if (n == None)
                    {
                        foundTri = None;
                        return false;
                    }

                    t = n;
                    walked = true;
                    break;
                }
            }

            if (!walked)
            {
                _last = t;
                foundTri = t;
                return true;
            }
        }

        // A walk can cycle on near-degenerate input: fall back to a scan.
        for (int ti = 0; ti < Tris.Count; ti++)
        {
            if (EdgeDist(ti, 0, q) >= -_tol &&
                EdgeDist(ti, 1, q) >= -_tol &&
                EdgeDist(ti, 2, q) >= -_tol)
            {
                _last = ti;
                foundTri = ti;
                return true;
            }
        }

        foundTri = None;
        return false;
    }

    private void ReplaceNeighbor(int t, int oldN, int newN)
    {
        if (t == None)
        {
            return;
        }

        Int3 nb = Neighbors[t];
        if (nb.V0 == oldN)
        {
            nb.V0 = newN;
        }
        else if (nb.V1 == oldN)
        {
            nb.V1 = newN;
        }
        else if (nb.V2 == oldN)
        {
            nb.V2 = newN;
        }

        Neighbors[t] = nb;
    }

    private void SplitTri(int t, int v)
    {
        Int3 tri = Tris[t];
        Int3 nb = Neighbors[t];
        Bool3 fx = Fixed[t];

        int a = tri.V0;
        int b = tri.V1;
        int c = tri.V2;
        int na = nb.V0;
        int nbb = nb.V1;
        int nc = nb.V2;
        bool fa = fx.V0;
        bool fb = fx.V1;
        bool fc = fx.V2;

        int t0 = t;
        int t1 = Tris.Count;
        int t2 = t1 + 1;

        Tris[t] = new Int3(a, b, v);
        Neighbors[t] = new Int3(t1, t2, nc);
        Fixed[t] = new Bool3(false, false, fc);

        Tris.Add(new Int3(b, c, v));
        Neighbors.Add(new Int3(t2, t0, na));
        Fixed.Add(new Bool3(false, false, fa));

        Tris.Add(new Int3(c, a, v));
        Neighbors.Add(new Int3(t0, t1, nbb));
        Fixed.Add(new Bool3(false, false, fb));

        ReplaceNeighbor(na, t0, t1);
        ReplaceNeighbor(nbb, t0, t2);
        _vTri[a] = t0;
        _vTri[b] = t0;
        _vTri[c] = t1;
        _vTri.Add(t0);

        _legalizeStack.Clear();
        _legalizeStack.Push((t0, 2));
        _legalizeStack.Push((t1, 2));
        _legalizeStack.Push((t2, 2));
        Legalize();
    }

    private bool SplitEdge(int t, int i, int v)
    {
        Int3 tri = Tris[t];
        int a = tri[i];
        int b = tri[(i + 1) % 3];
        int c = tri[(i + 2) % 3];
        int u = Neighbors[t][i];

        bool hasU = false;
        int d = None;
        int j = -1;
        if (u != None)
        {
            Int3 ut = Tris[u];
            j = FindOppositeCorner(ut, b, c);
            if (j < 0 || ut[(j + 1) % 3] != c || ut[(j + 2) % 3] != b)
            {
                return false;
            }

            hasU = true;
            d = ut[j];
        }

        bool f = Fixed[t][i];
        int nAb = Neighbors[t][(i + 2) % 3];
        bool fAb = Fixed[t][(i + 2) % 3];
        int nCa = Neighbors[t][(i + 1) % 3];
        bool fCa = Fixed[t][(i + 1) % 3];

        int t0 = t;
        int t1 = Tris.Count;
        int u0 = u == None ? None : u;
        int u1 = u == None ? None : t1 + 1;

        Tris[t] = new Int3(a, b, v);
        Neighbors[t] = new Int3(u1, t1, nAb);
        Fixed[t] = new Bool3(f, false, fAb);

        Tris.Add(new Int3(a, v, c));
        Neighbors.Add(new Int3(u0, nCa, t0));
        Fixed.Add(new Bool3(f, fCa, false));

        ReplaceNeighbor(nCa, t0, t1);
        _vTri[a] = t0;
        _vTri[b] = t0;
        _vTri[c] = t1;
        _vTri.Add(t0);

        _legalizeStack.Clear();
        _legalizeStack.Push((t0, 2));
        _legalizeStack.Push((t1, 1));

        if (hasU)
        {
            int nDc = Neighbors[u][(j + 2) % 3];
            bool fDc = Fixed[u][(j + 2) % 3];
            int nBd = Neighbors[u][(j + 1) % 3];
            bool fBd = Fixed[u][(j + 1) % 3];

            Tris[u] = new Int3(d, c, v);
            Neighbors[u] = new Int3(t1, u1, nDc);
            Fixed[u] = new Bool3(f, false, fDc);

            Tris.Add(new Int3(d, v, b));
            Neighbors.Add(new Int3(t0, nBd, u0));
            Fixed.Add(new Bool3(f, fBd, false));

            ReplaceNeighbor(nBd, u0, u1);
            _vTri[d] = u0;
            _legalizeStack.Push((u0, 2));
            _legalizeStack.Push((u1, 1));
        }

        Legalize();
        return true;
    }

    private bool Flip(int t, int k, out int flippedU)
    {
        Int3 tri = Tris[t];
        int w = tri[k];
        int b = tri[(k + 1) % 3];
        int c = tri[(k + 2) % 3];
        int u = Neighbors[t][k];
        if (u == None)
        {
            flippedU = None;
            return false;
        }

        Int3 ut = Tris[u];
        int j = FindOppositeCorner(ut, b, c);
        if (j < 0)
        {
            flippedU = None;
            return false;
        }

        int d = ut[j];
        int x1 = Neighbors[t][(k + 1) % 3];
        bool fx1 = Fixed[t][(k + 1) % 3];
        int x2 = Neighbors[t][(k + 2) % 3];
        bool fx2 = Fixed[t][(k + 2) % 3];
        int y1 = Neighbors[u][(j + 1) % 3];
        bool fy1 = Fixed[u][(j + 1) % 3];
        int y2 = Neighbors[u][(j + 2) % 3];
        bool fy2 = Fixed[u][(j + 2) % 3];

        Tris[t] = new Int3(w, b, d);
        Neighbors[t] = new Int3(y1, u, x2);
        Fixed[t] = new Bool3(fy1, false, fx2);

        Tris[u] = new Int3(w, d, c);
        Neighbors[u] = new Int3(y2, x1, t);
        Fixed[u] = new Bool3(fy2, fx1, false);

        ReplaceNeighbor(x1, t, u);
        ReplaceNeighbor(y1, u, t);
        _vTri[w] = t;
        _vTri[b] = t;
        _vTri[d] = t;
        _vTri[c] = u;
        flippedU = u;
        return true;
    }

    private void Legalize()
    {
        int guard = 0;
        while (_legalizeStack.Count > 0)
        {
            (int t, int k) = _legalizeStack.Pop();
            guard++;
            if (guard > (64 * Tris.Count) + 64)
            {
                _legalizeStack.Clear();
                return;
            }

            if (Fixed[t][k])
            {
                continue;
            }

            int u = Neighbors[t][k];
            if (u == None)
            {
                continue;
            }

            Int3 tri = Tris[t];
            int b = tri[(k + 1) % 3];
            int c = tri[(k + 2) % 3];
            Int3 ut = Tris[u];
            int j = FindOppositeCorner(ut, b, c);
            if (j < 0)
            {
                continue;
            }

            Vec2 pw = Points[tri[k]];
            Vec2 pb = Points[b];
            Vec2 pc = Points[c];
            Vec2 pd = Points[ut[j]];
            if (InCircle(pw, pb, pc, pd) > 0.0 &&
                Orient(pw, pb, pd) > 0.0 &&
                Orient(pw, pd, pc) > 0.0)
            {
                if (Flip(t, k, out int ui))
                {
                    _legalizeStack.Push((t, 0));
                    _legalizeStack.Push((ui, 0));
                }
            }
        }
    }

    private static int CornerOf(in Int3 tri, int v)
    {
        if (tri.V0 == v)
        {
            return 0;
        }

        if (tri.V1 == v)
        {
            return 1;
        }

        if (tri.V2 == v)
        {
            return 2;
        }

        return -1;
    }

    private static int FindOppositeCorner(in Int3 tri, int b, int c)
    {
        if (tri.V0 != b && tri.V0 != c)
        {
            return 0;
        }

        if (tri.V1 != b && tri.V1 != c)
        {
            return 1;
        }

        if (tri.V2 != b && tri.V2 != c)
        {
            return 2;
        }

        return -1;
    }

    private bool FindEdge(int a, int b, out int foundT, out int foundK)
    {
        if ((uint)a < (uint)_vTri.Count)
        {
            int t0 = _vTri[a];
            if ((uint)t0 < (uint)Tris.Count)
            {
                int pos0 = CornerOf(Tris[t0], a);
                if (pos0 >= 0)
                {
                    int cap = Tris.Count;
                    int cur = t0;
                    int pos = pos0;
                    bool hitBoundary = false;
                    bool cleanWalk = true;
                    for (int step = 0; step <= cap; step++)
                    {
                        if (step > 0 && cur == t0)
                        {
                            foundT = None;
                            foundK = None;
                            return false;
                        }

                        if (step == cap)
                        {
                            cleanWalk = false;
                            break;
                        }

                        Int3 tri = Tris[cur];
                        int n1 = (pos + 1) % 3;
                        int n2 = (pos + 2) % 3;
                        if (tri[n1] == b)
                        {
                            foundT = cur;
                            foundK = n2;
                            return true;
                        }

                        if (tri[n2] == b)
                        {
                            foundT = cur;
                            foundK = n1;
                            return true;
                        }

                        int nextT = Neighbors[cur][n2];
                        if (nextT == None)
                        {
                            hitBoundary = true;
                            break;
                        }

                        cur = nextT;
                        int np = CornerOf(Tris[cur], a);
                        if (np < 0)
                        {
                            cleanWalk = false;
                            break;
                        }

                        pos = np;
                    }

                    if (cleanWalk && hitBoundary)
                    {
                        int c = Neighbors[t0][(pos0 + 1) % 3];
                        int steps = 0;
                        while (c != None)
                        {
                            if (c == t0 || steps >= cap)
                            {
                                cleanWalk = false;
                                break;
                            }

                            steps++;
                            int cpos = CornerOf(Tris[c], a);
                            if (cpos < 0)
                            {
                                cleanWalk = false;
                                break;
                            }

                            Int3 tri = Tris[c];
                            int n1 = (cpos + 1) % 3;
                            int n2 = (cpos + 2) % 3;
                            if (tri[n1] == b)
                            {
                                foundT = c;
                                foundK = n2;
                                return true;
                            }

                            if (tri[n2] == b)
                            {
                                foundT = c;
                                foundK = n1;
                                return true;
                            }

                            c = Neighbors[c][n1];
                        }

                        if (cleanWalk)
                        {
                            foundT = None;
                            foundK = None;
                            return false;
                        }
                    }
                }
            }
        }

        return FindEdgeScan(a, b, out foundT, out foundK);
    }

    private bool FindEdgeScan(int a, int b, out int foundT, out int foundK)
    {
        for (int ti = 0; ti < Tris.Count; ti++)
        {
            Int3 tri = Tris[ti];
            for (int k = 0; k < 3; k++)
            {
                int u = tri[(k + 1) % 3];
                int v = tri[(k + 2) % 3];
                if ((u == a && v == b) || (u == b && v == a))
                {
                    foundT = ti;
                    foundK = k;
                    return true;
                }
            }
        }

        foundT = None;
        foundK = None;
        return false;
    }

    private void MarkFixed(int t, int k)
    {
        Bool3 fx = Fixed[t];
        fx.Set(k, true);
        Fixed[t] = fx;

        int u = Neighbors[t][k];
        if (u == None)
        {
            return;
        }

        Int3 tri = Tris[t];
        int b = tri[(k + 1) % 3];
        int c = tri[(k + 2) % 3];
        int j = FindOppositeCorner(Tris[u], b, c);
        if (j >= 0)
        {
            Bool3 ufx = Fixed[u];
            ufx.Set(j, true);
            Fixed[u] = ufx;
        }
    }

    private bool Crosses(int a, int b, int u, int v)
    {
        if (u == a || u == b || v == a || v == b)
        {
            return false;
        }

        Vec2 pa = Points[a];
        Vec2 pb = Points[b];
        Vec2 pu = Points[u];
        Vec2 pv = Points[v];
        double o1 = Orient(pa, pb, pu);
        double o2 = Orient(pa, pb, pv);
        double o3 = Orient(pu, pv, pa);
        double o4 = Orient(pu, pv, pb);
        return ((o1 > 0.0 && o2 < 0.0) || (o1 < 0.0 && o2 > 0.0)) &&
            ((o3 > 0.0 && o4 < 0.0) || (o3 < 0.0 && o4 > 0.0));
    }

    /// <summary>
    /// Returns 1 if crossings were collected cleanly, 0 if a fixed edge blocks
    /// constraint recovery, or <c>null</c> to fall back to a full scan.
    /// </summary>
    private int? CollectCrossingsWalk(int a, int b, Queue<(int A, int B)> queue)
    {
        if ((uint)a >= (uint)_vTri.Count)
        {
            return null;
        }

        int t0 = _vTri[a];
        if ((uint)t0 >= (uint)Tris.Count)
        {
            return null;
        }

        int pos0 = CornerOf(Tris[t0], a);
        if (pos0 < 0)
        {
            return null;
        }

        int cap = Tris.Count;
        int startTri = None;
        int startK = None;
        int cur = t0;
        int pos = pos0;
        bool hitBoundary = false;

        for (int step = 0; step <= cap; step++)
        {
            if (step > 0 && cur == t0)
            {
                break;
            }

            if (step == cap)
            {
                return null;
            }

            Int3 tri = Tris[cur];
            int u = tri[(pos + 1) % 3];
            int v = tri[(pos + 2) % 3];
            if (Crosses(a, b, u, v))
            {
                startTri = cur;
                startK = pos;
                break;
            }

            int nextT = Neighbors[cur][(pos + 2) % 3];
            if (nextT == None)
            {
                hitBoundary = true;
                break;
            }

            cur = nextT;
            pos = CornerOf(Tris[cur], a);
            if (pos < 0)
            {
                return null;
            }
        }

        if (startTri == None && hitBoundary)
        {
            int c = Neighbors[t0][(pos0 + 1) % 3];
            int steps = 0;
            while (c != None)
            {
                if (c == t0 || steps >= cap)
                {
                    return null;
                }

                steps++;
                int cpos = CornerOf(Tris[c], a);
                if (cpos < 0)
                {
                    return null;
                }

                Int3 tri = Tris[c];
                int u = tri[(cpos + 1) % 3];
                int v = tri[(cpos + 2) % 3];
                if (Crosses(a, b, u, v))
                {
                    startTri = c;
                    startK = cpos;
                    break;
                }

                c = Neighbors[c][(cpos + 1) % 3];
            }
        }

        if (startTri == None)
        {
            return null;
        }

        int triIdx = startTri;
        int exitK = startK;
        queue.Clear();

        for (int step = 0; step <= cap; step++)
        {
            if (Fixed[triIdx][exitK])
            {
                return 0;
            }

            Int3 tri = Tris[triIdx];
            int u = tri[(exitK + 1) % 3];
            int v = tri[(exitK + 2) % 3];
            queue.Enqueue((u, v));

            int nextIdx = Neighbors[triIdx][exitK];
            if (nextIdx == None)
            {
                queue.Clear();
                return null;
            }

            Int3 ntri = Tris[nextIdx];
            int enterK = FindOppositeCorner(ntri, u, v);
            if (enterK < 0)
            {
                queue.Clear();
                return null;
            }

            if (ntri[enterK] == b)
            {
                return 1;
            }

            int k1 = (enterK + 1) % 3;
            int k2 = (enterK + 2) % 3;
            bool c1 = Crosses(a, b, ntri[(k1 + 1) % 3], ntri[(k1 + 2) % 3]);
            bool c2 = Crosses(a, b, ntri[(k2 + 1) % 3], ntri[(k2 + 2) % 3]);
            if (c1 && !c2)
            {
                triIdx = nextIdx;
                exitK = k1;
            }
            else if (!c1 && c2)
            {
                triIdx = nextIdx;
                exitK = k2;
            }
            else
            {
                queue.Clear();
                return null;
            }
        }

        queue.Clear();
        return null;
    }
}
