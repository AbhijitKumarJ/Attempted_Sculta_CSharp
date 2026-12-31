using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Language;

namespace Sculta.Cad.Params;

/// <summary>Structured metadata for one top-level scalar parameter in a <c>.sculta</c> script.</summary>
public sealed record ParamSpec(
    string Name,
    string Label,
    double Default,
    double Value,
    double? Min,
    double? Max,
    double? Step,
    string? Unit,
    string? Description,
    int Line,
    bool Drifted);

/// <summary>Extracted parameter schema for a <c>.sculta</c> script.</summary>
public sealed record ParamSchema(ImmutableArray<ParamSpec> Params);

/// <summary>Comparison delta between a baseline parameter default and an override value.</summary>
public sealed record ParamDelta(string Name, double Baseline, double Current, double Delta);

/// <summary>Result of evaluating a <c>.sculta</c> script with parameter overrides.</summary>
public sealed record ParamEvalResult(
    ParamSchema Schema,
    string RewrittenScript,
    ModelingScene Scene);

/// <summary>
/// Bidirectional parametric schema extraction, bounded override evaluation, and
/// variant drift detection for <c>.sculta</c> scripts.
/// Port of <c>sculta-cad/src/params.rs</c>.
/// </summary>
public static class ParamSchemaService
{
    public static ParamSchema ExtractParams(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        var builder = ImmutableArray.CreateBuilder<ParamSpec>();
        string[] lines = SplitLines(script);

        for (int idx = 0; idx < lines.Length; idx++)
        {
            int lineNo = idx + 1;
            string rawLine = lines[idx];
            if (rawLine.Length > 0 && (rawLine[0] == ' ' || rawLine[0] == '\t'))
            {
                continue;
            }

            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0 ||
                trimmed.StartsWith("//", StringComparison.Ordinal) ||
                trimmed.StartsWith('#') ||
                trimmed.StartsWith("def ", StringComparison.Ordinal) ||
                trimmed.StartsWith("units(", StringComparison.Ordinal))
            {
                continue;
            }

            (string codePart, string? commentPart) = SplitLineComment(trimmed);
            int eq = codePart.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            string lhs = codePart[..eq];
            string rhs = codePart[(eq + 1)..];
            if (rhs.StartsWith('=') || lhs.EndsWith('!') || lhs.EndsWith('<') || lhs.EndsWith('>'))
            {
                continue;
            }

            string name = lhs.Trim();
            if (!IsPublicParamIdent(name))
            {
                continue;
            }

            string rhsClean = rhs.Trim().TrimEnd(';').Trim();
            if (!double.TryParse(rhsClean, NumberStyles.Float, CultureInfo.InvariantCulture, out double defaultVal) ||
                !double.IsFinite(defaultVal))
            {
                continue;
            }

            CommentAnnotation ann = commentPart is not null ? ParseCommentAnnotation(commentPart) : default;
            double? min;
            double? max;
            double? step;
            if (ann.Min.HasValue && ann.Max.HasValue)
            {
                min = ann.Min;
                max = ann.Max;
                step = ann.Step;
            }
            else
            {
                (double autoLo, double autoHi, double autoStep) = InferDefaultRange(defaultVal);
                min = ann.Min ?? autoLo;
                max = ann.Max ?? autoHi;
                step = ann.Step ?? autoStep;
            }

            string label = !string.IsNullOrEmpty(ann.Description) && ann.Description.Length <= 40
                ? ann.Description
                : HumanizeIdent(name);

            builder.Add(new ParamSpec(
                name,
                label,
                defaultVal,
                defaultVal,
                min,
                max,
                step,
                ann.Unit,
                ann.Description,
                lineNo,
                Drifted: false));
        }

