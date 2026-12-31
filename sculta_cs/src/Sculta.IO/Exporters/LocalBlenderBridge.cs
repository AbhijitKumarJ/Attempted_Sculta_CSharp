using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Sculta.IO.Exporters;

public sealed class LocalBlenderBridge : IBlenderBridge
{
    private const int DefaultTimeoutSeconds = 120;
    private static long s_sequence;

    public void ExportBlendFromGlb(byte[] glbBytes, string outputBlendPath) =>
        ExportBlendFromGlbAsync(glbBytes, outputBlendPath, CancellationToken.None).GetAwaiter().GetResult();

    public async Task ExportBlendFromGlbAsync(
        byte[] glbBytes,
        string outputBlendPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(glbBytes);
        if (string.IsNullOrWhiteSpace(outputBlendPath))
        {
            throw new ArgumentException("Output .blend path must not be empty.", nameof(outputBlendPath));
        }

        string blenderBin = ResolveBlenderExecutable();
        string absOut = Path.GetFullPath(outputBlendPath);
        string? outDir = Path.GetDirectoryName(absOut);
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
        }

        long seq = Interlocked.Increment(ref s_sequence);
        string tmpGlb = Path.Combine(
            Path.GetTempPath(),
            string.Create(CultureInfo.InvariantCulture, $"sculta_blend_bridge_{Environment.ProcessId}_{seq}.glb"));

        try
        {
            await File.WriteAllBytesAsync(tmpGlb, glbBytes, cancellationToken).ConfigureAwait(false);

            string pyExpr =
                "import bpy; " +
                "bpy.ops.wm.read_factory_settings(use_empty=True); " +
                $"bpy.ops.import_scene.gltf(filepath={JsonEscapeString(tmpGlb)}); " +
                $"bpy.ops.wm.save_as_mainfile(filepath={JsonEscapeString(absOut)})";

            var psi = new ProcessStartInfo
            {
                FileName = blenderBin,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("--background");
            psi.ArgumentList.Add("--factory-startup");
            psi.ArgumentList.Add("--python-expr");
            psi.ArgumentList.Add(pyExpr);

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException($"Failed to launch Blender executable '{blenderBin}'.");

            Task<string> stdOutTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> stdErrTask = proc.StandardError.ReadToEndAsync(cancellationToken);

            TimeSpan timeout = ResolveTimeout();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                TryKill(proc);
                throw new TimeoutException(
                    $"Blender .blend export timed out after {timeout.TotalSeconds:F0}s (set BLENDER_TIMEOUT_SECS to adjust).");
            }

            string stderr = await stdErrTask.ConfigureAwait(false);
            _ = await stdOutTask.ConfigureAwait(false);

            if (proc.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"Blender exited with code {proc.ExitCode}: {stderr.Trim()}");
            }

            if (!File.Exists(absOut))
            {
                throw new InvalidOperationException(
                    $"Blender completed without producing '{absOut}'.");
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tmpGlb))
                {
                    File.Delete(tmpGlb);
                }
            }
            catch (IOException)
            {
                // Best-effort temp cleanup
            }
        }
    }

    private static string ResolveBlenderExecutable()
    {
        string? envBin = Environment.GetEnvironmentVariable("BLENDER_BIN");
        if (!string.IsNullOrWhiteSpace(envBin))
        {
            return envBin.Trim();
        }

        string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "blender.exe" : "blender";
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(dir, exeName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            const string macDefault = "/Applications/Blender.app/Contents/MacOS/Blender";
            if (File.Exists(macDefault))
            {
                return macDefault;
            }
        }

        throw new FileNotFoundException(
            "Blender executable not found. Install Blender on PATH or set BLENDER_BIN to export .blend files.");
    }

    private static TimeSpan ResolveTimeout()
    {
        string? raw = Environment.GetEnvironmentVariable("BLENDER_TIMEOUT_SECS");
        if (!string.IsNullOrWhiteSpace(raw) &&
            int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int secs) &&
            secs > 0)
        {
            return TimeSpan.FromSeconds(secs);
        }

        return TimeSpan.FromSeconds(DefaultTimeoutSeconds);
    }

    private static void TryKill(Process proc)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Already exited
        }
    }

    private static string JsonEscapeString(string value)
    {
        using var ms = new MemoryStream(value.Length + 16);
        using (var writer = new Utf8JsonWriter(ms))
        {
            writer.WriteStringValue(value);
        }

        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }
}

