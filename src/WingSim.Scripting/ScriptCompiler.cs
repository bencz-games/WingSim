using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using WingSim.Sdk.Scripting;

namespace WingSim.Scripting;

/// <summary>Compilation failure; <see cref="Exception.Message"/> lists every diagnostic as <c>file(line,col): id: text</c>.</summary>
public sealed class ScriptCompilationException : Exception
{
    /// <summary>Creates the exception with the formatted diagnostics.</summary>
    /// <param name="message">Every diagnostic, one per line.</param>
    public ScriptCompilationException(string message) : base(message)
    {
    }
}

/// <summary>A compiled package: its load context (unloadable for hot-reload) and script types in declaration order.</summary>
public sealed class CompiledScripts : IDisposable
{
    private readonly AssemblyLoadContext _context;

    internal CompiledScripts(AssemblyLoadContext context, Assembly assembly, IReadOnlyList<Type> scriptTypes)
    {
        _context = context;
        Assembly = assembly;
        ScriptTypes = scriptTypes;
    }

    /// <summary>The in-memory script assembly.</summary>
    public Assembly Assembly { get; }

    /// <summary>Every concrete <see cref="AircraftScript"/> in the package, in declaration order.</summary>
    public IReadOnlyList<Type> ScriptTypes { get; }

    /// <summary>Unloads the collectible load context (the assembly goes once no instance is referenced).</summary>
    public void Dispose() => _context.Unload();
}

/// <summary>
/// Compiles package scripts in memory with the same rules as the engine: latest C#, nullable enabled,
/// every warning is an error. Scripts reference the framework, WingSim.Core and WingSim.Sdk only, which
/// keeps them on the stable API surface.
/// </summary>
public static class ScriptCompiler
{
    private static readonly Lazy<MetadataReference[]> References = new(BuildReferences);

    private const string ImplicitUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.Linq;
        """;

    /// <summary>Compiles the sources into one collectible assembly; throws <see cref="ScriptCompilationException"/> on any diagnostic.</summary>
    /// <param name="assemblyName">Name of the in-memory assembly (the package id).</param>
    /// <param name="sourceFiles">Script source paths, in declaration order.</param>
    /// <returns>The loaded assembly and its script types.</returns>
    public static CompiledScripts Compile(string assemblyName, IEnumerable<string> sourceFiles)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var trees = sourceFiles.Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), parseOptions, f, Encoding.UTF8)).ToList();
        // Same implicit usings as an SDK-style project, so scripts read like normal C# files.
        trees.Add(CSharpSyntaxTree.ParseText(ImplicitUsings, parseOptions, "<implicit-usings>.cs", Encoding.UTF8));

        var options = new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Release,
                nullableContextOptions: NullableContextOptions.Enable,
                generalDiagnosticOption: ReportDiagnostic.Error,
                warningLevel: 9999,
                deterministic: true);

        var compilation = CSharpCompilation.Create(assemblyName, trees, References.Value, options);
        using var pe = new MemoryStream();
        using var pdb = new MemoryStream();
        var result = compilation.Emit(pe, pdb);
        var problems = result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning).ToList();
        if (!result.Success || problems.Count > 0)
        {
            var sb = new StringBuilder($"Script compilation failed for '{assemblyName}':");
            foreach (var d in problems)
            {
                var span = d.Location.GetMappedLineSpan();
                sb.Append('\n').Append(span.Path).Append('(').Append(span.StartLinePosition.Line + 1).Append(',')
                  .Append(span.StartLinePosition.Character + 1).Append("): ").Append(d.Id).Append(": ").Append(d.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
            }
            throw new ScriptCompilationException(sb.ToString());
        }

        pe.Position = 0;
        pdb.Position = 0;
        var context = new AssemblyLoadContext(assemblyName, isCollectible: true);
        var assembly = context.LoadFromStream(pe, pdb);

        // Order of execution = order of the files in package.json, then declaration order inside a file.
        var order = DeclarationOrder(compilation, trees);
        var types = assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsClass: true } && typeof(AircraftScript).IsAssignableFrom(t))
            .OrderBy(t => order.TryGetValue(t.FullName ?? t.Name, out int o) ? o : int.MaxValue)
            .ToList();
        return new CompiledScripts(context, assembly, types);
    }

    private static Dictionary<string, int> DeclarationOrder(CSharpCompilation compilation, List<SyntaxTree> trees)
    {
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        int next = 0;
        foreach (var tree in trees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var decl in tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(decl) is { } symbol)
                    order.TryAdd(symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", "", StringComparison.Ordinal), next++);
            }
        }
        return order;
    }

    private static MetadataReference[] BuildReferences()
    {
        // The running framework's reference set (System.*.dll) plus the WingSim public API.
        var tpa = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal)
                        || Path.GetFileName(p) is "netstandard.dll" or "mscorlib.dll");
        var wingsim = new[] { typeof(AircraftScript).Assembly.Location, typeof(Core.Mathematics.Vec3d).Assembly.Location };
        return tpa.Concat(wingsim).Distinct(StringComparer.Ordinal)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToArray();
    }
}
