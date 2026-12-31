using System;
using System.IO;
using Sculta.Application.Policies;
using Xunit;

namespace Sculta.Application.Tests;

public sealed class FsRootsPolicyTests
{
    [Fact]
    public void McpRootArgs_RejectUnknownFlagsAndBlankValues()
    {
        string tmp = Path.GetTempPath();
        Assert.Empty(FsRootsPolicy.ParseMcpRootArgs([], null));
        Assert.Single(FsRootsPolicy.ParseMcpRootArgs(["--root", tmp], null));
        Assert.Equal(2, FsRootsPolicy.ParseMcpRootArgs([$"--root={tmp}", "--root", tmp], null).Count);

        Assert.Throws<ArgumentException>(() => FsRootsPolicy.ParseMcpRootArgs(["--roots", tmp], null));
        Assert.Throws<ArgumentException>(() => FsRootsPolicy.ParseMcpRootArgs(["--root"], null));
        Assert.Throws<ArgumentException>(() => FsRootsPolicy.ParseMcpRootArgs(["--root="], null));
        Assert.Throws<ArgumentException>(() => FsRootsPolicy.ParseMcpRootArgs(["--root", "  "], null));
        Assert.Single(FsRootsPolicy.ParseMcpRootArgs([], tmp));
    }

    [Fact]
    public void ParseRootsFrom_FailsClosedOnMissingOrBlankEntries()
    {
        string tmp = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);
        string sep = Path.PathSeparator.ToString();
        string missing = Path.Combine(tmp, "sculta-no-such-root-folder-" + Guid.NewGuid().ToString("N"));

        Assert.Empty(FsRootsPolicy.ParseRootsFrom([], null));
        Assert.Empty(FsRootsPolicy.ParseRootsFrom([], string.Empty));
        Assert.Single(FsRootsPolicy.ParseRootsFrom(["--root", tmp], null));
        Assert.Single(FsRootsPolicy.ParseRootsFrom([], tmp));

        Assert.Throws<ArgumentException>(() => FsRootsPolicy.ParseRootsFrom(["--root"], null));
        Assert.Throws<ArgumentException>(() => FsRootsPolicy.ParseRootsFrom(["--root", ""], null));
        Assert.Throws<ArgumentException>(() => FsRootsPolicy.ParseRootsFrom(["--root", "   "], null));
        Assert.Throws<ArgumentException>(() => FsRootsPolicy.ParseRootsFrom(["--root="], null));
        Assert.Throws<ArgumentException>(() => FsRootsPolicy.ParseRootsFrom(["--root", missing], null));
        Assert.Throws<ArgumentException>(() => FsRootsPolicy.ParseRootsFrom(["--root", tmp, "--root="], null));
        Assert.Throws<ArgumentException>(() => FsRootsPolicy.ParseRootsFrom([], sep));
        Assert.Throws<ArgumentException>(() => FsRootsPolicy.ParseRootsFrom([], $"{tmp}{sep}"));
        Assert.Throws<ArgumentException>(() => FsRootsPolicy.ParseRootsFrom([], $"{tmp}{sep}{sep}{tmp}"));
        Assert.Throws<ArgumentException>(() => FsRootsPolicy.ParseRootsFrom([], missing));
    }

    [Fact]
    public void CheckInsideRoots_BlocksParentTraversalAndSymlinkEscape()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "sculta-roots-test-" + Guid.NewGuid().ToString("N"));
        string allowed = Path.Combine(baseDir, "allowed");
        string outside = Path.Combine(baseDir, "outside");
        Directory.CreateDirectory(allowed);
        Directory.CreateDirectory(outside);

        try
        {
            string okFile = Path.Combine(allowed, "nested", "part.sculta");
            string escapeDotDot = Path.Combine(allowed, "..", "outside", "secret.sculta");

            var roots = FsRootsPolicy.ParseRootsFrom(["--root", allowed], null);
            string resolved = FsRootsPolicy.CheckInsideRoots(roots, okFile, "output path");
            Assert.StartsWith(roots[0], resolved, StringComparison.Ordinal);

            Assert.Throws<UnauthorizedAccessException>(
                () => FsRootsPolicy.CheckInsideRoots(roots, escapeDotDot, "output path"));

            // Also verify ExecutionPolicy enforces multi-root confinement.
            var policy = new ExecutionPolicy
            {
                AllowFsImport = true,
                FsImportRoots = roots
            };
            Assert.Throws<UnauthorizedAccessException>(() => policy.ResolveAllowedImportPath(escapeDotDot));
            Assert.Equal(resolved, policy.ResolveAllowedImportPath(okFile));

            // Symlink escape (including dangling link target outside root).
            string linkPath = Path.Combine(allowed, "escape_link.sculta");
            string outsideTarget = Path.Combine(outside, "target.sculta");
            try
            {
                File.CreateSymbolicLink(linkPath, outsideTarget);
            }
            catch (IOException)
            {
                // Skip symlink sub-check if the host OS forbids creating symlinks.
                return;
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }

            Assert.Throws<UnauthorizedAccessException>(
                () => FsRootsPolicy.CheckInsideRoots(roots, linkPath, "output path"));
        }
        finally
        {
            try
            {
                Directory.Delete(baseDir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
