using System;
using System.Collections.Generic;
using Sculta.Kernel.Selectors;
using Sculta.Kernel.Selectors.Internal;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using ViewKind = Sculta.Kernel.Rendering.RenderView;

namespace Sculta.Kernel.Rendering.Internal;

/// <summary>
/// Thread-local pooled orthographic rasterizer supporting single-part and
/// multi-part scenes with display-sRGB PBR shading, Z-tested sharp edges,
/// SSAO-lite silhouettes, and all seven view presets.
/// </summary>
internal static class SoftwareQuadRasterizer
{
    [ThreadStatic]
    private static SoftwareFramebuffer? t_framebuffer;

    private readonly record struct OrthoCam(Vec3 Right, Vec3 Up, Vec3 Forward)
    {
        public static OrthoCam FromDirection(Vec3 viewDir, Vec3 worldUp)
        {
            Vec3 fwd = viewDir.Normalized();
            Vec3 right = fwd.Cross(worldUp).Normalized();
            if (right.LengthSquared < 1e-12)
            {
                right = fwd.Cross(Vec3.UnitY).Normalized();
            }

            Vec3 up = right.Cross(fwd).Normalized();
            return new OrthoCam(right, up, fwd);
        }
    }

    private readonly record struct ViewSpec(string Label, OrthoCam Cam, int X0, int Y0, int X1, int Y1);

    private readonly record struct RenderTri(
        Vec3 V0,
        Vec3 V1,
        Vec3 V2,
        Vec3 Normal,
        byte BaseR,
        byte BaseG,
        byte BaseB,
        float Alpha,
        float Metallic,
        float Roughness,
        float EmissiveR,
        float EmissiveG,
        float EmissiveB);

    private readonly record struct SharpEdge(Vec3 A, Vec3 B);

    public static byte[] RenderView(PolyMesh mesh, ViewKind view, int size, PreviewOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.IsEmpty)
        {
            throw new InvalidOperationException("cannot render empty mesh.");
        }

