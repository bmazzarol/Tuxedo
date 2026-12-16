using System;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Tuxedo;
using Tuxedo.SourceGenerator;
using Tuxedo.SourceGenerator.Analysers;
using Xunit;

namespace Tuxedo.Tests;

/// <summary>
/// The analyser tests compile time constants against predicates whose raw types
/// are not the obvious ones: the special numeric types, tuples, generic refined
/// types and types that only exist in a referenced assembly.
/// </summary>
public sealed class AnalyserRawTypeTests
{
    private static Compilation Compile(string source)
    {
        var compilation = CSharpCompilation.Create(
            "raw types",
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

        var errors = generatorDiagnostics
            .Where(x => x.Severity == DiagnosticSeverity.Error)
            .Select(x => x.ToString())
            .ToArray();

        if (errors.Length > 0)
        {
            throw new InvalidOperationException("generator failed: " + string.Join(", ", errors));
        }

        return result;
    }

    private static string[] Errors(Compilation compilation) =>
        compilation
            .GetDiagnostics()
            .Where(x => x.Severity == DiagnosticSeverity.Error)
            .Select(x => x.ToString())
            .ToArray();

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

    [Fact(DisplayName = "Constants are boxed into every special raw type")]
    public async Task Case1()
    {
        var generated = Compile(
            """
            using System;
            using Tuxedo;

            public static class NumberChecks
            {
                [Refinement("the char must be a digit, but was '{value}'", Name = "DigitChar")]
                public static bool IsDigit(char value) => char.IsDigit(value);

                [Refinement("the short must be positive, but was {value}", Name = "PositiveShort")]
                public static bool PositiveShort(short value) => value > 0;

                [Refinement("the long must be positive, but was {value}", Name = "PositiveLong")]
                public static bool PositiveLong(long value) => value > 0;

                [Refinement("the ushort must be positive, but was {value}", Name = "PositiveUShort")]
                public static bool PositiveUShort(ushort value) => value > 0;

                [Refinement("the uint must be positive, but was {value}", Name = "PositiveUInt")]
                public static bool PositiveUInt(uint value) => value > 0;

                [Refinement("the ulong must be positive, but was {value}", Name = "PositiveULong")]
                public static bool PositiveULong(ulong value) => value > 0;

                [Refinement("the float must be positive, but was {value}", Name = "PositiveFloat")]
                public static bool PositiveFloat(float value) => value > 0;

                [Refinement("the double must be positive, but was {value}", Name = "PositiveDouble")]
                public static bool PositiveDouble(double value) => value > 0;

                [Refinement("the decimal must be positive, but was {value}", Name = "PositiveDecimal")]
                public static bool PositiveDecimal(decimal value) => value > 0;

                [Refinement("the byte must be positive, but was {value}", Name = "PositiveByte")]
                public static bool PositiveByte(byte value) => value > 0;

                [Refinement("the sbyte must be positive, but was {value}", Name = "PositiveSByte")]
                public static bool PositiveSByte(sbyte value) => value > 0;

                [Refinement("the text must not be empty, but was '{value}'", Name = "NonEmptyText")]
                public static bool NonEmpty(string value) => value.Length != 0;
            }

            public class UseIt
            {
                public static void Method()
                {
                    var a = DigitChar.Parse('a');
                    var b = PositiveShort.Parse(0);
                    var c = PositiveLong.Parse(0);
                    var d = PositiveUShort.Parse((ushort)0);
                    var e = PositiveUInt.Parse(0u);
                    var f = PositiveULong.Parse(0ul);
                    var g = PositiveFloat.Parse((float)-1.5);
                    var h = PositiveDouble.Parse(-1.5);
                    var i = PositiveDecimal.Parse((decimal)-1.5);
                    var j = PositiveByte.Parse(0);
                    var k = PositiveSByte.Parse(0);
                    var l = NonEmptyText.Parse(string.Empty);
                    var m = NonEmptyText.Parse(null);
                }
            }
            """
        );

        Assert.Empty(Errors(generated));

        var messages = await AnalyserMessages(generated);

        Assert.Equal(12, messages.Length);

        string[] expected =
        [
            "the char must be a digit, but was 'a'",
            "the float must be positive, but was -1.5",
            "the decimal must be positive, but was -1.5",
        ];

        foreach (var item in expected)
        {
            Assert.True(Array.IndexOf(messages, item) >= 0);
        }
    }

    [Fact(DisplayName = "Tuple constants are rebuilt for every supported arity")]
    public async Task Case2()
    {
        var generated = Compile(
            """
            using System;
            using Tuxedo;

            public static class TupleChecks
            {
                [Refinement("two must be positive", Name = "PositiveTwo")]
                public static bool PositiveTwo((int a, int b) value) => value.a > 0 && value.b > 0;

                [Refinement("three must be positive", Name = "PositiveThree")]
                public static bool PositiveThree((int a, int b, int c) value) =>
                    value.a > 0 && value.b > 0 && value.c > 0;

                [Refinement("four must be positive", Name = "PositiveFour")]
                public static bool PositiveFour((int a, int b, int c, int d) value) =>
                    value.a > 0 && value.b > 0 && value.c > 0 && value.d > 0;

                [Refinement("five must be positive", Name = "PositiveFive")]
                public static bool PositiveFive((int a, int b, int c, int d, int e) value) =>
                    value.a > 0 && value.b > 0 && value.c > 0 && value.d > 0 && value.e > 0;

                [Refinement("six must be positive", Name = "PositiveSix")]
                public static bool PositiveSix(
                    (int a, int b, int c, int d, int e, int f) value
                ) =>
                    value.a > 0
                    && value.b > 0
                    && value.c > 0
                    && value.d > 0
                    && value.e > 0
                    && value.f > 0;

                [Refinement("seven must be positive", Name = "PositiveSeven")]
                public static bool PositiveSeven(
                    (int a, int b, int c, int d, int e, int f, int g) value
                ) =>
                    value.a > 0
                    && value.b > 0
                    && value.c > 0
                    && value.d > 0
                    && value.e > 0
                    && value.f > 0
                    && value.g > 0;
            }

            public class UseIt
            {
                public static void Method()
                {
                    var two = PositiveTwo.Parse((0, 0));
                    var three = PositiveThree.Parse((0, 0, 0));
                    var four = PositiveFour.Parse((0, 0, 0, 0));
                    var five = PositiveFive.Parse((0, 0, 0, 0, 0));
                    var six = PositiveSix.Parse((0, 0, 0, 0, 0, 0));
                    var seven = PositiveSeven.Parse((0, 0, 0, 0, 0, 0, 0));
                }
            }
            """
        );

        Assert.Empty(Errors(generated));

        var messages = await AnalyserMessages(generated);

        // every tuple literal fails its predicate, so every one is reported
        Assert.Equal(6, messages.Length);
    }

    [Fact(DisplayName = "A tuple refined type rejects values it cannot rebuild")]
    public async Task Case3()
    {
        var generated = Compile(
            """
            using System;
            using Tuxedo;

            public static class RangeChecks
            {
                [Refinement("the start must be less than the end", Name = "ValidRange")]
                public static bool IsValid((int Start, int End) value) => value.Start < value.End;
            }

            public class UseIt
            {
                public static void Method(int[] values)
                {
                    var ok = ValidRange.Parse((1, 2));
                    var unknown = ValidRange.Parse((values[0], values[1]));
                }
            }
            """
        );

        Assert.Empty(Errors(generated));

        var messages = await AnalyserMessages(generated);

        // only the literal that is known at compile time is checked
        Assert.Empty(messages);
    }

    [Fact(
        DisplayName = "A generic refined type inside a generic method is skipped, not crashed on"
    )]
    public async Task Case4()
    {
        var generated = Compile(
            """
            using System;
            using System.Numerics;
            using Tuxedo;

            public readonly partial struct OddT
            {
                [Refinement("the number must be odd, but was '{value}'")]
                internal static bool Odd<T>(T value) where T : INumberBase<T> => T.IsOddInteger(value);
            }

            public class UseIt
            {
                public static void Method<T>(T value) where T : INumberBase<T>
                {
                    var refined = OddT<T>.Parse(value);
                }
            }
            """
        );

        Assert.Empty(Errors(generated));

        var messages = await AnalyserMessages(generated);

        // the type argument is a type parameter, so there is no runtime predicate to call
        Assert.Empty(messages);
    }

    [Fact(DisplayName = "A refined type in a namespace is reached by its qualified name")]
    public async Task Case5()
    {
        var generated = Compile(
            """
            using System;
            using Tuxedo;

            namespace Library.Checks
            {
                public enum Colour
                {
                    Red,
                    Blue,
                }

                public static class ColourChecks
                {
                    [Refinement("the colour must be red, but was '{value}'", Name = "RedColour")]
                    public static bool IsRed(Colour value) => value == Colour.Red;
                }
            }

            public class UseIt
            {
                public static void Method()
                {
                    var bad = Library.Checks.RedColour.Parse(Library.Checks.Colour.Blue);
                }
            }
            """
        );

        Assert.Empty(Errors(generated));

        var messages = await AnalyserMessages(generated);

        Assert.Single(messages);
        Assert.Equal("the colour must be red, but was 'Blue'", messages[0]);
    }

    [Fact(DisplayName = "A refinement of a nested type is reached by its CLR name")]
    public async Task Case6()
    {
        var generated = Compile(
            """
            using System;
            using Tuxedo;

            public partial class Container
            {
                public enum Level
                {
                    Low,
                    High,
                }
            }

            public static class LevelChecks
            {
                [Refinement("the level must be high, but was '{value}'", Name = "HighLevel")]
                public static bool IsHigh(Container.Level value) => value == Container.Level.High;
            }

            public class UseIt
            {
                public static void Method()
                {
                    var bad = HighLevel.Parse(Container.Level.Low);
                }
            }
            """
        );

        Assert.Empty(Errors(generated));

        var messages = await AnalyserMessages(generated);

        Assert.Single(messages);
        Assert.Equal("the level must be high, but was 'Low'", messages[0]);
    }

    [Fact(DisplayName = "A compilation that cannot be emitted has no refinement service")]
    public async Task Case7()
    {
        var generated = Compile(
            """
            using System;
            using Tuxedo;

            public static class BrokenChecks
            {
                [Refinement("the value must be positive", Name = "PositiveValue", HasImplicitConversionFromRaw = true)]
                public static bool Positive(int value) => value > 0;
            }

            public class UseIt
            {
                public static void Method()
                {
                    // this does not compile, so the analyser has no assembly to run
                    string text = 1;
                    PositiveValue fromLiteral = -1;
                    PositiveValue fromMethod = (PositiveValue)Four();
                }

                private static int Four() => 4;
            }
            """
        );

        Assert.NotEmpty(Errors(generated));

        var messages = await AnalyserMessages(generated);

        // there is no service to ask, so nothing is reported
        Assert.Empty(messages);
    }

    [Fact(DisplayName = "A value that is only known at runtime is not refined")]
    public async Task Case8()
    {
        var generated = Compile(
            """
            using System;
            using Tuxedo;

            public static class PositiveChecks
            {
                [Refinement("the value must be positive, but was {value}", Name = "PositiveValue", HasImplicitConversionFromRaw = true)]
                public static bool Positive(int value) => value > 0;
            }

            public class UseIt
            {
                public static void Method(int[] values)
                {
                    var good = PositiveValue.Parse(1);
                    var unknown = (PositiveValue)values[0];
                }
            }
            """
        );

        Assert.Empty(Errors(generated));

        var messages = await AnalyserMessages(generated);

        // only the constant is checked, the array element is not known at compile time
        Assert.Empty(messages);
    }

    [Fact(DisplayName = "A compilation with no refinements is left alone")]
    public async Task Case9()
    {
        var generated = Compile(
            """
            using System;

            public class UseIt
            {
                public static string Method(string value) => value.Trim();
            }
            """
        );

        Assert.Empty(Errors(generated));

        var messages = await AnalyserMessages(generated);

        Assert.Empty(messages);
    }
}
