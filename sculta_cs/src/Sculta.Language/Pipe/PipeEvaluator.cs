using System;
using System.Collections.Generic;
using System.Globalization;
using Sculta.Application.Observations;
using Sculta.Application.Sessions;
using Sculta.Application.State;
using Sculta.IO.Exporters;
using Sculta.IO.Importers;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Deform;
using Sculta.Kernel.Operations;
using Sculta.Kernel.Repair;
using Sculta.Kernel.Sketch;
using Sculta.Kernel.Spatial;
using Sculta.Language.Compact;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Rendering;
using Sculta.Primitives.Selectors;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.Language.Pipe;

internal sealed class PipeEvaluator
{
    private const int MaxExprDepth = 64;
    private const int MaxMacroDepth = 16;
    private const int MaxMacroCalls = 512;
    private const int MaxCompSteps = 4_096;

    // 1:1 mirror of `pipe-op` in grammar/sculta_pipe.gbnf
    internal static readonly string[] PipeOpNames =
    [
        "add", "union", "cut", "sub", "diff", "intersect",
        "bevel", "shell", "extrude", "inset", "subsurf", "subdiv",
        "move", "translate", "rot", "rotate", "scale",
        "align_z0", "align", "on", "place_on", "mirror",
        "pattern_linear", "pattern_radial", "array", "radial",
        "mat", "material", "color", "decimate", "lod",
        "smooth", "flat", "solidify", "deform", "unwrap", "uv",
        "remesh", "bisect", "imprint", "pivot", "group",
        "tangents", "decal_anchor", "anchor", "vcolor", "bake_color",
        "smooth_add", "sadd", "smooth_cut", "scut", "smooth_intersect", "sintersect",
        "repair",
    ];

    internal static readonly string[] BuiltinFunctionNames =
    [
        // Primitives & curves
        "box", "cyl", "cylinder", "cone", "sphere", "icosphere", "torus", "pipe",
        "revolve", "extrude2d", "loft", "sheet", "gear", "arc_tube",
        "tube", "thread", "sweep", "text3d", "bezier", "nurbs", "load", "load_scene",
        // 2D sketch primitives & ops
        "rect2d", "circle2d", "ellipse2d", "slot2d", "regpoly2d",
        "fillet2d", "chamfer2d", "offset2d", "union2d", "cut2d", "intersect2d",
        // Scene, queries, contracts, tx & units
        "inst", "group", "del", "units", "clearance", "section", "section_loops", "section_area",
        "grounded", "connected", "swing_clear", "slide_clear",
        "volume", "size_x", "size_y", "size_z",
        "features", "facts", "between",
        "checkpoint", "rollback", "undo",
        // Math
        "sqrt", "sin", "cos", "tan", "asin", "acos", "atan", "atan2",
        "abs", "min", "max", "deg", "rad", "floor", "ceil", "round",
        "clamp", "pow", "rand", "len", "sum",
        // Functional fallbacks for pipe ops
        "add", "union", "cut", "sub", "diff", "intersect",
        "bevel", "shell", "extrude", "inset", "subsurf", "subdiv",
        "move", "translate", "rot", "rotate", "scale",
        "align_z0", "align", "on", "place_on", "mirror",
        "pattern_linear", "pattern_radial", "array", "radial",
        "mat", "material", "color", "decimate", "lod",
        "smooth", "flat", "solidify", "deform", "unwrap", "uv",
        "remesh", "bisect",
    ];