        return RenderSceneView([mesh], view, size, options);
    }

    public static byte[] RenderSceneView(IReadOnlyList<PolyMesh> parts, ViewKind view, int size, PreviewOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(parts);
        PreviewOptions opts = options ?? PreviewOptions.Default;

        var tris = new List<RenderTri>(1024);
        var sharpEdges = new List<SharpEdge>(256);
        Aabb sceneBounds = Aabb.Empty;

        for (int pi = 0; pi < parts.Count; pi++)
        {
            PolyMesh mesh = parts[pi];
            if (mesh is null || mesh.IsEmpty)
            {
                continue;
            }

            sceneBounds = sceneBounds.Union(mesh.Bounds);
            ExtractTrianglesAndSharpEdges(mesh, tris, sharpEdges);
        }

        if (tris.Count == 0 || !sceneBounds.IsValid)
        {
            throw new InvalidOperationException("cannot render empty scene.");
        }

        int clampedSize = System.Math.Clamp(size, 128, 2048);
        int half = clampedSize / 2;

        // Z-up right-handed orthographic views matching sculta-core/src/render.rs.
        OrthoCam camFront = OrthoCam.FromDirection(new(0.0, 1.0, 0.0), Vec3.UnitZ);
        OrthoCam camBack = OrthoCam.FromDirection(new(0.0, -1.0, 0.0), Vec3.UnitZ);
        OrthoCam camRight = OrthoCam.FromDirection(new(-1.0, 0.0, 0.0), Vec3.UnitZ);
        OrthoCam camLeft = OrthoCam.FromDirection(new(1.0, 0.0, 0.0), Vec3.UnitZ);
        OrthoCam camTop = OrthoCam.FromDirection(new(0.0, 0.0, -1.0), Vec3.UnitY);
        OrthoCam camIso = opts.AlternateIso
            ? OrthoCam.FromDirection(new(1.0, -1.0, -0.82), Vec3.UnitZ)
            : OrthoCam.FromDirection(new(-1.0, 1.0, -0.82), Vec3.UnitZ);

        bool drawCrosshairs = view == ViewKind.Quad;
        ViewSpec[] views = view switch
        {
            ViewKind.Quad =>
            [
                new("FRONT (+Y)", camFront, 0, 0, half, half),
                new("RIGHT (-X)", camRight, half, 0, clampedSize, half),
                new("TOP (-Z)", camTop, 0, half, half, clampedSize),
                new("ISO 3/4", camIso, half, half, clampedSize, clampedSize)
            ],
            ViewKind.Front => [new("FRONT (+Y)", camFront, 0, 0, clampedSize, clampedSize)],
            ViewKind.Back => [new("BACK (-Y)", camBack, 0, 0, clampedSize, clampedSize)],
            ViewKind.Right => [new("RIGHT (-X)", camRight, 0, 0, clampedSize, clampedSize)],
            ViewKind.Left => [new("LEFT (+X)", camLeft, 0, 0, clampedSize, clampedSize)],
            ViewKind.Top => [new("TOP (-Z)", camTop, 0, 0, clampedSize, clampedSize)],
            ViewKind.Iso => [new("ISO 3/4", camIso, 0, 0, clampedSize, clampedSize)],
            _ => throw new ArgumentOutOfRangeException(nameof(view), view, "Unknown render view.")
        };

        SoftwareFramebuffer fb = t_framebuffer ??= new SoftwareFramebuffer();
        fb.Reset(clampedSize, clampedSize);

        // Separate opaque vs translucent passes so blended glass composite cleanly.
        var opaqueTris = new List<RenderTri>(tris.Count);
        var blendTris = new List<RenderTri>(16);
        for (int i = 0; i < tris.Count; i++)
        {
            if (tris[i].Alpha < 0.99f)
            {
                blendTris.Add(tris[i]);
            }
            else
            {
                opaqueTris.Add(tris[i]);
            }
        }

        int labelScale = clampedSize >= 768 ? 2 : 1;

        for (int vi = 0; vi < views.Length; vi++)
        {
            ViewSpec spec = views[vi];
            ProjectSceneBounds(
                sceneBounds, spec.Cam,
                out double uMin, out double uMax,
                out double vMin, out double vMax,
                out double dMin, out double dMax);

            int vpW = spec.X1 - spec.X0;
            int vpH = spec.Y1 - spec.Y0;
            double spanU = System.Math.Max(uMax - uMin, 1e-6);
            double spanV = System.Math.Max(vMax - vMin, 1e-6);
            double spanD = System.Math.Max(dMax - dMin, 1e-6);

            // Keep a 12% studio breathing margin around geometry inside each viewport.
            double usableW = vpW * 0.78;
            double usableH = vpH * 0.78;
            double scale = System.Math.Min(usableW / spanU, usableH / spanV);

            double uMid = 0.5 * (uMin + uMax);
            double vMid = 0.5 * (vMin + vMax);
            double cx = spec.X0 + (vpW * 0.5);
            double cy = spec.Y0 + (vpH * 0.5) + (labelScale * 4.0);
            double invSpanD = 1.0 / spanD;

            // Camera-relative studio lights (key upper-left, fill lower-right, rim behind).
            Vec3 keyDir = ((spec.Cam.Right * -0.45) + (spec.Cam.Up * 0.65) - (spec.Cam.Forward * 0.75)).Normalized();
            Vec3 fillDir = ((spec.Cam.Right * 0.60) - (spec.Cam.Up * 0.20) - (spec.Cam.Forward * 0.55)).Normalized();
            Vec3 halfVec = (keyDir - spec.Cam.Forward).Normalized();

            // 1. Opaque Z-buffered rasterization.
            for (int ti = 0; ti < opaqueTris.Count; ti++)
            {
                RasterizeTriangle(
                    fb, opaqueTris[ti], spec, uMid, vMid, dMin, invSpanD, scale, cx, cy,
                    keyDir, fillDir, halfVec, isBlend: false);
            }

            // 2. Branchless 8-neighbour SSAO-lite and depth silhouettes.
            fb.ApplySsaoAndSilhouettes(spec.X0, spec.Y0, spec.X1, spec.Y1);

            // 3. Z-tested sharp feature-edge overlay (subtle architectural crispness).
            for (int ei = 0; ei < sharpEdges.Count; ei++)
            {
                SharpEdge edge = sharpEdges[ei];
                ProjectPoint(edge.A, spec.Cam, uMid, vMid, dMin, invSpanD, scale, cx, cy, out float ax, out float ay, out float az);
                ProjectPoint(edge.B, spec.Cam, uMid, vMid, dMin, invSpanD, scale, cx, cy, out float bx, out float by, out float bz);
                fb.DrawDepthTestedLine(ax, ay, az, bx, by, bz, spec.X0, spec.Y0, spec.X1, spec.Y1, 42, 50, 66, alpha: 0.35f);
            }

            // 4. Translucent/glass overlay pass (depth-tested, no Z-write, alpha-blended).
            for (int ti = 0; ti < blendTris.Count; ti++)
            {
                RasterizeTriangle(
                    fb, blendTris[ti], spec, uMid, vMid, dMin, invSpanD, scale, cx, cy,
                    keyDir, fillDir, halfVec, isBlend: true);
            }

            // 5. Crisp viewport label.
            if (opts.Labels)
            {
                fb.DrawLabel(spec.X0 + 8, spec.Y0 + 8, spec.Label, labelScale);
            }
        }

        if (drawCrosshairs && !opts.Transparent)
        {
            fb.DrawQuadCrosshairs();
        }

        return opts.Transparent
            ? EncodeTransparentRgba(fb, blendTris.Count > 0)
            : PngEncoder.EncodeRgb24(fb.Width, fb.Height, fb.Rgb);
    }

    public static byte[] RenderCamera(PolyMesh mesh, CameraFrame camera, bool transparent = false)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(camera);
        if (mesh.IsEmpty)
        {
            throw new InvalidOperationException("cannot render empty mesh.");
        }

        return RenderSceneCamera([mesh], camera, transparent);
    }

    public static byte[] RenderSceneCamera(IReadOnlyList<PolyMesh> parts, CameraFrame camera, bool transparent = false)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(camera);
        camera.Validate();

        Vec3 eye = camera.Eye;
        Vec3 direction = camera.Target - eye;
        OrthoCam axes = OrthoCam.FromDirection(direction, camera.Up.Normalized());
        bool perspective = camera.FovYDegrees.HasValue;
        double height = camera.Height;
        double camScale = perspective
            ? (height * 0.5) / System.Math.Tan((camera.FovYDegrees!.Value * System.Math.PI / 180.0) * 0.5)
            : height / camera.OrthoHeight!.Value;
        double near = direction.Length * 1e-4;
        double cx = camera.Width * 0.5;
        double cy = height * 0.5;

        double lo = double.PositiveInfinity;
        double hi = double.NegativeInfinity;
        bool hasAnyVert = false;
        for (int pi = 0; pi < parts.Count; pi++)
        {
            PolyMesh mesh = parts[pi];
            if (mesh is null || mesh.IsEmpty)
            {
                continue;
            }

            hasAnyVert = true;
            for (int vi = 0; vi < mesh.Vertices.Length; vi++)
            {
                double d = System.Math.Max((mesh.Vertices[vi] - eye).Dot(axes.Forward), near);
                if (d < lo)
                {
                    lo = d;
                }

                if (d > hi)
                {
                    hi = d;
                }
            }
        }

        if (!hasAnyVert)
        {
            throw new InvalidOperationException("cannot render empty scene.");
        }

        if (perspective)
        {
            lo = -1.0 / lo;
            hi = -1.0 / hi;
        }

        double depthOrigin = perspective ? hi : lo;
        double depthSpan = System.Math.Max(hi - lo, 1e-12);
        double invDepthSpan = 1.0 / depthSpan;

        var tris = new List<RenderTri>(1024);
        var sharpEdges = new List<SharpEdge>(256);
        for (int pi = 0; pi < parts.Count; pi++)
        {
            PolyMesh mesh = parts[pi];
            if (mesh is null || mesh.IsEmpty)
            {
                continue;
            }

            PolyMesh effective = ClipAgainstNearPlane(mesh, eye, axes.Forward, near);
            if (!effective.IsEmpty)
            {
                ExtractTrianglesAndSharpEdges(effective, tris, sharpEdges);
            }
        }

        SoftwareFramebuffer fb = t_framebuffer ??= new SoftwareFramebuffer();
        fb.Reset(camera.Width, camera.Height);

        var opaqueTris = new List<RenderTri>(tris.Count);
        var blendTris = new List<RenderTri>(16);
        for (int i = 0; i < tris.Count; i++)
        {
            if (tris[i].Alpha < 0.99f)
            {
                blendTris.Add(tris[i]);
            }
            else
            {
                opaqueTris.Add(tris[i]);
            }
        }

        Vec3 keyDir = ((axes.Right * -0.45) + (axes.Up * 0.65) - (axes.Forward * 0.75)).Normalized();
        Vec3 fillDir = ((axes.Right * 0.60) - (axes.Up * 0.20) - (axes.Forward * 0.55)).Normalized();
        Vec3 halfVec = (keyDir - axes.Forward).Normalized();

        for (int ti = 0; ti < opaqueTris.Count; ti++)
        {
            RasterizeCameraTriangle(
                fb, opaqueTris[ti], axes, eye, cx, cy, camScale, perspective, depthOrigin, invDepthSpan,
                keyDir, fillDir, halfVec, isBlend: false);
        }

        fb.ApplySsaoAndSilhouettes(0, 0, camera.Width, camera.Height);

        for (int ei = 0; ei < sharpEdges.Count; ei++)
        {
            SharpEdge edge = sharpEdges[ei];
            ProjectCameraPoint(edge.A, axes, eye, cx, cy, camScale, perspective, depthOrigin, invDepthSpan, out float ax, out float ay, out float az);
            ProjectCameraPoint(edge.B, axes, eye, cx, cy, camScale, perspective, depthOrigin, invDepthSpan, out float bx, out float by, out float bz);
            fb.DrawDepthTestedLine(ax, ay, az, bx, by, bz, 0, 0, camera.Width, camera.Height, 42, 50, 66, alpha: 0.35f);
        }

        for (int ti = 0; ti < blendTris.Count; ti++)
        {
            RasterizeCameraTriangle(
                fb, blendTris[ti], axes, eye, cx, cy, camScale, perspective, depthOrigin, invDepthSpan,
                keyDir, fillDir, halfVec, isBlend: true);
        }

        return transparent
            ? EncodeTransparentRgba(fb, blendTris.Count > 0)
            : PngEncoder.EncodeRgb24(fb.Width, fb.Height, fb.Rgb);
    }

    private static byte[] EncodeTransparentRgba(SoftwareFramebuffer fb, bool hadBlend)
    {
        int pixels = fb.Width * fb.Height;
        byte[] rgba = new byte[pixels * 4];
        byte[] rgb = fb.Rgb;
        float[] depth = fb.Depth;
        _ = hadBlend;

        for (int i = 0; i < pixels; i++)
        {
            int si = i * 3;
            int di = i * 4;
            bool hit = depth[i] <= 1.5f;
            if (hit)
            {
                rgba[di] = rgb[si];
                rgba[di + 1] = rgb[si + 1];
                rgba[di + 2] = rgb[si + 2];
                rgba[di + 3] = 255;
            }
        }

        return PngEncoder.EncodeRgba32(fb.Width, fb.Height, rgba);
    }

    private static PolyMesh ClipAgainstNearPlane(PolyMesh mesh, Vec3 eye, Vec3 fwd, double near)
    {
        bool needsClip = false;
        for (int i = 0; i < mesh.Vertices.Length; i++)
        {
            if ((mesh.Vertices[i] - eye).Dot(fwd) < near)
            {
                needsClip = true;
                break;
            }
        }

        if (!needsClip)
        {
            return mesh;
        }

        var builder = new PolyMeshBuilder(mesh.Vertices.Length + 16, mesh.Faces.Length + 16)
        {
            SmoothAngleDeg = mesh.SmoothAngleDeg,
            WeightedNormals = mesh.WeightedNormals
        };
        for (int m = 0; m < mesh.Materials.Length; m++)
        {
            builder.AddMaterial(mesh.Materials[m]);
        }

        for (int v = 0; v < mesh.Vertices.Length; v++)
        {
            builder.AddVertex(mesh.Vertices[v]);
        }

        var intersections = new SortedDictionary<ulong, int>();
        Span<int> uArr = stackalloc int[3];
        Span<int> vArr = stackalloc int[3];
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            Face face = mesh.Faces[fi];
            bool allInFront = true;
            for (int k = 0; k < face.VertexCount; k++)
            {
                if ((mesh.Vertices[face.VertexIndices[k]] - eye).Dot(fwd) < near)
                {
                    allInFront = false;
                    break;
                }
            }

            if (allInFront)
            {
                builder.AddRawFace(face);
                continue;
            }

            (int A, int B, int C)[] tris = mesh.TriangulateFace(fi);
            for (int ti = 0; ti < tris.Length; ti++)
            {
                var (ta, tb, tc) = tris[ti];
                var clipped = new List<int>(4);
                uArr[0] = ta;
                uArr[1] = tb;
                uArr[2] = tc;
                vArr[0] = tb;
                vArr[1] = tc;
                vArr[2] = ta;
                for (int e = 0; e < 3; e++)
                {
                    int a = uArr[e];
                    int b = vArr[e];
                    Vec3 p = mesh.Vertices[a];
                    Vec3 q = mesh.Vertices[b];
                    double da = (p - eye).Dot(fwd);
                    double db = (q - eye).Dot(fwd);
                    if (da >= near)
                    {
                        clipped.Add(a);
                    }

                    if ((da < near && db > near) || (da > near && db < near))
                    {
                        ulong key = EdgeKey.Undirected(a, b);
                        if (!intersections.TryGetValue(key, out int mid))
                        {
                            double t = (near - da) / (db - da);
                            mid = builder.AddVertex(p + ((q - p) * t));
                            intersections[key] = mid;
                        }

                        clipped.Add(mid);
                    }
                }

                if (clipped.Count >= 3)
                {
                    builder.AddFaceWithTags(
                        [.. clipped],
                        face.OpId,
                        face.Tags,
                        face.MaterialId,
                        face.Lineage);
                }
            }
        }

        return builder.Build();
    }

    private static void ProjectCameraPoint(
        Vec3 p,
        OrthoCam axes,
        Vec3 eye,
        double cx,
        double cy,
        double camScale,
        bool perspective,
        double depthOrigin,
        double invDepthSpan,
        out float sx,
        out float sy,
        out float sz)
    {
        Vec3 offset = p - eye;
        double d = offset.Dot(axes.Forward);
        double s = perspective ? (camScale / System.Math.Max(d, 1e-12)) : camScale;
        sx = (float)(cx + (offset.Dot(axes.Right) * s));
        sy = (float)(cy - (offset.Dot(axes.Up) * s));
        double z = perspective ? (-1.0 / System.Math.Max(d, 1e-12)) : d;
        sz = (float)((z - depthOrigin) * invDepthSpan);
    }

    private static void RasterizeCameraTriangle(
        SoftwareFramebuffer fb,
        in RenderTri tri,
        OrthoCam axes,
        Vec3 eye,
        double cx,
        double cy,
        double camScale,
        bool perspective,
        double depthOrigin,
        double invDepthSpan,
        Vec3 keyDir,
        Vec3 fillDir,
        Vec3 halfVec,
        bool isBlend)
    {
        double viewDot = -tri.Normal.Dot(axes.Forward);
        Vec3 n = tri.Normal;
        if (viewDot < -1e-6)
        {
            if (!isBlend)
            {
                return;
            }

            n = -n;
            viewDot = -viewDot;
        }

        ProjectCameraPoint(tri.V0, axes, eye, cx, cy, camScale, perspective, depthOrigin, invDepthSpan, out float x0, out float y0, out float z0);
        ProjectCameraPoint(tri.V1, axes, eye, cx, cy, camScale, perspective, depthOrigin, invDepthSpan, out float x1, out float y1, out float z1);
        ProjectCameraPoint(tri.V2, axes, eye, cx, cy, camScale, perspective, depthOrigin, invDepthSpan, out float x2, out float y2, out float z2);

        float area = EdgeFunction(x0, y0, x1, y1, x2, y2);
        if (MathF.Abs(area) < 1e-4f)
        {
            return;
        }

        if (area < 0.0f)
        {
            (x1, x2) = (x2, x1);
            (y1, y2) = (y2, y1);
            (z1, z2) = (z2, z1);
            area = -area;
        }

        int minX = System.Math.Max(0, (int)MathF.Floor(System.Math.Min(x0, System.Math.Min(x1, x2))));
        int maxX = System.Math.Min(fb.Width - 1, (int)MathF.Ceiling(System.Math.Max(x0, System.Math.Max(x1, x2))));
        int minY = System.Math.Max(0, (int)MathF.Floor(System.Math.Min(y0, System.Math.Min(y1, y2))));
        int maxY = System.Math.Min(fb.Height - 1, (int)MathF.Ceiling(System.Math.Max(y0, System.Math.Max(y1, y2))));
        if (minX > maxX || minY > maxY)
        {
            return;
        }

        float hemi = 0.24f + (0.14f * (float)(0.5 * (n.Dot(axes.Up) + 1.0)));
        float diffKey = (float)System.Math.Max(n.Dot(keyDir), 0.0) * 0.62f;
        float diffFill = (float)System.Math.Max(n.Dot(fillDir), 0.0) * 0.22f;
        float diffuse = hemi + diffKey + diffFill;

        float shininess = 8.0f + ((1.0f - tri.Roughness) * 56.0f);
        float ndh = (float)System.Math.Max(n.Dot(halfVec), 0.0);
        float spec = MathF.Pow(ndh, shininess) * (0.18f + (0.55f * tri.Metallic)) * (1.0f - (0.6f * tri.Roughness));
        float rim = MathF.Pow(1.0f - System.Math.Clamp((float)viewDot, 0.0f, 1.0f), 2.5f) * 0.16f;

        float baseRf = tri.BaseR / 255.0f;
        float baseGf = tri.BaseG / 255.0f;
        float baseBf = tri.BaseB / 255.0f;

        float specR = (spec * ((1.0f - tri.Metallic) + (tri.Metallic * baseRf))) + rim;
        float specG = (spec * ((1.0f - tri.Metallic) + (tri.Metallic * baseGf))) + rim;
        float specB = (spec * ((1.0f - tri.Metallic) + (tri.Metallic * baseBf))) + (rim * 1.1f);

        byte shadeR = (byte)System.Math.Clamp(MathF.Round(((baseRf * diffuse) + specR + tri.EmissiveR) * 255.0f), 0.0f, 255.0f);
        byte shadeG = (byte)System.Math.Clamp(MathF.Round(((baseGf * diffuse) + specG + tri.EmissiveG) * 255.0f), 0.0f, 255.0f);
        byte shadeB = (byte)System.Math.Clamp(MathF.Round(((baseBf * diffuse) + specB + tri.EmissiveB) * 255.0f), 0.0f, 255.0f);

        float invArea = 1.0f / area;
        int fbW = fb.Width;
        float[] zbuf = fb.Depth;
        byte[] rgb = fb.Rgb;
        float alpha = tri.Alpha;
        float oma = 1.0f - alpha;

        for (int py = minY; py <= maxY; py++)
        {
            float fy = py + 0.5f;
            int rowOff = py * fbW;

            for (int px = minX; px <= maxX; px++)
            {
                float fx = px + 0.5f;
                float w0 = EdgeFunction(x1, y1, x2, y2, fx, fy);
                if (w0 < -1e-4f)
                {
                    continue;
                }

                float w1 = EdgeFunction(x2, y2, x0, y0, fx, fy);
                if (w1 < -1e-4f)
                {
                    continue;
                }

                float w2 = EdgeFunction(x0, y0, x1, y1, fx, fy);
                if (w2 < -1e-4f)
                {
                    continue;
                }

                float z = ((w0 * z0) + (w1 * z1) + (w2 * z2)) * invArea;
                int idx = rowOff + px;

                if (z < zbuf[idx])
                {
                    int ci = idx * 3;
                    if (!isBlend)
                    {
                        zbuf[idx] = z;
                        rgb[ci] = shadeR;
                        rgb[ci + 1] = shadeG;
                        rgb[ci + 2] = shadeB;
                    }
                    else
                    {
                        rgb[ci] = (byte)((rgb[ci] * oma) + (shadeR * alpha));
                        rgb[ci + 1] = (byte)((rgb[ci + 1] * oma) + (shadeG * alpha));
                        rgb[ci + 2] = (byte)((rgb[ci + 2] * oma) + (shadeB * alpha));
                    }
                }
            }
        }
    }

    private static void ExtractTrianglesAndSharpEdges(
        PolyMesh mesh,
        List<RenderTri> outTris,
        List<SharpEdge> outSharpEdges)
    {
        var mats = mesh.Materials;

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            Face f = mesh.Faces[fi];
            var fv = f.VertexIndices;
            if (fv.Length < 3)
            {
                continue;
            }

            // Default studio cool steel-gray when no explicit material is assigned.
            float r = 0.64f, g = 0.71f, b = 0.79f, a = 1.0f;
            float metallic = 0.15f, roughness = 0.45f;
            float er = 0.0f, eg = 0.0f, eb = 0.0f;

            if (!mats.IsDefaultOrEmpty && f.MaterialId < mats.Length)
            {
                MaterialDescriptor mat = mats[f.MaterialId];
                r = System.Math.Clamp(mat.Color.R, 0.0f, 1.0f);
                g = System.Math.Clamp(mat.Color.G, 0.0f, 1.0f);
                b = System.Math.Clamp(mat.Color.B, 0.0f, 1.0f);
                a = System.Math.Clamp(mat.Color.A * (1.0f - (0.65f * mat.Transmission)), 0.08f, 1.0f);
                metallic = mat.Metallic;
                roughness = mat.Roughness;
                if (mat.Emissive.IsNonZero)
                {
                    float es = System.Math.Clamp(mat.EmissiveStrength, 0.0f, 4.0f);
                    er = mat.Emissive.R * es;
                    eg = mat.Emissive.G * es;
                    eb = mat.Emissive.B * es;
                }
            }

            byte br = (byte)System.Math.Clamp(MathF.Round(r * 255.0f), 0.0f, 255.0f);
            byte bg = (byte)System.Math.Clamp(MathF.Round(g * 255.0f), 0.0f, 255.0f);
            byte bb = (byte)System.Math.Clamp(MathF.Round(b * 255.0f), 0.0f, 255.0f);

            Vec3 v0 = mesh.Vertices[fv[0]];
            for (int k = 1; k < fv.Length - 1; k++)
            {
                Vec3 v1 = mesh.Vertices[fv[k]];
                Vec3 v2 = mesh.Vertices[fv[k + 1]];
                Vec3 n = (v1 - v0).Cross(v2 - v0).Normalized();
                if (n.LengthSquared < 1e-12)
                {
                    continue;
                }

                outTris.Add(new RenderTri(v0, v1, v2, n, br, bg, bb, a, metallic, roughness, er, eg, eb));
            }
        }

        // Extract sharp feature edges (>= 30 degree dihedral or boundary) for line overlays.
        HalfEdgeAdjacency adj = HalfEdgeAdjacency.Build(mesh);
        ReadOnlySpan<ResolvedEdge> edges = adj.Edges;
        for (int i = 0; i < edges.Length; i++)
        {
            ResolvedEdge e = edges[i];
            if (e.IsBoundary || e.DihedralDegrees >= 30.0)
            {
                outSharpEdges.Add(new SharpEdge(mesh.Vertices[e.VertexA], mesh.Vertices[e.VertexB]));
            }
        }
    }

    private static void ProjectSceneBounds(
        Aabb bb,
        OrthoCam cam,
        out double uMin, out double uMax,
        out double vMin, out double vMax,
        out double dMin, out double dMax)
    {
        uMin = vMin = dMin = double.PositiveInfinity;
        uMax = vMax = dMax = double.NegativeInfinity;

        for (int corner = 0; corner < 8; corner++)
        {
            Vec3 p = new(
                (corner & 1) == 0 ? bb.Min.X : bb.Max.X,
                (corner & 2) == 0 ? bb.Min.Y : bb.Max.Y,
                (corner & 4) == 0 ? bb.Min.Z : bb.Max.Z);

            double u = p.Dot(cam.Right);
            double v = p.Dot(cam.Up);
            double d = p.Dot(cam.Forward);

            if (u < uMin)
            {
                uMin = u;
            }

            if (u > uMax)
            {
                uMax = u;
            }

            if (v < vMin)
            {
                vMin = v;
            }

            if (v > vMax)
            {
                vMax = v;
            }

            if (d < dMin)
            {
                dMin = d;
            }

            if (d > dMax)
            {
                dMax = d;
            }
        }
    }

    private static void ProjectPoint(
        Vec3 p,
        OrthoCam cam,
        double uMid,
        double vMid,
        double dMin,
        double invSpanD,
        double scale,
        double cx,
        double cy,
        out float sx,
        out float sy,
        out float sz)
    {
        sx = (float)(cx + ((p.Dot(cam.Right) - uMid) * scale));
        sy = (float)(cy - ((p.Dot(cam.Up) - vMid) * scale));
        sz = (float)System.Math.Clamp((p.Dot(cam.Forward) - dMin) * invSpanD, 0.0, 1.0);
    }

    private static void RasterizeTriangle(
        SoftwareFramebuffer fb,
        in RenderTri tri,
        in ViewSpec vp,
        double uMid,
        double vMid,
        double dMin,
        double invSpanD,
        double scale,
        double cx,
        double cy,
        Vec3 keyDir,
        Vec3 fillDir,
        Vec3 halfVec,
        bool isBlend)
    {
        // Backface cull opaque triangles (two-sided lighting for translucent glass).
        double viewDot = -tri.Normal.Dot(vp.Cam.Forward);
        Vec3 n = tri.Normal;
        if (viewDot < -1e-6)
        {
            if (!isBlend)
            {
                return;
            }

            n = -n;
            viewDot = -viewDot;
        }

        ProjectPoint(tri.V0, vp.Cam, uMid, vMid, dMin, invSpanD, scale, cx, cy, out float x0, out float y0, out float z0);
        ProjectPoint(tri.V1, vp.Cam, uMid, vMid, dMin, invSpanD, scale, cx, cy, out float x1, out float y1, out float z1);
        ProjectPoint(tri.V2, vp.Cam, uMid, vMid, dMin, invSpanD, scale, cx, cy, out float x2, out float y2, out float z2);

        float area = EdgeFunction(x0, y0, x1, y1, x2, y2);
        if (MathF.Abs(area) < 1e-4f)
        {
            return;
        }

        // Ensure positive screen-space winding for the barycentric loop.
        if (area < 0.0f)
        {
            (x1, x2) = (x2, x1);
            (y1, y2) = (y2, y1);
            (z1, z2) = (z2, z1);
            area = -area;
        }

        int minX = System.Math.Max(vp.X0, (int)MathF.Floor(System.Math.Min(x0, System.Math.Min(x1, x2))));
        int maxX = System.Math.Min(vp.X1 - 1, (int)MathF.Ceiling(System.Math.Max(x0, System.Math.Max(x1, x2))));
        int minY = System.Math.Max(vp.Y0, (int)MathF.Floor(System.Math.Min(y0, System.Math.Min(y1, y2))));
        int maxY = System.Math.Min(vp.Y1 - 1, (int)MathF.Ceiling(System.Math.Max(y0, System.Math.Max(y1, y2))));
        if (minX > maxX || minY > maxY)
        {
            return;
        }

        // Hemisphere + key + fill + Blinn-Phong specular + rim studio lighting.
        float hemi = 0.24f + (0.14f * (float)(0.5 * (n.Dot(vp.Cam.Up) + 1.0)));
        float diffKey = (float)System.Math.Max(n.Dot(keyDir), 0.0) * 0.62f;
        float diffFill = (float)System.Math.Max(n.Dot(fillDir), 0.0) * 0.22f;
        float diffuse = hemi + diffKey + diffFill;

        float shininess = 8.0f + ((1.0f - tri.Roughness) * 56.0f);
        float ndh = (float)System.Math.Max(n.Dot(halfVec), 0.0);
        float spec = MathF.Pow(ndh, shininess) * (0.18f + (0.55f * tri.Metallic)) * (1.0f - (0.6f * tri.Roughness));
        float rim = MathF.Pow(1.0f - System.Math.Clamp((float)viewDot, 0.0f, 1.0f), 2.5f) * 0.16f;

        float baseRf = tri.BaseR / 255.0f;
        float baseGf = tri.BaseG / 255.0f;
        float baseBf = tri.BaseB / 255.0f;

        float specR = (spec * ((1.0f - tri.Metallic) + (tri.Metallic * baseRf))) + rim;
        float specG = (spec * ((1.0f - tri.Metallic) + (tri.Metallic * baseGf))) + rim;
        float specB = (spec * ((1.0f - tri.Metallic) + (tri.Metallic * baseBf))) + (rim * 1.1f);

        byte shadeR = (byte)System.Math.Clamp(MathF.Round(((baseRf * diffuse) + specR + tri.EmissiveR) * 255.0f), 0.0f, 255.0f);
        byte shadeG = (byte)System.Math.Clamp(MathF.Round(((baseGf * diffuse) + specG + tri.EmissiveG) * 255.0f), 0.0f, 255.0f);
        byte shadeB = (byte)System.Math.Clamp(MathF.Round(((baseBf * diffuse) + specB + tri.EmissiveB) * 255.0f), 0.0f, 255.0f);

        float invArea = 1.0f / area;
        int fbW = fb.Width;
        float[] zbuf = fb.Depth;
        byte[] rgb = fb.Rgb;
        float alpha = tri.Alpha;
        float oma = 1.0f - alpha;

        for (int py = minY; py <= maxY; py++)
        {
            float fy = py + 0.5f;
            int rowOff = py * fbW;

            for (int px = minX; px <= maxX; px++)
            {
                float fx = px + 0.5f;
                float w0 = EdgeFunction(x1, y1, x2, y2, fx, fy);
                if (w0 < -1e-4f)
                {
                    continue;
                }

                float w1 = EdgeFunction(x2, y2, x0, y0, fx, fy);
                if (w1 < -1e-4f)
                {
                    continue;
                }

                float w2 = EdgeFunction(x0, y0, x1, y1, fx, fy);
                if (w2 < -1e-4f)
                {
                    continue;
                }

                float z = ((w0 * z0) + (w1 * z1) + (w2 * z2)) * invArea;
                int idx = rowOff + px;

                if (z < zbuf[idx])
                {
                    int ci = idx * 3;
                    if (!isBlend)
                    {
                        zbuf[idx] = z;
                        rgb[ci] = shadeR;
                        rgb[ci + 1] = shadeG;
                        rgb[ci + 2] = shadeB;
                    }
                    else
                    {
                        rgb[ci] = (byte)((rgb[ci] * oma) + (shadeR * alpha));
                        rgb[ci + 1] = (byte)((rgb[ci + 1] * oma) + (shadeG * alpha));
                        rgb[ci + 2] = (byte)((rgb[ci + 2] * oma) + (shadeB * alpha));
                    }
                }
            }
        }
    }

    private static float EdgeFunction(float ax, float ay, float bx, float by, float px, float py) =>
        ((px - ax) * (by - ay)) - ((py - ay) * (bx - ax));
}
