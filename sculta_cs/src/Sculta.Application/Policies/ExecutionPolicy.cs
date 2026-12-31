using System;
using System.Collections.Generic;
using System.IO;
using Sculta.IO.Importers;

namespace Sculta.Application.Policies;

/// <summary>
/// Runtime guardrails shared by the CLI, HTTP, MCP, and WASM surfaces. The
/// defaults mirror a trusted local session; hardened surfaces start from
/// <see cref="CreateSandboxedServer"/> or <see cref="CreateWasmDefault"/>.
/// </summary>
public sealed class ExecutionPolicy
{
    private int _maxFacesPerPart = ImportLimits.MaxImportFaces;
    private int _maxStatements = 4_096;

    public bool StrictManifold { get; set; } = true;

    /// <summary>
    /// Reject a Boolean result that required shifting its tool. Upstream
    /// enables this with strict mode; staged off here until the localized CSG
    /// work package removes the C# kernel's remaining perturbation retries.
    /// </summary>
    public bool RejectBooleanNudges { get; set; }

    public bool AllowFsImport { get; set; } = true;

    public string? FsImportRoot { get; set; }

    /// <summary>
    /// Optional canonicalized multi-root confinement list populated from
    /// <c>--root DIR</c> / <c>SCULTA_MCP_ROOT</c> via <see cref="FsRootsPolicy"/>.
    /// </summary>
    public IReadOnlyList<string> FsImportRoots { get; set; } = Array.Empty<string>();

    public int MaxFacesPerPart
    {
        get => _maxFacesPerPart;
        set => _maxFacesPerPart = value > 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), "MaxFacesPerPart must be positive.");
    }

    public int MaxStatements
    {
        get => _maxStatements;
        set => _maxStatements = value > 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), "MaxStatements must be positive.");
    }

    public static ExecutionPolicy CreateLocalDefault() => new()
    {
        StrictManifold = true,
        AllowFsImport = true,
        FsImportRoot = null,
        MaxFacesPerPart = ImportLimits.MaxImportFaces,
        MaxStatements = 4_096,
        RejectBooleanNudges = false,
    };

    public static ExecutionPolicy CreateSandboxedServer() => new()
    {
        StrictManifold = true,
        AllowFsImport = false,
        FsImportRoot = null,
        MaxFacesPerPart = ImportLimits.MaxImportFaces,
        MaxStatements = 1_024,
    };

    public static ExecutionPolicy CreateWasmDefault() => new()
    {
        StrictManifold = true,
        AllowFsImport = false,
        FsImportRoot = null,
        MaxFacesPerPart = ImportLimits.MaxImportFaces,
        MaxStatements = 4_096,
    };

    public ExecutionPolicy Clone() => new()
    {
        StrictManifold = StrictManifold,
        RejectBooleanNudges = RejectBooleanNudges,
        AllowFsImport = AllowFsImport,
        FsImportRoot = FsImportRoot,
        FsImportRoots = FsImportRoots.Count == 0 ? Array.Empty<string>() : [.. FsImportRoots],
        MaxFacesPerPart = MaxFacesPerPart,
        MaxStatements = MaxStatements,
    };

    /// <summary>
    /// Validates filesystem import permission and prevents symlink / <c>..</c>
    /// traversal outside <see cref="FsImportRoots"/> or <see cref="FsImportRoot"/>
    /// when configured.
    /// </summary>
    public string ResolveAllowedImportPath(string requestedPath)
    {
        if (!AllowFsImport)
        {
            throw new UnauthorizedAccessException(
                "Filesystem mesh imports are disabled by ExecutionPolicy (AllowFsImport=false).");
        }

        if (string.IsNullOrWhiteSpace(requestedPath))
        {
            throw new ArgumentException("Import path must not be empty.", nameof(requestedPath));
        }

        if (FsImportRoots.Count > 0)
        {
            return FsRootsPolicy.CheckInsideRoots(FsImportRoots, requestedPath, "input path");
        }

        if (!string.IsNullOrWhiteSpace(FsImportRoot))
        {
            string canonicalRoot = FsRootsPolicy.CanonicalPath(FsImportRoot);
            string canonicalTarget = FsRootsPolicy.CanonicalPath(requestedPath);
            string normalizedRoot = canonicalRoot
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            StringComparison cmp = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            if (!canonicalTarget.StartsWith(normalizedRoot, cmp))
            {
                throw new UnauthorizedAccessException(
                    $"Import path '{requestedPath}' escapes allowed directory '{FsImportRoot}'.");
            }

            return canonicalTarget;
        }

        return FsRootsPolicy.CanonicalPath(requestedPath);
    }
}
