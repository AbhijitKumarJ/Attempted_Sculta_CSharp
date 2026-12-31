using System;

namespace Sculta.Application.Sessions;

public enum SceneErrorKind : byte
{
    General = 0,
    NotFound = 1,
    InvariantViolation = 2,
    PolicyViolation = 3,
}

public sealed class SceneException : Exception
{
    public SceneException(SceneErrorKind kind, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
    }

    public SceneErrorKind Kind { get; }

    public static SceneException InvariantViolation(string message) =>
        new(SceneErrorKind.InvariantViolation, message);

    public static SceneException NotFound(string message) =>
        new(SceneErrorKind.NotFound, message);

    public static SceneException PolicyViolation(string message) =>
        new(SceneErrorKind.PolicyViolation, message);
}
