using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Sculta.Application.Sessions;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Operations;
using Sculta.Primitives.Math;
using Sculta.Primitives.Selectors;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.Language.Compact;

internal static class CompactEvaluator
{
    public static void Evaluate(ModelingScene scene, string source)
    {
        using var reader = new StringReader(source);
        string? rawLine;
        int lineNum = 0;
        int stmtCount = 0;

        while ((rawLine = reader.ReadLine()) is not null)
        {
            lineNum++;
            int hashIdx = rawLine.IndexOf('#');
            string clean = (hashIdx >= 0 ? rawLine[..hashIdx] : rawLine).Trim();
            if (clean.Length == 0) continue;

            stmtCount++;
            if (stmtCount > scene.Policy.MaxStatements)
            {
                throw SceneException.PolicyViolation(
                    $"Statement count exceeded MaxStatements ({scene.Policy.MaxStatements}).");
            }

            string[] tok = clean.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            string op = tok[0].ToLowerInvariant();

            switch (op)
            {
                case "units":
                    RequireCount(tok, 2, lineNum);
                    scene.Unit = LengthUnitExtensions.Parse(tok[1]);
                    break;

                case "ckpt":
                    scene.Checkpoint(tok.Length >= 2 ? tok[1] : "default");
                    break;

                case "rb":
                    scene.Rollback(tok.Length >= 2 ? tok[1] : "default");
                    break;

                case "undo":
                    scene.Undo();
                    break;

                case "del":
                    RequireCount(tok, 2, lineNum);
                    scene.DeletePart(tok[1]);
                    break;

                case "new":
                {
                    RequireCount(tok, 3, lineNum);
                    string name = tok[1];
                    PolyMesh mesh = ParsePrimitive(scene, tok.AsSpan(2), lineNum);
                    scene.PutPart(name, mesh);
                    break;
                }

                case "add" or "sub" or "int":
                {
                    RequireCount(tok, 3, lineNum);
                    string targetName = tok[1];
                    PolyMesh target = scene.GetPart(targetName);
                    BoolOp boolOp = op switch
                    {
                        "add" => BoolOp.Union,
                        "sub" => BoolOp.Difference,
                        _ => BoolOp.Intersection,
                    };

                    // Split optional batched "@ x y z, x2 y2 z2" clause
                    int atIdx = Array.IndexOf(tok, "@", 2);
                    ReadOnlySpan<string> toolTokens = atIdx >= 0 ? tok.AsSpan(2, atIdx - 2) : tok.AsSpan(2);
                    PolyMesh tool = toolTokens.Length == 1 && scene.TryGetPart(toolTokens[0], out PolyMesh? existing)
                        ? existing!
                        : ParsePrimitive(scene, toolTokens, lineNum);

                    PolyMesh result;
                    if (atIdx >= 0)
                    {
                        List<Vec3> positions = ParseAtList(string.Join(' ', tok[(atIdx + 1)..]), lineNum);
                        result = target;
                        for (int p = 0; p < positions.Count; p++)
                        {
                            result = scene.Kernel.Boolean.Apply(
                                result, tool.Translate(positions[p]), boolOp, scene.NextOpId());
                        }
                    }
                    else
                    {
                        result = scene.Kernel.Boolean.Apply(target, tool, boolOp, scene.NextOpId());
                    }

                    scene.PutPart(targetName, result);
                    break;
                }

                case "bev":
                {
                    RequireCount(tok, 4, lineNum);
                    string name = tok[1];
                    EdgeSelector sel = ParseEdgeSelector(tok[2], lineNum);
                    double width = ParseNum(tok[3], lineNum);
                    int segs = tok.Length >= 5 ? (int)Math.Round(ParseNum(tok[4], lineNum)) : 1;
                    PolyMesh res = scene.Kernel.Operations.Bevel(scene.GetPart(name), sel, width, segs, scene.NextOpId()).Mesh;
                    scene.PutPart(name, res);
                    break;
                }

                case "shl":
                {
                    RequireCount(tok, 3, lineNum);
                    string name = tok[1];
                    double t = ParseNum(tok[2], lineNum);
                    bool openTop = tok.Length < 4 || !string.Equals(tok[3], "closed", StringComparison.OrdinalIgnoreCase);
                    PolyMesh res = scene.Kernel.Operations.Shell(scene.GetPart(name), t, openTop, scene.NextOpId());
                    scene.PutPart(name, res);
                    break;
                }

                case "ext":
                {
                    RequireCount(tok, 4, lineNum);
                    string name = tok[1];
                    FaceSelector sel = ParseFaceSelector(tok[2], lineNum);
                    double dist = ParseNum(tok[3], lineNum);
                    PolyMesh res = scene.Kernel.Operations.Extrude(scene.GetPart(name), sel, dist, opId: scene.NextOpId());
                    scene.PutPart(name, res);
                    break;
                }

                case "ins":
                {
                    RequireCount(tok, 4, lineNum);
                    string name = tok[1];
                    FaceSelector sel = ParseFaceSelector(tok[2], lineNum);
                    double amt = ParseNum(tok[3], lineNum);
                    double depth = tok.Length >= 5 ? ParseNum(tok[4], lineNum) : 0.0;
                    PolyMesh res = scene.Kernel.Operations.Inset(scene.GetPart(name), sel, amt, depth, scene.NextOpId());
                    scene.PutPart(name, res);
                    break;
                }

                case "subdiv":
                {
                    RequireCount(tok, 3, lineNum);
                    string name = tok[1];
                    int levels = (int)Math.Round(ParseNum(tok[2], lineNum));
                    PolyMesh res = scene.Kernel.Operations.SubdivideCatmullClark(scene.GetPart(name), levels, preserveCreases: false, opId: scene.NextOpId());
                    scene.PutPart(name, res);
                    break;
                }

                case "mov":
                {
                    RequireCount(tok, 5, lineNum);
                    string name = tok[1];
                    Vec3 d = new(ParseNum(tok[2], lineNum), ParseNum(tok[3], lineNum), ParseNum(tok[4], lineNum));
                    scene.PutPart(name, scene.GetPart(name).Translate(d));
                    break;
                }

                case "rot":
                {
                    RequireCount(tok, 5, lineNum);
                    string name = tok[1];
                    PolyMesh m = scene.GetPart(name);
                    m = ApplyEulerDegrees(m, ParseNum(tok[2], lineNum), ParseNum(tok[3], lineNum), ParseNum(tok[4], lineNum));
                    scene.PutPart(name, m);
                    break;
                }

                case "scl":
                {
                    RequireCount(tok, 5, lineNum);
                    string name = tok[1];
                    PolyMesh m = scene.GetPart(name).Transform(Transform3D.FromScale(
                        ParseNum(tok[2], lineNum), ParseNum(tok[3], lineNum), ParseNum(tok[4], lineNum)));
                    scene.PutPart(name, m);
                    break;
                }

                case "z0":
                {
                    RequireCount(tok, 3, lineNum);
                    string name = tok[1];
                    double targetZ = ParseNum(tok[2], lineNum);
                    PolyMesh m = scene.Kernel.Operations.Align(scene.GetPart(name), Axis.Z, AlignMode.Min, targetZ);
                    scene.PutPart(name, m);
                    break;
                }

                case "mir":
                {
                    RequireCount(tok, 3, lineNum);
                    string name = tok[1];
                    Axis axis = ParseAxis(tok[2], lineNum);
                    PolyMesh res = scene.Kernel.Operations.Mirror(scene.GetPart(name), axis, opId: scene.NextOpId());
                    scene.PutPart(name, res);
                    break;
                }

                default:
                    throw new FormatException($"Line {lineNum}: unknown Sculta-DSL command '{tok[0]}'.");
            }
        }
    }

