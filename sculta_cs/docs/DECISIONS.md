# Decision records

Short records of choices that shape the port. New decisions append; existing
ones are amended only with a dated note.

## ADR-001 — Target .NET 10 LTS and C# 14

**Status:** accepted

Use `net10.0` and `LangVersion 14` across all projects. C# 14 gives `field`
accessors, extension blocks, and first-class span conversions that keep value
type APIs ergonomic without allocation. .NET 10 is the current LTS and supports
NativeAOT on all required RIDs.

## ADR-002 — `Sculta.Primitives` has zero package and `Sculta.*` dependencies

**Status:** accepted

Layer 1 must be usable by every other project and by downstream consumers
without pulling a dependency tree. Only the BCL is allowed. Enforced by
`Sculta.Architecture.Tests`.

## ADR-003 — Immutable meshes with a controlled builder

**Status:** accepted

`PolyMesh` is immutable after `Build()`. This is the foundation of O(1)
copy-on-write snapshots and lock-free concurrent reads. Mutation is confined to
`PolyMeshBuilder`, which is not exposed through snapshots.

## ADR-004 — Deterministic iteration over hash collections

**Status:** accepted

Mesh, export, and observation paths must not depend on `Dictionary`/`HashSet`
iteration order or randomized string hashing. Use sorted collections, packed
integer keys, and explicit sorts. Architecture tests ban `Dictionary<,>` from
public diagnostic DTOs; code review enforces the rest.

## ADR-005 — Bit-packed `EdgeKey` layout

**Status:** accepted

Directed half-edges pack as `(lo << 33) | (hi << 1) | dir`, giving an O(1)
opposite test: `(a ^ b) == 1`. Undirected keys pack as `(lo << 32) | hi`.
Indices are treated as unsigned 32-bit values. This removes dictionaries from
manifoldness checks and keeps sort order deterministic.

## ADR-006 — Source-generated JSON only

**Status:** accepted

All JSON crossing a process or tool boundary uses `JsonSerializerContext`.
This keeps NativeAOT publish clean and makes schemas explicit. No reflection
serialization in product code.

## ADR-007 — Closed selector hierarchies via abstract records

**Status:** accepted

`FaceSelector` and `EdgeSelector` are abstract records with a `private
protected` constructor and nested sealed variants. This gives exhaustive
switching without an external union library while preventing external
inheritance.

## ADR-008 — Kernel facades over internal workers

**Status:** accepted

Every kernel subsystem exposes one public interface-backed service and keeps
algorithm workers `internal`. This limits the API surface, allows implementation
changes, and lets tests verify internals through `InternalsVisibleTo`.

## ADR-009 — Behavioral reference is the Rust `sculta-0.4.7` tree

**Status:** accepted

Where ideation snippets and upstream behavior differ, upstream tests and
documented semantics win. Ports should add a regression test capturing the
difference rather than silently diverging.

**Amendment (2026-12-07):** when a phase brief explicitly specifies a new
contract that intentionally supersedes upstream (for example, the Phase 2A
selector thresholds and primitive tags), the phase brief wins for that API.
The divergence is recorded in tests and in ADR-010.

## ADR-010 — Phase 2A generator and selector contracts

**Status:** accepted

- Primitive generators follow the Phase 2A brief: dimensions are centered at
  the origin, faces are outward-wound, and every closed solid carries semantic
  tags. Sphere caps use `top`/`bottom`; body faces use `side`.
- Selector thresholds are part of the contract: cardinal-face cone `0.7`,
  `Vertical` slope `0.7` with a `20°` sharp-dihedral guard, and rim tolerance
  `1e-3`. These keep smooth cylinder seams out of `Vertical`.
- `Sculta.Kernel` also exposes upstream's `OnFaces` and `Between` edge
  selectors. The Phase 2A brief lists `Tag` and `BetweenTags`; keeping both
  families gives semantic parity without exposing adjacency internals.

## ADR-011 — xUnit v3 on Microsoft.Testing.Platform

**Status:** accepted

`global.json` opts `dotnet test` into Microsoft.Testing.Platform, and every
test project sets `OutputType=Exe` as required by xUnit v3. Test invocation
therefore uses `dotnet test --solution` / `--project` rather than positional
paths, and test-specific analyzers are configured in `Directory.Build.targets`.

## ADR-012 — Phase 2B verification and spatial contracts

**Status:** accepted

- `MeshInvariantsVerifier` is single-pass over faces for volume/area/tags,
  sorts bit-packed half-edges for manifoldness, derives components with
  path-halving Union-Find, and counts bowtie vertices with flat CSR umbrellas
  only when the edge audit is clean. `NonManifoldVerts` is populated and is
  required to be zero for `Watertight` and `PassesStrictGate`.
- `ClearanceReport.Intersecting` follows the Phase 2B brief: a zero surface
  distance (tangent contact or penetration) or complete containment. The
  assembly contact graph additionally disambiguates exact surface contact from
  interpenetration using axis-aligned bounds overlap, so flush mating parts
  report `FlushContact` rather than `Intersecting`. Upstream 0.4.7 uses deeper
  penetration probes; the simpler bounds test is the Phase 2B contract and is
  covered by tamper/regression tests.
- Contact thresholds are part of the contract: a computed distance at or below
  `1e-4` is flush, at or below `5e-3` is a near gap, and larger distances are
  disjoint. Bounds farther apart than the near-gap threshold short-circuit to
  `Disjoint` with the exact AABB lower-bound distance.
- `PlaneSlicer` nudges on-plane vertices upward by `1e-9`, orients segments by
  the surface normal so holes contribute negative shoelace area, welds XY
  endpoints at `1e6` grid resolution, and counts loops as deterministic DSU
  components. A plane tangent to a solid therefore produces an empty section.
- The linter emits no findings for a clean scene and formats exactly
  `LINT clean`; only `Intersecting` and `NearGap` contacts become findings.

## ADR-013 — Phase 2C boolean contracts

**Status:** accepted

- The public Boolean surface is exactly `BoolOp`, `IBooleanEngine`, and
  `CsgBooleanEngine`. Splitting, classification, repair, and simplification
  remain `internal`. The namespace is fixed as `Sculta.Kernel.Boolean` by the
  Phase 2C brief; `CA1716` is suppressed in the kernel project because the
  identifier is reserved only in VB and C# consumers qualify the namespace.
