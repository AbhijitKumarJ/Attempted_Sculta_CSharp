using System;

namespace Sculta.Cad;

public enum CadErrorKind
{
    StepParse,
    Nurbs,
    InvalidOption,
    InvalidFit,
    InvalidGeometry,
    Export,
    Scene,
    Language,
    Io,
}

public sealed class CadException : Exception
{
    public CadErrorKind Kind { get; }

    public CadException(CadErrorKind kind, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
    }

    public static CadException StepParse(string message, Exception? inner = null) =>
        new(CadErrorKind.StepParse, message, inner);

    public static CadException Nurbs(string message) =>
        new(CadErrorKind.Nurbs, message);

    public static CadException InvalidOption(string message) =>
        new(CadErrorKind.InvalidOption, message);

    public static CadException InvalidFit(string message) =>
        new(CadErrorKind.InvalidFit, message);

    public static CadException InvalidGeometry(string message) =>
        new(CadErrorKind.InvalidGeometry, message);

    public static CadException Export(string message, Exception? inner = null) =>
        new(CadErrorKind.Export, message, inner);

    public static CadException Language(string message, Exception? inner = null) =>
        new(CadErrorKind.Language, message, inner);

    public static CadException Io(string message, Exception? inner = null) =>
        new(CadErrorKind.Io, message, inner);
}
