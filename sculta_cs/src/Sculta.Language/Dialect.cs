using System;

namespace Sculta.Language;

public enum Dialect : byte
{
    Pipe = 0,
    Compact = 1,
}

public static class DialectParser
{
    public static Dialect Parse(string? value) =>
        (value ?? "pipe").Trim().ToLowerInvariant() switch
        {
            "" or "pipe" or "sculta-pipe" or "a" or "default" => Dialect.Pipe,
            "compact" or "dsl" or "sculta-dsl" or "b" => Dialect.Compact,
            var other => throw new ArgumentException(
                $"Unknown dialect '{other}' (valid: pipe, compact).", nameof(value)),
        };
}

