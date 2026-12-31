using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.IO.Exporters;

public static class StepExporter
{
    public static byte[] ExportBytes(PolyMesh mesh, LengthUnit unit = LengthUnit.Meter)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
        {
            throw new InvalidOperationException("Cannot export empty mesh to STEP.");
        }

        return ExportSceneBytes([("sculta_solid", mesh)], unit);
    }

    public static byte[] ExportSceneBytes(
        IReadOnlyList<(string Name, PolyMesh Mesh)> parts,
        LengthUnit unit = LengthUnit.Meter) =>
        AnalyticStepExporter.ExportSceneBytes(parts, unit);

    internal static byte[] ExportFacetedSceneBytes(
        IReadOnlyList<(string Name, PolyMesh Mesh)> parts,
        LengthUnit unit = LengthUnit.Meter)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0)
        {
            throw new InvalidOperationException("Cannot export empty scene to STEP.");
        }

        var sb = new StringBuilder(4096);
        sb.Append("ISO-10303-21;\n");
        sb.Append("HEADER;\n");
        sb.Append("FILE_DESCRIPTION(('Sculta faceted B-Rep'),'2;1');\n");
        sb.Append("FILE_NAME('sculta.step','2026-01-01T00:00:00',('sculta'),('sculta'),'sculta-io 0.6.0','sculta','');\n");
        sb.Append("FILE_SCHEMA(('AUTOMOTIVE_DESIGN { 1 0 10303 214 1 1 1 1 }'));\n");
        sb.Append("ENDSEC;\n");
        sb.Append("DATA;\n");

        int nextId = 1;
        int Emit(string entity)
        {
            int id = nextId++;
            sb.Append('#');
            sb.Append(id.ToString(CultureInfo.InvariantCulture));
            sb.Append('=');
            sb.Append(entity);
            sb.Append(";\n");
            return id;
        }

        int appCtx = Emit("APPLICATION_CONTEXT('automotive design')");
        Emit(string.Create(CultureInfo.InvariantCulture,
            $"APPLICATION_PROTOCOL_DEFINITION('international standard','automotive_design',2000,#{appCtx})"));
        int prodCtx = Emit(string.Create(CultureInfo.InvariantCulture,
            $"PRODUCT_CONTEXT('',# {appCtx},'mechanical')").Replace("# ", "#"));
        int prod = Emit(string.Create(CultureInfo.InvariantCulture,
            $"PRODUCT('sculta_model','sculta_model','',(#{prodCtx}))"));
        int pdf = Emit(string.Create(CultureInfo.InvariantCulture,
            $"PRODUCT_DEFINITION_FORMATION('1','',#{prod})"));
        int pdc = Emit(string.Create(CultureInfo.InvariantCulture,
            $"PRODUCT_DEFINITION_CONTEXT('part definition',#{appCtx},'design')"));
        int pd = Emit(string.Create(CultureInfo.InvariantCulture,
            $"PRODUCT_DEFINITION('design','',#{pdf},#{pdc})"));
        int pds = Emit(string.Create(CultureInfo.InvariantCulture,
            $"PRODUCT_DEFINITION_SHAPE('','',#{pd})"));

        // Unit declarations
        int lengthUnitId = EmitLengthUnit(unit, Emit);
        int angleUnitId = Emit("( NAMED_UNIT(*) PLANE_ANGLE_UNIT() SI_UNIT($,.RADIAN.) )");
        int solidAngleUnitId = Emit("( NAMED_UNIT(*) SI_UNIT($,.STERADIAN.) SOLID_ANGLE_UNIT() )");

        double accuracyInModelUnits = 1e-6 / unit.MetersPerUnit;
        int uncertaintyId = Emit(string.Create(CultureInfo.InvariantCulture,
            $"UNCERTAINTY_MEASURE_WITH_UNIT(LENGTH_MEASURE({accuracyInModelUnits:E6}),#{lengthUnitId},'distance_accuracy_value','confusion accuracy')"));
        int geomCtxId = Emit(string.Create(CultureInfo.InvariantCulture,
            $"( GEOMETRIC_REPRESENTATION_CONTEXT(3) GLOBAL_UNCERTAINTY_ASSIGNED_CONTEXT((#{uncertaintyId})) GLOBAL_UNIT_ASSIGNED_CONTEXT((#{lengthUnitId},#{angleUnitId},#{solidAngleUnitId})) REPRESENTATION_CONTEXT('Context3D','3D Context') )"));

        int originPt = Emit("CARTESIAN_POINT('',(0.,0.,0.))");
        int dirZ = Emit("DIRECTION('',(0.,0.,1.))");
        int dirX = Emit("DIRECTION('',(1.,0.,0.))");
        int axisPlacement = Emit(string.Create(CultureInfo.InvariantCulture,
            $"AXIS2_PLACEMENT_3D('',#{originPt},#{dirZ},#{dirX})"));

        var brepIds = new List<int>(parts.Count);
        for (int pi = 0; pi < parts.Count; pi++)
        {
            (string rawName, PolyMesh mesh) = parts[pi];
            if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
            {
                continue;
            }

            string solidName = EscapeStepString(string.IsNullOrWhiteSpace(rawName) ? $"solid_{pi}" : rawName);
            var cpIds = new int[mesh.Vertices.Length];
            for (int vi = 0; vi < mesh.Vertices.Length; vi++)
            {
                Vec3 v = mesh.Vertices[vi];
                cpIds[vi] = Emit(string.Create(CultureInfo.InvariantCulture,
                    $"CARTESIAN_POINT('',({v.X:G17},{v.Y:G17},{v.Z:G17}))"));
            }

            var faceIds = new List<int>(mesh.Faces.Length);
            var loopRefBuf = new StringBuilder(64);
            for (int fi = 0; fi < mesh.Faces.Length; fi++)
            {
                var verts = mesh.Faces[fi].VertexIndices;
                if (verts.Length < 3)
                {
                    continue;
                }

                loopRefBuf.Clear();
                for (int k = 0; k < verts.Length; k++)
                {
                    if (k > 0) loopRefBuf.Append(',');
                    loopRefBuf.Append('#');
                    loopRefBuf.Append(cpIds[verts[k]].ToString(CultureInfo.InvariantCulture));
                }

                int polyLoop = Emit($"POLY_LOOP('',({loopRefBuf}))");
                int bound = Emit(string.Create(CultureInfo.InvariantCulture,
                    $"FACE_OUTER_BOUND('',#{polyLoop},.T.)"));
                int face = Emit(string.Create(CultureInfo.InvariantCulture,
                    $"FACE('',(#{bound}))"));
                faceIds.Add(face);
            }

            if (faceIds.Count == 0)
            {
                continue;
            }

            var shellRefs = new StringBuilder(faceIds.Count * 8);
            for (int i = 0; i < faceIds.Count; i++)
            {
                if (i > 0) shellRefs.Append(',');
                shellRefs.Append('#');
                shellRefs.Append(faceIds[i].ToString(CultureInfo.InvariantCulture));
            }

            int shellId = Emit($"CLOSED_SHELL('',({shellRefs}))");
            int brepId = Emit($"FACETED_BREP('{solidName}',#{shellId})");
            brepIds.Add(brepId);
        }

        if (brepIds.Count == 0)
        {
            throw new InvalidOperationException("Scene had no non-empty solids to export to STEP.");
        }

        var repItems = new StringBuilder(brepIds.Count * 8 + 16);
        repItems.Append('#');
        repItems.Append(axisPlacement.ToString(CultureInfo.InvariantCulture));
        for (int i = 0; i < brepIds.Count; i++)
        {
            repItems.Append(",#");
            repItems.Append(brepIds[i].ToString(CultureInfo.InvariantCulture));
        }

        int shapeRep = Emit($"FACETED_BREP_SHAPE_REPRESENTATION('sculta_model',({repItems}),#{geomCtxId})");
        Emit(string.Create(CultureInfo.InvariantCulture,
            $"SHAPE_DEFINITION_REPRESENTATION(#{pds},#{shapeRep})"));

        sb.Append("ENDSEC;\n");
        sb.Append("END-ISO-10303-21;\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static int EmitLengthUnit(LengthUnit unit, Func<string, int> emit) =>
        unit switch
        {
            LengthUnit.Micrometer => emit("( LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT(.MICRO.,.METRE.) )"),
            LengthUnit.Millimeter => emit("( LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT(.MILLI.,.METRE.) )"),
            LengthUnit.Centimeter => emit("( LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT(.CENTI.,.METRE.) )"),
            LengthUnit.Meter => emit("( LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT($,.METRE.) )"),
            LengthUnit.Inch => EmitConversionLengthUnit("INCH", 25.4, emit),
            LengthUnit.Foot => EmitConversionLengthUnit("FOOT", 304.8, emit),
            _ => emit("( LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT($,.METRE.) )"),
        };

    private static int EmitConversionLengthUnit(string name, double millimeters, Func<string, int> emit)
    {
        int mmUnit = emit("( LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT(.MILLI.,.METRE.) )");
        int measure = emit(string.Create(CultureInfo.InvariantCulture,
            $"LENGTH_MEASURE_WITH_UNIT(LENGTH_MEASURE({millimeters:R}),#{mmUnit})"));
        int dimExp = emit("DIMENSIONAL_EXPONENTS(1.0,0.0,0.0,0.0,0.0,0.0,0.0)");
        return emit(string.Create(CultureInfo.InvariantCulture,
            $"( CONVERSION_BASED_UNIT('{name}',#{measure}) LENGTH_UNIT() NAMED_UNIT(#{dimExp}) )"));
    }

    private static string EscapeStepString(string s) => s.Replace("'", "''", StringComparison.Ordinal);
}