        return new ParamSchema(builder.ToImmutable());
    }

    public static (ParamSchema Schema, string RewrittenScript) ApplyParamOverrides(
        string script,
        IReadOnlyDictionary<string, double> overrides,
        bool enforceBounds = true)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(overrides);

        ParamSchema baseline = ExtractParams(script);
        var specs = new ParamSpec[baseline.Params.Length];
        for (int i = 0; i < specs.Length; i++)
        {
            specs[i] = baseline.Params[i];
        }

        var byLine = new SortedDictionary<int, (string Name, double Value)>();
        var sortedOverrides = new SortedDictionary<string, double>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, double> kv in overrides)
        {
            sortedOverrides[kv.Key] = kv.Value;
        }

        foreach (KeyValuePair<string, double> kv in sortedOverrides)
        {
            string name = kv.Key;
            double val = kv.Value;
            if (!double.IsFinite(val))
            {
                throw CadException.InvalidOption(string.Create(
                    CultureInfo.InvariantCulture,
                    $"parameter '{name}' must be finite, got {val}"));
            }

            int pos = -1;
            for (int i = 0; i < specs.Length; i++)
            {
                if (string.Equals(specs[i].Name, name, StringComparison.Ordinal))
                {
                    pos = i;
                    break;
                }
            }

            if (pos < 0)
            {
                string known = specs.Length == 0
                    ? "none"
                    : string.Join(", ", Array.ConvertAll(specs, static s => s.Name));
                throw CadException.InvalidOption($"unknown parameter '{name}' (available: {known})");
            }

            ParamSpec spec = specs[pos];
            if (enforceBounds)
            {
                if (spec.Min.HasValue && val < spec.Min.Value - 1e-9)
                {
                    throw CadException.InvalidOption(string.Create(
                        CultureInfo.InvariantCulture,
                        $"parameter '{name}' value {val} is below min {spec.Min.Value}"));
                }

                if (spec.Max.HasValue && val > spec.Max.Value + 1e-9)
                {
                    throw CadException.InvalidOption(string.Create(
                        CultureInfo.InvariantCulture,
                        $"parameter '{name}' value {val} exceeds max {spec.Max.Value}"));
                }
            }

            bool drifted = Math.Abs(val - spec.Default) > 1e-9;
            specs[pos] = spec with { Value = val, Drifted = drifted };
            byLine[spec.Line] = (spec.Name, val);
        }

        string[] lines = SplitLines(script);
        var outLines = new string[lines.Length];
        for (int idx = 0; idx < lines.Length; idx++)
        {
            int lineNo = idx + 1;
            if (byLine.TryGetValue(lineNo, out (string Name, double Value) entry))
            {
                (_, string? comment) = SplitLineComment(lines[idx]);
                string formatted = FormatScalar(entry.Value);
                outLines[idx] = comment is not null
                    ? $"{entry.Name} = {formatted}  # {comment}"
                    : $"{entry.Name} = {formatted}";
            }
            else
            {
                outLines[idx] = lines[idx];
            }
        }

        string rewritten = string.Join("\n", outLines);
        if (script.EndsWith('\n'))
        {
            rewritten += "\n";
        }

        return (new ParamSchema(ImmutableArray.Create(specs)), rewritten);
    }

    public static ParamEvalResult EvalWithParams(
        string script,
        IReadOnlyDictionary<string, double> overrides,
        bool enforceBounds = true,
        bool strictManifold = false,
        IReadOnlyList<string>? roots = null)
    {
        (ParamSchema schema, string rewritten) = ApplyParamOverrides(script, overrides, enforceBounds);
        var policy = new ExecutionPolicy
        {
            StrictManifold = strictManifold,
            FsImportRoots = roots is { Count: > 0 } ? ImmutableArray.CreateRange(roots) : ImmutableArray<string>.Empty,
        };
        var scene = new ModelingScene(policy);
        var obs = ScriptEvaluator.Evaluate(scene, rewritten, Dialect.Pipe, strictOverride: strictManifold);
        if (!obs.Ok)
        {
            throw CadException.Language(obs.Text);
        }

        if (scene.PartNames.Count == 0)
        {
            throw CadException.InvalidGeometry("Sculta-Pipe script produced no parts");
        }

        return new ParamEvalResult(schema, rewritten, scene);
    }

    public static ImmutableArray<ParamDelta> DiffParams(
        ParamSchema baseline,
        IReadOnlyDictionary<string, double> overrides)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(overrides);

        var deltas = ImmutableArray.CreateBuilder<ParamDelta>();
        foreach (ParamSpec p in baseline.Params)
        {
            if (overrides.TryGetValue(p.Name, out double cur) && Math.Abs(cur - p.Default) > 1e-9)
            {
                deltas.Add(new ParamDelta(p.Name, p.Default, cur, cur - p.Default));
            }
        }

        return deltas.ToImmutable();
    }

    private struct CommentAnnotation
    {
        public double? Min;
        public double? Max;
        public double? Step;
        public string? Unit;
        public string? Description;
    }

    private static CommentAnnotation ParseCommentAnnotation(string comment)
    {
        CommentAnnotation ann = default;
        string trimmed = comment.Trim();
        string rest = trimmed;

        if (trimmed.StartsWith('['))
        {
            int close = trimmed.IndexOf(']');
            if (close > 0)
            {
                string bracket = trimmed[1..close];
                foreach (string rawPart in bracket.Split(','))
                {
                    string p = rawPart.Trim();
                    int dots = p.IndexOf("..", StringComparison.Ordinal);
                    if (dots >= 0)
                    {
                        if (double.TryParse(p[..dots].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lo))
                        {
                            ann.Min = lo;
                        }

                        if (double.TryParse(p[(dots + 2)..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double hi))
                        {
                            ann.Max = hi;
                        }
                    }
                    else if (p.StartsWith("step=", StringComparison.Ordinal))
                    {
                        if (double.TryParse(p["step=".Length..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double st))
                        {
                            ann.Step = st;
                        }
                    }
                }

                rest = trimmed[(close + 1)..].Trim();
            }
        }

        if (rest.Length > 0)
        {
            int colon = rest.IndexOf(':');
            if (colon > 0)
            {
                string u = rest[..colon].Trim();
                if (u is "mm" or "cm" or "m" or "in" or "deg" or "rad" or "%" or "count" or "kg" or "N")
                {
                    ann.Unit = u;
                    string d = rest[(colon + 1)..].Trim();
                    if (d.Length > 0)
                    {
                        ann.Description = d;
                    }

                    return ann;
                }
            }

            ann.Description = rest;
        }

        return ann;
    }

    private static (string Code, string? Comment) SplitLineComment(string line)
    {
        int hash = line.IndexOf('#');
        if (hash >= 0)
        {
            return (line[..hash], line[(hash + 1)..].Trim());
        }

        int slash = line.IndexOf("//", StringComparison.Ordinal);
        if (slash >= 0)
        {
            return (line[..slash], line[(slash + 2)..].Trim());
        }

        return (line, null);
    }

    private static bool IsPublicParamIdent(string s)
    {
        if (s.Length == 0 || !char.IsAsciiLetter(s[0]))
        {
            return false;
        }

        for (int i = 1; i < s.Length; i++)
        {
            char c = s[i];
            if (!char.IsAsciiLetterOrDigit(c) && c != '_')
            {
                return false;
            }
        }

        return true;
    }

    private static string HumanizeIdent(string ident)
    {
        var sb = new StringBuilder(ident.Length);
        bool firstWord = true;
        foreach (string part in ident.Split('_', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!firstWord)
            {
                sb.Append(' ');
            }

            firstWord = false;
            sb.Append(char.ToUpperInvariant(part[0]));
            if (part.Length > 1)
            {
                sb.Append(part.AsSpan(1));
            }
        }

        return sb.ToString();
    }

    private static (double Lo, double Hi, double Step) InferDefaultRange(double v)
    {
        bool isInt = Math.Abs(v - Math.Round(v)) < 1e-9;
        if (v > 0.0)
        {
            double lo = isInt ? Math.Max(1.0, Math.Floor(v * 0.25)) : Math.Round(v * 0.25 * 10.0) / 10.0;
            double hi = isInt ? Math.Max(v + 2.0, Math.Ceiling(v * 3.0)) : Math.Round(v * 3.0 * 10.0) / 10.0;
            double step = isInt ? 1.0 : (v >= 10.0 ? 0.5 : 0.1);
            return (lo, hi, step);
        }

        if (v < 0.0)
        {
            double span = Math.Max(1.0, Math.Abs(v));
            return (-span * 3.0, span * 3.0, isInt ? 1.0 : 0.5);
        }

        return (-10.0, 10.0, 0.5);
    }

    private static string FormatScalar(double v)
    {
        if (Math.Abs(v - Math.Round(v)) < 1e-9 && Math.Abs(v) < 1e12)
        {
            return ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
        }

        string s = v.ToString("F6", CultureInfo.InvariantCulture);
        return s.TrimEnd('0').TrimEnd('.');
    }

    private static string[] SplitLines(string text)
    {
        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (normalized.EndsWith('\n'))
        {
            normalized = normalized[..^1];
        }

        return normalized.Length == 0 ? [] : normalized.Split('\n');
    }
}