    private static readonly HashSet<string> BareSelectorKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "x", "y", "z",
        "min", "center", "max",
        "all", "top", "bottom", "front", "back", "left", "right", "sides",
        "vertical", "top_rim", "bottom_rim", "outer_rim", "sharp",
        "seam", "cut_rim", "boolean_seam", "last_op",
        "hole", "bevel", "side", "cap",
        "mikk", "radial", "spun", "aniso_radial", "auto", "uv",
        "origin", "world", "centre", "base",
        "bend", "twist", "taper", "curve", "lattice",
    };

    private readonly ModelingScene _scene;
    private readonly Dictionary<string, PipeValue> _vars = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DefMacroStmt> _macros = new(StringComparer.Ordinal);
    private int _stmtCount;
    private int _exprDepth;
    private int _macroDepth;
    private int _macroCalls;
    private int _compSteps;
    private string? _pendingGroupPath;

    private PipeEvaluator(ModelingScene scene)
    {
        _scene = scene;
        foreach (KeyValuePair<string, double> kv in scene.Scalars)
        {
            _vars[kv.Key] = PipeValue.FromNumber(kv.Value);
        }
    }

    public static void Evaluate(ModelingScene scene, string source)
    {
        List<PipeToken> tokens = PipeLexer.Tokenize(source);
        var parser = new PipeParser(tokens);
        List<PipeStmt> stmts = parser.ParseProgram();

        var evaluator = new PipeEvaluator(scene);
        evaluator.ExecuteStatements(stmts);
    }

    private void ExecuteStatements(List<PipeStmt> stmts)
    {
        for (int i = 0; i < stmts.Count; i++)
        {
            _stmtCount++;
            if (_stmtCount > _scene.Policy.MaxStatements)
            {
                throw SceneException.PolicyViolation(
                    $"Statement count exceeded MaxStatements ({_scene.Policy.MaxStatements}).");
            }

            _pendingGroupPath = null;
            PipeStmt stmt = stmts[i];

            switch (stmt)
            {
                case DefMacroStmt defStmt:
                    _macros[defStmt.Name] = defStmt;
                    break;

                case AssignStmt assign:
                {
                    PipeValue val = EvalExpr(assign.Value);
                    _vars[assign.Target] = val;

                    bool isLocal = assign.Target.StartsWith('_');
                    if (val.Kind == PipeValueKind.Mesh && val.MeshValue is PolyMesh mesh)
                    {
                        if (!isLocal)
                        {
                            _scene.PutPart(assign.Target, mesh, _pendingGroupPath);
                        }
                    }
                    else if (val.Kind == PipeValueKind.Number && !isLocal)
                    {
                        _scene.SetScalar(assign.Target, val.NumberValue);
                    }

                    break;
                }

                case AssertStmt assertStmt:
                {
                    PipeValue condVal = EvalExpr(assertStmt.Condition);
                    if (!IsTruthy(condVal))
                    {
                        string msg = "spatial contract failed";
                        if (assertStmt.Message is not null)
                        {
                            PipeValue msgVal = EvalExpr(assertStmt.Message);
                            msg = msgVal.Kind == PipeValueKind.String && msgVal.StringValue is not null
                                ? msgVal.StringValue
                                : msgVal.Kind.ToString();
                        }

                        throw SceneException.InvariantViolation($"Line {assertStmt.Line}: assert failed — {msg}");
                    }

                    break;
                }

                case ExprStmt exprStmt:
                    _ = EvalExpr(exprStmt.Expression);
                    break;
            }
        }
    }

    private PipeValue EvalExpr(PipeExpr expr)
    {
        _exprDepth++;
        if (_exprDepth > MaxExprDepth)
        {
            throw new FormatException($"Line {expr.Line}: expression nesting exceeded limit ({MaxExprDepth}).");
        }

        try
        {
            return expr switch
            {
                NumberExpr num => PipeValue.FromNumber(num.Value),
                StringExpr str => PipeValue.FromString(str.Value),
                BoolExpr b => PipeValue.FromBool(b.Value),
                IdentExpr id => ResolveIdentifier(id),
                UnaryExpr u => EvalUnary(u),
                NotExpr n => PipeValue.FromBool(!IsTruthy(EvalExpr(n.Operand))),
                BinaryExpr bin => EvalBinary(bin),
                LogicExpr logic => EvalLogic(logic),
                TernaryExpr tern => IsTruthy(EvalExpr(tern.Condition))
                    ? EvalExpr(tern.ThenExpr)
                    : EvalExpr(tern.ElseExpr),
                IndexExpr idx => EvalIndex(idx),
                TupleExpr tup => EvalTuple(tup),
                ListExpr list => EvalList(list),
                ListCompExpr comp => EvalListComp(comp),
                CallExpr call => EvalStandaloneCall(call),
                PipeChainExpr chain => EvalPipeChain(chain),
                _ => throw new FormatException($"Line {expr.Line}: unsupported AST node."),
            };
        }
        finally
        {
            _exprDepth--;
        }
    }

    private PipeValue ResolveIdentifier(IdentExpr id)
    {
        if (string.Equals(id.Name, "pi", StringComparison.OrdinalIgnoreCase))
        {
            return PipeValue.FromNumber(Math.PI);
        }

        if (_vars.TryGetValue(id.Name, out PipeValue? localVal))
        {
            return localVal;
        }

        if (_scene.TryGetPart(id.Name, out PolyMesh? partMesh) && partMesh is not null)
        {
            return PipeValue.FromMesh(partMesh);
        }

        if (BareSelectorKeywords.Contains(id.Name))
        {
            return PipeValue.FromString(id.Name.ToLowerInvariant());
        }

        var candidates = new List<string>(_vars.Keys.Count + _scene.PartNames.Count + 1);
        candidates.AddRange(_vars.Keys);
        candidates.AddRange(_scene.PartNames);
        candidates.Add("pi");
        string? hint = ObservationFormatter.SuggestClosest(id.Name, candidates);
        string suggest = hint is not null ? $" — did you mean '{hint}'?" : string.Empty;
        throw new FormatException($"Line {id.Line}: undefined identifier '{id.Name}'{suggest}.");
    }

    private PipeValue EvalUnary(UnaryExpr u)
    {
        double v = EvalExpr(u.Operand).ExpectNumber($"Line {u.Line}: unary operator");
        return PipeValue.FromNumber(u.Op == PipeTokenKind.Minus ? -v : v);
    }

    private static bool IsTruthy(PipeValue v) => v.Kind switch
    {
        PipeValueKind.Bool => v.BoolValue,
        PipeValueKind.Number => v.NumberValue != 0.0 && !double.IsNaN(v.NumberValue),
        PipeValueKind.String => !string.IsNullOrEmpty(v.StringValue),
        PipeValueKind.List or PipeValueKind.Tuple => v.Items is not null && v.Items.Count > 0,
        PipeValueKind.Mesh => v.MeshValue is not null && !v.MeshValue.IsEmpty,
        _ => false,
    };

    private PipeValue EvalLogic(LogicExpr logic)
    {
        PipeValue left = EvalExpr(logic.Left);
        if (logic.Op == "or")
        {
            return IsTruthy(left) ? PipeValue.FromBool(true) : PipeValue.FromBool(IsTruthy(EvalExpr(logic.Right)));
        }

        return !IsTruthy(left) ? PipeValue.FromBool(false) : PipeValue.FromBool(IsTruthy(EvalExpr(logic.Right)));
    }

    private PipeValue EvalIndex(IndexExpr idx)
    {
        PipeValue target = EvalExpr(idx.Target);
        if (target.Items is null)
        {
            throw new FormatException($"Line {idx.Line}: indexing requires a list or tuple.");
        }

        int index = EvalExpr(idx.Index).ExpectInt($"Line {idx.Line}: index");
        if (index < 0)
        {
            index += target.Items.Count;
        }

        if ((uint)index >= (uint)target.Items.Count)
        {
            throw new FormatException($"Line {idx.Line}: index {index} out of range (len={target.Items.Count}).");
        }

        return target.Items[index];
    }

    private PipeValue EvalBinary(BinaryExpr bin)
    {
        PipeValue left = EvalExpr(bin.Left);
        PipeValue right = EvalExpr(bin.Right);

        if (bin.Op is PipeTokenKind.EqEq or PipeTokenKind.BangEq)
        {
            bool eq;
            if (left.Kind == PipeValueKind.Number && right.Kind == PipeValueKind.Number)
            {
                eq = Math.Abs(left.NumberValue - right.NumberValue) <= 1e-12;
            }
            else if (left.Kind == PipeValueKind.Bool && right.Kind == PipeValueKind.Bool)
            {
                eq = left.BoolValue == right.BoolValue;
            }
            else if (left.Kind == PipeValueKind.String && right.Kind == PipeValueKind.String)
            {
                eq = string.Equals(left.StringValue, right.StringValue, StringComparison.Ordinal);
            }
            else
            {
                eq = false;
            }

            return PipeValue.FromBool(bin.Op == PipeTokenKind.EqEq ? eq : !eq);
        }

        if (bin.Op == PipeTokenKind.Plus &&
            (left.Kind is PipeValueKind.String or PipeValueKind.List ||
             right.Kind is PipeValueKind.String or PipeValueKind.List))
        {
            return ConcatValues(left, right, bin.Line);
        }

        double l = left.ExpectNumber($"Line {bin.Line}: arithmetic");
        double r = right.ExpectNumber($"Line {bin.Line}: arithmetic");
        if (bin.Op is PipeTokenKind.Less or PipeTokenKind.LessEq or PipeTokenKind.Greater or PipeTokenKind.GreaterEq)
        {
            bool cmp = bin.Op switch
            {
                PipeTokenKind.Less => l < r,
                PipeTokenKind.LessEq => l <= r,
                PipeTokenKind.Greater => l > r,
                _ => l >= r,
            };
            return PipeValue.FromBool(cmp);
        }

        double res = bin.Op switch
        {
            PipeTokenKind.Plus => l + r,
            PipeTokenKind.Minus => l - r,
            PipeTokenKind.Star => l * r,
            PipeTokenKind.Slash => Math.Abs(r) > 1e-15
                ? l / r
                : throw new FormatException($"Line {bin.Line}: division by zero."),
            PipeTokenKind.SlashSlash => FlooredDiv(l, r, bin.Line),
            PipeTokenKind.Percent => FlooredRem(l, r, bin.Line),
            _ => throw new FormatException($"Line {bin.Line}: unsupported binary operator."),
        };

        return PipeValue.FromNumber(NoNegativeZero(res));
    }

    private static double NoNegativeZero(double value) => value == 0.0 ? 0.0 : value;

    private static double FlooredDiv(double a, double b, int line)
    {
        if (b == 0.0)
        {
            throw new FormatException($"Line {line}: arithmetic: '//' by zero.");
        }
        double rem = a % b;
        double div = (a - rem) / b;
        if (rem != 0.0 && (b < 0.0) != (rem < 0.0))
        {
            div -= 1.0;
        }
        return NoNegativeZero(Math.Round(div));
    }

    private static double FlooredRem(double a, double b, int line)
    {
        if (b == 0.0)
        {
            throw new FormatException($"Line {line}: arithmetic: '%' by zero.");
        }
        double rem = a % b;
        if (rem != 0.0 && (rem < 0.0) != (b < 0.0))
        {
            rem += b;
        }
        return NoNegativeZero(rem);
    }

    private static PipeValue ConcatValues(PipeValue left, PipeValue right, int line)
    {
        string Text(PipeValue v) => v.Kind switch
        {
            PipeValueKind.String => v.StringValue ?? string.Empty,
            PipeValueKind.Number => NoNegativeZero(v.NumberValue).ToString("R", CultureInfo.InvariantCulture),
            _ => throw new FormatException($"Line {line}: '+' joins only strings, numbers and lists."),
        };

        if (left.Kind == PipeValueKind.List || right.Kind == PipeValueKind.List)
        {
            if (left.Kind != PipeValueKind.List || right.Kind != PipeValueKind.List)
            {
                throw new FormatException($"Line {line}: '+' cannot join a list with a scalar.");
            }
            var items = new List<PipeValue>((left.Items?.Count ?? 0) + (right.Items?.Count ?? 0));
            if (left.Items is not null) items.AddRange(left.Items);
            if (right.Items is not null) items.AddRange(right.Items);
            return PipeValue.FromList(items);
        }

        string joined = Text(left) + Text(right);
        if (joined.Length > 16 * 1024 * 1024)
        {
            throw new FormatException($"Line {line}: joined string exceeds 16 MiB.");
        }
        return PipeValue.FromString(joined);
    }

    private PipeValue EvalTuple(TupleExpr tup)
    {
        var items = new PipeValue[tup.Items.Count];
        for (int i = 0; i < tup.Items.Count; i++)
        {
            items[i] = EvalExpr(tup.Items[i]);
        }

        return PipeValue.FromTuple(items);
    }

    private PipeValue EvalList(ListExpr list)
    {
        var items = new PipeValue[list.Items.Count];
        for (int i = 0; i < list.Items.Count; i++)
        {
            items[i] = EvalExpr(list.Items[i]);
        }

        return PipeValue.FromList(items);
    }

    private PipeValue EvalListComp(ListCompExpr comp)
    {
        var results = new List<PipeValue>();
        EvalCompClause(comp, 0, results);
        return PipeValue.FromList(results);
    }

    private void EvalCompClause(ListCompExpr comp, int clauseIdx, List<PipeValue> results)
    {
        if (clauseIdx >= comp.Clauses.Count)
        {
            results.Add(EvalExpr(comp.ElementExpr));
            return;
        }

        CompClause clause = comp.Clauses[clauseIdx];
        var items = new List<PipeValue>();
        if (clause.IsRange)
        {
            int start = 0;
            int stop;
            int step = 1;
            if (clause.RangeArgs.Count == 1)
            {
                stop = EvalExpr(clause.RangeArgs[0]).ExpectInt($"Line {comp.Line}: range()");
            }
            else if (clause.RangeArgs.Count == 2)
            {
                start = EvalExpr(clause.RangeArgs[0]).ExpectInt($"Line {comp.Line}: range()");
                stop = EvalExpr(clause.RangeArgs[1]).ExpectInt($"Line {comp.Line}: range()");
            }
            else if (clause.RangeArgs.Count == 3)
            {
                start = EvalExpr(clause.RangeArgs[0]).ExpectInt($"Line {comp.Line}: range()");
                stop = EvalExpr(clause.RangeArgs[1]).ExpectInt($"Line {comp.Line}: range()");
                step = EvalExpr(clause.RangeArgs[2]).ExpectInt($"Line {comp.Line}: range()");
                if (step == 0)
                {
                    throw new FormatException($"Line {comp.Line}: range() step must not be 0.");
                }
            }
            else
            {
                throw new FormatException($"Line {comp.Line}: range() accepts 1 to 3 arguments.");
            }

            for (int cur = start; step > 0 ? cur < stop : cur > stop; cur += step)
            {
                items.Add(PipeValue.FromNumber(cur));
            }
        }
        else
        {
            PipeValue iterVal = EvalExpr(clause.Iterable!);
            if (iterVal.Items is null)
            {
                throw new FormatException($"Line {comp.Line}: list comprehension iterable must be a list or tuple.");
            }

            items.AddRange(iterVal.Items);
        }

        var saved = new (string Name, bool HadPrev, PipeValue? Prev)[clause.Targets.Count];
        for (int t = 0; t < clause.Targets.Count; t++)
        {
            string name = clause.Targets[t];
            bool had = _vars.TryGetValue(name, out PipeValue? prev);
            saved[t] = (name, had, prev);
        }

        try
        {
            foreach (PipeValue item in items)
            {
                _compSteps++;
                if (_compSteps > MaxCompSteps)
                {
                    throw SceneException.PolicyViolation(
                        $"Line {comp.Line}: list comprehension iterations exceeded limit ({MaxCompSteps}).");
                }

                if (clause.Targets.Count == 1)
                {
                    _vars[clause.Targets[0]] = item;
                }
                else
                {
                    if (item.Items is null || item.Items.Count != clause.Targets.Count)
                    {
                        throw new FormatException(
                            $"Line {comp.Line}: comprehension unpack expected {clause.Targets.Count} items.");
                    }

                    for (int t = 0; t < clause.Targets.Count; t++)
                    {
                        _vars[clause.Targets[t]] = item.Items[t];
                    }
                }

                bool pass = true;
                for (int f = 0; f < clause.Filters.Count; f++)
                {
                    if (!IsTruthy(EvalExpr(clause.Filters[f])))
                    {
                        pass = false;
                        break;
                    }
                }

                if (pass)
                {
                    EvalCompClause(comp, clauseIdx + 1, results);
                }
            }
        }
        finally
        {
            foreach (var (name, had, prev) in saved)
            {
                if (had && prev is not null) _vars[name] = prev;
                else _vars.Remove(name);
            }
        }
    }

    private PipeValue EvalPipeChain(PipeChainExpr chain)
    {
        PipeValue current = EvalExpr(chain.Seed);
        for (int i = 0; i < chain.Stages.Count; i++)
        {
            CallExpr stage = chain.Stages[i];
            string stageLow = stage.Callee.ToLowerInvariant();
            if (current.Kind != PipeValueKind.Mesh &&
                stageLow is "fillet2d" or "chamfer2d" or "offset2d" or "union2d" or "cut2d" or "intersect2d" or "extrude2d")
            {
                current = EvalSketchPipeStage(current, stageLow, stage.Args, stage.Line);
            }
            else
            {
                PolyMesh mesh = current.ExpectMesh($"Line {stage.Line}: left-hand side of '|'");
                current = PipeValue.FromMesh(EvalPipeOp(mesh, stage.Callee, stage.Args, stage.Line));
            }
        }

        return current;
    }

    private PipeValue EvalSketchPipeStage(PipeValue seed, string op, IReadOnlyList<CallArg> rawArgs, int line)
    {
        ArgBinder args = BindArgs(op, rawArgs, line);
        List<List<Pt2>> region = ToRegion2D(seed, args.Context);
        switch (op)
        {
            case "fillet2d":
            {
                double r = args.RequireNumber("r", "radius");
                int segs = args.OptionalInt("segs", 8);
                args.EnsureAllConsumed(["r", "radius", "segs"]);
                var outLoops = new List<List<Pt2>>(region.Count);
                foreach (List<Pt2> lp in region) outLoops.Add(Sketch2D.Fillet(lp, r, segs));
                return FromRegionOrLoop(outLoops);
            }

            case "chamfer2d":
            {
                double d = args.RequireNumber("d", "dist");
                args.EnsureAllConsumed(["d", "dist"]);
                var outLoops = new List<List<Pt2>>(region.Count);
                foreach (List<Pt2> lp in region) outLoops.Add(Sketch2D.Chamfer(lp, d));
                return FromRegionOrLoop(outLoops);
            }

            case "offset2d":
            {
                double d = args.RequireNumber("d", "delta");
                JoinStyle2d join = Sketch2D.ParseJoinStyle(args.OptionalString("join", "miter"));
                int segs = args.OptionalInt("segs", 8);
                args.EnsureAllConsumed(["d", "delta", "join", "segs"]);
                var outLoops = new List<List<Pt2>>();
                foreach (List<Pt2> lp in region) outLoops.AddRange(Sketch2D.Offset(lp, d, join, segs));
                return FromRegionOrLoop(outLoops);
            }

            case "union2d":
            case "cut2d":
            case "intersect2d":
            {
                List<List<Pt2>> other = ToRegion2D(args.Require("b", "other"), args.Context);
                args.EnsureAllConsumed(["b", "other"]);
                BoolOp2d bop = op switch
                {
                    "union2d" => BoolOp2d.Union,
                    "cut2d" => BoolOp2d.Difference,
                    _ => BoolOp2d.Intersection,
                };
                return FromRegionOrLoop(Sketch2D.Boolean(region, other, bop));
            }

            case "extrude2d":
            {
                double z0 = args.OptionalNumber("z0", 0.0);
                double z1 = args.OptionalNumber("z1", 1.0);
                string plane = args.OptionalString("plane", "xy").ToLowerInvariant();
                args.EnsureAllConsumed(["z0", "z1", "plane"]);
                PolyMesh solid = Sketch2D.ExtrudeRegion(region, z0, z1, _scene.NextOpId());
                if (plane == "xz") solid = CompactEvaluator.ApplyEulerDegrees(solid, -90.0, 0.0, 0.0);
                else if (plane == "yz") solid = CompactEvaluator.ApplyEulerDegrees(solid, 0.0, 90.0, 0.0);
                return PipeValue.FromMesh(solid);
            }

            default:
                throw new FormatException($"Line {line}: unsupported 2D sketch pipe op '{op}'.");
        }
    }

    private static Pt2 ParsePt2(PipeValue? val, string ctx)
    {
        if (val is null || val.Kind == PipeValueKind.None)
        {
            return Pt2.Zero;
        }

        if (val.Items is null || val.Items.Count < 2)
        {
            throw new FormatException($"{ctx}: expected (x, y) tuple for 'at'.");
        }

        return new Pt2(val.Items[0].ExpectNumber(ctx), val.Items[1].ExpectNumber(ctx));
    }

    private static List<List<Pt2>> ToRegion2D(PipeValue val, string ctx)
    {
        if (val.Items is null || val.Items.Count == 0)
        {
            throw new FormatException($"{ctx}: expected 2D loop or list of loops.");
        }

        // Distinguish single loop [(x,y), ...] from multi-loop region [[(x,y), ...], ...]
        PipeValue first = val.Items[0];
        if (first.Items is not null && first.Items.Count == 2 &&
            first.Items[0].Kind == PipeValueKind.Number &&
            first.Items[1].Kind == PipeValueKind.Number)
        {
            var single = new List<Pt2>(val.Items.Count);
            foreach (PipeValue pt in val.Items)
            {
                if (pt.Items is null || pt.Items.Count < 2)
                    throw new FormatException($"{ctx}: expected (x, y) point.");
                single.Add(new Pt2(pt.Items[0].ExpectNumber(ctx), pt.Items[1].ExpectNumber(ctx)));
            }

            return [single];
        }

        var region = new List<List<Pt2>>(val.Items.Count);
        foreach (PipeValue lpVal in val.Items)
        {
            if (lpVal.Items is null)
                throw new FormatException($"{ctx}: expected list of (x, y) points.");
            var lp = new List<Pt2>(lpVal.Items.Count);
            foreach (PipeValue pt in lpVal.Items)
            {
                if (pt.Items is null || pt.Items.Count < 2)
                    throw new FormatException($"{ctx}: expected (x, y) point.");
                lp.Add(new Pt2(pt.Items[0].ExpectNumber(ctx), pt.Items[1].ExpectNumber(ctx)));
            }

            region.Add(lp);
        }

        return region;
    }

    private static PipeValue FromLoop2D(List<Pt2> loop)
    {
        var list = new List<PipeValue>(loop.Count);
        for (int i = 0; i < loop.Count; i++)
        {
            list.Add(PipeValue.FromTuple([PipeValue.FromNumber(loop[i].X), PipeValue.FromNumber(loop[i].Y)]));
        }

        return PipeValue.FromList(list);
    }

    private static PipeValue FromRegionOrLoop(List<List<Pt2>> loops)
    {
        if (loops.Count == 1)
        {
            return FromLoop2D(loops[0]);
        }

        var list = new List<PipeValue>(loops.Count);
        for (int i = 0; i < loops.Count; i++)
        {
            list.Add(FromLoop2D(loops[i]));
        }

        return PipeValue.FromList(list);
    }

    private PipeValue EvalStandaloneCall(CallExpr call)
    {
        string name = call.Callee;

        // 1. User-defined def macro
        if (_macros.TryGetValue(name, out DefMacroStmt? macro))
        {
            return EvalMacroCall(macro, call);
        }

        string low = name.ToLowerInvariant();

        // 2. Math builtins
        if (TryEvalMath(low, call, out PipeValue? mathVal))
        {
            return mathVal!;
        }

        // 3. Evaluate arguments once for built-in functions
        ArgBinder args = BindArgs(name, call.Args, call.Line);

        // 4. Scene, query, transaction & curve helpers
        switch (low)
        {
            case "units":
            {
                string u = args.RequireString("unit");
                args.EnsureAllConsumed(["unit"]);
                _scene.Unit = LengthUnitExtensions.Parse(u);
                return PipeValue.None;
            }

            case "del":
            {
                string part = args.RequireString("name");
                args.EnsureAllConsumed(["name"]);
                _scene.DeletePart(part);
                _vars.Remove(part);
                return PipeValue.None;
            }

            case "checkpoint":
            {
                string tag = args.OptionalString("tag", "default");
                args.EnsureAllConsumed(["tag"]);
                _scene.Checkpoint(tag);
                return PipeValue.None;
            }

            case "rollback":
            {
                string tag = args.OptionalString("tag", "default");
                args.EnsureAllConsumed(["tag"]);
                _scene.Rollback(tag);
                RefreshScalarsFromScene();
                return PipeValue.None;
            }

            case "undo":
            {
                args.EnsureAllConsumed([]);
                _scene.Undo();
                RefreshScalarsFromScene();
                return PipeValue.None;
            }

            case "clearance":
            {
                string a = ResolvePartNameArg(call.Args, 0, args.Require("a"));
                string b = ResolvePartNameArg(call.Args, 1, args.Require("b"));
                args.EnsureAllConsumed(["a", "b"]);
                var rep = _scene.MeasureClearance(a, b, recordNote: true);
                return PipeValue.FromNumber(rep.MinDistance);
            }

            case "section":
            {
                string part = ResolvePartNameArg(call.Args, 0, args.Require("part"));
                double z = args.RequireNumber("z");
                args.EnsureAllConsumed(["part", "z"]);
                var rep = _scene.SliceSectionZ(part, z, recordNote: true);
                return PipeValue.FromNumber(rep.Area);
            }

            case "section_area":
            {
                string part = ResolvePartNameArg(call.Args, 0, args.Require("part"));
                double z = args.RequireNumber("z");
                args.EnsureAllConsumed(["part", "z"]);
                return PipeValue.FromNumber(_scene.SliceSectionZ(part, z, recordNote: false).Area);
            }

            case "section_loops":
            {
                string part = ResolvePartNameArg(call.Args, 0, args.Require("part"));
                double z = args.RequireNumber("z");
                args.EnsureAllConsumed(["part", "z"]);
                return PipeValue.FromNumber(_scene.SliceSectionZ(part, z, recordNote: false).Loops);
            }

            case "volume":
            {
                string part = ResolvePartNameArg(call.Args, 0, args.Require("part"));
                args.EnsureAllConsumed(["part"]);
                if (!_scene.TryGetPartInvariants(part, out MeshInvariants? inv) || inv is null)
                    throw new FormatException($"{args.Context}: part '{part}' not found.");
                return PipeValue.FromNumber(inv.Volume);
            }

            case "size_x":
            case "size_y":
            case "size_z":
            {
                string part = ResolvePartNameArg(call.Args, 0, args.Require("part"));
                args.EnsureAllConsumed(["part"]);
                if (!_scene.TryGetPart(part, out PolyMesh? pm) || pm is null)
                    throw new FormatException($"{args.Context}: part '{part}' not found.");
                Vec3 sz = pm.Bounds.Size;
                return PipeValue.FromNumber(low == "size_x" ? sz.X : low == "size_y" ? sz.Y : sz.Z);
            }

            case "grounded":
            {
                string part = ResolvePartNameArg(call.Args, 0, args.Require("part"));
                double z = args.OptionalNumber("z", 0.0);
                double tol = args.OptionalNumber("tol", 1e-4);
                args.EnsureAllConsumed(["part", "z", "tol"]);
                if (!_scene.TryGetPart(part, out PolyMesh? pm) || pm is null)
                    throw new FormatException($"{args.Context}: part '{part}' not found.");
                return PipeValue.FromBool(Math.Abs(pm.Bounds.Min.Z - z) <= tol);
            }

            case "connected":
            {
                double? tol = args.Optional("tol")?.ExpectNumber(args.Context);
                args.EnsureAllConsumed(["part", "tol"]);
                var partList = new List<(string Name, PolyMesh Mesh)>(_scene.PartNames.Count);
                foreach (string partName in _scene.PartNames)
                {
                    if (_scene.TryGetPart(partName, out PolyMesh? pm) && pm is not null)
                        partList.Add((partName, pm));
                }

                var (isConn, _) = new SpatialQueryService().IsAssemblyConnected(partList, tol);
                return PipeValue.FromBool(isConn);
            }

            case "swing_clear":
            {
                string movingName = ResolvePartNameArg(call.Args, 0, args.Require("moving"));
                string obsName = ResolvePartNameArg(call.Args, 1, args.Require("obstacle"));
                Vec3 origin = args.Require("origin").ExpectVec3(args.Context);
                Vec3 axis = args.Require("axis").ExpectVec3(args.Context);
                double deg = args.RequireNumber("deg");
                int steps = args.OptionalInt("steps", 24);
                double tol = args.OptionalNumber("tol", 0.0);
                args.EnsureAllConsumed(["moving", "obstacle", "origin", "axis", "deg", "steps", "tol"]);
                if (!_scene.TryGetPart(movingName, out PolyMesh? mv) || mv is null)
                    throw new FormatException($"{args.Context}: part '{movingName}' not found.");
                if (!_scene.TryGetPart(obsName, out PolyMesh? ob) || ob is null)
                    throw new FormatException($"{args.Context}: part '{obsName}' not found.");
                SweepClearanceReport rep = new SpatialQueryService().ComputeSwingClearance(mv, ob, origin, axis, deg, steps, tol);
                return PipeValue.FromBool(!rep.Colliding);
            }

            case "slide_clear":
            {
                string movingName = ResolvePartNameArg(call.Args, 0, args.Require("moving"));
                string obsName = ResolvePartNameArg(call.Args, 1, args.Require("obstacle"));
                Vec3 dir = args.Require("dir").ExpectVec3(args.Context);
                double dist = args.RequireNumber("dist");
                int steps = args.OptionalInt("steps", 24);
                double tol = args.OptionalNumber("tol", 0.0);
                args.EnsureAllConsumed(["moving", "obstacle", "dir", "dist", "steps", "tol"]);
                if (!_scene.TryGetPart(movingName, out PolyMesh? mv) || mv is null)
                    throw new FormatException($"{args.Context}: part '{movingName}' not found.");
                if (!_scene.TryGetPart(obsName, out PolyMesh? ob) || ob is null)
                    throw new FormatException($"{args.Context}: part '{obsName}' not found.");
                SweepClearanceReport rep = new SpatialQueryService().ComputeSlideClearance(mv, ob, dir, dist, steps, tol);
                return PipeValue.FromBool(!rep.Colliding);
            }

            case "rect2d":
            {
                double w = args.RequireNumber("w");
                double h = args.RequireNumber("h");
                Pt2 at = ParsePt2(args.Optional("at"), args.Context);
                double r = args.OptionalNumber("r", 0.0);
                int segs = args.OptionalInt("segs", 8);
                args.EnsureAllConsumed(["w", "h", "at", "r", "segs"]);
                return FromLoop2D(Sketch2D.Rect(w, h, at, r, segs));
            }

            case "circle2d":
            {
                double r = args.RequireNumber("r");
                Pt2 at = ParsePt2(args.Optional("at"), args.Context);
                int segs = args.OptionalInt("segs", 32);
                args.EnsureAllConsumed(["r", "at", "segs"]);
                return FromLoop2D(Sketch2D.Circle(r, at, segs));
            }

            case "ellipse2d":
            {
                double rx = args.RequireNumber("rx");
                double ry = args.RequireNumber("ry");
                Pt2 at = ParsePt2(args.Optional("at"), args.Context);
                int segs = args.OptionalInt("segs", 32);
                args.EnsureAllConsumed(["rx", "ry", "at", "segs"]);
                return FromLoop2D(Sketch2D.Ellipse(rx, ry, at, segs));
            }

            case "slot2d":
            {
                double len = args.RequireNumber("length", "l");
                double w = args.RequireNumber("width", "w");
                Pt2 at = ParsePt2(args.Optional("at"), args.Context);
                int segs = args.OptionalInt("segs", 12);
                args.EnsureAllConsumed(["length", "l", "width", "w", "at", "segs"]);
                return FromLoop2D(Sketch2D.Slot(len, w, at, segs));
            }

            case "regpoly2d":
            {
                int n = args.Require("n", "sides").ExpectInt(args.Context);
                double r = args.RequireNumber("r");
                Pt2 at = ParsePt2(args.Optional("at"), args.Context);
                double rot = args.OptionalNumber("rot", 0.0);
                args.EnsureAllConsumed(["n", "sides", "r", "at", "rot"]);
                return FromLoop2D(Sketch2D.RegPoly(n, r, at, rot));
            }

            case "fillet2d":
            {
                List<List<Pt2>> region = ToRegion2D(args.Require("pts"), args.Context);
                double r = args.OptionalNumber("r", 0.0);
                int segs = args.OptionalInt("segs", 8);
                args.EnsureAllConsumed(["pts", "r", "segs"]);
                var outLoops = new List<List<Pt2>>(region.Count);
                foreach (var lp in region) outLoops.Add(Sketch2D.Fillet(lp, r, segs));
                return FromRegionOrLoop(outLoops);
            }

            case "chamfer2d":
            {
                List<List<Pt2>> region = ToRegion2D(args.Require("pts"), args.Context);
                double d = args.RequireNumber("d", "dist");
                args.EnsureAllConsumed(["pts", "d", "dist"]);
                var outLoops = new List<List<Pt2>>(region.Count);
                foreach (var lp in region) outLoops.Add(Sketch2D.Chamfer(lp, d));
                return FromRegionOrLoop(outLoops);
            }

            case "offset2d":
            {
                List<List<Pt2>> region = ToRegion2D(args.Require("pts"), args.Context);
                double d = args.RequireNumber("d", "delta");
                JoinStyle2d join = Sketch2D.ParseJoinStyle(args.OptionalString("join", "miter"));
                int segs = args.OptionalInt("segs", 8);
                args.EnsureAllConsumed(["pts", "d", "delta", "join", "segs"]);
                var outLoops = new List<List<Pt2>>();
                foreach (var lp in region) outLoops.AddRange(Sketch2D.Offset(lp, d, join, segs));
                return FromRegionOrLoop(outLoops);
            }

            case "union2d":
            case "cut2d":
            case "intersect2d":
            {
                List<List<Pt2>> ra = ToRegion2D(args.Require("a"), args.Context);
                List<List<Pt2>> rb = ToRegion2D(args.Require("b"), args.Context);
                args.EnsureAllConsumed(["a", "b"]);
                BoolOp2d bop = low switch
                {
                    "union2d" => BoolOp2d.Union,
                    "cut2d" => BoolOp2d.Difference,
                    _ => BoolOp2d.Intersection,
                };
                return FromRegionOrLoop(Sketch2D.Boolean(ra, rb, bop));
            }

            case "features":
            case "facts":
            {
                string part = ResolvePartNameArg(call.Args, 0, args.Require("part"));
                args.EnsureAllConsumed(["part"]);
                if (!_scene.TryGetPartFeatures(part, out MeshFeatures? features) || features is null)
                {
                    throw new FormatException($"{args.Context}: part '{part}' not found.");
                }
                _scene.AddQueryNote(features.Summary(part, _scene.Unit));
                return PipeValue.FromNumber(features.Planes.Count + features.Cylinders.Count);
            }

            case "group":
            {
                string path = args.RequireString("path");
                PipeValue? partsVal = args.Optional("parts");
                args.EnsureAllConsumed(["path", "parts"]);
                if (partsVal is not null && partsVal.Items is not null)
                {
                    for (int i = 0; i < partsVal.Items.Count; i++)
                    {
                        string partName = partsVal.Items[i].ExpectString(args.Context);
                        _scene.SetPartGroup(partName, path);
                    }
                }

                return PipeValue.None;
            }

            case "inst":
                return EvalInstCall(args);

            case "bezier":
            {
                List<Vec3> pts = args.Require("points").ExpectVec3List(args.Context);
                int segs = args.OptionalInt("segs", 24);
                args.EnsureAllConsumed(["points", "segs"]);
                var curve = _scene.Kernel.Curves.EvaluateBezier3D(pts.ToArray(), segs);
                return Vec3ArrayToListValue(curve);
            }

            case "nurbs":
            {
                List<Vec3> pts = args.Require("points").ExpectVec3List(args.Context);
                int degree = args.OptionalInt("degree", 3);
                int segs = args.OptionalInt("segs", 32);
                PipeValue? wVal = args.OptionalNamedOnly("weights");
                args.EnsureAllConsumed(["points", "degree", "segs", "weights"]);
                double[] weights = [];
                if (wVal is not null && wVal.Items is not null)
                {
                    weights = new double[wVal.Items.Count];
                    for (int i = 0; i < wVal.Items.Count; i++)
                    {
                        weights[i] = wVal.Items[i].ExpectNumber(args.Context);
                    }
                }

                var curve = _scene.Kernel.Curves.EvaluateNurbs3D(pts.ToArray(), weights, degree, segs);
                return Vec3ArrayToListValue(curve);
            }

            case "load":
                return EvalLoadCall(args);

            case "load_scene":
                return EvalLoadSceneCall(args);

            case "between":
            {
                string first = args.RequireString("a", "first");
                string second = args.RequireString("b", "second");
                args.EnsureAllConsumed(["a", "first", "b", "second"]);
                _ = CompactEvaluator.ParseFaceSelector(first, call.Line);
                _ = CompactEvaluator.ParseFaceSelector(second, call.Line);
                return PipeValue.FromString($"between:{first},{second}");
            }
        }

        // 5. Primitives
        if (TryEvalPrimitive(low, args, out PolyMesh? primMesh))
        {
            return PipeValue.FromMesh(primMesh!);
        }

        // 6. Functional call fallback for pipe ops: e.g. cut(box(2,2,2), cyl(0.5,3))
        if (Array.IndexOf(PipeOpNames, low) >= 0)
        {
            if (call.Args.Count == 0)
            {
                throw new FormatException($"Line {call.Line}: {name}() requires a target mesh as its first argument.");
            }

            PolyMesh target = EvalExpr(call.Args[0].Value).ExpectMesh($"Line {call.Line}: {name}()");
            var restArgs = new List<CallArg>(call.Args.Count - 1);
            for (int i = 1; i < call.Args.Count; i++)
            {
                restArgs.Add(call.Args[i]);
            }

            return PipeValue.FromMesh(EvalPipeOp(target, name, restArgs, call.Line));
        }

        // 7. Unknown function error-scent suggestion
        string? suggestion = ObservationFormatter.SuggestClosest(low, BuiltinFunctionNames);
        string hint = suggestion is not null ? $" — did you mean '{suggestion}'?" : string.Empty;
        throw new FormatException(
            $"Line {call.Line}: unknown function '{name}'{hint} (accepted: {string.Join(", ", BuiltinFunctionNames)}).");
    }

    private PipeValue EvalMacroCall(DefMacroStmt macro, CallExpr call)
    {
        _macroDepth++;
        _macroCalls++;
        if (_macroDepth > MaxMacroDepth)
        {
            throw SceneException.PolicyViolation($"Line {call.Line}: macro recursion depth exceeded ({MaxMacroDepth}).");
        }

        if (_macroCalls > MaxMacroCalls)
        {
            throw SceneException.PolicyViolation($"Line {call.Line}: macro call limit exceeded ({MaxMacroCalls}).");
        }

        ArgBinder binder = BindArgs(macro.Name, call.Args, call.Line);
        var saved = new List<(string Name, bool HadPrev, PipeValue? Prev)>(macro.Parameters.Count);
        var paramNames = new string[macro.Parameters.Count];

        try
        {
            for (int i = 0; i < macro.Parameters.Count; i++)
            {
                MacroParam mp = macro.Parameters[i];
                paramNames[i] = mp.Name;
                PipeValue? bound = binder.Optional(mp.Name);
                PipeValue val = bound
                    ?? (mp.DefaultValue is not null
                        ? EvalExpr(mp.DefaultValue)
                        : throw new FormatException($"Line {call.Line}: {macro.Name}(): missing argument '{mp.Name}'."));

                bool hadPrev = _vars.TryGetValue(mp.Name, out PipeValue? prev);
                saved.Add((mp.Name, hadPrev, prev));
                _vars[mp.Name] = val;
            }

            binder.EnsureAllConsumed(paramNames);
            return EvalExpr(macro.Body);
        }
        finally
        {
            for (int i = saved.Count - 1; i >= 0; i--)
            {
                (string pName, bool hadPrev, PipeValue? prev) = saved[i];
                if (hadPrev && prev is not null) _vars[pName] = prev;
                else _vars.Remove(pName);
            }

            _macroDepth--;
        }
    }

    private bool TryEvalMath(string low, CallExpr call, out PipeValue? result)
    {
        result = null;
        string ctx = $"Line {call.Line}: {call.Callee}()";

        switch (low)
        {
            case "sqrt":
            case "sin":
            case "cos":
            case "tan":
            case "asin":
            case "acos":
            case "atan":
            case "abs":
            case "deg":
            case "rad":
            case "floor":
            case "ceil":
            case "round":
            {
                PipeValue arg = RequireMathArg(call, "x", ctx);
                double x = arg.ExpectNumber(ctx);
                double y = low switch
                {
                    "sqrt" => x >= 0.0 ? Math.Sqrt(x) : throw new FormatException($"{ctx}: sqrt of negative number."),
                    "sin" => Math.Sin(x),
                    "cos" => Math.Cos(x),
                    "tan" => Math.Tan(x),
                    "asin" => Math.Asin(Math.Clamp(x, -1.0, 1.0)),
                    "acos" => Math.Acos(Math.Clamp(x, -1.0, 1.0)),
                    "atan" => Math.Atan(x),
                    "abs" => Math.Abs(x),
                    "deg" => x * (180.0 / Math.PI),
                    "rad" => x * (Math.PI / 180.0),
                    "floor" => Math.Floor(x),
                    "ceil" => Math.Ceiling(x),
                    // 0.4.7 rounds halves away from zero, not banker's rounding.
                    "round" => Math.Sign(x) * Math.Floor(Math.Abs(x) + 0.5),
                    _ => x,
                };
                result = PipeValue.FromNumber(NoNegativeZero(y));
                return true;
            }

            case "min":
            case "max":
            {
                if (call.Args.Count < 2)
                {
                    throw new FormatException($"{ctx}: expects at least 2 arguments.");
                }
                double acc = EvalExpr(call.Args[0].Value).ExpectNumber(ctx);
                for (int i = 1; i < call.Args.Count; i++)
                {
                    double v = EvalExpr(call.Args[i].Value).ExpectNumber(ctx);
                    acc = low == "min" ? Math.Min(acc, v) : Math.Max(acc, v);
                }
                result = PipeValue.FromNumber(acc);
                return true;
            }

            case "atan2":
            {
                if (call.Args.Count != 2)
                {
                    throw new FormatException($"{ctx}: expects exactly 2 arguments.");
                }
                double y = EvalExpr(call.Args[0].Value).ExpectNumber(ctx);
                double x = EvalExpr(call.Args[1].Value).ExpectNumber(ctx);
                result = PipeValue.FromNumber(Math.Atan2(y, x));
                return true;
            }

            case "clamp":
            {
                double x = RequireMathArg(call, "x", ctx).ExpectNumber(ctx);
                double lo = RequireMathArg(call, "lo", ctx, 1).ExpectNumber(ctx);
                double hi = RequireMathArg(call, "hi", ctx, 2).ExpectNumber(ctx);
                if (lo > hi)
                {
                    throw new FormatException($"{ctx}: lo must not exceed hi.");
                }
                result = PipeValue.FromNumber(Math.Clamp(x, lo, hi));
                return true;
            }

            case "pow":
            {
                double b = RequireMathArg(call, "base", ctx).ExpectNumber(ctx);
                double e = RequireMathArg(call, "exp", ctx, 1).ExpectNumber(ctx);
                double p = Math.Pow(b, e);
                if (!double.IsFinite(p))
                {
                    throw new FormatException($"{ctx}: result is not finite.");
                }
                result = PipeValue.FromNumber(NoNegativeZero(p));
                return true;
            }

            case "rand":
            {
                double i = RequireMathArg(call, "i", ctx).ExpectNumber(ctx);
                PipeExpr? seedArg = FindNamedExpr(call, "seed") ?? FirstPositionalExpr(call, 1);
                double seed = seedArg is null ? 0.0 : EvalExpr(seedArg).ExpectNumber(ctx);
                if (!IsWholeIndex(i, ctx) || !IsWholeIndex(seed, ctx))
                {
                    throw new FormatException($"{ctx}: i and seed must be whole numbers in [-2^32, 2^32].");
                }
                ulong bitsI = BitConverter.DoubleToUInt64Bits(NoNegativeZero(i));
                ulong bitsSeed = BitConverter.DoubleToUInt64Bits(NoNegativeZero(seed));
                ulong value = Mix64(bitsI ^ Mix64(bitsSeed));
                result = PipeValue.FromNumber((value >> 11) / 9007199254740992.0);
                return true;
            }

            case "len":
            case "sum":
            {
                PipeExpr arg = FindNamedExpr(call, "xs", "list") ?? FirstPositionalExpr(call, 0)
                    ?? throw new FormatException($"{ctx}: missing argument 'xs'.");
                PipeValue value = EvalExpr(arg);
                if (low == "len")
                {
                    int length = value.Kind switch
                    {
                        PipeValueKind.List or PipeValueKind.Tuple => value.Items?.Count ?? 0,
                        PipeValueKind.String => (value.StringValue ?? string.Empty).Length,
                        _ => throw new FormatException($"{ctx}: len expects a list or string."),
                    };
                    result = PipeValue.FromNumber(length);
                    return true;
                }

                if (value.Kind is not (PipeValueKind.List or PipeValueKind.Tuple))
                {
                    throw new FormatException($"{ctx}: sum expects a numeric list.");
                }
                double total = 0.0;
                if (value.Items is not null)
                {
                    foreach (PipeValue item in value.Items)
                    {
                        total += item.ExpectNumber(ctx);
                    }
                }
                if (!double.IsFinite(total))
                {
                    throw new FormatException($"{ctx}: sum is not finite.");
                }
                result = PipeValue.FromNumber(total);
                return true;
            }

            default:
                return false;
        }
    }

    private PipeValue RequireMathArg(CallExpr call, string name, string ctx, int positionalIndex = 0)
    {
        PipeExpr expr = FindNamedExpr(call, name) ?? FirstPositionalExpr(call, positionalIndex)
            ?? throw new FormatException($"{ctx}: missing argument '{name}'.");
        return EvalExpr(expr);
    }

    private static PipeExpr? FindNamedExpr(CallExpr call, params string[] names)
    {
        foreach (CallArg arg in call.Args)
        {
            if (arg.Name is null) continue;
            foreach (string name in names)
            {
                if (string.Equals(arg.Name, name, StringComparison.Ordinal)) return arg.Value;
            }
        }
        return null;
    }

    private static PipeExpr? FirstPositionalExpr(CallExpr call, int index)
    {
        int seen = 0;
        foreach (CallArg arg in call.Args)
        {
            if (arg.Name is not null) continue;
            if (seen++ == index) return arg.Value;
        }
        return null;
    }

    private static bool IsWholeIndex(double v, string ctx) =>
        v == Math.Floor(v) && Math.Abs(v) <= 4_294_967_296.0;

    private static ulong Mix64(ulong value)
    {
        unchecked
        {
            value += 0x9E3779B97F4A7C15ul;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9ul;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBul;
            return value ^ (value >> 31);
        }
    }

    private static long IcosphereFaceCount(int subdiv) =>
        subdiv >= 31 ? long.MaxValue : 20L << (2 * subdiv);

    private static ColorRgba ToColorRgba((float R, float G, float B, float A)? rgba) =>
        rgba is { } v ? new ColorRgba(v.R, v.G, v.B, v.A) : new ColorRgba(1f, 1f, 1f, 1f);

    private static Vec3 AutoDecalOrigin(PolyMesh mesh, Vec3 normal)
    {
        if (!mesh.Bounds.IsValid)
        {
            return Vec3.Zero;
        }

        Vec3 n = normal.Normalized();
        Vec3 half = (mesh.Bounds.Max - mesh.Bounds.Min) * 0.5;
        double reach = (System.Math.Abs(n.X) * half.X) +
                       (System.Math.Abs(n.Y) * half.Y) +
                       (System.Math.Abs(n.Z) * half.Z);
        return mesh.Bounds.Center + (n * reach);
    }

    private bool TryEvalPrimitive(string low, ArgBinder args, out PolyMesh? mesh)
    {
        mesh = null;
        switch (low)
        {
            case "box":
            {
                double sx = args.RequireNumber("sx", "x", "w");
                double sy = args.OptionalNumber("sy", sx, "y", "d");
                double sz = args.OptionalNumber("sz", sy, "z", "h");
                PolyMesh raw = _scene.Kernel.Primitives.CreateBox(sx, sy, sz, _scene.NextOpId());
                mesh = ApplyPlacementKwargs(raw, args, ["sx", "sy", "sz", "x", "y", "z", "w", "d", "h"]);
                return true;
            }

            case "cyl" or "cylinder":
            {
                double r = args.RequireNumber("r", "radius");
                double h = args.RequireNumber("h", "height");
                int segs = args.OptionalInt("segs", 32, "segments");
                string axisStr = args.OptionalString("axis", "z");
                PolyMesh raw = _scene.Kernel.Primitives.CreateCylinder(r, h, segs, _scene.NextOpId());
                raw = CompactEvaluator.OrientZAxisTo(raw, CompactEvaluator.ParseAxis(axisStr, 0));
                mesh = ApplyPlacementKwargs(raw, args, ["r", "radius", "h", "height", "segs", "segments", "axis"]);
                return true;
            }

            case "cone":
            {
                double r0 = args.RequireNumber("r0", "bottom_r");
                double r1 = args.RequireNumber("r1", "top_r");
                double h = args.RequireNumber("h", "height");
                int segs = args.OptionalInt("segs", 32, "segments");
                string axisStr = args.OptionalString("axis", "z");
                PolyMesh raw = _scene.Kernel.Primitives.CreateCone(r0, r1, h, segs, _scene.NextOpId());
                raw = CompactEvaluator.OrientZAxisTo(raw, CompactEvaluator.ParseAxis(axisStr, 0));
                mesh = ApplyPlacementKwargs(raw, args, ["r0", "bottom_r", "r1", "top_r", "h", "height", "segs", "segments", "axis"]);
                return true;
            }

            case "sphere":
            {
                double r = args.RequireNumber("r", "radius");
                int segs = args.OptionalInt("segs", 24, "segments");
                int rings = args.OptionalInt("rings", Math.Max(8, segs / 2));
                PolyMesh raw = _scene.Kernel.Primitives.CreateSphere(r, segs, rings, _scene.NextOpId());
                mesh = ApplyPlacementKwargs(raw, args, ["r", "radius", "segs", "segments", "rings"]);
                return true;
            }

            case "icosphere":
            {
                const int maxSubdiv = 5; // keep in sync with IcosphereBuilder.MaxSubdivisions
                double r = args.RequireNumber("r", "radius");
                if (!double.IsFinite(r) || r <= 1e-9)
                {
                    throw new FormatException($"{args.Context}: icosphere requires positive radius (r={r:G}).");
                }

                PipeValue? levelValue = args.Optional("subdiv", "subdivisions", "level", "levels");
                double level = levelValue?.ExpectNumber(args.Context) ?? 1.0;
                if (!double.IsFinite(level) || level < 0.0 || System.Math.Round(level) != level)
                {
                    throw new FormatException(
                        $"{args.Context}: icosphere subdivision levels must be whole numbers >= 0.");
                }

                int subdiv = (int)level;
                if (subdiv > maxSubdiv)
                {
                    throw new FormatException(
                        $"{args.Context}: icosphere subdiv={subdiv} ({IcosphereFaceCount(subdiv)} faces) " +
                        $"exceeds max subdiv {maxSubdiv} ({IcosphereFaceCount(maxSubdiv)} faces).");
                }

                PolyMesh raw = _scene.Kernel.Primitives.CreateIcosphere(r, subdiv, _scene.NextOpId());
                mesh = ApplyPlacementKwargs(raw, args,
                    ["r", "radius", "subdiv", "subdivisions", "level", "levels"]);
                return true;
            }

            case "torus":
            {
                double major = args.RequireNumber("R", "major_r");
                double minor = args.RequireNumber("r", "minor_r");
                int segs = args.OptionalInt("segs", 32, "segments");
                PolyMesh raw = _scene.Kernel.Primitives.CreateTorus(major, minor, segs, Math.Max(12, segs / 2), _scene.NextOpId());
                mesh = ApplyPlacementKwargs(raw, args, ["R", "major_r", "r", "minor_r", "segs", "segments"]);
                return true;
            }

            case "pipe":
            {
                double ro = args.RequireNumber("ro", "r_out");
                double ri = args.RequireNumber("ri", "r_in");
                double h = args.RequireNumber("h", "height");
                int segs = args.OptionalInt("segs", 32, "segments");
                string axisStr = args.OptionalString("axis", "z");
                PolyMesh raw = _scene.Kernel.Primitives.CreatePipe(ro, ri, h, segs, _scene.NextOpId());
                raw = CompactEvaluator.OrientZAxisTo(raw, CompactEvaluator.ParseAxis(axisStr, 0));
                mesh = ApplyPlacementKwargs(raw, args, ["ro", "r_out", "ri", "r_in", "h", "height", "segs", "segments", "axis"]);
                return true;
            }

            case "revolve":
            {
                List<(double X, double Y)> prof = args.Require("profile").ExpectVec2List(args.Context);
                int segs = args.OptionalInt("segs", 32, "segments");
                PolyMesh raw = _scene.Kernel.Primitives.CreateRevolve(prof.ToArray(), segs, _scene.NextOpId());
                mesh = ApplyPlacementKwargs(raw, args, ["profile", "segs", "segments"]);
                return true;
            }

            case "extrude2d":
            {
                List<(double X, double Y)> outer = args.Require("outer").ExpectVec2List(args.Context);
                double z0 = args.OptionalNumber("z0", 0.0);
                double z1 = args.OptionalNumber("z1", 1.0);
                PipeValue? holesVal = args.OptionalNamedOnly("holes");
                List<(double X, double Y)[]>? holes = null;
                if (holesVal is not null && holesVal.Items is not null)
                {
                    holes = new List<(double X, double Y)[]>(holesVal.Items.Count);
                    for (int i = 0; i < holesVal.Items.Count; i++)
                    {
                        holes.Add(holesVal.Items[i].ExpectVec2List(args.Context).ToArray());
                    }
                }

                PolyMesh raw = _scene.Kernel.Curves.Extrude2D(outer.ToArray(), z0, z1, holes, _scene.NextOpId());
                mesh = ApplyPlacementKwargs(raw, args, ["outer", "z0", "z1", "holes"], suppressZ0Align: true);
                return true;
            }

            case "loft":
            {
                PipeValue sectionsVal = args.Require("sections");
                if (sectionsVal.Items is null || sectionsVal.Items.Count < 2)
                {
                    throw new FormatException($"{args.Context}: loft() requires at least 2 (z, [(x,y),...]) sections.");
                }

                var rings = new ReadOnlyMemory<Vec3>[sectionsVal.Items.Count];
                for (int i = 0; i < sectionsVal.Items.Count; i++)
                {
                    PipeValue sec = sectionsVal.Items[i];
                    if (sec.Items is null || sec.Items.Count != 2)
                    {
                        throw new FormatException($"{args.Context}: each loft section must be (z, [(x,y),...]).");
                    }

                    double z = sec.Items[0].ExpectNumber(args.Context);
                    List<(double X, double Y)> ring2d = sec.Items[1].ExpectVec2List(args.Context);
                    var ring3d = new Vec3[ring2d.Count];
                    for (int k = 0; k < ring2d.Count; k++)
                    {
                        ring3d[k] = new Vec3(ring2d[k].X, ring2d[k].Y, z);
                    }

                    rings[i] = ring3d;
                }

                double t = args.OptionalNumber("t", 0.0);
                PolyMesh raw = _scene.Kernel.Primitives.CreateLoft(rings, capEnds: true, opId: _scene.NextOpId());
                if (t > 1e-9)
                {
                    raw = _scene.Kernel.Operations.Shell(raw, t, openTop: true, _scene.NextOpId());
                }

                mesh = ApplyPlacementKwargs(raw, args, ["sections", "t", "segs"]);
                return true;
            }

            case "sheet":
            {
                PipeValue gridVal = args.Require("grid");
                if (gridVal.Items is null || gridVal.Items.Count < 2)
                {
                    throw new FormatException($"{args.Context}: sheet() requires at least 2 rows of 3D points.");
                }

                var grid = new ReadOnlyMemory<Vec3>[gridVal.Items.Count];
                for (int i = 0; i < gridVal.Items.Count; i++)
                {
                    List<Vec3> row = gridVal.Items[i].ExpectVec3List(args.Context);
                    grid[i] = row.ToArray();
                }

                double t = args.OptionalNumber("t", 0.02, "thickness");
                bool closed = args.OptionalBool("closed", false, "wrap_u");
                PolyMesh raw = _scene.Kernel.Primitives.CreateSheet(grid, t, closed, _scene.NextOpId());
                mesh = ApplyPlacementKwargs(raw, args, ["grid", "t", "thickness", "closed", "wrap_u"]);
                return true;
            }

            case "gear":
            {
                int teeth = (int)Math.Round(args.RequireNumber("z", "teeth"));
                double module = args.OptionalNumber("m", 1.0, "module");
                double h = args.OptionalNumber("h", 1.0, "height");
                double pa = args.OptionalNumber("pressure_angle", 20.0);
                double bore = args.OptionalNumber("bore", 0.0);
                PolyMesh raw = _scene.Kernel.Primitives.CreateGear(teeth, module, h, pa, bore, _scene.NextOpId());
                mesh = ApplyPlacementKwargs(raw, args, ["z", "teeth", "m", "module", "h", "height", "pressure_angle", "bore"]);
                return true;
            }

            case "arc_tube":
            {
                Vec3 center = args.Optional("center")?.ExpectVec3(args.Context) ?? Vec3.Zero;
                double rx = args.RequireNumber("rx");
                double rz = args.RequireNumber("rz");
                double start = args.OptionalNumber("start", -90.0);
                double end = args.OptionalNumber("end", 90.0);
                double r = args.OptionalNumber("r", 0.08, "radius");
                int segs = args.OptionalInt("segs", 16);
                PolyMesh raw = _scene.Kernel.Primitives.CreateArcTube(center, rx, rz, start, end, r, segs, 12, _scene.NextOpId());
                mesh = ApplyPlacementKwargs(raw, args, ["center", "rx", "rz", "start", "end", "r", "radius", "segs"]);
                return true;
            }

            case "tube":
            {
                List<Vec3> pts = args.Require("points").ExpectVec3List(args.Context);
                double r = args.OptionalNumber("r", 0.08, "radius");
                int segs = args.OptionalInt("segs", 12);
                bool closed = args.OptionalBool("closed", false);
                PolyMesh raw = _scene.Kernel.Primitives.CreateTube(pts.ToArray(), r, segs, closed, _scene.NextOpId());
                mesh = ApplyPlacementKwargs(raw, args, ["points", "r", "radius", "segs", "closed"]);
                return true;
            }

            case "thread":
            {
                double r0 = args.RequireNumber("r0", "r_minor");
                double r1 = args.RequireNumber("r1", "r_major");
                double pitch = args.RequireNumber("pitch");
                double turns = args.RequireNumber("turns");
                int segs = args.OptionalInt("segs", 28);
                PolyMesh raw = _scene.Kernel.Primitives.CreateThread(r0, r1, pitch, turns, segs, _scene.NextOpId());
                mesh = ApplyPlacementKwargs(raw, args, ["r0", "r_minor", "r1", "r_major", "pitch", "turns", "segs"]);
                return true;
            }

            case "sweep":
            {
                List<(double X, double Y)> profile = args.Require("profile").ExpectVec2List(args.Context);
                List<Vec3> path = args.Require("path").ExpectVec3List(args.Context);
                double scaleEnd = args.OptionalNumber("scale_end", 1.0);
                double twist = args.OptionalNumber("twist", 0.0);
                bool closed = args.OptionalBool("closed", false);
                PolyMesh raw = _scene.Kernel.Curves.Sweep(profile.ToArray(), path.ToArray(), scaleEnd, twist, closed, _scene.NextOpId());
                mesh = ApplyPlacementKwargs(raw, args, ["profile", "path", "scale_end", "twist", "closed"]);
                return true;
            }

            case "text3d":
            {
                string text = args.RequireString("text");
                double height = args.OptionalNumber("height", 0.5, "size");
                double depth = args.OptionalNumber("depth", 0.1);
                PolyMesh raw = _scene.Kernel.Primitives.CreateText3D(text, height, depth, _scene.NextOpId());
                mesh = ApplyPlacementKwargs(raw, args, ["text", "height", "size", "depth"]);
                return true;
            }

            default:
                return false;
        }
    }

    private PolyMesh ApplyPlacementKwargs(
        PolyMesh mesh,
        ArgBinder args,
        string[] baseValid,
        bool suppressZ0Align = false)
    {
        PipeValue? rotVal = args.OptionalNamedOnly("rot");
        PipeValue? atVal = args.OptionalNamedOnly("at");
        PipeValue? z0Val = suppressZ0Align ? null : args.OptionalNamedOnly("z0");

        var valid = new List<string>(baseValid.Length + 3);
        valid.AddRange(baseValid);
        valid.Add("at");
        valid.Add("rot");
        if (!suppressZ0Align) valid.Add("z0");
        args.EnsureAllConsumed(valid);

        PolyMesh cur = mesh;
        if (rotVal is not null)
        {
            Vec3 r = rotVal.ExpectVec3(args.Context);
            cur = CompactEvaluator.ApplyEulerDegrees(cur, r.X, r.Y, r.Z);
        }

        if (atVal is not null)
        {
            List<Vec3> positions = atVal.ExpectVec3OrList(args.Context);
            if (positions.Count == 1)
            {
                cur = cur.Translate(positions[0]);
            }
            else if (positions.Count > 1)
            {
                PolyMesh combined = cur.Translate(positions[0]);
                for (int i = 1; i < positions.Count; i++)
                {
                    combined = _scene.Kernel.Boolean.Apply(
                        combined, cur.Translate(positions[i]), BoolOp.Union, _scene.NextOpId());
                }

                cur = combined;
            }
        }

        if (z0Val is not null)
        {
            double z0 = z0Val.ExpectNumber(args.Context);
            cur = _scene.Kernel.Operations.Align(cur, Axis.Z, AlignMode.Min, z0);
        }

        return cur;
    }

    private PolyMesh EvalPipeOp(PolyMesh target, string opName, IReadOnlyList<CallArg> rawArgs, int line)
    {
        string low = opName.ToLowerInvariant();
        if (Array.IndexOf(PipeOpNames, low) < 0)
        {
            string? suggestion = ObservationFormatter.SuggestClosest(low, PipeOpNames);
            string hint = suggestion is not null ? $" — did you mean '{suggestion}'?" : string.Empty;
            throw new FormatException(
                $"Line {line}: unknown pipeline op '{opName}'{hint} (accepted: {string.Join(", ", PipeOpNames)}).");
        }

        ArgBinder args = BindArgs(opName, rawArgs, line);

        switch (low)
        {
            case "add" or "union":
                return EvalBooleanPipeOp(target, args, BoolOp.Union);

            case "cut" or "sub" or "diff":
                return EvalBooleanPipeOp(target, args, BoolOp.Difference);

            case "intersect":
            {
                PolyMesh tool = args.Require("b", "tool").ExpectMesh(args.Context);
                args.EnsureAllConsumed(["b", "tool"]);
                return _scene.Kernel.Boolean.Apply(target, tool, BoolOp.Intersection, _scene.NextOpId());
            }

            case "bevel":
            {
                string edgeStr = args.RequireString("edges");
                double w = args.RequireNumber("w", "width");
                int segs = args.OptionalInt("segs", 1, "segments");
                args.EnsureAllConsumed(["edges", "w", "width", "segs", "segments"]);
                EdgeSelector sel = CompactEvaluator.ParseEdgeSelector(edgeStr, line);
                return _scene.Kernel.Operations.Bevel(target, sel, w, segs, _scene.NextOpId()).Mesh;
            }

            case "shell":
            {
                double t = args.RequireNumber("t", "thickness");
                bool openTop = args.OptionalBool("open_top", true);
                args.EnsureAllConsumed(["t", "thickness", "open_top"]);
                return _scene.Kernel.Operations.Shell(target, t, openTop, _scene.NextOpId());
            }

            case "solidify":
            {
                double t = args.RequireNumber("t", "thickness");
                double offset = args.OptionalNumber("offset", -1.0);
                bool openTop = args.OptionalBool("open_top", false);
                args.EnsureAllConsumed(["t", "thickness", "offset", "open_top"]);
                return _scene.Kernel.Operations.Solidify(target, t, offset, openTop, _scene.NextOpId());
            }

            case "extrude":
            {
                string faceStr = args.RequireString("faces");
                double d = args.RequireNumber("d", "dist", "distance");
                args.EnsureAllConsumed(["faces", "d", "dist", "distance"]);
                FaceSelector sel = CompactEvaluator.ParseFaceSelector(faceStr, line);
                return _scene.Kernel.Operations.Extrude(target, sel, d, opId: _scene.NextOpId());
            }

            case "inset":
            {
                string faceStr = args.RequireString("faces");
                double amt = args.RequireNumber("amt", "amount");
                double depth = args.OptionalNumber("depth", 0.0);
                args.EnsureAllConsumed(["faces", "amt", "amount", "depth"]);
                FaceSelector sel = CompactEvaluator.ParseFaceSelector(faceStr, line);
                return _scene.Kernel.Operations.Inset(target, sel, amt, depth, _scene.NextOpId());
            }

            case "subsurf" or "subdiv":
            {
                int levels = args.OptionalInt("levels", 1, "n");
                bool crease = args.OptionalBool("crease", false);
                args.EnsureAllConsumed(["levels", "n", "crease"]);
                return _scene.Kernel.Operations.SubdivideCatmullClark(target, levels, preserveCreases: crease, opId: _scene.NextOpId());
            }

            case "move" or "translate":
            {
                Vec3 delta = ReadVec3OrThreeNumbers(args, "x", "y", "z");
                args.EnsureAllConsumed(["x", "y", "z", "delta", "by"]);
                return target.Translate(delta);
            }

            case "rot" or "rotate":
            {
                Vec3 deg = ReadVec3OrThreeNumbers(args, "rx", "ry", "rz");
                args.EnsureAllConsumed(["rx", "ry", "rz", "angles"]);
                return CompactEvaluator.ApplyEulerDegrees(target, deg.X, deg.Y, deg.Z);
            }

            case "scale":
            {
                Vec3 sc;
                PipeValue first = args.Require("sx", "x");
                if (first.Kind is PipeValueKind.Tuple or PipeValueKind.List)
                {
                    sc = first.ExpectVec3(args.Context);
                }
                else
                {
                    double sx = first.ExpectNumber(args.Context);
                    double sy = args.OptionalNumber("sy", sx, "y");
                    double sz = args.OptionalNumber("sz", sy, "z");
                    sc = new Vec3(sx, sy, sz);
                }

                args.EnsureAllConsumed(["sx", "sy", "sz", "x", "y", "z"]);
                return target.Transform(Transform3D.FromScale(sc.X, sc.Y, sc.Z));
            }

            case "align_z0":
            {
                double z = args.OptionalNumber("z", 0.0);
                args.EnsureAllConsumed(["z"]);
                return _scene.Kernel.Operations.Align(target, Axis.Z, AlignMode.Min, z);
            }

            case "align":
            {
                Axis axis = CompactEvaluator.ParseAxis(args.RequireString("axis"), line);
                string anchorStr = args.RequireString("anchor").ToLowerInvariant();
                AlignMode anchor = anchorStr switch
                {
                    "min" => AlignMode.Min,
                    "center" => AlignMode.Center,
                    "max" => AlignMode.Max,
                    _ => throw new FormatException($"{args.Context}: expected anchor min|center|max, got '{anchorStr}'."),
                };
                double val = args.OptionalNumber("val", 0.0);
                args.EnsureAllConsumed(["axis", "anchor", "val"]);
                return _scene.Kernel.Operations.Align(target, axis, anchor, val);
            }

            case "on" or "place_on":
            {
                PolyMesh baseMesh = args.Require("base").ExpectMesh(args.Context);
                double gap = args.OptionalNumber("gap", 0.0);
                args.EnsureAllConsumed(["base", "gap"]);
                return _scene.Kernel.Operations.PlaceOn(target, baseMesh, gap);
            }

            case "mirror":
            {
                Axis axis = CompactEvaluator.ParseAxis(args.RequireString("axis"), line);
                args.EnsureAllConsumed(["axis"]);
                return _scene.Kernel.Operations.Mirror(target, axis, opId: _scene.NextOpId());
            }

            case "array" or "pattern_linear":
            {
                int n = (int)Math.Round(args.RequireNumber("n", "count"));
                Vec3 step = args.Require("step").ExpectVec3(args.Context);
                args.EnsureAllConsumed(["n", "count", "step"]);
                return _scene.Kernel.Operations.PatternLinear(target, n, step, opId: _scene.NextOpId());
            }

            case "radial" or "pattern_radial":
            {
                int n = (int)Math.Round(args.RequireNumber("n", "count"));
                double r = args.OptionalNumber("r", 0.0, "radius");
                Axis axis = CompactEvaluator.ParseAxis(args.OptionalString("axis", "z"), line);
                args.EnsureAllConsumed(["n", "count", "r", "radius", "axis"]);
                return _scene.Kernel.Operations.PatternRadial(target, n, r, axis, opId: _scene.NextOpId());
            }

            case "mat" or "material":
            {
                string matName = args.RequireString("name");
                float alpha = (float)args.OptionalNumber("alpha", 1.0);
                (float r, float g, float b, float a) = args.Optional("color")?.ExpectColorRgba(args.Context, alpha)
                    ?? (0.8f, 0.8f, 0.8f, alpha);
                float metallic = (float)args.OptionalNumber("metallic", 0.0);
                float roughness = (float)args.OptionalNumber("roughness", 0.5);
                (float er, float eg, float eb, _) = args.OptionalNamedOnly("emissive")?.ExpectColorRgba(args.Context, 1.0f)
                    ?? (0.0f, 0.0f, 0.0f, 1.0f);
                float emStr = (float)args.OptionalNumber("emissive_strength", 1.0);
                float transmission = (float)args.OptionalNumber("transmission", 0.0);
                float ior = (float)args.OptionalNumber("ior", 1.5);
                bool doubleSided = args.OptionalBool("double_sided", false);
                string? facesStr = args.OptionalNamedOnly("faces")?.ExpectString(args.Context);
                args.EnsureAllConsumed([
                    "name", "color", "metallic", "roughness", "alpha",
                    "emissive", "emissive_strength", "transmission", "ior", "double_sided", "faces",
                ]);

                var mat = new MaterialDescriptor
                {
                    Name = matName,
                    Color = new ColorRgba(r, g, b, a),
                    Metallic = metallic,
                    Roughness = roughness,
                    Emissive = new ColorRgb(er, eg, eb),
                    EmissiveStrength = emStr,
                    Transmission = transmission,
                    Ior = ior,
                    DoubleSided = doubleSided,
                };

                FaceSelector? sel = facesStr is not null ? CompactEvaluator.ParseFaceSelector(facesStr, line) : null;
                return _scene.Kernel.Operations.ApplyMaterial(target, mat, sel);
            }

            case "color":
            {
                float alpha = (float)args.OptionalNumber("alpha", 1.0);
                PipeValue first = args.Require("r", "color");
                (float r, float g, float b, float a) rgba;
                if (first.Kind is PipeValueKind.Tuple or PipeValueKind.List)
                {
                    rgba = first.ExpectColorRgba(args.Context, alpha);
                }
                else
                {
                    float r = (float)first.ExpectNumber(args.Context);
                    float g = (float)args.RequireNumber("g");
                    float b = (float)args.RequireNumber("b");
                    float a = (float)args.OptionalNumber("a", alpha);
                    rgba = (r, g, b, a);
                }

                args.EnsureAllConsumed(["r", "g", "b", "a", "alpha", "color"]);
                var mat = new MaterialDescriptor
                {
                    Name = "color",
                    Color = new ColorRgba(rgba.r, rgba.g, rgba.b, rgba.a),
                };
                return _scene.Kernel.Operations.ApplyMaterial(target, mat, selector: null);
            }

            case "smooth":
            {
                double angle = args.OptionalNumber("angle", 35.0);
                bool weighted = args.OptionalBool("weighted", true);
                args.EnsureAllConsumed(["angle", "weighted"]);
                return _scene.Kernel.Operations.SmoothNormals(target, angle, weighted);
            }

            case "flat":
            {
                args.EnsureAllConsumed([]);
                return _scene.Kernel.Operations.FlatNormals(target);
            }

            case "unwrap" or "uv":
            {
                double angle = args.OptionalNumber("angle", 45.0);
                double margin = args.OptionalNumber("margin", 0.01);
                args.EnsureAllConsumed(["angle", "margin"]);
                return _scene.Kernel.Uv.UnwrapLscm(target, angle, (float)margin).Mesh;
            }

            case "decimate" or "lod":
            {
                double? ratio = args.Optional("ratio")?.ExpectNumber(args.Context);
                int? faces = args.OptionalNamedOnly("faces")?.ExpectInt(args.Context);
                args.EnsureAllConsumed(["ratio", "faces"]);
                int targetFaces = faces ?? Math.Max(4, (int)Math.Round(target.Faces.Length * (ratio ?? 0.5)));
                return _scene.Kernel.Uv.Decimate(target, targetFaces: targetFaces, opId: _scene.NextOpId());
            }

            case "deform":
            {
                string mode = args.RequireString("mode").ToLowerInvariant();
                if (mode is "bend" or "twist" or "taper" or "shear")
                {
                    Axis axis = CompactEvaluator.ParseAxis(args.OptionalString("axis", "z"), line);
                    double angle = args.OptionalNumber("angle", 45.0);
                    double factor = args.OptionalNumber("factor", 0.5);
                    int subdivs = args.OptionalInt("subdivs", 0);
                    args.EnsureAllConsumed(["mode", "axis", "angle", "factor", "subdivs"]);

                    SimpleDeformMode dm = mode switch
                    {
                        "bend" => SimpleDeformMode.Bend,
                        "twist" => SimpleDeformMode.Twist,
                        "shear" => SimpleDeformMode.Shear,
                        _ => SimpleDeformMode.Taper,
                    };
                    return _scene.Kernel.Deform.DeformSimple(target, dm, axis, angle, factor, subdivs, _scene.NextOpId());
                }

                if (mode == "curve")
                {
                    List<Vec3> path = args.Require("path").ExpectVec3List(args.Context);
                    Axis axis = CompactEvaluator.ParseAxis(args.OptionalString("axis", "x"), line);
                    args.EnsureAllConsumed(["mode", "path", "axis"]);
                    return _scene.Kernel.Deform.DeformCurve(target, path.ToArray(), axis, _scene.NextOpId());
                }

                if (mode == "lattice")
                {
                    List<Vec3> corners = args.Require("corners").ExpectVec3List(args.Context);
                    args.EnsureAllConsumed(["mode", "corners"]);
                    return _scene.Kernel.Deform.DeformLattice(target, corners.ToArray(), _scene.NextOpId());
                }

                throw new FormatException($"{args.Context}: unknown deform mode '{mode}' (valid: bend, twist, taper, curve, lattice).");
            }

            case "remesh":
            {
                double voxelSize = args.OptionalNumber("voxel_size", 0.0);
                args.EnsureAllConsumed(["voxel_size"]);
                return _scene.Kernel.Remesh.RemeshVoxel(target, voxelSize, _scene.NextOpId());
            }

            case "repair":
            {
                double weldTol = args.OptionalNumber("weld_tol", 0.0);
                bool fillHoles = args.OptionalBool("fill_holes", true);
                bool fixWinding = args.OptionalBool("fix_winding", true);
                args.EnsureAllConsumed(["weld_tol", "fill_holes", "fix_winding"]);
                var (repaired, _) = MeshRepairService.Repair(target, new RepairOptions(weldTol, fillHoles, fixWinding));
                return repaired;
            }

            case "smooth_add":
            case "sadd":
            case "smooth_cut":
            case "scut":
            case "smooth_intersect":
            case "sintersect":
            {
                PolyMesh other = args.Require("other", "b").ExpectMesh(args.Context);
                double r = args.RequireNumber("r", "radius");
                double voxelSize = args.OptionalNumber("voxel_size", 0.0);
                args.EnsureAllConsumed(["other", "b", "r", "radius", "voxel_size"]);
                SmoothBoolOp sop = low is "smooth_add" or "sadd"
                    ? SmoothBoolOp.Union
                    : low is "smooth_cut" or "scut"
                        ? SmoothBoolOp.Difference
                        : SmoothBoolOp.Intersection;
                return SdfSmoothBoolean.Apply(target, other, sop, r, voxelSize, _scene.NextOpId());
            }

            case "bisect":
            {
                Vec3 normal = args.Optional("normal")?.ExpectVec3(args.Context) ?? new Vec3(0.0, 0.0, 1.0);
                double offset = args.OptionalNumber("offset", 0.0);
                bool clearInner = args.OptionalBool("clear_inner", false);
                args.EnsureAllConsumed(["normal", "offset", "clear_inner"]);
                return _scene.Kernel.Remesh.Bisect(target, normal, offset, clearInner, _scene.NextOpId());
            }

            case "group":
            {
                string path = args.RequireString("path");
                args.EnsureAllConsumed(["path"]);
                _pendingGroupPath = path;
                return target;
            }

            case "tangents":
            {
                string mode = args.OptionalString("mode", "mikk").ToLowerInvariant();
                PipeValue? originVal = args.Optional("origin", "at");
                PipeValue? axisVal = args.Optional("axis");
                args.EnsureAllConsumed(["mode", "origin", "at", "axis"]);

                TangentMode tangentMode;
                switch (mode)
                {
                    case "mikk" or "uv" or "auto":
                        if (originVal is not null || axisVal is not null)
                        {
                            throw new FormatException(
                                $"{args.Context}: origin=/axis= apply only to tangents(\"radial\", origin=, axis=).");
                        }

                        tangentMode = TangentMode.Mikk;
                        break;

                    case "radial" or "spun" or "aniso_radial":
                        Vec3 origin = originVal?.ExpectVec3(args.Context) ?? target.Bounds.Center;
                        Vec3 axis = axisVal?.ExpectVec3(args.Context) ?? Vec3.UnitZ;
                        tangentMode = TangentMode.Radial(origin, axis);
                        break;

                    default:
                        throw new FormatException($"{args.Context}: unknown tangent mode '{mode}'.");
                }

                return _scene.Kernel.Operations.Tangents(target, tangentMode, _scene.NextOpId());
            }

            case "vcolor" or "bake_color":
            {
                float alpha = (float)args.OptionalNumber("alpha", 1.0);
                ColorRgba? color = args.Optional("color") is { } colorValue
                    ? ToColorRgba(colorValue.ExpectColorRgba(args.Context, alpha))
                    : null;
                Vec3? lowPoint = args.Optional("low")?.ExpectVec3(args.Context);
                Vec3? highPoint = args.Optional("high")?.ExpectVec3(args.Context);
                Axis axis = CompactEvaluator.ParseAxis(args.OptionalString("axis", "z"), line);
                Vec3? sun = args.Optional("sun")?.ExpectVec3(args.Context);
                Vec3? shadow = args.Optional("shadow")?.ExpectVec3(args.Context);
                double ambient = args.OptionalNumber("ambient", 0.35);
                int steps = args.OptionalInt("steps", 0);
                double ao = args.OptionalNumber("ao", 0.0);
                string? facesStr = args.Optional("faces")?.ExpectString(args.Context);
                bool multiply = args.OptionalBool("multiply", false);
                if ((lowPoint is null) != (highPoint is null))
                {
                    throw new FormatException($"{args.Context}: vcolor requires both low= and high= or neither.");
                }

                args.EnsureAllConsumed([
                    "color", "low", "high", "axis", "sun", "shadow", "ambient",
                    "steps", "ao", "faces", "multiply", "alpha",
                ]);

                FaceSelector? selector = facesStr is not null
                    ? CompactEvaluator.ParseFaceSelector(facesStr, line)
                    : null;
                var parameters = new VColorParams(
                    color, lowPoint, highPoint, axis, sun, shadow, ambient, steps, ao, selector, multiply);
                return _scene.Kernel.Operations.VColor(target, parameters, _scene.NextOpId());
            }

            case "decal_anchor" or "anchor":
            {
                string name = args.RequireString("name");
                PipeValue? sizeVal = args.Optional("size");
                Vec3 normal = args.Optional("normal")?.ExpectVec3(args.Context) ?? Vec3.UnitZ;
                Vec3 up = args.Optional("up")?.ExpectVec3(args.Context) ?? Vec3.UnitY;
                PipeValue? atVal = args.Optional("at", "origin");
                _ = args.Optional("mode")?.ExpectString(args.Context);
                args.EnsureAllConsumed(["name", "size", "normal", "up", "at", "origin", "mode"]);

                if (sizeVal is null)
                {
                    throw new FormatException($"{args.Context}: decal_anchor requires size=(w,h[,d]).");
                }

                if (sizeVal.Items is null || sizeVal.Items.Count < 2)
                {
                    throw new FormatException($"{args.Context}: decal_anchor size needs at least (w,h).");
                }

                Vec3 size;
                if (sizeVal.Items.Count == 3 && sizeVal.Items[0].Kind == PipeValueKind.Number)
                {
                    size = sizeVal.ExpectVec3(args.Context);
                }
                else
                {
                    double w = sizeVal.Items[0].ExpectNumber(args.Context);
                    double h = sizeVal.Items[1].ExpectNumber(args.Context);
                    double d = sizeVal.Items.Count >= 3
                        ? sizeVal.Items[2].ExpectNumber(args.Context)
                        : System.Math.Max(0.25 * System.Math.Min(w, h), 1e-3);
                    size = new Vec3(w, h, d);
                }

                Vec3 origin = atVal?.ExpectVec3(args.Context) ?? AutoDecalOrigin(target, normal);
                DecalAnchor anchor = DecalAnchor.Create(name, origin, normal, up, size);
                return _scene.Kernel.Operations.AddDecalAnchor(target, anchor, _scene.NextOpId());
            }

            case "pivot":
            {
                PipeValue value = args.Require("name", "pivot", "at");
                args.EnsureAllConsumed(["name", "pivot", "at"]);

                Pivot pivot;
                if (value.Kind is PipeValueKind.Tuple or PipeValueKind.List)
                {
                    pivot = Pivot.At(value.ExpectVec3(args.Context));
                }
                else
                {
                    pivot = Pivot.Parse(value.ExpectString(args.Context));
                }

                return _scene.Kernel.Operations.SetPivot(target, pivot);
            }

            default:
                throw new FormatException($"Line {line}: unhandled pipeline op '{opName}'.");
        }
    }

    private PolyMesh EvalBooleanPipeOp(PolyMesh target, ArgBinder args, BoolOp op)
    {
        PolyMesh tool = args.Require("b", "tool").ExpectMesh(args.Context);
        PipeValue? atVal = args.OptionalNamedOnly("at");
        args.EnsureAllConsumed(["b", "tool", "at"]);

        if (atVal is null)
        {
            return _scene.Kernel.Boolean.Apply(target, tool, op, _scene.NextOpId());
        }

        List<Vec3> positions = atVal.ExpectVec3OrList(args.Context);
        if (positions.Count == 0)
        {
            return target;
        }

        if (positions.Count == 1)
        {
            return _scene.Kernel.Boolean.Apply(target, tool.Translate(positions[0]), op, _scene.NextOpId());
        }

        var tools = new List<PolyMesh>(positions.Count);
        for (int i = 0; i < positions.Count; i++)
        {
            tools.Add(tool.Translate(positions[i]));
        }

        return _scene.Kernel.Boolean.ApplyBatch(target, tools, op, _scene.NextOpId());
    }

    private PipeValue EvalInstCall(ArgBinder args)
    {
        PolyMesh proto = args.Require("proto", "p").ExpectMesh(args.Context);
        PipeValue? atVal = args.OptionalNamedOnly("at");
        PipeValue? rotVal = args.OptionalNamedOnly("rot");
        PipeValue? scaleVal = args.OptionalNamedOnly("scale");
        string? groupPath = args.OptionalNamedOnly("group")?.ExpectString(args.Context);
        string baseName = args.OptionalNamedOnly("name")?.ExpectString(args.Context) ?? "inst";
        args.EnsureAllConsumed(["proto", "p", "at", "rot", "scale", "group", "name"]);

        List<Vec3> positions = atVal is not null ? atVal.ExpectVec3OrList(args.Context) : [Vec3.Zero];
        List<Vec3>? rots = rotVal is not null ? rotVal.ExpectVec3OrList(args.Context) : null;
        List<Vec3>? scales = scaleVal is not null ? scaleVal.ExpectVec3OrList(args.Context) : null;

        for (int i = 0; i < positions.Count; i++)
        {
            Vec3 t = positions[i];
            Vec3 rDeg = rots is not null && rots.Count > 0 ? rots[i % rots.Count] : Vec3.Zero;
            Vec3 s = scales is not null && scales.Count > 0 ? scales[i % scales.Count] : new Vec3(1.0, 1.0, 1.0);
            (double qx, double qy, double qz, double qw) = EulerDegreesToQuaternion(rDeg.X, rDeg.Y, rDeg.Z);

            var trs = new TrsTransform(t, qx, qy, qz, qw, s);
            string instName = positions.Count == 1 ? baseName : $"{baseName}_{i}";
            _scene.AddInstance(baseName, new SceneInstance(instName, proto, trs, groupPath));
        }

        return PipeValue.None;
    }

    private PipeValue EvalLoadCall(ArgBinder args)
    {
        string path = args.RequireString("path");
        bool? yup = args.OptionalNamedOnly("yup")?.ExpectBool(args.Context);
        args.EnsureAllConsumed(["path", "yup"]);

        var opts = new MeshImportOptions(Yup: yup, TargetUnit: _scene.Unit, OpId: _scene.NextOpId());

        // Check in-memory uploaded assets first (used by Sculta.Server /v1/eval)
        if (_scene.Assets.TryGetValue(path, out byte[]? uploadedBytes))
        {
            string ext = System.IO.Path.GetExtension(path);
            return PipeValue.FromMesh(MeshImporter.ImportBytes(uploadedBytes, ext, opts));
        }

        string resolved = _scene.Policy.ResolveAllowedImportPath(path);
        return PipeValue.FromMesh(MeshImporter.ImportFromFile(resolved, opts));
    }

    private PipeValue EvalLoadSceneCall(ArgBinder args)
    {
        string path = args.RequireString("path");
        bool? yup = args.OptionalNamedOnly("yup")?.ExpectBool(args.Context);
        bool frames = args.OptionalNamedOnly("frames")?.ExpectBool(args.Context) ?? false;
        args.EnsureAllConsumed(["path", "yup", "frames"]);

        var opts = new MeshImportOptions(Yup: yup, TargetUnit: _scene.Unit, OpId: _scene.NextOpId());
        byte[] bytes;
        if (_scene.Assets.TryGetValue(path, out byte[]? uploadedBytes))
        {
            bytes = uploadedBytes;
        }
        else
        {
            string resolved = _scene.Policy.ResolveAllowedImportPath(path);
            ImportLimits.ValidateByteLength(new System.IO.FileInfo(resolved).Length, "GLB");
            bytes = System.IO.File.ReadAllBytes(resolved);
        }

        IReadOnlyList<(string Name, string GroupPath, PolyMesh Mesh)> parts = GlbImporter.ImportSceneParts(bytes, opts);
        if (parts.Count == 0)
        {
            throw new InvalidOperationException($"{args.Context}: GLB scene '{path}' contained no meshes.");
        }

        PolyMesh last = parts[^1].Mesh;
        for (int i = 0; i < parts.Count; i++)
        {
            (string name, string groupPath, PolyMesh mesh) = parts[i];
            if (frames && !mesh.IsEmpty && mesh.Bounds.IsValid)
            {
                Vec3 center = (mesh.Bounds.Min + mesh.Bounds.Max) * 0.5;
                PolyMeshBuilder pb = PolyMeshBuilder.FromMesh(mesh);
                pb.RenderMeta = mesh.RenderMeta with { Pivot = Sculta.Primitives.Rendering.Pivot.At(center) };
                mesh = pb.Build();
            }

            _scene.PutPart(name, mesh, string.IsNullOrEmpty(groupPath) ? null : groupPath);
            last = mesh;
        }

        return PipeValue.FromMesh(last);
    }

    private ArgBinder BindArgs(string callee, IReadOnlyList<CallArg> callArgs, int line)
    {
        var positional = new List<PipeValue>(callArgs.Count);
        var named = new Dictionary<string, PipeValue>(StringComparer.Ordinal);
        bool seenNamed = false;

        for (int i = 0; i < callArgs.Count; i++)
        {
            CallArg a = callArgs[i];
            PipeValue val = EvalExpr(a.Value);
            if (a.Name is not null)
            {
                seenNamed = true;
                named[a.Name] = val;
            }
            else
            {
                if (seenNamed)
                {
                    throw new FormatException(
                        $"Line {line}: {callee}(): positional argument cannot follow keyword argument.");
                }

                positional.Add(val);
            }
        }

        return new ArgBinder(callee, line, positional, named);
    }

    private static string ResolvePartNameArg(IReadOnlyList<CallArg> callArgs, int idx, PipeValue evaluated)
    {
        if (evaluated.Kind == PipeValueKind.String && evaluated.StringValue is not null)
        {
            return evaluated.StringValue;
        }

        if (idx < callArgs.Count && callArgs[idx].Value is IdentExpr id)
        {
            return id.Name;
        }

        throw new FormatException($"Expected part name or part identifier at argument {idx + 1}.");
    }

    private static Vec3 ReadVec3OrThreeNumbers(ArgBinder args, string n0, string n1, string n2)
    {
        PipeValue first = args.Require(n0);
        if (first.Kind is PipeValueKind.Tuple or PipeValueKind.List)
        {
            return first.ExpectVec3(args.Context);
        }

        double x = first.ExpectNumber(args.Context);
        double y = args.OptionalNumber(n1, 0.0);
        double z = args.OptionalNumber(n2, 0.0);
        return new Vec3(x, y, z);
    }

    private static PipeValue Vec3ArrayToListValue(IReadOnlyList<Vec3> pts)
    {
        var list = new PipeValue[pts.Count];
        for (int i = 0; i < pts.Count; i++)
        {
            list[i] = PipeValue.FromTuple([
                PipeValue.FromNumber(pts[i].X),
                PipeValue.FromNumber(pts[i].Y),
                PipeValue.FromNumber(pts[i].Z),
            ]);
        }

        return PipeValue.FromList(list);
    }

    private void RefreshScalarsFromScene()
    {
        var staleScalarKeys = new List<string>();
        foreach (KeyValuePair<string, PipeValue> kv in _vars)
        {
            if (kv.Value.Kind == PipeValueKind.Number && !kv.Key.StartsWith('_'))
            {
                staleScalarKeys.Add(kv.Key);
            }
        }

        for (int i = 0; i < staleScalarKeys.Count; i++)
        {
            _vars.Remove(staleScalarKeys[i]);
        }

        foreach (KeyValuePair<string, double> kv in _scene.Scalars)
        {
            _vars[kv.Key] = PipeValue.FromNumber(kv.Value);
        }
    }

    private static (double X, double Y, double Z, double W) EulerDegreesToQuaternion(double rxDeg, double ryDeg, double rzDeg)
    {
        const double halfD2R = Math.PI / 360.0;
        double hx = rxDeg * halfD2R, hy = ryDeg * halfD2R, hz = rzDeg * halfD2R;
        double cx = Math.Cos(hx), sx = Math.Sin(hx);
        double cy = Math.Cos(hy), sy = Math.Sin(hy);
        double cz = Math.Cos(hz), sz = Math.Sin(hz);

        // Intrinsic/extrinsic Z * Y * X composition matching ApplyEulerDegrees
        double w = cz * cy * cx + sz * sy * sx;
        double x = cz * cy * sx - sz * sy * cx;
        double y = cz * sy * cx + sz * cy * sx;
        double z = sz * cy * cx - cz * sy * sx;
        return (x, y, z, w);
    }
}

