using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Tuxedo.SourceGenerator;

namespace Tuxedo.Tests;

public sealed class EnumCollisionTests
{
    private static (ImmutableArray<Diagnostic> Diagnostics, ImmutableList<string> Generated) Run(
        string source
    )
    {
        var driver = CSharpGeneratorDriver.Create(new RefinementSourceGenerator());

        driver.RunGeneratorsAndUpdateCompilation(
            CSharpCompilation.Create(
                "name",
                [CSharpSyntaxTree.ParseText(source)],
                [
                    MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                    MetadataReference.CreateFromFile(typeof(RefinementAttribute).Assembly.Location),
                ],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            ),
            out var compilation,
            out var diagnostics
        );

        return (
            diagnostics,
            compilation.SyntaxTrees.Skip(1).Select(tree => tree.ToString()).ToImmutableList()
        );
    }

    [Fact(DisplayName = "The same refined name in two namespaces produces two types")]
    public void Case1()
    {
        var (diagnostics, generated) = Run(
            """
            using Tuxedo;

            namespace First
            {
                public enum Status { Active }

                public static class Checks
                {
                    [Refinement("one", Name = "ActiveStatus")]
                    public static bool Pred(Status value) => value == Status.Active;
                }
            }

            namespace Second
            {
                public enum Status { Active }

                public static class Checks
                {
                    [Refinement("two", Name = "ActiveStatus")]
                    public static bool Pred(Status value) => value == Status.Active;
                }
            }
            """
        );

        Assert.DoesNotContain(diagnostics, d => d.Id.Equals("AD0001", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics, d => d.Id.Equals("FB0002", StringComparison.Ordinal));

        Assert.Equal(
            2,
            generated.Count(text => text.Contains("struct ActiveStatus", StringComparison.Ordinal))
        );
    }
}
