using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Tuxedo;
using Tuxedo.SourceGenerator;
using Tuxedo.SourceGenerator.Analysers;
using Xunit;

namespace Tuxedo.Tests;

/// <summary>
/// Checks that the code the generator produces actually compiles, and that the
/// analyser can run against it.
/// </summary>
public sealed class RefinedTypeCompilationTests
{
    private record Generated(
        Compilation Compilation,
        ImmutableArray<Diagnostic> GeneratorDiagnostics
    );

    private static Generated Compile(string source)
    {
        var compilation = CSharpCompilation.Create(
            "refinements",
            [CSharpSyntaxTree.ParseText(source)],
            [
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(DateOnly).Assembly.Location),
                MetadataReference.CreateFromFile(
                    typeof(System.Numerics.INumberBase<int>).Assembly.Location
                ),
                MetadataReference.CreateFromFile(typeof(RefinementAttribute).Assembly.Location),
            ],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        var driver = CSharpGeneratorDriver.Create(new RefinementSourceGenerator());

        driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var result,
            out var generatorDiagnostics
        );
        return new Generated(result, generatorDiagnostics);
    }

    private static string[] Errors(Generated generated) =>
        generated
            .Compilation.GetDiagnostics()
            .Where(x => x.Severity == DiagnosticSeverity.Error)
            .Select(x => x.ToString())
            .ToArray();

    private static string[] GeneratorMessages(Generated generated, string diagnosticId) =>
        generated
            .GeneratorDiagnostics.Where(x => x.Id == diagnosticId)
            .Select(x => x.GetMessage())
            .ToArray();

    private static async Task<string[]> AnalyserMessages(Generated generated, string diagnosticId)
    {
        var analyser = generated.Compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new InvalidConstAssignmentAnalyser())
        );

        var diagnostics = await analyser.GetAnalyzerDiagnosticsAsync(
            TestContext.Current.CancellationToken
        );

        return diagnostics.Where(x => x.Id == diagnosticId).Select(x => x.GetMessage()).ToArray();
    }

    [Fact(DisplayName = "A refined type in the global namespace compiles")]
    public void Case1()
    {
        var compilation = Compile(
            """
            using System;
            using Tuxedo;

            public readonly partial struct NotEmptyString
            {
                [Refinement("The string must not be empty")]
                internal static bool NotEmpty(string value) => value.Length != 0;
            }

            public class UseIt
            {
                public static void Method()
                {
                    var refined = (NotEmptyString)"hello";
                    var ok = NotEmptyString.TryParse("hi", out _, out _);
                }
            }
            """
        );

        Assert.Empty(Errors(compilation));
    }

    [Fact(DisplayName = "Refined types with the same name in different namespaces do not clash")]
    public void Case2()
    {
        var compilation = Compile(
            """
            using System;
            using Tuxedo;

            namespace First
            {
                public readonly partial struct PositiveInt
                {
                    [Refinement("The value must be positive")]
                    internal static bool Positive(int value) => value > 0;
                }
            }

            namespace Second
            {
                public readonly partial struct PositiveInt
                {
                    [Refinement("The value must be positive")]
                    internal static bool Positive(int value) => value > 0;
                }
            }

            public class UseIt
            {
                public static void Method()
                {
                    var first = First.PositiveInt.Parse(1);
                    var second = Second.PositiveInt.Parse(2);
                }
            }
            """
        );

        Assert.Empty(Errors(compilation));
    }

    [Fact(DisplayName = "A private predicate declared inside the refined type is reachable")]
    public void Case3()
    {
        var compilation = Compile(
            """
            using System;
            using Tuxedo;

            public readonly partial struct PositiveInt
            {
                [Refinement("The value must be positive")]
                private static bool Positive(int value) => value > 0;
            }

            public class UseIt
            {
                public static void Method()
                {
                    var refined = (PositiveInt)1;
                }
            }
            """
        );

        Assert.Empty(Errors(compilation));
    }

    [Fact(DisplayName = "A private predicate declared outside the refined type is reported")]
    public void Case4()
    {
        var generated = Compile(
            """
            using System;
            using Tuxedo;

            public class Helper
            {
                [Refinement("The value must be positive")]
                private static bool Positive(int value) => value > 0;
            }
            """
        );

        var messages = GeneratorMessages(generated, "TUX008");
        Assert.NotEmpty(messages);
    }

    [Fact(DisplayName = "A refinement inside a nested type is reported, not generated badly")]
    public void Case4b()
    {
        var generated = Compile(
            """
            using System;
            using Tuxedo;

            public partial class Outer
            {
                public readonly partial struct Digit
                {
                    [Refinement("The character must be a digit")]
                    internal static bool IsDigit(char value) => char.IsDigit(value);
                }
            }
            """
        );

        var messages = GeneratorMessages(generated, "TUX008");
        Assert.NotEmpty(messages);
    }

    [Fact(DisplayName = "A refined type with a tuple raw type compiles")]
    public void Case5()
    {
        var compilation = Compile(
            """
            using System;
            using Tuxedo;

            public readonly partial struct ValidRange
            {
                [Refinement("The start must be less than the end", Name = nameof(ValidRange))]
                internal static bool IsValid((int Start, int End) value) => value.Start < value.End;
            }

            public class UseIt
            {
                public static void Method()
                {
                    var refined = (ValidRange)(1, 2);
                }
            }
            """
        );

        Assert.Empty(Errors(compilation));
    }

    [Fact(DisplayName = "The analyser reports an invalid constant for a generic refined type")]
    public async Task Case6()
    {
        var generated = Compile(
            """
            using System;
            using System.Numerics;
            using Tuxedo;

            public readonly partial struct OddT
            {
                [Refinement("The number must be an odd number, but was '{value}'")]
                internal static bool Odd<T>(T value) where T : INumberBase<T> => T.IsOddInteger(value);
            }

            public class UseIt
            {
                public static void Method()
                {
                    const int four = 4;
                    var refined = OddT<int>.Parse(four);
                }
            }
            """
        );

        Assert.Empty(Errors(generated));

        var messages = await AnalyserMessages(generated, "TUX003");
        Assert.NotEmpty(messages);
    }

    [Fact(DisplayName = "The analyser reports an invalid constant assigned through a conversion")]
    public async Task Case7()
    {
        var compilation = Compile(
            """
            using System;
            using Tuxedo;

            public readonly partial struct PositiveInt
            {
                [Refinement("The value must be positive", Name = nameof(PositiveInt), HasImplicitConversionFromRaw = true)]
                internal static bool IsPositive(int value) => value > 0;
            }

            public class UseIt
            {
                public static void Method()
                {
                    PositiveInt value = -1;
                }
            }
            """
        );

        Assert.Empty(Errors(compilation));

        var messages = await AnalyserMessages(compilation, "TUX003");
        Assert.NotEmpty(messages);
    }

    [Fact(DisplayName = "The analyser reports an invalid enum member constant")]
    public async Task Case8()
    {
        var generated = Compile(
            """
            using System;
            using Tuxedo;

            public enum Status
            {
                Active,
                Inactive,
            }

            public static class EnumChecks
            {
                [Refinement("The status must be active, but was '{value}'")]
                public static bool IsActive(Status value) => value == Status.Active;
            }

            public class UseIt
            {
                public static void Method()
                {
                    var refined = IsActiveStatus.Parse(Status.Inactive);
                    var alsoRefined = IsActiveStatus.Parse(Status.Active);
                }
            }
            """
        );

        Assert.Empty(Errors(generated));

        var messages = await AnalyserMessages(generated, "TUX003");
        Assert.Single(messages);
        Assert.Equal("The status must be active, but was 'Inactive'", messages[0]);
    }

    [Fact(DisplayName = "The analyser reports an invalid tuple literal")]
    public async Task Case9()
    {
        var generated = Compile(
            """
            using System;
            using Tuxedo;

            public static class RangeChecks
            {
                [Refinement("The start must be less than the end, but was {value}", Name = "ValidRange")]
                public static bool IsValid((int Start, int End) value) => value.Start < value.End;
            }

            public class UseIt
            {
                public static void Method(int[] args)
                {
                    var bad = ValidRange.Parse((5, 1));
                    var good = ValidRange.Parse((1, 5));
                    var notKnownAtCompileTime = ValidRange.Parse((args[0], args[1]));
                }
            }
            """
        );

        Assert.Empty(Errors(generated));

        var messages = await AnalyserMessages(generated, "TUX003");
        Assert.Single(messages);
        Assert.Equal("The start must be less than the end, but was (5, 1)", messages[0]);
    }

    [Fact(DisplayName = "The analyser reports string.Empty as an empty string")]
    public async Task Case10()
    {
        var generated = Compile(
            """
            using System;
            using Tuxedo;

            public static class StringChecks
            {
                [Refinement("The string must not be empty, but was '{value}'")]
                public static bool NotEmpty(string value) => value.Length != 0;
            }

            public class UseIt
            {
                public static void Method()
                {
                    var refined = NotEmptyString.Parse(string.Empty);
                }
            }
            """
        );

        Assert.Empty(Errors(generated));

        var messages = await AnalyserMessages(generated, "TUX003");
        Assert.Single(messages);
        Assert.Equal("The string must not be empty, but was ''", messages[0]);
    }

    [Fact(DisplayName = "The analyser reports a constant that makes the predicate throw")]
    public async Task Case11()
    {
        var generated = Compile(
            """
            using System;
            using Tuxedo;

            public static class NumberChecks
            {
                [Refinement("The number must be positive, but was {value}")]
                public static bool Positive(int value)
                {
                    if (value < 0)
                    {
                        throw new InvalidOperationException("negative numbers are not handled");
                    }

                    return value > 0;
                }
            }

            public class UseIt
            {
                public static void Method()
                {
                    var refined = PositiveInt.Parse(-3);
                }
            }
            """
        );

        Assert.Empty(Errors(generated));

        var messages = await AnalyserMessages(generated, "TUX003");
        Assert.Single(messages);
        Assert.Contains("threw InvalidOperationException", messages[0], StringComparison.Ordinal);
    }
}