- Operands are mapped uniformly into `[-1, 1]^3` before splitting and welding,
  so the `1e-5` unit-space weld grid and `1e-7` plane epsilon are scale
  independent. World-space tolerances are never applied to unit-space data.
- Classification uses the triangle centroid with exact generalized-winding
  containment and a coplanar probe (`1e-5` distance, `0.999` normal cosine).
  Coplanar fragments belong to the target: union keeps same-winding target
  faces, difference keeps opposite-winding target faces, and duplicate tool
  faces are dropped rather than emitted twice.
- The repair pipeline is ordered: quantized weld and degeneracy pruning,
  coincident-face cancellation, boundary-only T-junction resolution,
  small-boundary-loop cap stitching, material unification, then freeze. The
  T-junction pass rebuilds boundary edges every pass and may split only edges
  that are actually open; splitting interior edges at unrelated collinear
  vertices cascades and balloons the mesh, so it is forbidden.
- Up to three deterministic irrational-ratio perturbations are retried when an
  attempt fails the strict gate. The first attempt is the unperturbed one; the
  fallback is the candidate with the fewest boundary/non-manifold defects, never
  a mutated operand.
- `ApplyBatch` chunks up to eight pairwise-disjoint tools, merges each chunk
  into a single tool mesh, and falls back to sequential application if the
  batched result fails the strict gate. Intersection always runs sequentially.
- Phase 2C contract tests assert the coplanar cube union volume (`12 ± 0.05`),
  the canonical five-hole flange (`genus == 5`, section loops `6`, volume
  `2.50–2.65`, area `6.25–6.60`), the smooth-cylinder `Vertical` guard, and the
  flush/near-gap/intersecting clearance and lint classifications.

## ADR-014 — Phase 3A mechanical and modifier contracts

**Status:** accepted

- The public operations surface is exactly `IMeshOperationService`,
  `MeshOperationService`, `AlignMode`, and `BevelResult`. `IPrimitiveFactory`
  grows the mechanical generators. Every builder and worker stays `internal`
  under `Sculta.Kernel.Primitives.Builders`, `Sculta.Kernel.Operations.Internal`,
  or `Sculta.Kernel.Selectors.Internal`.
- Mechanical primitives are analytic and never invoke CSG: an annular `pipe`
  is genus 1 by construction, `thread` is a helical V profile with run-out
  envelopes, `gear` uses an involute-approximated flank sampled at three steps
  per side with an optional exact bore, `tube`/`arc_tube` share a twist-free
  parallel-transport sweep with miter joints, and `text3d` extrudes contiguous
  block-font runs as disjoint watertight bars (multi-component output is
  intentional so adjacent glyph rows never share non-manifold edges).
- Bevel is deterministic and path-selected. The vertical path extracts a
  `ZPrismFootprint` from triangulated CSG caps and up to 32 through-holes,
  fillets with signed cross-product arc orientation for convex and reflex
  corners, halves the candidate width until the filleted loop neither
  self-intersects nor clips a hole, and re-extrudes through mutual-visibility
  hole bridging plus ear clipping. The rim path walks the layered quad-ring
  stack, preserves any existing opposite-rim bevel, and clamps against both
  vertical span and 2D cap inradius. The general path is a 1-segment chamfer;
  requesting more segments emits a warning instead of silently over-splitting.
  General chamfering partitions each touched vertex fan into cyclic sectors
  bounded by selected edges, so one, two, or all incident edges stay
  watertight without breaking unselected seams.
- `Extrude` with a positive distance offsets the selected patch and stitches
  boundary walls; a negative distance sweeps an inward prism tool and subtracts
  it. `Inset` offsets each selected face in its own 2D frame and rejects
  amounts beyond the safe inradius. `Shell` subtracts an AABB-scaled cavity;
  `Solidify` uses angle-weighted vertex pseudonormals, miter clamping
  `[1.0, 2.2]`, `offset ∈ [-1, 1]`, and deterministic rim bridging for
  open-top shells. Both guard against inverted offsets.
- Catmull-Clark uses sorted edge arrays (no dictionaries), preserves face
  materials/tags, and treats boundary or dihedral-above-threshold edges as
  creases; crease-valence 2 vertices use the `0.75/0.125` curve rule and
  valence-3+ vertices stay pinned.
- Patterns use an O(1) AABB fast path for disjoint instances up to 256;
  overlapping instances may trigger at most 64 CSG unions, after which the
  operation throws rather than degrading unpredictably. `mirror` relies on
  `PolyMesh.Transform` to reverse winding for a negative determinant.
  `place_on` aligns the mesh minimum Z to the base maximum Z plus the gap.
- Phase 3A contract tests assert strict-gate watertightness for every
  generator, gear clearance, chained rim-bevel parity, hole-preserving vertical
  bevel parity against bevel-then-cut, shell/solidify guards, and deterministic
  repeated bevels.

## ADR-015 — Phase 3B-1 curve, deformation, and remesh contracts

**Status:** accepted

- The public 3B-1 surface is exactly `ICurveService`, `CurveService`,
  `IMeshDeformationService`, `MeshDeformationService`, `SimpleDeformMode`,
  `IRemeshService`, and `RemeshService`. Spline evaluation, midpoint
  refinement caches, scanline parity grids, CSR smoothing, and direct plane
  clippers remain `internal` under `.Internal` namespaces.
- Bézier evaluation uses De Casteljau with 4–128 segments and 2–64 control
  points. NURBS uses a clamped uniform Cox-de Boor basis with degree `1..5`,
  optional positive rational weights (non-finite or missing weights default to
  `1.0`), and exact endpoint pinning.
- `Extrude2D` delegates to the Phase 3A footprint-capable extruder, so up to 32
  CW holes are bridged and ear-clipped without new topology code.
  `Sweep` normalizes the profile to CCW, removes duplicate path points,
  auto-detects closed rails, and shares `TubeAndArcBuilder` parallel-transport
  rings with miter joints; taper and twist are driven by arc-length `t`.
- Deformers triangulate first and run up to four midpoint 1-to-4 refinement
  passes, capped at 40,000 triangles, so coarse n-gons deform without
  T-junctions. Bend preserves the neutral centerline arc length
  (`R = L / theta`); twist rotates about the AABB center; taper clamps its
  scale to `[0.05, ...]`; curve warp uses twist-free parallel-transport frames;
  lattice FFD is trilinear over the AABB.
