using System;
using System.IO;
using System.Reflection;

namespace Sculta.Language;

public static class SpecCatalog
{
    private static readonly Lazy<string> s_gbnf = new(LoadEmbeddedGbnf);

    public const string SpecPipe =
        """
        Sculta-Pipe (Z-up, watertight, default m; scalars persist): name = expr | op (multi-line |; _tmp local; del("name"); def f(a=1)=expr; [e for i in range(n)]; # comments; math + - * / // % sqrt sin cos tan asin acos atan atan2 abs pi floor ceil round min max clamp pow rand len sum; strings join with +; last exports; pass --scene (CLI) or scene=true (MCP) to export/render ALL parts).
        Prims (at=(x,y,z)|[...], z0=Z, rot=(rx,ry,rz)):
        box(sx,sy,sz) cyl(r,h,segs=32,axis=z) [6:k*60deg] cone(r0,r1,h) sphere(r,segs=32,rings=) icosphere(r,subdiv=1) torus(R,r,segs=32,rings=) pipe(ro,ri,h) revolve([(r,z),...],segs=32) extrude2d([(x,y),...],z0,z1,holes=) loft([(z,[(x,y),...]),...],t=0) sheet([[(x,y,z),...],...],t=0.02,closed=false) gear(z,m=,h=,bore=) arc_tube(center=,rx=,rz=,start=-90,end=90,r=) tube([(x,y,z),...],r=) thread(r0,r1,pitch,turns) text3d("T",height=,depth=)
        Ops (| or op(m,...); add/cut take at=): add(b,at=) cut(b,at=) intersect(b) mirror(x|y|z) array(n,step) radial(n,r=,axis=z) shell(t,open_top=true) subsurf(levels=1,crease=false) bevel(edges,w,segs=1) [vertical|top_rim|bottom_rim|outer_rim|sharp|seam|between(a,b)|all] extrude(faces,d) inset(faces,amt,depth=0) [top|bottom|sides|all] move(x,y,z) rot(rx,ry,rz) scale(sx,sy,sz) align(x|y|z,min|center|max,val) on(base) align_z0(z) mat(name,color=(r,g,b[,a]),metallic=0,roughness=0.5,alpha=1,emissive=(r,g,b),transmission=0,double_sided=false) color(r,g,b[,a]) smooth(angle=35) flat() group(path) inst(p,at=,rot=,group=) units("mm") [m|cm|mm|um|in|ft] clearance(a,b) section(part,z) features(part)|facts(part) pivot(origin|center|base) tangents(mode=mikk|radial) vcolor(...) decal_anchor(...) 
        Topics: patterns|deform|curves|uv|remesh|scene|stdlib|limits
        """;

    public const string SpecCompact =
        """
        Sculta-DSL (Z-up, default meters, watertight 3D line DSL; last modified part exports):
        EBNF:
        stmt := 'new' ID prim | ('add'|'sub'|'int') ID (ID|prim) ['@' x y z (',' x y z)*] | mod | tx
        prim := 'box' sx sy sz [opts] | 'cyl' r h [segs] [ax] [opts] | 'cone' r0 r1 h [segs] [ax] [opts]
              | 'sph' r [opts] | 'ico' r [subdiv] | 'tor' R r [opts] | 'rev' segs r0,z0 r1,z1 ...
              | 'arc' cx cy cz rx rz a0 a1 r [segs] | 'tube' r x0,y0,z0 ... | 'ext2' z0 z1 x0,y0 ...
        opts := ('@' x y z | 'z0' z | 'ax' x|y|z | 'rot' rx ry rz)*
        mod  := 'bev' ID vertical|top_rim|bottom_rim|outer_rim|sharp|all w [segs]
              | 'shl' ID t [open|closed] | 'ext' ID top|bottom|sides d | 'ins' ID top|bottom a [d]
              | 'subdiv' ID n | 'mov'|'rot'|'scl' ID a b c | 'z0' ID z | 'mir' ID x|y|z | 'del' ID
        tx   := 'ckpt' ID | 'rb' ID | 'undo' | 'units' m|cm|mm|um|in|ft
        Notes: centered unless @ x y z or z0 z. cyl 6 segs vertices at k*60deg. rev auto-closes to r=0. arc is XZ ellipse (deg).
        """;

