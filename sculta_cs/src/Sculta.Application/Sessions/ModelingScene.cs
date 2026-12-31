using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using Sculta.Application.Observations;
using Sculta.Application.Policies;
using Sculta.Application.State;
using Sculta.IO.Exporters;
using Sculta.IO.Importers;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Rendering;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.Application.Sessions;

/// <summary>
/// Transactional aggregate root for a Sculta modeling session. All mutations
/// replace an immutable <see cref="SceneSnapshot"/>; failure paths can rewind the
/// complete session state (including checkpoints and undo history) in O(1).
/// </summary>
public sealed class ModelingScene
{
    private readonly KernelServices _kernel;
    private readonly ICraftsmanshipLinter _linter;
    private readonly ISoftwareRenderer _renderer;
    private readonly IBlenderBridge? _blenderBridge;

    private SceneSnapshot _current = SceneSnapshot.Empty;
    private readonly Stack<SceneSnapshot> _undoStack = new();
    private readonly SortedDictionary<string, SceneSnapshot> _checkpoints = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, byte[]> _assets = new(StringComparer.Ordinal);
    private readonly List<string> _queryNotes = [];
    private readonly List<string> _evalWarnings = [];

    public ModelingScene(
        ExecutionPolicy? policy = null,
        KernelServices? kernel = null,
        ICraftsmanshipLinter? linter = null,
        ISoftwareRenderer? renderer = null,
        IBlenderBridge? blenderBridge = null)
    {
        Policy = policy ?? ExecutionPolicy.CreateLocalDefault();
        _kernel = kernel ?? KernelServices.CreateDefault();
        _linter = linter ?? _kernel.Linter;
        _renderer = renderer ?? new SoftwareRenderer();
        _blenderBridge = blenderBridge;
    }

    /// <summary>
    /// Creates a local scene with the default kernel, linter, and renderer. This
    /// overload keeps the constructor signature free of optional kernel/rendering
    /// types so surface layers (CLI, MCP) do not acquire Layer 3/4 references
    /// solely from default-argument metadata.
    /// </summary>
    public ModelingScene(ExecutionPolicy? policy)
        : this(policy, kernel: null, linter: null, renderer: null, blenderBridge: null)
    {
    }

    public ExecutionPolicy Policy { get; }

    public ulong Revision { get; private set; }

    public ulong? LastRenderedRevision { get; private set; }

    public ulong? LastExportedRevision { get; private set; }

    public bool IsStaleSinceRender => LastRenderedRevision is ulong r && r < Revision;

    public bool IsStaleSinceExport => LastExportedRevision is ulong e && e < Revision;

    public LengthUnit Unit
    {
        get => _current.Unit;
        set
        {
            if (_current.Unit != value)
            {
                _current = _current with { Unit = value };
                Revision++;
            }
        }
    }

    public string? LastModifiedPartName => _current.LastModified;

    public IReadOnlyList<string> PartNames => [.. _current.Parts.Keys];

    public int TotalInstanceCount => _current.Instances.Values.Sum(arr => arr.Length);

    public IReadOnlyDictionary<string, double> Scalars => _current.Scalars;

    public IDictionary<string, byte[]> Assets => _assets;

    public KernelServices Kernel => _kernel;

    // -------------------------------------------------------------------------
    // Transactional savepoints & O(1) copy-on-write state control
    // -------------------------------------------------------------------------

    public SceneTransaction BeginTransaction()
    {
        ImmutableSortedDictionary<string, SceneSnapshot> savedCheckpoints =
            _checkpoints.ToImmutableSortedDictionary(StringComparer.Ordinal);

        // Stack<T> enumerates top-to-bottom; the abort path replays it in reverse.
        ImmutableArray<SceneSnapshot> savedUndo = [.. _undoStack];
        return new SceneTransaction(_current, Revision, savedCheckpoints, savedUndo);
    }

    public void CommitTransaction(SceneTransaction tx)
    {
        ArgumentNullException.ThrowIfNull(tx);
        if (!ReferenceEquals(tx.PreSnapshot, _current))
        {
            _undoStack.Push(tx.PreSnapshot);
        }
    }