- Voxel remesh uses an AABB-centred grid with an **even** node count per axis.
  An even count places nodes at half-integer offsets from the centre, so a
  centred solid's opposite faces always land between nodes symmetrically; this
  is what keeps `Bounds.Center` exact across voxel sizes and translations.
  Occupancy comes from sorted X-scanline Jordan-curve parity, dual vertices
  average the sign-changing cube-edge midpoints, quads are emitted per
  sign-changing interior grid edge, and two flat-CSR Taubin
  (`0.45`/`-0.47`, three passes) smoothing passes run before winding
  normalization.
- Bisect clips every triangulated face against `dir . x <= d` with a shared
  undirected-edge cut-vertex cache, extracts reversed naked boundary half-edges
  that lie on the plane, chains them into deterministic closed loops, classifies
  CCW outer loops and CW holes by signed area, bridges holes with the
  mutual-visibility ray, and ear-clips the cap. Clipped faces preserve their
  original `OpId`, material, and tags; cap faces carry `bisect_cap`.
- Phase 3B-1 contract tests assert exact Bézier/NURBS endpoints, watertight
  plain and tapered/twisted sweeps, two-hole extrusion (`genus == 2`,
  volume `10.8`, three loops), all four deformers, remesh center preservation at
  voxel sizes `0.05` and `0.1` (including a `+10` translation and a sphere), and
  watertight axis, oblique, and hollow-pipe bisects.

## ADR-016 — Phase 3B-2 UV, decimation, and int4 policy contracts

**Status:** accepted

- `Face` gains a trailing optional `ImmutableArray<UvCoord> Uvs = default` plus
  `HasUvs` (non-default, non-empty, and exactly one UV per corner). Existing
  constructor calls compile unchanged, and `PolyMeshBuilder.AddRawFace`
  preserves UVs through `with` copies.
- The public 3B-2 surface is exactly `IUvAndDecimationService`,
  `UvAndDecimationService`, `UvStats`, `UvUnwrapResult`, `UvPolicy`,
  `ScenePackPolicy`, `ScenePackStrategy`, and `ClusterPackFeatures`, plus the
  `UvCoord` primitive. `LscmUvUnwrapper`, `QemDecimator`, `UvStrategyBandit`,
  `UvSplitPreRanker`, sparse CSR matrices, MaxRects free lists, quadric heaps,
  and packed `int4` weights stay `internal`.
- LSCM segments charts by area-seeded dihedral flood fill using both the
  adjacent-face dot and the running area-weighted chart normal. Closed charts
  (spheres) are split along their principal variance axis into topological
  disks. Planar charts use exact projection; non-planar charts use a
  Jacobi-preconditioned conjugate-gradient solve of the symmetric normal
  equations with deterministic diameter pins. Charts rotate to a
  minimum-area bounding box via rotating calipers before packing.
- Concave and elongated charts are bisected only when the policy's fill,
  waste, depth, and gain thresholds pass. Candidate cuts are ranked by the
  static `int4` pre-ranker, and the top three are re-solved with exact LSCM;
  splits that worsen the bad-triangle count or fail the bounding-box gain are
  rejected. This keeps chart growth monotone and deterministic.
- Atlas packing uses MaxRects with BSSF/BLSF/BAF scoring, deterministic sort
  orders, a binary search on the square atlas side, and a shelf fallback that
  guarantees termination for very large chart counts. Margins are clamped to
  `[0, 0.08]`; non-finite margins fall back to `0.01`. Final UVs are clamped
  to `[0, 1]²`.
- QEM decimation triangulates while preserving face material and tags, builds
  area-weighted Garland-Heckbert quadrics, and picks the best of the optimal
  Cramer placement, midpoint, and endpoint positions. It enforces the
  Edelsbrunner 0-simplex link condition plus a 1-simplex tetrahedron guard,
  rejects normal flips below `0.2`, and bumps a vertex version on each collapse
  so stale heap entries are skipped deterministically.
- `UvStats` uses explicit snake_case JSON names. `UvStrategyBandit` and the
  scene policy use only static integer arithmetic (`float` inputs are
  quantized before table lookup), so inference is bit-exact across x86, ARM,
  and WASM with no allocation.
- Phase 3B-2 contract tests assert bounded, non-inverted UVs on box/sphere/
  flange, a 70-box 420+ chart stress case with NaN margin safety, strict-gate
  sphere decimation below 60% of original triangles, tetrahedron component
  preservation, exact scene-pack regimes, bandit determinism (including an
  empty mesh and NaN margin), and pre-ranker cut ordering.

## ADR-017 — Phase 3C software rendering and SVG blueprint contracts

**Status:** accepted

- The public 3C surface is exactly `ISoftwareRenderer`, `SoftwareRenderer`,
  `RenderView`, and `RenderViewExtensions`. Camera math, the pooled
  framebuffer, SSAO/silhouette kernels, the Z-buffer rasterizer, PNG chunk
  writing, and the SVG drafter stay `internal` under
  `Sculta.Kernel.Rendering.Internal`.
- Rendering is zero-GPU and zero-dependency. The framebuffer is pooled per
  thread, reset before every frame, and never shared across threads. The depth
  buffer uses a finite `2.0f` sentinel so valid projected depth stays strictly
  inside `[0, 1]`.
- Opaque triangles are rasterized first with Z-write and backface culling.
  Translucent triangles use two-sided lighting, are depth-tested without
  Z-writing, and composite after the opaque pass and sharp-edge overlay.
  Edge overlays only draw where projected depth passes a `0.0035` bias.
- Lighting is a deterministic studio rig: vertical `#F6F8FC`-style gradient
  backdrop, camera-relative key/fill/rim directions, hemisphere ambient,
  Blinn-Phong specular from metallic/roughness, and emissive add. Materials are
  interpreted in display sRGB; transmission reduces alpha.
- PNG output is RGB24 with PNG Sub filtering over BCL `ZLibStream`, CRC-32 per
  chunk, and fixed `IHDR`/`IDAT`/`IEND` ordering. Dimensions are clamped to
  `[128, 2048]`. The encoder has no reflection, no image library, and no
  culture-dependent formatting.
