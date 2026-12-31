using System;
using System.Collections.Generic;
using System.IO;

namespace Sculta.Application.Policies;

/// <summary>
/// Opt-in file-access roots shared by the MCP servers (<c>sculta-mcp</c>,
/// <c>sculta-print --mcp</c>, <c>sculta-cad --mcp</c>): <c>--root DIR</c>
/// (repeatable) or <c>SCULTA_MCP_ROOT=DIR[:DIR]</c>.
///
/// An empty root list means unrestricted. With roots set, every path is
/// resolved through symlinks (including dangling links) and <c>..</c> before
/// comparison so neither existing nor newly-created files can escape a root.
/// Port of <c>sculta-core/src/fs_roots.rs</c>.
/// </summary>
public static class FsRootsPolicy
{
    public const string RootEnv = "SCULTA_MCP_ROOT";
    private const int MaxSymlinkHops = 40;

    /// <summary>
    /// Resolves symlinks (including dangling links) on <paramref name="path"/>
    /// and its ancestors, then collapses <c>.</c> and <c>..</c> in the
    /// not-yet-existing tail.
    /// </summary>
    public static string CanonicalPath(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        string abs = Path.IsPathRooted(path)
            ? path
            : Path.Combine(Environment.CurrentDirectory, path);

        for (int hop = 0; hop < MaxSymlinkHops; hop++)
        {
            string cur = abs;
            var tail = new List<string>();
            bool resolvedNext = false;

            while (true)
            {
                if (TryCanonicalizeExisting(cur, out string? real) && real is not null)
                {
                    string joined = real;
                    for (int i = tail.Count - 1; i >= 0; i--)
                    {
                        joined = Path.Combine(joined, tail[i]);
                    }

                    return NormalizeLexically(joined);
                }

                if (TryReadSymlinkTarget(cur, out string? target) && target is not null)
                {
                    string next = Path.IsPathRooted(target)
                        ? target
                        : Path.Combine(Path.GetDirectoryName(cur) ?? string.Empty, target);

                    for (int i = tail.Count - 1; i >= 0; i--)
                    {
                        next = Path.Combine(next, tail[i]);
                    }

                    abs = NormalizeLexically(next);
                    resolvedNext = true;
                    break;
                }

                string? parent = Path.GetDirectoryName(cur);
                string name = Path.GetFileName(cur);
                if (parent is null || string.Equals(parent, cur, StringComparison.Ordinal))
                {
                    return NormalizeLexically(abs);
                }

                if (!string.IsNullOrEmpty(name) && !string.Equals(name, ".", StringComparison.Ordinal))
                {
                    tail.Add(name);
                }

                cur = parent;
            }

            if (!resolvedNext)
            {
                break;
            }
        }

        throw new UnauthorizedAccessException(
            $"path '{path}' exceeds symlink resolution limit");
    }

