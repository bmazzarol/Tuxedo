using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Tuxedo.SourceGenerator;

namespace Tuxedo.Tests;

public sealed class GeneratorFailureTests
{
    private static CSharpCompilation Compile(string source)
    {
        return CSharpCompilation.Create(
            "name",
            [CSharpSyntaxTree.ParseText(source)],
            [
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(RefinementAttribute).Assembly.Location),
            ],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
    }

    private static (ImmutableArray<Diagnostic> Diagnostics, ImmutableList<string> Generated) Run(
        string source
    )
    {
        var driver = CSharpGeneratorDriver.Create(new RefinementSourceGenerator());

        driver.RunGeneratorsAndUpdateCompilation(
            Compile(source),
            out var compilation,
            out var diagnostics
        );

        var generated = compilation
            .SyntaxTrees.Skip(1)
            .Select(tree => tree.ToString())
            .ToImmutableList();

        return (diagnostics, generated);
    }

    private static bool Is(string id, Diagnostic diagnostic) =>
        diagnostic.Id.Equals(id, StringComparison.Ordinal);

    [Fact(DisplayName = "Two refinements with the same name are reported, not crashed on")]
    public void DuplicateRefinedNamesAreReported()
    {
        var (diagnostics, generated) = Run(
            """
            using Tuxedo;

            internal static class Test
            {
                [Refinement("one", Name = "Same")]
                internal static bool Pred1(string value) => true;

                [Refinement("two", Name = "Same")]
                internal static bool Pred2(int value) => true;
            }
            """
        );

        Assert.DoesNotContain(diagnostics, d => Is("AD0001", d));
        Assert.DoesNotContain(diagnostics, d => Is("CS8785", d));

        var collisions = diagnostics.Where(d => Is("FB0002", d)).ToList();
        Assert.Single(collisions);
        Assert.Contains(
            "Same.g.cs",
            collisions[0].GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal
        );
        Assert.NotEqual(Location.None, collisions[0].Location);

        Assert.Equal(
            1,
            generated.Count(text => text.Contains("struct Same", StringComparison.Ordinal))
        );
    }

    [Fact(DisplayName = "A refined type name that is not an identifier is reported")]
    public void InvalidRefinedNameIsReported()
    {
        var (diagnostics, generated) = Run(
            """
            using Tuxedo;

            internal static class Test
            {
                [Refinement("not a name", Name = "a b")]
                internal static bool Pred1(string value) => true;
            }
            """
        );

        Assert.DoesNotContain(diagnostics, d => Is("AD0001", d));

        var diagnostic = diagnostics.FirstOrDefault(d => Is("TUX006", d));
        Assert.NotNull(diagnostic);
        Assert.NotEqual(Location.None, diagnostic.Location);
        Assert.Contains(
            "'a b' is not a valid name for a refined type",
            diagnostic.GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal
        );

        Assert.DoesNotContain(generated, text => text.Contains("a b", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "A refinement that cannot be built does not sink the others")]
    public void ABadRefinementDoesNotSinkTheGoodOnes()
    {
        var (diagnostics, generated) = Run(
            """
            using Tuxedo;

            internal static class Test
            {
                [Refinement("fine", Name = "GoodName")]
                internal static bool Pred1(string value) => true;

                [Refinement("broken", Name = "a b")]
                internal static bool Pred2(string value) => true;
            }
            """
        );

        Assert.Contains(diagnostics, d => Is("TUX006", d));

        Assert.Contains(
            generated,
            text => text.Contains("struct GoodName", StringComparison.Ordinal)
        );

        var service = generated.FirstOrDefault(text =>
            text.Contains("RefinementService", StringComparison.Ordinal)
        );

        Assert.NotNull(service);
        Assert.Contains("GoodName", service, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A refined type with no name at all is reported")]
    public void AnEmptyRefinedNameIsReported()
    {
        var (diagnostics, _) = Run(
            """
            using Tuxedo;

            internal static class Test
            {
                [Refinement("empty name", Name = "")]
                internal static bool Pred1(string value) => true;
            }
            """
        );

        var diagnostic = diagnostics.FirstOrDefault(d => Is("TUX006", d));
        Assert.NotNull(diagnostic);
        Assert.NotEqual(Location.None, diagnostic.Location);
    }

    [Fact(DisplayName = "A method that cannot be a predicate is reported, not ignored")]
    public void AnUnusableRefinementIsReported()
    {
        var (diagnostics, generated) = Run(
            """
            using Tuxedo;

            internal static class Test
            {
                [Refinement("two raw values", Name = "PairCheck")]
                internal static bool Pred1(int left, int right) => left == right;

                [Refinement("nothing to refine", Name = "NoValue")]
                internal static bool Pred2() => true;

                [Refinement("a message is not a predicate", Name = "NotPredicate")]
                internal static void Pred3(int value)
                {
                }
            }
            """
        );

        var problems = diagnostics.Where(d => Is("TUX005", d)).ToList();
        Assert.Equal(3, problems.Count);

        foreach (var problem in problems)
        {
            Assert.NotEqual(Location.None, problem.Location);
        }

        Assert.DoesNotContain(
            generated,
            text => text.Contains("struct PairCheck", StringComparison.Ordinal)
        );
    }

    [Fact(DisplayName = "An empty failure message falls back to a message the code can compile")]
    public void AnEmptyFailureMessageFallsBack()
    {
        var (diagnostics, generated) = Run(
            """
            using Tuxedo;

            internal static class Test
            {
                [Refinement("", Name = "PositiveInt")]
                internal static bool Positive(int value) => value > 0;
            }
            """
        );

        Assert.DoesNotContain(diagnostics, d => Is("TUX005", d) || Is("TUX006", d));

        var refinedType = generated.FirstOrDefault(text =>
            text.Contains("struct PositiveInt", StringComparison.Ordinal)
        );

        Assert.NotNull(refinedType);
        Assert.Contains(
            "\"{value} is not a valid PositiveInt\"",
            refinedType,
            StringComparison.Ordinal
        );
    }
}
