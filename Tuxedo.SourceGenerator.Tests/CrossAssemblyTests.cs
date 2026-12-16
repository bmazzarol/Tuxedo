using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Tuxedo.SourceGenerator;
using Tuxedo.SourceGenerator.Analysers;
using Xunit;

namespace Tuxedo.Tests;

/// <summary>
/// The refinement of a type that lives in a referenced assembly is checked with
/// the code of that assembly, because the consuming compilation has no copy of
/// the predicates.
/// </summary>
public sealed class CrossAssemblyTests
{
    private static Compilation Library(string source)
    {
        var compilation = CSharpCompilation.Create(
            "library",
            [CSharpSyntaxTree.ParseText(source)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        var driver = CSharpGeneratorDriver.Create(new RefinementSourceGenerator());

        driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var result,
            out var generatorDiagnostics
        );

        var errors = generatorDiagnostics
            .Where(x => x.Severity == DiagnosticSeverity.Error)
            .Select(x => x.ToString())
            .ToArray();

        if (errors.Length > 0)
        {
            throw new InvalidOperationException(
                "library generator failed: " + string.Join(", ", errors)
            );
        }

        return result;
    }

    private static string EmitToTempFile(Compilation compilation)
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "tuxedo-cross-assembly-" + Guid.NewGuid().ToString("N") + ".dll"
        );

        var result = compilation.Emit(path);

        if (!result.Success)
        {
            var errors = result
                .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)
                .Select(x => x.ToString())
                .ToArray();

            throw new InvalidOperationException(
                "library failed to build: " + string.Join(", ", errors)
            );
        }

        return path;
    }

    private static async Task<string[]> AnalyserMessages(Compilation compilation)
    {
        var analyser = compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new InvalidConstAssignmentAnalyser())
        );

        var diagnostics = await analyser.GetAnalyzerDiagnosticsAsync(
            TestContext.Current.CancellationToken
        );

        return diagnostics.Where(x => x.Id == "TUX003").Select(x => x.GetMessage()).ToArray();
    }

    [Fact(DisplayName = "A refined type from another assembly is checked")]
    public async Task Case1()
    {
        var libraryPath = EmitToTempFile(
            Library(
                """
                using System;
                using Tuxedo;

                public static class Checks
                {
                    [Refinement("The number must be odd, but was '{value}'")]
                    public static bool Odd(int value) => value % 2 != 0;
                }
                """
            )
        );

        try
        {
            var compilation = CSharpCompilation.Create(
                "consumer",
                [
                    CSharpSyntaxTree.ParseText(
                        """
                        public class UseIt
                        {
                            public static void Method()
                            {
                                var refined = OddInt.Parse(4);
                            }
                        }
                        """
                    ),
                ],
                [
                    MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                    MetadataReference.CreateFromFile(libraryPath),
                ]
            );

            var messages = await AnalyserMessages(compilation);

            Assert.Single(messages);
            Assert.Equal("The number must be odd, but was '4'", messages[0]);
        }
        finally
        {
            File.Delete(libraryPath);
        }
    }

    [Fact(DisplayName = "A valid constant of a refined type from another assembly is not reported")]
    public async Task Case2()
    {
        var libraryPath = EmitToTempFile(
            Library(
                """
                using System;
                using Tuxedo;

                public static class Checks
                {
                    [Refinement("The number must be odd, but was '{value}'")]
                    public static bool Odd(int value) => value % 2 != 0;
                }
                """
            )
        );

        try
        {
            var compilation = CSharpCompilation.Create(
                "consumer",
                [
                    CSharpSyntaxTree.ParseText(
                        """
                        public class UseIt
                        {
                            public static void Method()
                            {
                                var refined = OddInt.Parse(5);
                            }
                        }
                        """
                    ),
                ],
                [
                    MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                    MetadataReference.CreateFromFile(libraryPath),
                ]
            );

            var messages = await AnalyserMessages(compilation);

            Assert.Empty(messages);
        }
        finally
        {
            File.Delete(libraryPath);
        }
    }

    [Fact(
        DisplayName = "A refined type from another assembly is checked when the compilation has its own service"
    )]
    public async Task Case3()
    {
        var libraryPath = EmitToTempFile(
            Library(
                """
                using System;
                using Tuxedo;

                public static class Checks
                {
                    [Refinement("The number must be odd, but was '{value}'")]
                    public static bool Odd(int value) => value % 2 != 0;
                }
                """
            )
        );

        try
        {
            var compilation = CSharpCompilation.Create(
                "consumer",
                [
                    CSharpSyntaxTree.ParseText(
                        """
                        using Tuxedo;

                        public static class LocalChecks
                        {
                            [Refinement("The number must be positive")]
                            public static bool Positive(int value) => value > 0;
                        }

                        public class UseIt
                        {
                            public static void Method()
                            {
                                var local = PositiveInt.Parse(1);
                                var foreign = OddInt.Parse(4);
                            }
                        }
                        """
                    ),
                ],
                [
                    MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                    MetadataReference.CreateFromFile(libraryPath),
                ]
            );

            CSharpGeneratorDriver
                .Create(new RefinementSourceGenerator())
                .RunGeneratorsAndUpdateCompilation(
                    compilation,
                    out var generated,
                    out var generatorDiagnostics
                );

            Assert.True(
                generatorDiagnostics.All(x => x.Severity != DiagnosticSeverity.Error),
                "the generator failed: " + string.Join(", ", generatorDiagnostics)
            );

            var messages = await AnalyserMessages(generated);

            Assert.Single(messages);
            Assert.Equal("The number must be odd, but was '4'", messages[0]);
        }
        finally
        {
            File.Delete(libraryPath);
        }
    }
}