    /// <summary>
    /// Collapses <c>.</c> and <c>..</c> segments lexically without touching the
    /// filesystem.
    /// </summary>
    public static string NormalizeLexically(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        string root = Path.GetPathRoot(path) ?? string.Empty;
        string rest = path[root.Length..];
        string[] rawParts = rest.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        var stack = new List<string>(rawParts.Length);
        for (int i = 0; i < rawParts.Length; i++)
        {
            string part = rawParts[i];
            if (string.Equals(part, ".", StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(part, "..", StringComparison.Ordinal))
            {
                if (stack.Count > 0 && !string.Equals(stack[^1], "..", StringComparison.Ordinal))
                {
                    stack.RemoveAt(stack.Count - 1);
                }
                else if (string.IsNullOrEmpty(root))
                {
                    stack.Add("..");
                }

                continue;
            }

            stack.Add(part);
        }

        string combined = string.Join(Path.DirectorySeparatorChar, stack);
        if (string.IsNullOrEmpty(root))
        {
            return combined;
        }

        return string.IsNullOrEmpty(combined)
            ? root
            : root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
              + Path.DirectorySeparatorChar
              + combined;
    }

    /// <summary>
    /// Collects roots from <c>--root DIR</c> / <c>--root=DIR</c> arguments
    /// (other arguments are skipped) plus <paramref name="envRoot"/>. Fails
    /// closed on bare <c>--root</c>, blank values, blank path-list entries, or
    /// non-existent folders.
    /// </summary>
    public static IReadOnlyList<string> ParseRootsFrom(
        IReadOnlyList<string> args,
        string? envRoot)
    {
        ArgumentNullException.ThrowIfNull(args);

        var raw = new List<string>();
        for (int i = 0; i < args.Count; i++)
        {
            string s = args[i];
            if (string.Equals(s, "--root", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Count)
                {
                    throw new ArgumentException("--root needs a folder");
                }

                raw.Add(args[++i]);
            }
            else if (s.StartsWith("--root=", StringComparison.Ordinal))
            {
                raw.Add(s["--root=".Length..]);
            }
        }

        if (!string.IsNullOrEmpty(envRoot))
        {
            string[] pieces = envRoot.Split(Path.PathSeparator, StringSplitOptions.None);
            for (int i = 0; i < pieces.Length; i++)
            {
                raw.Add(pieces[i]);
            }
        }

        var result = new List<string>(raw.Count);
        for (int i = 0; i < raw.Count; i++)
        {
            string dir = raw[i].Trim();
            if (dir.Length == 0 || !Directory.Exists(dir))
            {
                throw new ArgumentException($"--root '{dir}' is not a folder");
            }

            try
            {
                result.Add(CanonicalPath(dir));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ArgumentException($"--root '{dir}' cannot be resolved: {ex.Message}", ex);
            }
        }

        return result;
    }

    /// <summary>
    /// Parses arguments following <c>--mcp</c> for <c>sculta-print</c> and
    /// <c>sculta-cad</c>: only <c>--root DIR</c> and <c>--root=DIR</c> are
    /// accepted so typos fail loudly instead of starting an unrestricted server.
    /// </summary>
    public static IReadOnlyList<string> ParseMcpRootArgs(
        IReadOnlyList<string> args,
        string? envRoot)
    {
        ArgumentNullException.ThrowIfNull(args);

        for (int i = 0; i < args.Count; i++)
        {
            string s = args[i];
            if (string.Equals(s, "--root", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Count || string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    throw new ArgumentException("--root needs a folder");
                }

                i++;
            }
            else if (s.StartsWith("--root=", StringComparison.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(s["--root=".Length..]))
                {
                    throw new ArgumentException("--root needs a folder");
                }
            }
            else
            {
                throw new ArgumentException($"--mcp only accepts --root DIR (got '{s}')");
            }
        }

        return ParseRootsFrom(args, envRoot);
    }

    /// <summary>
    /// Refuses <paramref name="path"/> when <paramref name="roots"/> is
    /// non-empty and the canonical path does not reside inside any root.
    /// </summary>
    public static string CheckInsideRoots(
        IReadOnlyList<string> roots,
        string path,
        string what)
    {
        ArgumentNullException.ThrowIfNull(roots);

        if (roots.Count == 0)
        {
            return CanonicalPath(path);
        }

        string real = CanonicalPath(path);
        StringComparison cmp = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        for (int i = 0; i < roots.Count; i++)
        {
            string root = roots[i];
            string normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(real, normalizedRoot, cmp))
            {
                return real;
            }

            string prefix = normalizedRoot.Length == 0
                ? Path.DirectorySeparatorChar.ToString()
                : normalizedRoot + Path.DirectorySeparatorChar;

            if (real.StartsWith(prefix, cmp))
            {
                return real;
            }
        }

        throw new UnauthorizedAccessException(
            $"{what} '{path}' is outside the allowed --root folder(s): {string.Join(", ", roots)}");
    }

    private static bool TryCanonicalizeExisting(string path, out string? resolved)
    {
        resolved = null;
        try
        {
            FileAttributes attrs;
            try
            {
                attrs = File.GetAttributes(path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
            {
                return false;
            }

            FileSystemInfo info = (attrs & FileAttributes.Directory) != 0
                ? new DirectoryInfo(path)
                : new FileInfo(path);

            FileSystemInfo? target = info.ResolveLinkTarget(returnFinalTarget: true);
            if (target is not null)
            {
                if (!target.Exists)
                {
                    return false;
                }

                resolved = Path.GetFullPath(target.FullName);
                return true;
            }

            if (!info.Exists)
            {
                return false;
            }

            resolved = Path.GetFullPath(info.FullName);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryReadSymlinkTarget(string path, out string? target)
    {
        target = null;
        try
        {
            var fileInfo = new FileInfo(path);
            if (fileInfo.LinkTarget is not null)
            {
                target = fileInfo.LinkTarget;
                return true;
            }

            var dirInfo = new DirectoryInfo(path);
            if (dirInfo.LinkTarget is not null)
            {
                target = dirInfo.LinkTarget;
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }
}
