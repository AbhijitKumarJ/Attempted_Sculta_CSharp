using System;

namespace Sculta.Addons.Print;

/// <summary>
/// Structured addon error taxonomy. Mirrors the Rust <c>PrintError</c>
/// variants so a future CLI/MCP surface can map failures to deterministic
/// exit codes and JSON-RPC errors.
/// </summary>
public enum PrintErrorKind
{
    UnknownPrinter,
    UnknownMaterial,
    UnknownHeatInsert,
    InvalidUnit,
    InvalidOption,
    InvalidMesh,
    Render,
    Export,
    Scene,
    Language,
    Io,
}

public sealed class PrintException : Exception
{
    public PrintException(PrintErrorKind kind, string message, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
    }

    public PrintErrorKind Kind { get; }

    public static PrintException UnknownPrinter(string id) =>
        new(PrintErrorKind.UnknownPrinter, $"Unknown printer profile '{id}'.");

    public static PrintException UnknownMaterial(string id) =>
        new(PrintErrorKind.UnknownMaterial, $"Unknown material profile '{id}'.");

    public static PrintException UnknownHeatInsert(string id) =>
        new(PrintErrorKind.UnknownHeatInsert, $"Unknown heat-set insert spec '{id}'.");

    public static PrintException InvalidUnit(string detail) =>
        new(PrintErrorKind.InvalidUnit, $"Invalid unit or scale: {detail}");

    public static PrintException InvalidMesh(string detail) =>
        new(PrintErrorKind.InvalidMesh, $"Invalid or empty mesh: {detail}");
}