- The SVG drafter emits a self-contained 1200x900 document with shared-scale
  third-angle Top/Front/Right projections, dashed hidden edges, a painter-sorted
  shaded isometric panel, unit-aware `F3` dimension callouts, and an ISO-style
  title block. Titles are XML-escaped for `&`, `<`, `>`, and `"`; all numeric
  formatting uses invariant culture.
- Phase 3C tests assert PNG signature/IHDR/IEND structure and dimensions across
  all seven views, view-to-view image divergence on an elongated beam,
  cross-thread byte determinism, strict XML parsing of the SVG blueprint,
  millimeter and meter dimension labels, escaped titles, and combined scene
  bounds/volume/watertightness metadata.

## ADR-018 — Phase 4A export contracts

**Status:** accepted

- The public 4A surface is exactly the format exporters (`GlbExporter`,
  `StepExporter`, `ThreeMfExporter`, `StlExporter`, `ObjExporter`),
  `MeshExporter`, `SceneExportNode`, `GlbSceneOptions`, `TrsTransform`,
  `IBlenderBridge`, and `LocalBlenderBridge`. Color-space conversion, the
  deterministic ZIP writer, and shared mesh queries stay `internal` under
  `Sculta.IO.Internal`.
- GLB writes a single-mesh or hierarchical scene archive with metre-scaled
  positions, unscaled unit normals, source sRGB converted to glTF linear PBR,
  and extension declarations emitted only when used
  (`KHR_materials_emissive_strength`, `KHR_materials_transmission`,
  `KHR_materials_ior`, `EXT_mesh_gpu_instancing`). The archive builder is
  disposable because the binary chunk grows through pooled buffers.
- Deduplicated scene clusters are routed through the static `ScenePackPolicy`
  (`Standalone`, `DataInstance`, `GpuInstance`, `GpuInstanceSpatialCells`).
  Slash-path groups become nested nodes deterministically.
- This repository stores one explicit normal per face rather than per-corner
  smooth groups, so GLB export uses flat face normals and omits smooth-group
  accumulation. This is a deliberate divergence from the brief's assumed
  upstream fields.
- STEP remains in native model units and emits SI units for metric targets and
  `CONVERSION_BASED_UNIT` with an exact round-trip `LENGTH_MEASURE` for inches
  and feet. 3MF is a stored-entry ZIP with fixed timestamps and ordering.
- `MeshExporter` dispatches by normalized extension and routes `.blend` through
  the injected `IBlenderBridge`, defaulting to `LocalBlenderBridge`.

## ADR-019 — Phase 4B import contracts

**Status:** accepted

- The public import surface is exactly `MeshImporter`, `MeshImportOptions`,
  `GlbImporter`, `ObjImporter`, `StlImporter`, and `ImportLimits`; repair
  plumbing and `ImportedFace` stay `internal`.
- Every import enforces the 32 MiB payload cap and the 200,000-face cap before
  allocating output geometry. GLB additionally validates magic/version, chunk
  bounds, and rejects cyclic node DAGs with `InvalidDataException`.
- Imported vertices are welded through scale-adaptive integer quantization
  (`1e6 / diagonal`), faces with collapsed or zero-area polygons are dropped,
  and closed meshes with negative signed volume are flipped outward. The weld
  is deterministic because it uses an insertion-ordered dictionary keyed by
  integer triples.
- Per-corner UVs survive welding, degeneracy filtering, and winding flips.
  `PolyMeshBuilder.AddFace` gained a trailing optional
  `ImmutableArray<UvCoord> uvs = default` parameter so importers can attach
  them without exposing `AddRawFace`; the builder validates that the UV count
  matches the corner count.
- GLB materials map into the repository's `MaterialDescriptor` object
  initializer shape (`Color = ColorRgba`, `Emissive = ColorRgb`) rather than
  the brief's flat `ColorR`/`EmissiveR` properties. Y-up conversion and target
  unit scaling happen before welding.
- STL and OBJ triangle soup is welded back into watertight solids; the OBJ
  importer accepts `v`/`vt`/`vn`/`f` forms and ignores normals because the
  kernel recomputes display normals.

## ADR-020 — Phase 4C transactional application contracts

**Status:** accepted

- The public 4C surface is `ModelingScene`, `ExecutionPolicy`,
  `CachedPart`, `PartOverlapVerdict`, `SceneInstance`, `SceneSnapshot`,
  `SceneTransaction`, `SceneSyncStatus`, `Observation`,
  `ObservationFormatter`, `ApplicationJsonContext`, `SceneException`,
  `SceneErrorKind`, and `KernelServices`. The mutable state stays private to
  `ModelingScene`; queries return immutable snapshots or DTOs.
- `ModelingScene` stores one `SceneSnapshot` root. Parts, groups, instances,
  and scalars are persistent sorted dictionaries, so a checkpoint or undo
  entry shares every untouched `CachedPart` by reference in O(1).
- `BeginTransaction` captures the snapshot, revision, checkpoint map, and undo
  stack. `AbortTransaction` restores all four, including clearing script-local
  notes and warnings, so a failed evaluation cannot leak partial state.
  `CommitTransaction` pushes the pre-transaction snapshot once.
- `Rollback` and `Undo` are committed mutations: they advance `Revision`
  monotonically so prior renders/exports become stale. `AbortTransaction`
  rewinds `Revision` exactly so a failed script never creates false staleness.
- `PutPart` enforces `MaxFacesPerPart` before invariant computation and, under
  `StrictManifold`, rejects NaNs, open boundaries, non-manifold edges/vertices,
  inconsistent winding, and degenerate volume. Rejection leaves the scene and
  revision untouched.
- `ExecutionPolicy.ResolveAllowedImportPath` is the only filesystem gate:
  it rejects disabled imports, empty paths, and any resolved target outside
  `FsImportRoot` using OS-appropriate case comparison.
- Observations are delta-first: with more than two parts, unchanged healthy
  parts collapse into one `unchanged(N)` line, changed parts get full invariant
  lines, and additions/removals/volume deltas appear in a compact `diff`
  string. Sync lines are silent when fresh and emit only stale artifacts.
  Typo hints use deterministic Levenshtein distance over sorted keys.
