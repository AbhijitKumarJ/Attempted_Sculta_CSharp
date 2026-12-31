using System;
using System.Collections.Generic;
using System.Globalization;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Language.Pipe;

internal enum PipeValueKind : byte
{
    None = 0,
    Number,
    String,
    Bool,
    Mesh,
    Tuple,
    List,
}

internal sealed class PipeValue
{
    public static PipeValue None { get; } = new(PipeValueKind.None);

    public PipeValueKind Kind { get; }
    public double NumberValue { get; }
    public string? StringValue { get; }
    public bool BoolValue { get; }
    public PolyMesh? MeshValue { get; }
    public IReadOnlyList<PipeValue>? Items { get; }

    private PipeValue(PipeValueKind kind) => Kind = kind;

    private PipeValue(double n)
    {
        Kind = PipeValueKind.Number;
        NumberValue = n;
    }

    private PipeValue(string s)
    {
        Kind = PipeValueKind.String;
        StringValue = s;
    }

    private PipeValue(bool b)
    {
        Kind = PipeValueKind.Bool;
        BoolValue = b;
    }

    private PipeValue(PolyMesh m)
    {
        Kind = PipeValueKind.Mesh;
        MeshValue = m;
    }

    private PipeValue(PipeValueKind kind, IReadOnlyList<PipeValue> items)
    {
        Kind = kind;
        Items = items;
    }

    public static PipeValue FromNumber(double n) => new(n);
    public static PipeValue FromString(string s) => new(s);
    public static PipeValue FromBool(bool b) => new(b);
    public static PipeValue FromMesh(PolyMesh m) => new(m);
    public static PipeValue FromTuple(IReadOnlyList<PipeValue> items) => new(PipeValueKind.Tuple, items);
    public static PipeValue FromList(IReadOnlyList<PipeValue> items) => new(PipeValueKind.List, items);

    public double ExpectNumber(string context)
    {
        if (Kind == PipeValueKind.Number && double.IsFinite(NumberValue))
        {
            return NumberValue;
        }

        throw new FormatException($"{context}: expected number, got {DescribeKind()}.");
    }

    public int ExpectInt(string context) => (int)Math.Round(ExpectNumber(context));

    public string ExpectString(string context)
    {
        if (Kind == PipeValueKind.String && StringValue is not null)
        {
            return StringValue;
        }

        throw new FormatException($"{context}: expected string/identifier, got {DescribeKind()}.");
    }

    public bool ExpectBool(string context) => Kind switch
    {
        PipeValueKind.Bool => BoolValue,
        PipeValueKind.Number => Math.Abs(NumberValue) > 1e-12,
        _ => throw new FormatException($"{context}: expected boolean, got {DescribeKind()}."),
    };

    public PolyMesh ExpectMesh(string context)
    {
        if (Kind == PipeValueKind.Mesh && MeshValue is not null)
        {
            return MeshValue;
        }

        throw new FormatException($"{context}: expected mesh, got {DescribeKind()}.");
    }

    public Vec3 ExpectVec3(string context)
    {
        if (Kind is PipeValueKind.Tuple or PipeValueKind.List && Items is not null && Items.Count == 3)
        {
            return new Vec3(
                Items[0].ExpectNumber(context),
                Items[1].ExpectNumber(context),
                Items[2].ExpectNumber(context));
        }

        throw new FormatException($"{context}: expected 3-tuple (x, y, z), got {DescribeKind()}.");
    }

    public (double X, double Y) ExpectVec2(string context)
    {
        if (Kind is PipeValueKind.Tuple or PipeValueKind.List && Items is not null && Items.Count == 2)
        {
            return (Items[0].ExpectNumber(context), Items[1].ExpectNumber(context));
        }

        throw new FormatException($"{context}: expected 2-tuple (x, y), got {DescribeKind()}.");
    }

    public List<Vec3> ExpectVec3OrList(string context)
    {
        if (Kind == PipeValueKind.Tuple && Items is not null && Items.Count == 3 &&
            Items[0].Kind == PipeValueKind.Number)
        {
            return [ExpectVec3(context)];
        }

        if (Kind is PipeValueKind.List or PipeValueKind.Tuple && Items is not null)
        {
            if (Items.Count == 3 && Items[0].Kind == PipeValueKind.Number &&
                Items[1].Kind == PipeValueKind.Number && Items[2].Kind == PipeValueKind.Number)
            {
                return [ExpectVec3(context)];
            }

            var list = new List<Vec3>(Items.Count);
            for (int i = 0; i < Items.Count; i++)
            {
                list.Add(Items[i].ExpectVec3(context));
            }

            return list;
        }

        throw new FormatException($"{context}: expected (x,y,z) or [(x,y,z), ...], got {DescribeKind()}.");
    }

    public List<(double X, double Y)> ExpectVec2List(string context)
    {
        if (Kind is not (PipeValueKind.List or PipeValueKind.Tuple) || Items is null)
        {
            throw new FormatException($"{context}: expected list of (x, y) pairs, got {DescribeKind()}.");
        }

        var pts = new List<(double X, double Y)>(Items.Count);
        for (int i = 0; i < Items.Count; i++)
        {
            pts.Add(Items[i].ExpectVec2(context));
        }

        return pts;
    }

    public List<Vec3> ExpectVec3List(string context)
    {
        if (Kind is not (PipeValueKind.List or PipeValueKind.Tuple) || Items is null)
        {
            throw new FormatException($"{context}: expected list of (x, y, z) points, got {DescribeKind()}.");
        }

        var pts = new List<Vec3>(Items.Count);
        for (int i = 0; i < Items.Count; i++)
        {
            pts.Add(Items[i].ExpectVec3(context));
        }

        return pts;
    }

    public (float R, float G, float B, float A) ExpectColorRgba(string context, float defaultAlpha = 1.0f)
    {
        if (Kind is PipeValueKind.Tuple or PipeValueKind.List && Items is not null && Items.Count is 3 or 4)
        {
            float r = (float)Items[0].ExpectNumber(context);
            float g = (float)Items[1].ExpectNumber(context);
            float b = (float)Items[2].ExpectNumber(context);
            float a = Items.Count == 4 ? (float)Items[3].ExpectNumber(context) : defaultAlpha;
            return (r, g, b, a);
        }

        throw new FormatException($"{context}: expected color (r, g, b) or (r, g, b, a), got {DescribeKind()}.");
    }

    private string DescribeKind() => Kind switch
    {
        PipeValueKind.Number => string.Create(CultureInfo.InvariantCulture, $"number({NumberValue:G6})"),
        PipeValueKind.String => $"string(\"{StringValue}\")",
        PipeValueKind.Bool => BoolValue ? "bool(true)" : "bool(false)",
        PipeValueKind.Mesh => "mesh",
        PipeValueKind.Tuple => $"tuple(len={Items?.Count ?? 0})",
        PipeValueKind.List => $"list(len={Items?.Count ?? 0})",
        _ => "none",
    };
}