    public void AbortTransaction(SceneTransaction tx)
    {
        ArgumentNullException.ThrowIfNull(tx);
        _current = tx.PreSnapshot;
        Revision = tx.PreRevision;

        _checkpoints.Clear();
        foreach (KeyValuePair<string, SceneSnapshot> kv in tx.SavedCheckpoints)
        {
            _checkpoints[kv.Key] = kv.Value;
        }

        _undoStack.Clear();
        for (int i = tx.SavedUndoHistory.Length - 1; i >= 0; i--)
        {
            _undoStack.Push(tx.SavedUndoHistory[i]);
        }

        _queryNotes.Clear();
        _evalWarnings.Clear();
    }

    public void PushUndo() => _undoStack.Push(_current);

    public void Checkpoint(string tag = "default")
    {
        string key = string.IsNullOrWhiteSpace(tag) ? "default" : tag.Trim();
        _checkpoints[key] = _current;
    }

    public void Rollback(string tag = "default")
    {
        string key = string.IsNullOrWhiteSpace(tag) ? "default" : tag.Trim();
        if (!_checkpoints.TryGetValue(key, out SceneSnapshot? target))
        {
            string? hint = ObservationFormatter.SuggestClosest(key, _checkpoints.Keys);
            string available = _checkpoints.Count == 0
                ? "none"
                : string.Join(", ", _checkpoints.Keys);
            string suggestion = hint is not null ? $" — did you mean '{hint}'?" : string.Empty;
            throw SceneException.NotFound(
                $"Unknown checkpoint '{key}'{suggestion} (available: {available}).");
        }

        _undoStack.Push(_current);
        _current = target;
        Revision++; // Monotonic: invalidates renders/exports captured after target state
    }

    public void Undo()
    {
        if (_undoStack.Count == 0)
        {
            throw SceneException.NotFound("Undo stack is empty — nothing to undo.");
        }

        _current = _undoStack.Pop();
        Revision++;
    }

    public void Reset()
    {
        _current = SceneSnapshot.Empty;
        _undoStack.Clear();
        _checkpoints.Clear();
        _queryNotes.Clear();
        _evalWarnings.Clear();
        Revision++;
    }

    // -------------------------------------------------------------------------
    // Staleness & observation channel
    // -------------------------------------------------------------------------

    public void MarkRendered() => LastRenderedRevision = Revision;

    public void MarkExported() => LastExportedRevision = Revision;

    public SceneSyncStatus GetSyncStatus(bool includeWhenFresh = false) => new(
        Revision: Revision,
        StaleRender: IsStaleSinceRender,
        StaleExport: IsStaleSinceExport,
        LastRenderedRevision: LastRenderedRevision,
        LastExportedRevision: LastExportedRevision,
        Text: ObservationFormatter.FormatSyncLine(Revision, LastRenderedRevision, LastExportedRevision, includeWhenFresh));

    public void AddQueryNote(string note)
    {
        if (!string.IsNullOrWhiteSpace(note))
        {
            _queryNotes.Add(note);
        }
    }

    public void AddWarning(string warning)
    {
        if (!string.IsNullOrWhiteSpace(warning))
        {
            _evalWarnings.Add(warning);
        }
    }

    public List<string> TakeNotes()
    {
        var copy = new List<string>(_queryNotes);
        _queryNotes.Clear();
        return copy;
    }

    public List<string> TakeWarnings()
    {
        var copy = new List<string>(_evalWarnings);
        _evalWarnings.Clear();
        return copy;
    }

    public SortedDictionary<string, MeshInvariants> SnapshotInvariantsMap()
    {
        var map = new SortedDictionary<string, MeshInvariants>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, CachedPart> kv in _current.Parts)
        {
            map[kv.Key] = kv.Value.Invariants;
        }