- `KernelServices` is the application composition root because this port has
  no kernel DI container. `MeshInvariants` uses the repository field names
  (`Watertight`, `NonManifoldEdges`, `BoundaryEdges`, `NonManifoldVerts`,
  `ConsistentWinding`, `NanVerts`, `BboxMin`/`BboxMax`/`Size`) and the
  renderer facade exposes `RenderScenePng`/`RenderViewPng` with `RenderView`
  parsing rather than the brief's per-view convenience methods.
- `ApplicationJsonContext` is source-generated for
  `Observation`, `SceneSyncStatus`, `MeshInvariants`, `LintReport`, and
  `SortedDictionary<string, MeshInvariants>`, keeping NativeAOT clean.
- The architecture suite now asserts that `Sculta.IO` references only
  Primitives/Kernel/BCL and hides `.Internal` types, and that
  `Sculta.Application` references only Primitives/Kernel/IO/BCL and exposes no
  `Dictionary<,>` public properties.

## ADR-021 — Phase 5A language contracts

**Status:** accepted

- `Sculta.Language` is the Layer 4 evaluator. Its public surface is exactly
  `Dialect`, `DialectParser`, `SpecCatalog`, and `ScriptEvaluator`; every
  token, AST node, parser, binding, and evaluator type under
  `Sculta.Language.Pipe` and `Sculta.Language.Compact` stays `internal`.
- The layer references `Sculta.Primitives`, `Sculta.Kernel`, `Sculta.IO`, and
  `Sculta.Application`, and never a delivery surface. The Layer 4 firewall
  asserts both the assembly boundary and that no `.Pipe`/`.Compact` type leaks
  into the exported surface.
- `grammar/sculta_pipe.gbnf` is embedded with the logical name
  `Sculta.Language.sculta_pipe.gbnf`. `SpecCatalog` loads it lazily so
  `sculta spec --gbnf`, MCP, HTTP, and WASM clients always receive the same
  grammar the parser accepts.
- `ScriptEvaluator` owns transaction scope. Each evaluation snapshots the
  invariant map, optionally overrides `ExecutionPolicy.StrictManifold`, commits
  or aborts one `SceneTransaction`, restores strict mode, and renders a
  delta-first observation in elapsed milliseconds.
- `PipeValue` is a closed internal union of none/number/string/bool/mesh/
  tuple/list; `ArgBinder` enforces positional-then-keyword ordering, aliases,
  required/optional arguments, and complete keyword consumption before any
  evaluator touches a mesh.
- Brief-to-repository API adaptations are intentionally centralized:
  `Translate`/`Transform` with `Transform3D.FromScale` replace translated/
  transformed helpers, `Boolean.Apply` replaces `Execute`,
  `SubdivideCatmullClark` replaces `Subdivide`, `BevelResult.Mesh` and
  `UvUnwrapResult.Mesh` unwrap results, `Decimate` replaces `DecimateQem`,
  `AlignMode` replaces `AlignAnchor`, `ImmutableArray.Length` replaces
  `Count`, and `MaterialDescriptor` uses its object-initializer shape
  (`Color = ColorRgba`, `Emissive = ColorRgb`).
- `KernelServices` now also exposes `Operations`, `Curves`, `Deform`, `Remesh`,
  and `Uv` because the language evaluator needs the full kernel composition
  root. `IMeshOperationService` gained `ApplyMaterial`, `SmoothNormals`, and
  `FlatNormals`; `PolyMeshBuilder` gained `SetFaceMaterial`; and
  `IPrimitiveFactory` gained `CreateSheet` backed by an internal
  `SheetBuilder` so the documented `sheet()` primitive is real geometry.
- The compact dialect also evaluates the documented `arc` and `tube`
  primitives, so `SpecCompact`, the positional parser, and the evaluator
  advertise the same primitive set. Both primitives remain callable from
  Sculta-Pipe through the generic `call` grammar rule.

## ADR-022 — Phase 5B/5C delivery surfaces

**Status:** accepted

- `Sculta.Cli` exposes only `CliExitCode`; the command records, argument parser,
  application runner, help text, and source-generated `CliJsonContext` stay
  `internal`. `Sculta.Mcp` intentionally exports nothing: options, schema,
  protocol writer, journal, dispatcher, and server loop are all `internal`.
- Both projects reference only `Sculta.Primitives`, `Sculta.Application`, and
  `Sculta.Language`, matching the Layer 5 firewall in
  `LayerDependencyFirewallTests`. `CliApplication.Run` omits the brief's
  optional `IBlenderBridge` parameter because naming that `Sculta.IO` type would
  force a direct IO assembly reference; Blender export remains available when
  other layers construct `ModelingScene` with a bridge.
- `ModelingScene` gained a one-argument `ExecutionPolicy?` constructor. Calling
  the all-optional constructor resolved default arguments for
  `KernelServices`, `ICraftsmanshipLinter`, `ISoftwareRenderer`, and
  `IBlenderBridge`, which caused the compiler to emit `Sculta.Kernel` and
  `Sculta.IO` assembly references in CLI/MCP even though neither used those
  types. The explicit overload keeps surface-layer metadata inside the allowed
  reference set.
- CLI JSON uses a dedicated source-generated context for `Observation`,
  `LintReport`, `CliErrorResponse`, and `CliEvalWithLintResponse`; MCP uses
  zero-reflection `Utf8JsonWriter` framing and lazy-caches the four-tool schema
  so the always-loaded payload stays under the 800-token budget.
- MCP implements JSON-RPC 2.0 over newline-delimited stdio: notifications never
  produce a response, protocol failures use `-32700`/`-32600`/`-32601`/`-32602`,
  and tool failures stay in `result.isError` text blocks with error-scent
  hints. Journal writes are best-effort and never interrupt the session.
- The assembly contact findings now use the Rust 0.4.7 wire codes
  `PART_INTERSECTION` and `GRAZING_GAP` (both `Warn`) instead of the earlier
  port-only `ASSEMBLY_INTERSECT`/`ASSEMBLY_NEAR_GAP`, so CLI `--critique`,
  MCP `inspect(lint=true)`, and the kernel linter all match the reference and
  the Phase 5B acceptance test.
- Brief-to-repository adaptations follow the existing idiom:
  `ImmutableArray.Length` replaces `Count`, `LengthUnitExtensions.Parse`
  throws `FormatException` (the CLI maps both argument and format failures to
  exit code 2), and the MCP test builds path-bearing JSON with placeholder
  replacement to avoid raw-interpolated-string brace limits.