    private static PolyMesh ParsePrimitive(ModelingScene scene, ReadOnlySpan<string> tok, int line)
    {
        if (tok.Length == 0)
        {
            throw new FormatException($"Line {line}: expected primitive specification.");
        }

        string kind = tok[0].ToLowerInvariant();
        int idx;
        PolyMesh mesh;

        switch (kind)
        {
            case "box":
                if (tok.Length < 4) throw new FormatException($"Line {line}: box requires sx sy sz.");
                mesh = scene.Kernel.Primitives.CreateBox(
                    ParseNum(tok[1], line), ParseNum(tok[2], line), ParseNum(tok[3], line), scene.NextOpId());
                idx = 4;
                break;

            case "cyl":
            {
                if (tok.Length < 3) throw new FormatException($"Line {line}: cyl requires r h.");
                double r = ParseNum(tok[1], line);
                double h = ParseNum(tok[2], line);
                int segs = 32;
                idx = 3;
                if (idx < tok.Length && TryParseNum(tok[idx], out double s)) { segs = (int)Math.Round(s); idx++; }
                mesh = scene.Kernel.Primitives.CreateCylinder(r, h, segs, scene.NextOpId());
                if (idx < tok.Length && tok[idx] is "x" or "y" or "z" or "X" or "Y" or "Z")
                {
                    mesh = OrientZAxisTo(mesh, ParseAxis(tok[idx++], line));
                }

                break;
            }

            case "cone":
            {
                if (tok.Length < 4) throw new FormatException($"Line {line}: cone requires r0 r1 h.");
                double r0 = ParseNum(tok[1], line);
                double r1 = ParseNum(tok[2], line);
                double h = ParseNum(tok[3], line);
                int segs = 32;
                idx = 4;
                if (idx < tok.Length && TryParseNum(tok[idx], out double s)) { segs = (int)Math.Round(s); idx++; }
                mesh = scene.Kernel.Primitives.CreateCone(r0, r1, h, segs, scene.NextOpId());
                if (idx < tok.Length && tok[idx] is "x" or "y" or "z" or "X" or "Y" or "Z")
                {
                    mesh = OrientZAxisTo(mesh, ParseAxis(tok[idx++], line));
                }

                break;
            }

            case "sph":
                if (tok.Length < 2) throw new FormatException($"Line {line}: sph requires r.");
                mesh = scene.Kernel.Primitives.CreateSphere(ParseNum(tok[1], line), opId: scene.NextOpId());
                idx = 2;
                break;

            case "tor":
                if (tok.Length < 3) throw new FormatException($"Line {line}: tor requires R r.");
                mesh = scene.Kernel.Primitives.CreateTorus(
                    ParseNum(tok[1], line), ParseNum(tok[2], line), opId: scene.NextOpId());
                idx = 3;
                break;

            case "ico":
            {
                if (tok.Length < 2) throw new FormatException($"Line {line}: ico requires r.");
                double radius = ParseNum(tok[1], line);
                if (!double.IsFinite(radius) || radius <= 1e-9)
                {
                    throw new FormatException($"Line {line}: ico requires positive radius (r={radius:G}).");
                }

                double level = tok.Length >= 3 ? ParseNum(tok[2], line) : 1.0;
                if (!double.IsFinite(level) || level < 0.0 || Math.Round(level) != level || level > 5.0)
                {
                    throw new FormatException(
                        $"Line {line}: ico subdivision levels must be whole numbers 0..5.");
                }

                mesh = scene.Kernel.Primitives.CreateIcosphere(
                    radius, (int)level, scene.NextOpId());
                idx = 3;
                break;
            }

            case "rev":
            {
                if (tok.Length < 4) throw new FormatException($"Line {line}: rev requires segs and r,z pairs.");
                int segs = (int)Math.Round(ParseNum(tok[1], line));
                var prof = new List<(double Radius, double Z)>();
                idx = 2;
                while (idx < tok.Length && tok[idx].Contains(','))
                {
                    string[] p = tok[idx++].Split(',');
                    prof.Add((ParseNum(p[0], line), ParseNum(p[1], line)));
                }

                mesh = scene.Kernel.Primitives.CreateRevolve(prof.ToArray(), segs, scene.NextOpId());
                break;
            }

            case "arc":
            {
                if (tok.Length < 9) throw new FormatException($"Line {line}: arc requires cx cy cz rx rz a0 a1 r.");
                var center = new Vec3(
                    ParseNum(tok[1], line), ParseNum(tok[2], line), ParseNum(tok[3], line));
                double rx = ParseNum(tok[4], line);
                double rz = ParseNum(tok[5], line);
                double a0 = ParseNum(tok[6], line);
                double a1 = ParseNum(tok[7], line);
                double r = ParseNum(tok[8], line);
                int segs = 16;
                idx = 9;
                if (idx < tok.Length && TryParseNum(tok[idx], out double s)) { segs = (int)Math.Round(s); idx++; }

                mesh = scene.Kernel.Primitives.CreateArcTube(center, rx, rz, a0, a1, r, segs, 12, scene.NextOpId());
                break;
            }

            case "tube":
            {
                if (tok.Length < 3) throw new FormatException($"Line {line}: tube requires r and at least two x,y,z points.");
                double r = ParseNum(tok[1], line);
                var pts = new List<Vec3>();
                idx = 2;
                while (idx < tok.Length && tok[idx].Contains(','))
                {
                    string[] p = tok[idx++].Split(',');
                    if (p.Length != 3) throw new FormatException($"Line {line}: tube point must be x,y,z.");
                    pts.Add(new Vec3(ParseNum(p[0], line), ParseNum(p[1], line), ParseNum(p[2], line)));
                }

                mesh = scene.Kernel.Primitives.CreateTube(pts.ToArray(), r, 12, false, scene.NextOpId());
                break;
            }

            case "ext2":
            {
                if (tok.Length < 6) throw new FormatException($"Line {line}: ext2 requires z0 z1 and >=3 x,y pairs.");
                double z0 = ParseNum(tok[1], line);
                double z1 = ParseNum(tok[2], line);
                var pts = new List<(double X, double Y)>();
                idx = 3;
                while (idx < tok.Length && tok[idx].Contains(','))
                {
                    string[] p = tok[idx++].Split(',');
                    pts.Add((ParseNum(p[0], line), ParseNum(p[1], line)));
                }

                mesh = scene.Kernel.Curves.Extrude2D(pts.ToArray(), z0, z1, holes: null, opId: scene.NextOpId());
                break;
            }

            default:
                throw new FormatException($"Line {line}: unknown Sculta-DSL primitive '{tok[0]}'.");
        }

        // Trailing inline placement options: @ x y z | z0 z | ax x|y|z | rot rx ry rz
        while (idx < tok.Length)
        {
            string opt = tok[idx++].ToLowerInvariant();
            switch (opt)
            {
                case "@":
                    if (idx + 2 >= tok.Length) throw new FormatException($"Line {line}: '@' requires x y z.");
                    mesh = mesh.Translate(new Vec3(
                        ParseNum(tok[idx++], line), ParseNum(tok[idx++], line), ParseNum(tok[idx++], line)));
                    break;
                case "z0":
                    if (idx >= tok.Length) throw new FormatException($"Line {line}: 'z0' requires z.");
                    mesh = scene.Kernel.Operations.Align(mesh, Axis.Z, AlignMode.Min, ParseNum(tok[idx++], line));
                    break;
                case "ax":
                    if (idx >= tok.Length) throw new FormatException($"Line {line}: 'ax' requires x|y|z.");
                    mesh = OrientZAxisTo(mesh, ParseAxis(tok[idx++], line));
                    break;
                case "rot":
                    if (idx + 2 >= tok.Length) throw new FormatException($"Line {line}: 'rot' requires rx ry rz.");
                    mesh = ApplyEulerDegrees(
                        mesh, ParseNum(tok[idx++], line), ParseNum(tok[idx++], line), ParseNum(tok[idx++], line));
                    break;
                default:
                    throw new FormatException($"Line {line}: unknown primitive option '{opt}'.");
            }
        }

        return mesh;
    }

