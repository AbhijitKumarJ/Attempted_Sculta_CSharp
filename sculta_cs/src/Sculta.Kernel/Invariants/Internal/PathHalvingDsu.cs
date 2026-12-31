namespace Sculta.Kernel.Invariants.Internal;

/// <summary>
/// Allocation-minimal disjoint-set union with path halving and union by rank
/// for O(alpha(V)) connected-component counting.
/// </summary>
internal struct PathHalvingDsu
{
    private readonly int[] _parent;
    private readonly byte[] _rank;

    public PathHalvingDsu(int count)
    {
        _parent = new int[count];
        _rank = new byte[count];
        for (int i = 0; i < count; i++)
        {
            _parent[i] = i;
        }
    }

    public int Find(int x)
    {
        while (_parent[x] != x)
        {
            _parent[x] = _parent[_parent[x]];
            x = _parent[x];
        }

        return x;
    }

    public void Union(int a, int b)
    {
        int rootA = Find(a);
        int rootB = Find(b);
        if (rootA == rootB)
        {
            return;
        }

        if (_rank[rootA] < _rank[rootB])
        {
            _parent[rootA] = rootB;
        }
        else if (_rank[rootA] > _rank[rootB])
        {
            _parent[rootB] = rootA;
        }
        else
        {
            _parent[rootB] = rootA;
            _rank[rootA]++;
        }
    }
}