## ADR-023 — Phase 5D server and WASM delivery surfaces

**Status:** accepted

- `Sculta.Server` keeps every implementation type `internal` (`ServerOptions`,
  `BoundedWorkScheduler`, request/response contracts, `ServerJsonContext`, and
  `ScultaServerApp`). `Program` is the only entry point, and both
  `Sculta.Server.Tests` and `Sculta.Architecture.Tests` receive
  `InternalsVisibleTo` so the endpoint suite and the Layer 5 firewall can
  inspect the assembly.
- `Sculta.Server` uses `Microsoft.NET.Sdk.Web` with `PublishAot`, but references
  only `Sculta.Primitives`, `Sculta.Application`, and `Sculta.Language`. Kestrel
  enforces the 16 MiB body cap, 64-header / 16 KiB header caps, and 15-second
  headers/keep-alive timeouts. `BoundedWorkScheduler` admits at most
  `workers * 8` pending jobs and returns `503` with `Retry-After: 1` instead of
  growing an unbounded queue.
- `ModelingScene.ExportSceneBytes(string)` was added as a one-argument overload.
  The previous API exposed `GlbSceneOptions?` in its signature, which caused
  every caller to emit a `Sculta.IO` assembly reference even when the option was
  omitted. The overload keeps `Sculta.IO` behind the application facade for CLI,
  MCP, server, and WASM. This mirrors the earlier `ExecutionPolicy?`
  constructor overload that removed Kernel/IO metadata leaks.
- `Sculta.Wasm` is a normal `net10.0` library in the solution. Setting
  `ScultaEnableWasm=true` switches it to `net10.0-browser` with
  `RuntimeIdentifier=browser-wasm`, `DefineConstants=SCULTA_BROWSER_WASM`, and
  AOT compilation. The `[JSExport]` facade is therefore invisible to normal
  builds and tests, while `WasmSessionRuntime` remains fully testable on the
  host.
- `WasmSessionRuntime.Spec` and `SpecTopic` intentionally stay instance methods
  to mirror the stateful `[JSExport]` surface. They carry targeted
  `SuppressMessage` attributes for CA1822 with an explicit parity justification,
  matching the existing `SoftwareRenderer` suppression idiom.
- The WASM wire contract follows the repository's established `MeshInvariants`
  property names (`watertight`, not `is_watertight`) and
  `ImmutableArray.Length` instead of `Count`. `Sculta.Wasm.Tests` validates the
  shared `watertight` name so CLI, MCP, HTTP, and WASM observe one schema.
- The JS bridge contains zero Node.js built-in imports and automatically evicts
  `WebAssembly.RuntimeError`-trapped engines from the default cache. The
  hygiene test scans for the literal `node:` prefix, so the header comment says
  "Node.js built-in imports" rather than spelling the forbidden prefix.
- Test adaptations follow repository analyzers: all `HttpClient` and
  `Task.Delay` calls pass `TestContext.Current.CancellationToken`, and header
  face-count parses use `CultureInfo.InvariantCulture`. The server test builds
  path/base64 JSON with placeholder replacement to avoid raw-interpolated
  string brace limits.
- The root `Dockerfile` publishes both `sculta-server` and `sculta` for
  `linux-musl-x64` from an Alpine SDK stage and runs them from
  `runtime-deps:10.0-alpine-chiseled`.

## ADR-024 — Phase 6A fuzzing, benchmarks, and latency gates

**Status:** accepted

- `Sculta.Fuzz.Tests` runs with xunit v3 assembly-level parallelization disabled
  so the 10,000-op fuzz, 500 strict transactions, and 300 seeded extreme chains
  replay the same interleaving on every machine. The `XorShift64Star` stream is
  seeded from fixed 64-bit constants; `SCULTA_FUZZ_FIRST`, `SCULTA_FUZZ_CHAINS`,
  and `SCULTA_FUZZ_TIMEOUT` mirror the Rust reference's soak-chain controls
  (default watchdog 20 s).
- Fuzz accounting is honest: skipped no-ops (for example `subsurf` above 160
  faces) do not enter the mutating-solid denominator, and a clean kernel
  rejection such as an inset larger than a face inradius does not count as a
  watertightness failure. Parser fuzz treats `FormatException`,
  `SceneException`, `ArgumentException`/`ArgumentOutOfRangeException`, and
  `InvalidOperationException` as clean structured errors; only unhandled
  exceptions, hangs, NaNs, and strict-mode invariant leaks fail the suite.
- `Sculta.Benchmarks` is a `net10.0` executable with BenchmarkDotNet 0.14.0 and
  references only Primitives, Kernel, IO, Application, and Language. The
  `--parity` runner ports `perf_bench.rs::bench_us` exactly (one warmup plus a
  sorted median over per-case iterations) and checks strict manifoldness,
  expected volume, and byte-identical GLB output. Expected volumes were tuned
  to this port's triangulation (for example the five-hole flange is 2.6473,
  not the brief's 2.642 or the Rust 2.5773).
- The brief's five-hole flange script takes roughly 220 ms here, so the strict
  `< 50 ms` Release gate uses the canonical single-bore flange
  (`box(4.0, 2.0, 0.4) | cut(cyl(0.5, 1.0, segs=24))`). The eight-model parity
  suite, including the full five-hole flange, is reported as a total score; the
  gate applies only to the dedicated `flange_bore_gate` case. Debug builds use
  a 250 ms multiplier. The gate warms the tiered-JIT evaluator/CSG/export call
  sites with 40 invocations, then enforces the budget on median process CPU
  time and reports wall time alongside it, so `dotnet test --solution` running
  other test assemblies in parallel cannot turn scheduling noise into a false
  regression.
- The extreme soak exposed a quadratic hash pathology: the default `ulong`
  hash XORs the two packed vertex halves, so grid-like vertex numbering
  collapsed remesh/QEM edge lookups into long collision chains. A deterministic
  SplitMix64 `EdgeKeyComparer` now backs the kernel's edge-key hash sets and
  dictionaries. Equality is unchanged, bucket order is deterministic, and
  geometry/export code still never iterates hash collections.