    private static List<Vec3> ParseAtList(string clause, int line)
    {
        var points = new List<Vec3>();
        foreach (string item in clause.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] c = item.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (c.Length != 3)
            {
                throw new FormatException($"Line {line}: '@' coordinate '{item}' must have 3 numbers.");
            }

            points.Add(new Vec3(ParseNum(c[0], line), ParseNum(c[1], line), ParseNum(c[2], line)));
        }

        return points;
    }

    internal static PolyMesh OrientZAxisTo(PolyMesh mesh, Axis axis) => axis switch
    {
        Axis.X => mesh.Transform(Transform3D.FromAxisAngle(Axis.Y, Math.PI * 0.5)),
        Axis.Y => mesh.Transform(Transform3D.FromAxisAngle(Axis.X, -Math.PI * 0.5)),
        _ => mesh,
    };

    internal static PolyMesh ApplyEulerDegrees(PolyMesh mesh, double rxDeg, double ryDeg, double rzDeg)
    {
        const double d2r = Math.PI / 180.0;
        PolyMesh m = mesh;
        if (Math.Abs(rxDeg) > 1e-12) m = m.Transform(Transform3D.FromAxisAngle(Axis.X, rxDeg * d2r));
        if (Math.Abs(ryDeg) > 1e-12) m = m.Transform(Transform3D.FromAxisAngle(Axis.Y, ryDeg * d2r));
        if (Math.Abs(rzDeg) > 1e-12) m = m.Transform(Transform3D.FromAxisAngle(Axis.Z, rzDeg * d2r));
        return m;
    }

    internal static Axis ParseAxis(string s, int line) => s.Trim().ToLowerInvariant() switch
    {
        "x" => Axis.X,
        "y" => Axis.Y,
        "z" => Axis.Z,
        _ => throw new FormatException($"Line {line}: expected axis x|y|z, got '{s}'."),
    };

    internal static EdgeSelector ParseEdgeSelector(string s, int line)
    {
        string low = s.Trim().ToLowerInvariant();
        if (low.StartsWith("sharp:", StringComparison.Ordinal) &&
            double.TryParse(low[6..], NumberStyles.Float, CultureInfo.InvariantCulture, out double deg))
        {
            return new EdgeSelector.Sharp(deg);
        }

        if (low.StartsWith("between:", StringComparison.Ordinal))
        {
            string[] parts = low[8..].Split(',', 2);
            if (parts.Length == 2)
            {
                return new EdgeSelector.Between(
                    ParseFaceSelector(parts[0], line), ParseFaceSelector(parts[1], line));
            }
        }

        if (low.StartsWith("between(", StringComparison.Ordinal) && low.EndsWith(')'))
        {
            string[] parts = low[8..^1].Split(',', 2);
            if (parts.Length == 2)
            {
                return new EdgeSelector.Between(
                    ParseFaceSelector(parts[0], line), ParseFaceSelector(parts[1], line));
            }
        }

        return low switch
        {
            "seam" or "cut_rim" or "boolean_seam" or "last_op" => new EdgeSelector.Seam(),
            "vertical" => new EdgeSelector.Vertical(),
            "top_rim" => new EdgeSelector.TopRim(),
            "bottom_rim" => new EdgeSelector.BottomRim(),
            "outer_rim" => new EdgeSelector.OuterRim(),
            "sharp" => new EdgeSelector.Sharp(35.0),
            "all" => new EdgeSelector.All(),
            _ => throw new FormatException($"Line {line}: unknown edge selector '{s}'."),
        };
    }

    internal static FaceSelector ParseFaceSelector(string s, int line) => s.Trim().ToLowerInvariant() switch
    {
        "all" => new FaceSelector.All(),
        "top" => new FaceSelector.Top(),
        "bottom" => new FaceSelector.Bottom(),
        "front" => new FaceSelector.Front(),
        "back" => new FaceSelector.Back(),
        "left" => new FaceSelector.Left(),
        "right" => new FaceSelector.Right(),
        "sides" => new FaceSelector.Sides(),
        var tag => new FaceSelector.Tag(tag),
    };

    private static double ParseNum(string s, int line)
    {
        if (TryParseNum(s, out double val)) return val;
        throw new FormatException($"Line {line}: expected number, got '{s}'.");
    }

    private static bool TryParseNum(string s, out double value)
    {
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        int slash = s.IndexOf('/');
        if (slash > 0 &&
            double.TryParse(s.AsSpan(0, slash), NumberStyles.Float, CultureInfo.InvariantCulture, out double a) &&
            double.TryParse(s.AsSpan(slash + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double b) &&
            Math.Abs(b) > 1e-15)
        {
            value = a / b;
            return true;
        }

        int star = s.IndexOf('*');
        if (star > 0 &&
            double.TryParse(s.AsSpan(0, star), NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
            double.TryParse(s.AsSpan(star + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double y))
        {
            value = x * y;
            return true;
        }

        value = 0.0;
        return false;
    }

    private static void RequireCount(string[] tok, int min, int line)
    {
        if (tok.Length < min)
        {
            throw new FormatException($"Line {line}: '{tok[0]}' expects at least {min - 1} argument(s).");
        }
    }
}

