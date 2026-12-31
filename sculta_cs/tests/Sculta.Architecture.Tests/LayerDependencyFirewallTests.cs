using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Architecture.Tests;

public sealed class LayerDependencyFirewallTests
{
    [Fact]
    public void Primitives_Has_Zero_Internal_Forma_Or_ThirdParty_Dependencies()
    {
        Assembly primitives = typeof(PolyMesh).Assembly;
        AssemblyName[] referenced = primitives.GetReferencedAssemblies();

        string[] disallowed = referenced
            .Select(a => a.Name ?? string.Empty)
            .Where(name =>
                !name.Equals("System.Runtime", StringComparison.Ordinal) &&
                !name.StartsWith("System.", StringComparison.Ordinal) &&
                !name.Equals("netstandard", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(disallowed);
    }

    [Fact]
    public void Primitives_Public_Diagnostics_Never_Expose_NonDeterministic_Collections()
    {
        Assembly primitives = typeof(PolyMesh).Assembly;

        var offenders = primitives
            .GetExportedTypes()
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Where(p => IsUnorderedCollection(p.PropertyType))
            .Select(p => $"{p.DeclaringType?.FullName}.{p.Name}")
            .ToArray();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Primitive_Meshes_Are_Immutable_On_Their_Public_Surface()
    {
        var mutableProperties = typeof(PolyMesh)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.SetMethod is not null && !IsInitOnly(p.SetMethod))
            .Select(p => p.Name)
            .ToArray();

        Assert.Empty(mutableProperties);
    }

    [Fact]
    public void Every_Exported_Class_Is_Sealed_Or_Abstract()
    {
        Assembly primitives = typeof(PolyMesh).Assembly;

        string[] open = primitives
            .GetExportedTypes()
            .Where(t => t.IsClass && !t.IsSealed && !t.IsAbstract)
            .Select(t => t.FullName ?? t.Name)
            .ToArray();

        Assert.Empty(open);
    }

    [Fact]
    public void Selector_Hierarchies_Are_Closed_To_External_Inheritance()
    {
        Type[] selectors =
        [
            typeof(Sculta.Primitives.Selectors.FaceSelector),
            typeof(Sculta.Primitives.Selectors.EdgeSelector)
        ];

        foreach (Type selector in selectors)
        {
            ConstructorInfo[] constructors = selector.GetConstructors(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            Assert.All(constructors, ctor =>
            {
                ParameterInfo[] parameters = ctor.GetParameters();
                bool isCompilerRecordCopyConstructor =
                    ctor.IsFamily &&
                    parameters.Length == 1 &&
                    parameters[0].ParameterType == selector;

                Assert.True(
                    ctor.IsFamilyAndAssembly || isCompilerRecordCopyConstructor,
                    $"{selector.Name} exposes a constructor that permits external inheritance.");
            });
        }
    }

    [Fact]
    public void All_Exported_Types_Live_In_The_Primitives_Namespace()
    {
        Assembly primitives = typeof(PolyMesh).Assembly;

        string[] misplaced = primitives
            .GetExportedTypes()
            .Where(t => t.Namespace is null || !t.Namespace.StartsWith("Sculta.Primitives", StringComparison.Ordinal))
            .Select(t => t.FullName ?? t.Name)
            .ToArray();

        Assert.Empty(misplaced);
    }

    [Fact]
    public void Kernel_Only_Depends_On_Primitives_And_Bcl()
    {
        Assembly kernel = typeof(Sculta.Kernel.Primitives.PrimitiveFactory).Assembly;

        string[] disallowed = kernel
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name =>
                !name.Equals("Sculta.Primitives", StringComparison.Ordinal) &&
                !name.Equals("System.Runtime", StringComparison.Ordinal) &&
                !name.StartsWith("System.", StringComparison.Ordinal) &&
                !name.Equals("netstandard", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(disallowed);
    }

    [Fact]
    public void Kernel_Internal_Builders_And_Adjacency_Are_Not_Publicly_Exposed()
    {
        Assembly kernel = typeof(Sculta.Kernel.Primitives.PrimitiveFactory).Assembly;

        string[] leaked = kernel
            .GetExportedTypes()
            .Where(t =>
                (t.Namespace?.Contains(".Builders", StringComparison.Ordinal) ?? false) ||
                (t.Namespace?.Contains(".Internal", StringComparison.Ordinal) ?? false))
            .Select(t => t.FullName ?? t.Name)
            .ToArray();

        Assert.Empty(leaked);
    }

    [Fact]
    public void Kernel_Public_Surface_Is_Limited_To_Narrow_Facades_And_ResolvedEdge()
    {
        Assembly kernel = typeof(Sculta.Kernel.Primitives.PrimitiveFactory).Assembly;

        string[] expected =
        [
            "Sculta.Kernel.Boolean.BoolOp",
            "Sculta.Kernel.Boolean.CsgBooleanEngine",
            "Sculta.Kernel.Boolean.IBooleanEngine",
            "Sculta.Kernel.Boolean.SdfSmoothBoolean",
            "Sculta.Kernel.Boolean.SmoothBoolOp",
            "Sculta.Kernel.Codecs.BinaryCodecs",
            "Sculta.Kernel.Curves.CurveService",
            "Sculta.Kernel.Curves.ICurveService",
            "Sculta.Kernel.Deform.IMeshDeformationService",
            "Sculta.Kernel.Deform.MeshDeformationService",
            "Sculta.Kernel.Deform.SimpleDeformMode",
            "Sculta.Kernel.Features.IMeshFeatureExtractor",
            "Sculta.Kernel.Features.MeshFeatureExtractor",
            "Sculta.Kernel.Invariants.CraftsmanshipLinter",
            "Sculta.Kernel.Invariants.ICraftsmanshipLinter",
            "Sculta.Kernel.Invariants.IInvariantVerifier",
            "Sculta.Kernel.Invariants.MeshInvariantsVerifier",
            "Sculta.Kernel.Operations.AlignMode",
            "Sculta.Kernel.Operations.BevelResult",
            "Sculta.Kernel.Operations.IMeshOperationService",
            "Sculta.Kernel.Operations.MeshOperationService",
            "Sculta.Kernel.Policies.ClusterPackFeatures",
            "Sculta.Kernel.Policies.ScenePackPolicy",
            "Sculta.Kernel.Policies.ScenePackStrategy",
            "Sculta.Kernel.Policies.UvPolicy",
            "Sculta.Kernel.Primitives.IPrimitiveFactory",
            "Sculta.Kernel.Primitives.PrimitiveFactory",
            "Sculta.Kernel.Remesh.IRemeshService",
            "Sculta.Kernel.Remesh.RemeshService",
            "Sculta.Kernel.Rendering.CameraFrame",
            "Sculta.Kernel.Rendering.ISoftwareRenderer",
            "Sculta.Kernel.Rendering.PreviewOptions",
            "Sculta.Kernel.Rendering.RenderMode",
            "Sculta.Kernel.Rendering.RenderView",
            "Sculta.Kernel.Rendering.RenderViewExtensions",
            "Sculta.Kernel.Rendering.SoftwareRenderer",
            "Sculta.Kernel.Repair.MeshRepairService",
            "Sculta.Kernel.Selectors.ISelectorResolver",
            "Sculta.Kernel.Selectors.ResolvedEdge",
            "Sculta.Kernel.Selectors.SelectorResolver",
            "Sculta.Kernel.Sketch.BoolOp2d",
            "Sculta.Kernel.Sketch.JoinStyle2d",
            "Sculta.Kernel.Sketch.Sketch2D",
            "Sculta.Kernel.Spatial.ISpatialQueryService",
            "Sculta.Kernel.Spatial.SpatialQueryService",
            "Sculta.Kernel.Topology.BoxFrame",
            "Sculta.Kernel.Topology.BoxGridBuilder",
            "Sculta.Kernel.Topology.EdgeFanSplit",
            "Sculta.Kernel.Topology.EdgeFanSplitter",
            "Sculta.Kernel.Topology.InfluenceDistance",
            "Sculta.Kernel.Topology.QuadRingCut",
            "Sculta.Kernel.Topology.QuadRingCutter",
            "Sculta.Kernel.Topology.SharpBoxGrid",
            "Sculta.Kernel.Topology.SoftInfluence",
            "Sculta.Kernel.Topology.WindingComponent",
            "Sculta.Kernel.Topology.WindingPlan",
            "Sculta.Kernel.Topology.WindingPlanner",
            "Sculta.Kernel.Uv.IUvAndDecimationService",
            "Sculta.Kernel.Uv.UvAndDecimationService",
            "Sculta.Kernel.Uv.UvStats",
            "Sculta.Kernel.Uv.UvUnwrapResult"
        ];

        string[] actual = kernel
            .GetExportedTypes()
            .Select(t => t.FullName ?? t.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Kernel_Phase3_Internal_Workers_And_Int4_Weight_Tables_Stay_Encapsulated()
    {
        Assembly kernel = typeof(Sculta.Kernel.Rendering.SoftwareRenderer).Assembly;

        string[] leaked = kernel
            .GetExportedTypes()
            .Where(t =>
                (t.Namespace?.Contains(".Builders", StringComparison.Ordinal) ?? false) ||
                (t.Namespace?.Contains(".Internal", StringComparison.Ordinal) ?? false) ||
                t.Name.Contains("Worker", StringComparison.Ordinal) ||
                t.Name.Contains("Bandit", StringComparison.Ordinal) ||
                t.Name.Contains("PreRanker", StringComparison.Ordinal))
            .Select(t => t.FullName ?? t.Name)
            .ToArray();

        Assert.Empty(leaked);
    }

    [Fact]
    public void Kernel_Exported_Classes_Are_Sealed_Or_Abstract()
    {
        Assembly kernel = typeof(Sculta.Kernel.Primitives.PrimitiveFactory).Assembly;

        string[] open = kernel
            .GetExportedTypes()
            .Where(t => t.IsClass && !t.IsSealed && !t.IsAbstract)
            .Select(t => t.FullName ?? t.Name)
            .ToArray();

        Assert.Empty(open);
    }

    [Fact]
    public void Kernel_Public_Properties_Never_Expose_Unordered_Collections()
    {
        Assembly kernel = typeof(Sculta.Kernel.Primitives.PrimitiveFactory).Assembly;

        string[] offenders = kernel
            .GetExportedTypes()
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Where(p => IsUnorderedCollection(p.PropertyType))
            .Select(p => $"{p.DeclaringType?.FullName}.{p.Name}")
            .ToArray();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Io_References_Only_Primitives_Kernel_And_Bcl()
    {
        Assembly io = typeof(Sculta.IO.Exporters.GlbExporter).Assembly;

        string[] disallowed = io
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name =>
                !name.Equals("Sculta.Primitives", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Kernel", StringComparison.Ordinal) &&
                !name.Equals("System.Runtime", StringComparison.Ordinal) &&
                !name.StartsWith("System.", StringComparison.Ordinal) &&
                !name.Equals("netstandard", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(disallowed);
    }

    [Fact]
    public void Io_Internal_Helpers_Are_Not_Publicly_Exposed()
    {
        Assembly io = typeof(Sculta.IO.Exporters.GlbExporter).Assembly;

        string[] leaked = io
            .GetExportedTypes()
            .Where(t => t.Namespace?.Contains(".Internal", StringComparison.Ordinal) ?? false)
            .Select(t => t.FullName ?? t.Name)
            .ToArray();

        Assert.Empty(leaked);
    }

    [Fact]
    public void Application_References_Only_Primitives_Kernel_Io_And_Bcl()
    {
        Assembly app = typeof(Sculta.Application.Sessions.ModelingScene).Assembly;

        string[] disallowed = app
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name =>
                !name.Equals("Sculta.Primitives", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Kernel", StringComparison.Ordinal) &&
                !name.Equals("Sculta.IO", StringComparison.Ordinal) &&
                !name.Equals("System.Runtime", StringComparison.Ordinal) &&
                !name.StartsWith("System.", StringComparison.Ordinal) &&
                !name.Equals("netstandard", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(disallowed);
    }

    [Fact]
    public void Application_Public_Dtos_Never_Expose_NonDeterministic_Dictionary()
    {
        Assembly app = typeof(Sculta.Application.Sessions.ModelingScene).Assembly;

        string[] offenders = app
            .GetExportedTypes()
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Where(p => p.PropertyType.IsGenericType &&
                        p.PropertyType.GetGenericTypeDefinition() == typeof(Dictionary<,>))
            .Select(p => $"{p.DeclaringType?.FullName}.{p.Name}")
            .ToArray();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Language_References_Only_Core_Layers_And_Bcl_Never_Surfaces_Or_ThirdParty()
    {
        Assembly lang = typeof(Sculta.Language.ScriptEvaluator).Assembly;

        string[] disallowed = lang
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name =>
                !name.Equals("Sculta.Primitives", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Kernel", StringComparison.Ordinal) &&
                !name.Equals("Sculta.IO", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Application", StringComparison.Ordinal) &&
                !name.Equals("System.Runtime", StringComparison.Ordinal) &&
                !name.StartsWith("System.", StringComparison.Ordinal) &&
                !name.Equals("netstandard", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(disallowed);
    }

    [Fact]
    public void Language_Parser_And_Evaluator_Internals_Are_Not_Publicly_Exposed()
    {
        Assembly lang = typeof(Sculta.Language.ScriptEvaluator).Assembly;

        string[] leaked = lang
            .GetExportedTypes()
            .Where(t =>
                (t.Namespace?.Contains(".Pipe", StringComparison.Ordinal) ?? false) ||
                (t.Namespace?.Contains(".Compact", StringComparison.Ordinal) ?? false))
            .Select(t => t.FullName ?? t.Name)
            .ToArray();

        Assert.Empty(leaked);
    }

    [Fact]
    public void Cli_References_Only_Primitives_Application_Language_And_Bcl()
    {
        Assembly cli = typeof(Sculta.Cli.CliExitCode).Assembly;

        string[] disallowed = cli
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name =>
                !name.Equals("Sculta.Primitives", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Application", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Language", StringComparison.Ordinal) &&
                !name.Equals("System.Runtime", StringComparison.Ordinal) &&
                !name.StartsWith("System.", StringComparison.Ordinal) &&
                !name.Equals("netstandard", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(disallowed);
    }

    [Fact]
    public void Mcp_References_Only_Primitives_Application_Language_And_Bcl()
    {
        Assembly mcp = typeof(Sculta.Mcp.McpServerLoop).Assembly;

        string[] disallowed = mcp
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name =>
                !name.Equals("Sculta.Primitives", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Application", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Language", StringComparison.Ordinal) &&
                !name.Equals("System.Runtime", StringComparison.Ordinal) &&
                !name.StartsWith("System.", StringComparison.Ordinal) &&
                !name.Equals("netstandard", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(disallowed);
    }

    [Fact]
    public void Server_Never_References_Kernel_Io_Cli_Or_Mcp_Directly()
    {
        Assembly srv = typeof(Sculta.Server.ServerOptions).Assembly;

        string[] forbidden = ["Sculta.Kernel", "Sculta.IO", "Sculta.Cli", "Sculta.Mcp", "Sculta.Wasm"];
        string[] violations = srv
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name => forbidden.Contains(name, StringComparer.Ordinal))
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void Wasm_References_Only_Primitives_Application_Language_And_Bcl()
    {
        Assembly wasm = typeof(Sculta.Wasm.WasmSessionRuntime).Assembly;

        string[] disallowed = wasm
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name =>
                !name.Equals("Sculta.Primitives", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Application", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Language", StringComparison.Ordinal) &&
                !name.Equals("System.Runtime", StringComparison.Ordinal) &&
                !name.StartsWith("System.", StringComparison.Ordinal) &&
                !name.Equals("netstandard", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(disallowed);
    }

    [Fact]
    public void Print_Addon_References_Only_Core_Layers_And_Bcl()
    {
        Assembly print = typeof(Sculta.Addons.Print.PrintException).Assembly;

        string[] disallowed = print
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name =>
                !name.Equals("Sculta.Primitives", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Kernel", StringComparison.Ordinal) &&
                !name.Equals("Sculta.IO", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Application", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Language", StringComparison.Ordinal) &&
                !name.Equals("System.Runtime", StringComparison.Ordinal) &&
                !name.StartsWith("System.", StringComparison.Ordinal) &&
                !name.Equals("netstandard", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(disallowed);
    }

    [Fact]
    public void No_Core_Assembly_References_The_Opt_In_Print_Addon()
    {
        string printAssembly = typeof(Sculta.Addons.Print.PrintException).Assembly.GetName().Name!;

        Assembly[] core =
        [
            typeof(PolyMesh).Assembly,
            typeof(Sculta.Kernel.Invariants.MeshInvariantsVerifier).Assembly,
            typeof(Sculta.IO.Exporters.GlbExporter).Assembly,
            typeof(Sculta.Application.Sessions.ModelingScene).Assembly,
            typeof(Sculta.Language.ScriptEvaluator).Assembly,
            typeof(Sculta.Cli.CliExitCode).Assembly,
            typeof(Sculta.Mcp.McpCliOptions).Assembly,
            typeof(Sculta.Server.ServerOptions).Assembly,
            typeof(Sculta.Wasm.WasmSessionRuntime).Assembly,
        ];

        string[] violations = core
            .SelectMany(a => a.GetReferencedAssemblies())
            .Select(a => a.Name ?? string.Empty)
            .Where(name => name.Equals(printAssembly, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void Cad_Addon_References_Only_Core_Layers_And_Bcl()
    {
        Assembly cad = typeof(Sculta.Cad.CadException).Assembly;

        string[] disallowed = cad
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name =>
                !name.Equals("Sculta.Primitives", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Kernel", StringComparison.Ordinal) &&
                !name.Equals("Sculta.IO", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Application", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Language", StringComparison.Ordinal) &&
                !name.Equals("System.Runtime", StringComparison.Ordinal) &&
                !name.StartsWith("System.", StringComparison.Ordinal) &&
                !name.Equals("netstandard", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(disallowed);
    }

    [Fact]
    public void No_Core_Assembly_References_The_Opt_In_Cad_Addon()
    {
        string cadAssembly = typeof(Sculta.Cad.CadException).Assembly.GetName().Name!;

        Assembly[] core =
        [
            typeof(PolyMesh).Assembly,
            typeof(Sculta.Kernel.Invariants.MeshInvariantsVerifier).Assembly,
            typeof(Sculta.IO.Exporters.GlbExporter).Assembly,
            typeof(Sculta.Application.Sessions.ModelingScene).Assembly,
            typeof(Sculta.Language.ScriptEvaluator).Assembly,
            typeof(Sculta.Cli.CliExitCode).Assembly,
            typeof(Sculta.Mcp.McpCliOptions).Assembly,
            typeof(Sculta.Server.ServerOptions).Assembly,
            typeof(Sculta.Wasm.WasmSessionRuntime).Assembly,
        ];

        string[] violations = core
            .SelectMany(a => a.GetReferencedAssemblies())
            .Select(a => a.Name ?? string.Empty)
            .Where(name => name.Equals(cadAssembly, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void Sheet_Addon_References_Only_Core_Layers_And_No_Core_Assembly_References_It()
    {
        Assembly sheet = typeof(Sculta.Sheet.SheetException).Assembly;
        string sheetName = sheet.GetName().Name!;
        string[] disallowed = sheet.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name =>
                !name.Equals("Sculta.Primitives", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Kernel", StringComparison.Ordinal) &&
                !name.Equals("Sculta.IO", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Application", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Language", StringComparison.Ordinal) &&
                !name.Equals("System.Runtime", StringComparison.Ordinal) &&
                !name.StartsWith("System.", StringComparison.Ordinal) &&
                !name.Equals("netstandard", StringComparison.Ordinal))
            .ToArray();
        Assert.Empty(disallowed);

        Assembly[] core =
        [
            typeof(PolyMesh).Assembly,
            typeof(Sculta.Kernel.Invariants.MeshInvariantsVerifier).Assembly,
            typeof(Sculta.IO.Exporters.GlbExporter).Assembly,
            typeof(Sculta.Application.Sessions.ModelingScene).Assembly,
            typeof(Sculta.Language.ScriptEvaluator).Assembly,
            typeof(Sculta.Cli.CliExitCode).Assembly,
            typeof(Sculta.Mcp.McpCliOptions).Assembly,
            typeof(Sculta.Server.ServerOptions).Assembly,
            typeof(Sculta.Wasm.WasmSessionRuntime).Assembly,
        ];
        Assert.DoesNotContain(sheetName, core.SelectMany(a => a.GetReferencedAssemblies()).Select(a => a.Name));
    }

    [Fact]
    public void Fem_Addon_References_Only_Core_Layers_And_No_Core_Assembly_References_It()
    {
        Assembly fem = typeof(Sculta.Fem.FemException).Assembly;
        string femName = fem.GetName().Name!;
        string[] disallowed = fem.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name =>
                !name.Equals("Sculta.Primitives", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Kernel", StringComparison.Ordinal) &&
                !name.Equals("Sculta.IO", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Application", StringComparison.Ordinal) &&
                !name.Equals("Sculta.Language", StringComparison.Ordinal) &&
                !name.Equals("System.Runtime", StringComparison.Ordinal) &&
                !name.StartsWith("System.", StringComparison.Ordinal) &&
                !name.Equals("netstandard", StringComparison.Ordinal))
            .ToArray();
        Assert.Empty(disallowed);

        Assembly[] core =
        [
            typeof(PolyMesh).Assembly,
            typeof(Sculta.Kernel.Invariants.MeshInvariantsVerifier).Assembly,
            typeof(Sculta.IO.Exporters.GlbExporter).Assembly,
            typeof(Sculta.Application.Sessions.ModelingScene).Assembly,
            typeof(Sculta.Language.ScriptEvaluator).Assembly,
            typeof(Sculta.Cli.CliExitCode).Assembly,
            typeof(Sculta.Mcp.McpCliOptions).Assembly,
            typeof(Sculta.Server.ServerOptions).Assembly,
            typeof(Sculta.Wasm.WasmSessionRuntime).Assembly,
        ];
        Assert.DoesNotContain(femName, core.SelectMany(a => a.GetReferencedAssemblies()).Select(a => a.Name));
    }

    private static bool IsUnorderedCollection(Type type)
    {
        if (!type.IsGenericType)
        {
            return false;
        }

        Type definition = type.GetGenericTypeDefinition();
        return definition == typeof(Dictionary<,>) ||
               definition == typeof(HashSet<>);
    }

    private static bool IsInitOnly(MethodInfo setter)
    {
        return setter.ReturnParameter
            .GetRequiredCustomModifiers()
            .Any(m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit");
    }
}