    public static string SpecPipeGbnf => s_gbnf.Value;

    public static string GetSpec(Dialect dialect = Dialect.Pipe, bool gbnf = false) =>
        gbnf
            ? SpecPipeGbnf
            : (dialect == Dialect.Compact ? SpecCompact : SpecPipe);

    public static string GetTopic(string topic) =>
        (topic ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "patterns" =>
                """
                Sculta-Pipe // Modeling Patterns for Complex Multi-Part & Organic/Mechanical Props:
                1. Silhouette-first contoured bodies: build side/plan profiles with `fillet2d([(x,z,r),...], segs=6)` + `extrude2d(..., -w/2, w/2, plane="xz")` (or `plane="yz"` for end profiles).
                2. Functional decomposition & material separation: split assemblies into named sub-parts with distinct `mat(...)` finishes and `group("sub/part")` hierarchy; use `inst(proto, at=[...], rot=[...])` for repeated hardware.
                3. Clean parametric reuse: define reusable `def` macros, inline `a if cond else b`, and nested/filtered comprehensions `[e for i in range(nx) for j in range(ny) if cond]`; keep helpers prefixed with `_`.
                4. Verify with `assert grounded/connected/clearance/swing_clear/slide_clear` and `--strict --critique --scene --view quad`.
                """,
            "deform" =>
                """
                Sculta-Pipe // Deform, Solidify & Smooth SDF Blending:
                - solidify(t, offset=-1.0, open_top=false) — true vertex-normal offset shell (safe on concave/curved shapes)
                - deform("bend"|"twist"|"taper"|"shear", axis=x|y|z, angle=45, factor=0.5, subdivs=0) — auto-subdivides & deforms
                - deform("curve", path=[(x,y,z),...], axis=x|y|z) — parallel-transport curve warp (accepts bezier()/nurbs())
                - deform("lattice", corners=[8 Vec3 points in (x,y,z) bit order: 000,100,010,110,001,101,011,111]) — trilinear 3D FFD cage
                - smooth_add(other, r, voxel_size=0) (sadd), smooth_cut(other, r, voxel_size=0) (scut), smooth_intersect(other, r, voxel_size=0) (sintersect) — C1 SDF smooth-filleted booleans (WT=ok NM=0 B=0)
                """,
            "curves" =>
                """
                Sculta-Pipe // 2D Sketching, 2D Booleans & Curves:
                - 2D primitives: rect2d(w, h, at=(0,0), r=0, segs=8), circle2d(r, at=(0,0), segs=32), ellipse2d(rx, ry, at=(0,0), segs=32), slot2d(length, width, at=(0,0), segs=12), regpoly2d(n, r, at=(0,0), rot=0)
                - 2D ops (pipeable or functional): fillet2d(r, segs=8), chamfer2d(d), offset2d(d, join="miter"|"round", segs=8), union2d(b), cut2d(b), intersect2d(b)
                - bezier([(x,y,z),...], segs=24) -> returns 3D path list for tube(), sweep(), deform("curve")
                - nurbs([(x,y,z),...], degree=3, segs=32, weights=) -> clamped Cox-de Boor NURBS 3D path
                - extrude2d(outer_or_region, z0, z1, holes=[[(x,y),...], ...], plane="xy"|"xz"|"yz") -> watertight extrusion with inner holes
                - sweep(profile2d, path3d, scale_end=1.0, twist=0.0, closed=false) -> tapered/twisted 3D rail sweep
                """,
            "uv" or "normals" =>
                """
                Sculta-Pipe // Smooth Normals, Tangents & LSCM UVs:
                - smooth(angle=35, weighted=true) / flat() — auto-smooth & area/angle-weighted normals in GLB (bare smooth(50)/flat() set the default for untouched parts)
                - unwrap(angle=45, margin=0.01) — LSCM conformal UV unwrap + MaxRects atlas pack into [0,1]^2
                - tangents(mode="mikk"|"radial", origin=, axis=z) — emit glTF TANGENT (VEC4); radial infers a revolution axis for spun-metal anisotropy
                - vcolor(color=(r,g,b), low=, high=, axis=z, sun=, shadow=, ambient=0.35, steps=0, ao=0, faces=, multiply=false) — bake per-corner vertex colours exported as glTF COLOR_0 (bake_color alias)
                - decimate(ratio=0.5, faces=) — Link-Condition QEM LOD reduction keeping WT=ok NM=0
                """,
            "remesh" =>
                """
                Sculta-Pipe // Remesh, Repair, Bisect & Import:
                - repair(weld_tol=0.0, fill_holes=true, fix_winding=true) — topology-preserving 6-stage mesh healing keeping original sharp CAD edges
                - remesh(voxel_size=0.0) — Surface Nets voxel remesh (0 = auto diag/28; heals dirty/multi-shell meshes to watertight)
                - bisect(normal=(0,0,1), offset=0.0, clear_inner=false) — exact watertight half-space plane cut + planar cap
                - load("path.glb|obj|stl") — import external 3D asset (or uploaded key in sculta-server)
                """,
            "scene" =>
                """
                Sculta-Pipe // Multi-Object Scene Graph, Contracts & Instancing:
                - assert <expr> [, "msg"] — declarative spatial & kinematic contracts: grounded(part, z=0, tol=1e-4), connected([part], tol=1e-4), clearance(a, b), swing_clear(...), slide_clear(...), section_loops(part, z), section_area(part, z), volume(part), size_x/y/z(part).
                - part = expr | group("pavilion/drum") or group("pavilion/drum", ["a", "b"]) — build nested glTF parent/child node hierarchies with zero booleans.
                - inst(proto, at=[(x,y,z),...], rot=[(rx,ry,rz),...], scale=..., group="pavilion/grille", name="bar") — spawn lightweight instances sharing 1 PolyMesh prototype.
                - Pass scene: true to MCP export (or --scene in sculta eval / sculta render / sculta draw) to export ALL named parts & instances together.
                - Prefix temporary/helper meshes with _ so they stay local; remove a part with del("name").
                - pivot("origin"|"center"|"base"|(x,y,z)) — attach an export pivot to a part.
                - decal_anchor(name, size=(w,h[,d]), at=, normal=(0,0,1), up=(0,1,0)) — attach a named decal frame.
                """,
            "stdlib" or "lib" or "library" or "hardware" or "macros" or "idioms" =>
                """
                Sculta-Pipe // Standard Library Macros:
                def cbore_hole(r_thru, r_head, depth_head, h_total, eps=0.5) = cyl(r_thru, h_total + 2*eps, z0=-eps) | add(cyl(r_head, depth_head + 2*eps, z0=h_total - depth_head))
                def heatset_boss(r_od, r_insert, h, depth_insert) = cyl(r_od, h, z0=0) | cut(cyl(r_insert, depth_insert + 1, z0=h - depth_insert))
                def d_shaft(r, flat_depth, h) = circle2d(r) | cut2d(rect2d(2*r, 2*r, at=(2*r - flat_depth, 0))) | extrude2d(0, h)
                def oring_groove(r_id, width, depth, z0=0) = pipe(r_id + width, r_id, depth, z0=z0)
                """,
            "limits" =>
                """
                Sculta-Pipe // Script, Geometry & Import Limits:
                - Statements per eval: 4,096 default (1,024 in sculta-server)
                - Faces per part / prototype: 200,000 max
                - Lists, range(), at=[...], boolean batches: 512 items max per call
                - Patterns: array()/radial() max 256 copies; use inst() for larger counts
                - Imports (load/load_scene): 32 MB file size, 200,000 faces
                """,
            var other => throw new ArgumentException(
                $"Unknown spec topic '{other}' (valid: patterns, deform, curves, uv, remesh, scene, stdlib, limits).", nameof(topic)),
        };

    private static string LoadEmbeddedGbnf()
    {
        Assembly asm = typeof(SpecCatalog).Assembly;
        using Stream? stream = asm.GetManifestResourceStream("Sculta.Language.sculta_pipe.gbnf")
            ?? throw new InvalidOperationException("Embedded resource 'Sculta.Language.sculta_pipe.gbnf' not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