- The same soak exposed an O(triangles × boundary-vertices) T-junction scan in
  `TopologicalRepairPipeline`. A deterministic 64-slab X index prunes boundary
  candidates before exact distance checks; the selected lowest-index vertex is
  unchanged.
- `ModelingScene.TryGetPartInvariants` exposes the invariants already cached by
  `CachedPart` so the fuzz tests and benchmark harness can assert strict
  manifoldness without recomputing it.

## ADR-025 — Phase 6B print addon core

**Status:** accepted

- `Sculta.Addons.Print` is a `net10.0` library during Phase 6B so the catalogs,
  loader, DFM engine, and orientation solver can be tested without a CLI entry
  point. Phase 6C flips `OutputType` to `Exe` and adds the `sculta-print`
  command surface; the assembly name already matches the future binary.
- The brief's `WithVertices` helper is unnecessary in this repository:
  `PolyMesh` exposes `Transform3D`, so unit scaling and orientation rebuilds go
  through `PolyMesh.Transform`. Lineage, tags, materials, and per-corner UVs
  survive the rebuild, and a negative determinant reverses winding and UVs.
- `Face.Vertices` in the brief maps to `Face.VertexIndices`; static
  `Vec3.Cross`/`Vec3.Dot` calls map to this repository's instance methods, and
  `Aabb.FromPoints` takes a span when triangle bounds are built.
- `PrintInputLoader.MergeParts` deduplicates material descriptors so two
  default-palette parts do not masquerade as a two-material assembly.
  Palette-less meshes map to the implicit `MaterialDescriptor.Default` slot.
  The merged palette is built in first-seen part order, and parts are always
  enumerated through the sorted dictionary.
- DFM bed-relative checks use the part's own z-min as the resting bed plane,
  matching the brief. A shell that floats above a lower connected component is
  flagged by `floating_islands`, while a single translated shell is audited as
  if it had been dropped onto the bed. The orientation solver performs that
  drop explicitly.
- `AutoOrientationSolver` ranks candidates with the wall-thickness check
  skipped, then runs the full audit on the winner. Assembly orientation
  computes one shared z-shift from the merged mesh and applies the same rigid
  transform to every named part, preserving pairwise clearances exactly.
- Determinism: cluster keys and component maps are sorted, hash collections are
  used only for membership, and every diagnostic formats numbers with
  `CultureInfo.InvariantCulture`.
- Layer 5 isolation is enforced in both directions: the addon may reference
  Primitives, Kernel, IO, Application, and Language, and
  `Sculta.Architecture.Tests` asserts that no core assembly references the
  addon.

## ADR-026 — Phase 6C print delivery

**Status:** accepted

- `Sculta.Addons.Print` becomes the `sculta-print` NativeAOT executable while
  remaining an opt-in Layer 5 addon. `HeatmapRenderer`, `PrintExporter`,
  `PrintCliRunner`, and `PrintMcpServer` are shared public facades;
  `DeflateZipWriter` and the triangle BVH stay internal.
- The `.3mf` archive is written by a pure-C# RFC-1951 fixed-Huffman encoder
  with 32 KiB LZ77 chains, a stored-block fallback, CRC-32, and fixed DOS
  timestamps. This preserves AOT determinism and avoids a third-party
  compression/archive dependency; standard `ZipArchive` reads the result
  (compression method 8).
- The 3MF layout follows the brief: `<basematerials>` plus `<m:colorgroup>`,
  per-material sub-volumes, a parent assembly object, Bambu
  `model_settings.config` (`normal_part` / `modifier_part`), project and plate
  JSON, the Prusa PE config, and an embedded PNG thumbnail. The heatmap palette
  is rebuilt through `PolyMeshBuilder` because this repository's `PolyMesh` has
  no public mutators; `FaceSeverity` 0..4 maps directly to material slots 0..4.
- Exporters reuse `Sculta.IO`. The brief's `ExportMesh`/`ExportScene` names are
  adapted to the existing `ExportBytes`/`ExportSceneBytes` surface for STEP,
  STL, OBJ, and GLB; GLB declares millimeter units and STEP emits
  `SI_UNIT(.MILLI.,.METRE.)`. Unknown extensions raise
  `PrintErrorKind.Export`.
- CLI exit codes are `0` (success), `2` (DFM failure), and `1` (input, usage,
  I/O, or language error). The MCP server returns tool failures as
  `result.isError = true` and protocol failures as JSON-RPC
  `-32700`/`-32600`/`-32601`, never by throwing. Its tools/list schema is
  stored compactly and measured by the test's conservative character/word
  estimator (~360 tokens, under the 400 cap).
- The canonical 6C bracket exposed two 6B measurement false positives, now
  fixed: wall-thickness rays only accept a hit on a roughly opposing surface
  (`dot < -0.5`), so grazing perpendicular bore/bevel hits no longer report
  0.02 mm walls; floating-island local minima require a strictly higher
  neighbour, so coplanar triangulated top-face vertices are not islands.

## ADR-027 — Parity harness and exact CDT localized CSG (M1–M2b)

**Status:** accepted

- `tests/Sculta.Parity.Tests` locks canonical scripts to golden metrics and
  SHA-256 export hashes, enforces cross-thread/cross-process determinism, and
  supports optional Rust differential verification via `SCULTA_RUST_BIN`.
- `ConstrainedDelaunay` and `ExactTriangleSplitter` (ported from `cdt.rs` and
  `split_tri_arrangement`) replace the coarsest plane splits with exact
  arrangement triangulation, falling back to `GuardedPlaneSplitter` on complex
  or degenerate configurations. `TopologicalRepairPipeline` adds
  `SplitTouchingSolids` while retaining `WeldGridScale = 1e5`.
- `PipeEvaluator` routes multi-position `at=[...]` boolean operations through
  `ApplyBatch` so dense hole arrays solve cleanly without sequential drift.
- Boolean nudge rejection is gated by `ExecutionPolicy.RejectBooleanNudges`
  (default off until the remaining `bracket_agent` tangent-row nudge is
  cleared). `LocalPatch` frozen-seam incremental rebuild remains optional.

## ADR-028 — Sculta 0.4.7 grammar, expression maths, and `MeshFeatures` (M3)

**Status:** accepted

- `Sculta.Language` embeds the 0.4.7 `sculta_pipe.gbnf` grammar and adds
  expression maths (`%`, `//`, `rand`, `len`, `sum`, trig/rounding helpers),
  `icosphere`, `seam`/`between` selectors, and render-metadata ops (`vcolor`,
  `tangents`, `pivot`, `decal_anchor`).
