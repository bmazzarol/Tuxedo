using System;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Tuxedo.SourceGenerator;
using Tuxedo.SourceGenerator.Analysers;

namespace Tuxedo.SourceGenerator.Benchmarks;

/// <summary>
/// Builds a compilation with a growing number of refined usages, then times it
/// four ways: the generator alone, the generator plus ordinary semantic
/// analysis, the generator plus a do-nothing analyser, and the generator plus
/// the real Tuxedo analyser.
///
/// The gap between the second and third column is Roslyn's charge for building
/// operation trees, which every analyser in a compilation pays. The gap between
/// the third and fourth is Tuxedo's own work.
/// </summary>
public static class CompileTimeProbe
{
    private static CSharpCompilation CreateCompilation(int usages)
    {
        var source = new StringBuilder();
        source.Append("using Tuxedo;\n");
        source.Append("[Refinement(\"The value must be greater than zero, but was '{value}'\")]\n");
        source.Append("public static bool IsPositive(int value) => value > 0;\n");
        source.Append("public class Service\n{\n");
        for (var i = 0; i < usages; i++)
        {
            source.Append(
                CultureInfo.InvariantCulture,
                $"    public static void Method{i}(IsPositiveInt value) => value.Value.ToString();\n"
            );
        }
        source.Append("}\n");

        return CSharpCompilation.Create(
            "Probe",
            new[] { CSharpSyntaxTree.ParseText(source.ToString()) },
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
    }

    private static CSharpCompilation RunGenerator(Compilation compilation)
    {
        var driver = CSharpGeneratorDriver.Create(new RefinementSourceGenerator());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var generated, out _);
        return (CSharpCompilation)generated;
    }

    private static long GeneratorOnly(Compilation compilation)
    {
        var stopwatch = Stopwatch.StartNew();
        RunGenerator(compilation);
        stopwatch.Stop();
        return stopwatch.ElapsedMilliseconds;
    }

    private static long SemanticAnalysis(Compilation compilation)
    {
        var generated = RunGenerator(compilation);

        var stopwatch = Stopwatch.StartNew();
        _ = generated.GetDiagnostics();
        stopwatch.Stop();
        return stopwatch.ElapsedMilliseconds;
    }

    private static long WithAnalyser(Compilation compilation, DiagnosticAnalyzer analyser)
    {
        var generated = RunGenerator(compilation);
        var withAnalyser = generated.WithAnalyzers(ImmutableArray.Create(analyser));

        var stopwatch = Stopwatch.StartNew();
        _ = withAnalyser.GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
        stopwatch.Stop();
        return stopwatch.ElapsedMilliseconds;
    }

    private static long BestOf(int usages, Func<Compilation, long> measure)
    {
        // Roslyn warms up on the first run of any compilation, so the first
        // measurement is never the real one
        measure(CreateCompilation(usages));

        var best = long.MaxValue;
        for (var run = 0; run < 3; run++)
        {
            best = Math.Min(best, measure(CreateCompilation(usages)));
        }
        return best;
    }

    public static void Run()
    {
        Console.WriteLine(
            "refined usages | generator only | semantic only | + no-op analyser | + Tuxedo analyser"
        );
        Console.WriteLine(
            "--------------|--------------|--------------|----------------|-----------------"
        );

        foreach (var usages in new[] { 0, 1000, 10000, 50000, 100000 })
        {
            var generator = BestOf(usages, GeneratorOnly);
            var semantic = BestOf(usages, SemanticAnalysis);
            var noOp = BestOf(usages, c => WithAnalyser(c, new NoOpAnalyser()));
            var tuxedo = BestOf(usages, c => WithAnalyser(c, new InvalidConstAssignmentAnalyser()));

            Console.WriteLine(
                $"{usages, 14} | {generator, 14} ms | {semantic, 13} ms | {noOp, 16} ms | {tuxedo, 17} ms"
            );
        }
    }
}