        return map;
    }

    /// <summary>True when the session accepted a Boolean that shifted its tool.</summary>
    public bool BooleanApproximate => _current.BooleanApproximate;

    public Observation Observe(
        double elapsedMs = 0.0,
        IReadOnlyDictionary<string, MeshInvariants>? previousInvariants = null)
    {
        List<string> warnings = [.. _evalWarnings];
        if (BooleanApproximate &&
            !warnings.Any(w => w.Contains(BooleanApproximation.Code, StringComparison.Ordinal)))
        {
            warnings.Add(BooleanApproximation.SceneWarning);
        }

        return ObservationFormatter.FormatScene(
            snapshot: _current,
            revision: Revision,
            sync: GetSyncStatus(includeWhenFresh: false),
            elapsedMs: elapsedMs,
            previousInvariants: previousInvariants,
            queryNotes: _queryNotes,
            evalWarnings: warnings,
            booleanApproximate: BooleanApproximate);
    }

    public string ObservePart(string name)
    {
        CachedPart part = RequireCachedPart(name);
        string? group = _current.PartGroups.GetValueOrDefault(name);
        string text = ObservationFormatter.FormatSinglePart(name, part, group, _current.Unit, GetSyncStatus());
        return text + "\n" + part.Features.Summary(name, _current.Unit);
    }

    /// <summary>Lazily compiled geometric facts for one named part.</summary>
    public bool TryGetPartFeatures(string name, out MeshFeatures? features)
    {
        if (_current.Parts.TryGetValue(name, out CachedPart? part))
        {
            features = part.Features;
            return true;
        }
        features = null;
        return false;
    }

    // -------------------------------------------------------------------------
    // Scalars, groups, instances & part mutation (with strict manifold gate)
    // -------------------------------------------------------------------------

    public uint NextOpId()
    {
        uint next = _current.OpCounter + 1;
        _current = _current with { OpCounter = next };
        return next;
    }

    public void SetScalar(string name, double value)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Scalar name must not be empty.", nameof(name));
        }

        if (!double.IsFinite(value))
        {
            throw SceneException.InvariantViolation($"Scalar '{name}' must be a finite number.");
        }

        _current = _current with { Scalars = _current.Scalars.SetItem(name, value) };
        Revision++;
    }

    public bool TryGetScalar(string name, out double value) =>
        _current.Scalars.TryGetValue(name, out value);

    public void ClearScalars()
    {
        if (_current.Scalars.Count > 0)
        {
            _current = _current with
            {
                Scalars = ImmutableSortedDictionary.Create<string, double>(StringComparer.Ordinal),
            };
            Revision++;
        }
    }

    public void SetPartGroup(string partName, string? groupPath)
    {
        _ = RequireCachedPart(partName);
        ImmutableSortedDictionary<string, string> nextGroups = string.IsNullOrWhiteSpace(groupPath)
            ? _current.PartGroups.Remove(partName)
            : _current.PartGroups.SetItem(partName, groupPath.Trim());
        _current = _current with { PartGroups = nextGroups };
        Revision++;
    }

    public string? GetPartGroup(string partName) =>
        _current.PartGroups.GetValueOrDefault(partName);

    public void AddInstance(string prototypeKey, SceneInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (string.IsNullOrWhiteSpace(prototypeKey))
        {
            throw new ArgumentException("Prototype key must not be empty.", nameof(prototypeKey));
        }

        ImmutableArray<SceneInstance> existing = _current.Instances.TryGetValue(prototypeKey, out ImmutableArray<SceneInstance> arr)
            ? arr
            : [];
        _current = _current with { Instances = _current.Instances.SetItem(prototypeKey, existing.Add(instance)) };
        Revision++;
    }

    public bool TryGetPart(string name, out PolyMesh? mesh)
    {
        if (_current.Parts.TryGetValue(name, out CachedPart? cached))
        {
            mesh = cached.Mesh;
            return true;
        }

        mesh = null;
        return false;
    }

    /// <summary>
    /// Reads the cached invariants captured when the part was committed. This
    /// avoids recomputing the half-edge audit for read-only observation paths
    /// such as fuzz invariants and CLI/MCP inspection.
    /// </summary>
    public bool TryGetPartInvariants(string name, out MeshInvariants? invariants)
    {
        if (_current.Parts.TryGetValue(name, out CachedPart? cached))
        {
            invariants = cached.Invariants;
            return true;
        }

        invariants = null;
        return false;
    }

    public PolyMesh GetPart(string name) => RequireCachedPart(name).Mesh;

    public CachedPart GetCachedPart(string name) => RequireCachedPart(name);

    public MeshInvariants PutPart(string name, PolyMesh mesh, string? groupPath = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Part name must not be empty.", nameof(name));
        }

        ArgumentNullException.ThrowIfNull(mesh);

        if (mesh.Faces.Length > Policy.MaxFacesPerPart)
        {
            throw SceneException.PolicyViolation(
                $"Part '{name}' has {mesh.Faces.Length:N0} faces, exceeding MaxFacesPerPart ({Policy.MaxFacesPerPart:N0}).");
        }

        MeshInvariants inv = _kernel.Invariants.Compute(mesh);
        bool approximate = BooleanApproximation.IsApproximate(mesh); // O(1) mesh flag
        if (Policy.StrictManifold)
        {
            ValidateStrictInvariants(name, inv);
            if (approximate && Policy.RejectBooleanNudges)
            {
                // Mirrors Rust's Scene::check_boolean_nudges: a strict session
                // rejects any result that required shifting the tool.
                throw SceneException.InvariantViolation(BooleanApproximation.Warning(null));
            }
        }

        var cached = new CachedPart(mesh, inv, featureExtractor: _kernel.Features);
        ImmutableSortedDictionary<string, string> groups = groupPath is null
            ? _current.PartGroups
            : (string.IsNullOrWhiteSpace(groupPath)
                ? _current.PartGroups.Remove(name)
                : _current.PartGroups.SetItem(name, groupPath.Trim()));

        _current = _current with
        {
            Parts = _current.Parts.SetItem(name, cached),
            PartGroups = groups,
            LastModified = name,
            BooleanApproximate = _current.BooleanApproximate || approximate,
        };
        Revision++;
        return inv;
    }

    public bool DeletePart(string name)
    {
        if (!_current.Parts.ContainsKey(name))
        {
            return false;
        }

        ImmutableSortedDictionary<string, CachedPart> nextParts = _current.Parts.Remove(name);
        ImmutableSortedDictionary<string, string> nextGroups = _current.PartGroups.Remove(name);
        string? nextLast = string.Equals(_current.LastModified, name, StringComparison.Ordinal)
            ? (nextParts.Count > 0 ? nextParts.Keys.Last() : null)
            : _current.LastModified;

        _current = _current with
        {
            Parts = nextParts,
            PartGroups = nextGroups,
            LastModified = nextLast,
        };
        Revision++;
        return true;
    }

    // -------------------------------------------------------------------------
    // High-level modeling, boolean, spatial query & lint operations
    // -------------------------------------------------------------------------

    public MeshInvariants AddBox(string name, double sx, double sy, double sz, Vec3 center = default)
    {
        PolyMesh box = _kernel.Primitives.CreateBox(sx, sy, sz, NextOpId());
        if (center != Vec3.Zero)
        {
            box = box.Translate(center);
        }

        return PutPart(name, box);
    }

    public MeshInvariants AddCylinder(string name, double radius, double height, int segments = 32, Vec3 center = default)
    {
        PolyMesh cylinder = _kernel.Primitives.CreateCylinder(radius, height, segments, NextOpId());
        if (center != Vec3.Zero)
        {
            cylinder = cylinder.Translate(center);
        }

        return PutPart(name, cylinder);
    }

    public MeshInvariants BooleanParts(string targetName, string toolName, BoolOp op, bool keepTool = false)
    {
        PolyMesh target = RequireCachedPart(targetName).Mesh;
        PolyMesh tool = RequireCachedPart(toolName).Mesh;
        PolyMesh result = _kernel.Boolean.Apply(target, tool, op, NextOpId());

        MeshInvariants inv = PutPart(targetName, result);
        if (!keepTool && !string.Equals(targetName, toolName, StringComparison.Ordinal))
        {
            DeletePart(toolName);
        }

        return inv;
    }

    public ClearanceReport MeasureClearance(string partA, string partB, bool recordNote = true)
    {
        PolyMesh a = RequireCachedPart(partA).Mesh;
        PolyMesh b = RequireCachedPart(partB).Mesh;
        ClearanceReport report = _kernel.Spatial.ComputeClearance(a, b);

        if (recordNote)
        {
            AddQueryNote(string.Create(CultureInfo.InvariantCulture,
                $"clearance({partA},{partB}): {(report.Intersecting ? "INTERSECTING" : "clear")} min_dist={report.MinDistance:F5} {_current.Unit.ShortCode}"));
        }

        return report;
    }

    public SectionReport SliceSectionZ(string partName, double z, bool recordNote = true)
    {
        PolyMesh mesh = RequireCachedPart(partName).Mesh;
        SectionReport report = _kernel.Spatial.SliceSectionZ(mesh, z);

        if (recordNote)
        {
            AddQueryNote(string.Create(CultureInfo.InvariantCulture,
                $"section({partName}, z={z:F4}): loops={report.Loops} area={report.Area:F5} perim={report.Perimeter:F5}"));
        }

        return report;
    }

    public LintReport Lint(bool includeRawBox = false) => Lint(includeRawBox, LintProfile.General);

    public LintReport Lint(bool includeRawBox, LintProfile profile)
    {
        var named = new List<(string Name, PolyMesh Mesh, MeshInvariants Invariants)>(_current.Parts.Count);
        foreach (KeyValuePair<string, CachedPart> kv in _current.Parts)
        {
            named.Add((kv.Key, kv.Value.Mesh, kv.Value.Invariants));
        }

        LintOptions options = LintProfiles.ForProfile(profile) with { IncludeRawBox = includeRawBox };
        LintReport report = _linter.Lint(named, options);
        if (named.Count == 0)
        {
            var emptyFindings = report.Findings.ToBuilder();
            emptyFindings.Add(new LintFinding(LintSeverity.Warn, "EMPTY_SCENE", "scene", "no parts or instances to check"));
            report = report with
            {
                Clean = false,
                Findings = emptyFindings.ToImmutable(),
                Text = report.Text + "\nWARN EMPTY_SCENE [scene]: no parts or instances to check",
            };
        }

        if (!BooleanApproximate)
        {
            return report;
        }

        ImmutableArray<LintFinding>.Builder findings = report.Findings.ToBuilder();
        findings.Add(new LintFinding(
            LintSeverity.Warn,
            BooleanApproximation.Code,
            "scene",
            BooleanApproximation.LintMessage));
        string text = report.Text + "\nWARN " + BooleanApproximation.Code + " [scene]: "
            + BooleanApproximation.LintMessage;
        return report with { Clean = false, Findings = findings.ToImmutable(), Text = text };
    }

    // -------------------------------------------------------------------------
    // Sandboxed import, multi-part scene export & studio rendering
    // -------------------------------------------------------------------------

    public MeshInvariants ImportPartFromFile(string name, string path, MeshImportOptions? options = null)
    {
        string resolved = Policy.ResolveAllowedImportPath(path);
        MeshImportOptions opts = (options ?? MeshImportOptions.Default) with
        {
            TargetUnit = _current.Unit,
            OpId = NextOpId(),
        };

        PolyMesh imported = MeshImporter.ImportFromFile(resolved, opts);
        return PutPart(name, imported);
    }

    public MeshInvariants ImportPartFromBytes(string name, ReadOnlySpan<byte> bytes, string format, MeshImportOptions? options = null)
    {
        MeshImportOptions opts = (options ?? MeshImportOptions.Default) with
        {
            TargetUnit = _current.Unit,
            OpId = NextOpId(),
        };

        PolyMesh imported = MeshImporter.ImportBytes(bytes, format, opts);
        return PutPart(name, imported);
    }

    public PolyMesh ResolveTargetMesh(string? partName = null)
    {
        if (!string.IsNullOrWhiteSpace(partName))
        {
            return RequireCachedPart(partName).Mesh;
        }

        if (_current.LastModified is string last && _current.Parts.TryGetValue(last, out CachedPart? lastPart))
        {
            return lastPart.Mesh;
        }

        if (_current.Parts.Count == 1)
        {
            return _current.Parts.Values.First().Mesh;
        }

        throw SceneException.NotFound("Scene has no active part to export.");
    }

    public List<SceneExportNode> BuildSceneExportNodes()
    {
        var nodes = new List<SceneExportNode>(_current.Parts.Count);
        foreach (KeyValuePair<string, CachedPart> kv in _current.Parts)
        {
            nodes.Add(new SceneExportNode(
                Name: kv.Key,
                Mesh: kv.Value.Mesh,
                GroupPath: _current.PartGroups.GetValueOrDefault(kv.Key)));
        }

        foreach (KeyValuePair<string, ImmutableArray<SceneInstance>> kv in _current.Instances)
        {
            foreach (SceneInstance inst in kv.Value)
            {
                nodes.Add(new SceneExportNode(
                    Name: inst.Name,
                    Mesh: inst.Mesh,
                    GroupPath: inst.GroupPath,
                    ExplicitTransform: inst.Transform));
            }
        }

        if (nodes.Count == 0)
        {
            throw SceneException.NotFound("Scene is empty — nothing to export.");
        }

        return nodes;
    }

    public byte[] ExportPartBytes(string format, string? partName = null)
    {
        PolyMesh mesh = ResolveTargetMesh(partName);
        byte[] bytes = MeshExporter.ExportMeshBytes(mesh, format, _current.Unit, BooleanApproximate);
        MarkExported();
        return bytes;
    }

    /// <summary>
    /// Exports the whole scene without exposing IO option types in the
    /// signature, so Layer 5 surfaces do not acquire a Sculta.IO reference.
    /// </summary>
    public byte[] ExportSceneBytes(string format) => ExportSceneBytes(format, null);

    public byte[] ExportSceneBytes(string format, GlbSceneOptions? glbOptions)
    {
        List<SceneExportNode> nodes = BuildSceneExportNodes();
        GlbSceneOptions effective = (glbOptions ?? GlbSceneOptions.Default) with
        {
            BooleanApproximate = BooleanApproximate,
        };
        byte[] bytes = MeshExporter.ExportSceneBytes(nodes, format, _current.Unit, effective);
        MarkExported();
        return bytes;
    }

    public byte[] RenderPngBytes(int size = 512, string view = "quad", bool scene = false, string? partName = null) =>
        RenderPngBytes(size, view, scene, partName, mode: null);

    public byte[] RenderPngBytes(int size, string view, bool scene, string? partName, string? mode)
    {
        string normalizedView = string.IsNullOrWhiteSpace(view) ? "quad" : view.Trim().ToLowerInvariant();
        RenderView renderView = RenderViewExtensions.Parse(normalizedView);
        RenderMode renderMode = ParseRenderMode(mode);
        var opts = PreviewOptions.Default with { Mode = renderMode };
        byte[] png;

        if (scene)
        {
            List<PolyMesh> meshes = [.. _current.Parts.Values.Select(p => p.Mesh)];
            if (meshes.Count == 0)
            {
                throw SceneException.NotFound("Scene is empty — nothing to render.");
            }

            png = _renderer.RenderScenePng(meshes, renderView, size, opts);
        }
        else
        {
            PolyMesh mesh = ResolveTargetMesh(partName);
            png = _renderer.RenderViewPng(mesh, renderView, size, opts);
        }

        MarkRendered();
        return png;
    }

    private static RenderMode ParseRenderMode(string? mode) =>
        (mode ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "" or "shaded" => RenderMode.Shaded,
            "section" => RenderMode.Section,
            "wire" or "wireframe" => RenderMode.Wire,
            "scale" => RenderMode.Scale,
            _ => throw new FormatException($"Unknown render mode '{mode}' (expected shaded|section|wire|scale)."),
        };

    public string RenderBlueprintSvg(bool scene = false, string? partName = null, string? title = null)
    {
        string svg;
        if (scene)
        {
            List<PolyMesh> meshes = [.. _current.Parts.Values.Select(p => p.Mesh)];
            if (meshes.Count == 0)
            {
                throw SceneException.NotFound("Scene is empty — nothing to draw.");
            }

            svg = _renderer.RenderSceneBlueprintSvg(meshes, title ?? "sculta_scene", _current.Unit);
        }
        else
        {
            string resolvedName = partName ?? _current.LastModified ?? "part";
            PolyMesh mesh = ResolveTargetMesh(partName);
            svg = _renderer.RenderBlueprintSvg(mesh, title ?? resolvedName, _current.Unit);
        }

        MarkExported();
        return svg;
    }

    public void ExportToFile(
        string path,
        bool scene = false,
        string? partName = null,
        int pngSize = 512,
        string view = "quad") =>
        ExportToFile(path, scene, partName, pngSize, view, mode: null);

    public void ExportToFile(
        string path,
        bool scene,
        string? partName,
        int pngSize,
        string view,
        string? mode)
    {
        string ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (ext == "png")
        {
            byte[] png = RenderPngBytes(pngSize, view, scene, partName, mode);
            File.WriteAllBytes(path, png);
            return;
        }

        if (ext == "svg")
        {
            string svg = RenderBlueprintSvg(scene, partName);
            File.WriteAllText(path, svg);
            return;
        }

        if (scene)
        {
            List<SceneExportNode> nodes = BuildSceneExportNodes();
            GlbSceneOptions effective = GlbSceneOptions.Default with
            {
                BooleanApproximate = BooleanApproximate,
            };
            MeshExporter.ExportSceneToFile(nodes, path, _current.Unit, effective, _blenderBridge);
            MarkExported();
        }
        else
        {
            PolyMesh mesh = ResolveTargetMesh(partName);
            MeshExporter.ExportMeshToFile(mesh, path, _current.Unit, _blenderBridge, BooleanApproximate);
            MarkExported();
        }
    }

    private CachedPart RequireCachedPart(string name)
    {
        if (_current.Parts.TryGetValue(name, out CachedPart? cached))
        {
            return cached;
        }

        string? hint = ObservationFormatter.SuggestClosest(name, _current.Parts.Keys);
        string available = _current.Parts.Count == 0
            ? "none"
            : string.Join(", ", _current.Parts.Keys);
        string suggestion = hint is not null ? $" — did you mean '{hint}'?" : string.Empty;
        throw SceneException.NotFound($"Unknown part '{name}'{suggestion} (available: {available}).");
    }

    private static void ValidateStrictInvariants(string name, MeshInvariants inv)
    {
        if (inv.NanVerts > 0)
        {
            throw SceneException.InvariantViolation($"Part '{name}' contains non-finite vertex coordinates.");
        }

        if (!inv.Watertight || inv.BoundaryEdges > 0)
        {
            throw SceneException.InvariantViolation(
                $"Part '{name}' is not watertight (boundary_edges={inv.BoundaryEdges}, WT=OPEN).");
        }

        if (inv.NonManifoldEdges > 0 || inv.NonManifoldVerts > 0)
        {
            throw SceneException.InvariantViolation(
                $"Part '{name}' is non-manifold (NM_edges={inv.NonManifoldEdges}, NM_verts={inv.NonManifoldVerts}).");
        }

        if (!inv.ConsistentWinding || inv.Volume <= 1e-12)
        {
            throw SceneException.InvariantViolation(
                string.Create(CultureInfo.InvariantCulture,
                    $"Part '{name}' has invalid orientation or degenerate volume (vol={inv.Volume:E4}, consistent_winding={inv.ConsistentWinding})."));
        }
    }
}