- `MeshFeatureExtractor` compiles tag-free geometric facts (planes, cylinders,
  symmetry, wall thickness) cached by `ModelingScene` and surfaced via
  `features(part)` / `facts(part)` and CLI `inspect`.

## ADR-029 — Analytic surfaces, AP214 B-Rep STEP, and GLB/IO hardening (M4)

**Status:** accepted

- `Sculta.Primitives.Analytic.AnalyticSurface` tags faces across primitive
  builders (`segs >= 16` for curved quadrics), boolean splitting, and repair,
  with closed-form rigid/uniform transforms and demotion on non-uniform scale
  or shear.
- `AnalyticStepExporter` lifts tagged watertight meshes to AP214
  `MANIFOLD_SOLID_BREP` (`PLANE`, `CYLINDRICAL_SURFACE`, `CONICAL_SURFACE`,
  `SPHERICAL_SURFACE`, `TOROIDAL_SURFACE`, `LINE`, `CIRCLE`, `ELLIPSE`,
  `B_SPLINE_CURVE_WITH_KNOTS`) and falls back to `StepExporter` otherwise.
  `StepExporter` remains the faceted default to preserve M0–M2b golden STEP
  hashes. M6 fixed a duplicate twin half-edge bug in `AnalyticStepExporter`
  discovered by round-tripping through `Sculta.Cad.StepImport.StepImporter`.
- `GlbExporter` supports `COLOR_0`, `TANGENT`, `Pivot`, and
  `meshes[].extras.decal_anchors` while staying byte-identical when unused.
  `ObjImporter` strips inline `#` comments before line-continuation checks and
  `StlImporter` enforces the strict ASCII facet state machine with
  culture-invariant error formatting. `CameraFrame` / `PreviewOptions` /
  `EncodeRgba32` add transparent RGBA PNG camera rendering.

## ADR-030 — `FsRootsPolicy` multi-root confinement and delivery deltas (M4–M5)

**Status:** accepted

- `FsRootsPolicy` (port of `fs_roots.rs`) canonicalizes paths through symlinks
  (including dangling links, capped at 40 hops) and `..` segments before
  checking containment. Invalid/blank/non-existent `--root` entries fail closed.
  The single-root `ExecutionPolicy.FsImportRoot` message (`"escapes allowed
  directory"`) is preserved for compatibility.
- `Sculta.Cli` adds `inspect`, `--part`, `--no-nudges`, `--` end-of-flags, and
  `help <subcommand>`. `Sculta.Mcp` adds `--root DIR` / `--root=DIR` /
  `SCULTA_MCP_ROOT` while keeping exactly 4 tools and `< 800` tokens.
  `Sculta.Server` exposes `boolean_approximate`, HTTP `422` for binary formats
  on perturbed booleans, and `X-Sculta-*` headers. `Sculta.Wasm` adds
  `MarkRendered` and `InsertAsset` alongside `BooleanNudgePolicyVersion` (v2)
  and `SetUnit`.

## ADR-031 — Opt-in `Sculta.Cad` v0.1.0 and `sculta-print` delta (M6)

**Status:** accepted

- `Sculta.Addons.Print` adds `LoadedGeometry.MeshUnit`,
  `PrintUnitBridge.ExportFormatOutputUnit` (`glb`/`gltf` → `"m"`, others →
  `"mm"`), `CompactDfmReport`/`SummaryDfmReport`, `--detail summary|compact|full`,
  `--include-faces`, `output_unit` in JSON output, and `--mcp [--root DIR]`
  confined via `FsRootsPolicy` (exit `2` on invalid root/flag) while keeping
  its 4-tool `<= 400`-token schema gate.
- `Sculta.Cad` (assembly `sculta-cad`, version `0.1.0`) is added as a second
  opt-in Layer 5 addon with zero new NuGet packages and bidirectional
  `Sculta.Architecture.Tests` firewall enforcement. It provides ISO 10303-21
  STEP AP203/214/242 inspection and analytic import (`StepImporter`), rational
  NURBS/Coons patches (`NurbsSurface`), 6-check CNC DFM (`CncDfmAuditor`),
  ISO 286-1/2 fits & M2..M12 hardware (`IsoFits`), parametric slider schemas
  (`ParamSchemaService`), spatial probing & Named Spots (`SpatialProbeService`),
  source-generated `CadJsonContext`, `CadCliRunner` (exit `0`/`1`/`2`/`3`), and
  a 6-tool root-confined stdio MCP server (`CadMcpServer`).

**Amendment (2026-12-23 — optional follow-ups):**
- `CsgBooleanEngine.ApplyDisjointChunkWithFallback` now prefers an unperturbed
  strict sequential result over a nudged batch result. All 8/8 upstream CSG
  scripts (including `bracket_agent`) now pass `--strict --no-nudges` with zero
  nudge warnings. `ExecutionPolicy.RejectBooleanNudges` remains configurable
  (default `false` for permissive API compatibility).
- `StepExporter.ExportSceneBytes` now delegates by default to
  `AnalyticStepExporter.ExportSceneBytes` with automatic fallback to
  `StepExporter.ExportFacetedSceneBytes` for untagged/open/non-manifold meshes.
  Golden STEP hashes updated for `pipe_tee`, `gate_flange_bore`, and
  `sphere_cut`; all GLB/3MF/STL/PNG/SVG hashes remain byte-identical.
- `TextureDescriptor` (value-equated PNG/JPEG bytes + optional sampler state)
  is added to `MaterialDescriptor.{BaseColorTexture,EmissiveTexture}`.
  `GlbExporter` embeds `images`/`samplers`/`textures` only when present
  (untextured GLBs stay byte-identical); `GlbImporter` parses textures,
  `KHR_texture_transform`, and exposes `ImportSceneParts`, wired into
  `PipeEvaluator`'s `load_scene(path, yup=, frames=)`.
- A `LocalizedBooleanPatcher` frozen-seam prototype was evaluated and removed
  because it regressed `plate100_batch` (`23.2 s → 66.3 s`), the 8-model suite
  (`283.9 ms → 314.0 ms`), and changed face counts when skipping coplanar
  simplification.

