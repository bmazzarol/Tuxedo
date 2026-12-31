#pragma warning disable MA0051

using System.Collections.Immutable;
using System.Text;
using Firebreak;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Pasted;

namespace Tuxedo.SourceGenerator;

/// <summary>
/// Primary source generator that builds refined types from predicate methods
/// </summary>
[Generator]
public sealed partial class RefinementSourceGenerator : IIncrementalGenerator
{
    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterPostInitializationOutput(ctx =>
        {
            ctx.AddSource("RefinementAttribute.g", EmbeddedFiles.RefinementAttribute_Source);
            ctx.AddSource("RefinedTypeAttribute.g", EmbeddedFiles.RefinedTypeAttribute_Source);
        });

        // Every refinement is built inside a capture, so a method the generator
        // cannot make sense of is reported against that method rather than
        // surfacing as the generic AD0001 warning. The builder returns a Result,
        // and Unwrap turns its failure back into the located exception this
        // capture expects, so the payload survives into the diagnostic.
        var refinements = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                "Tuxedo.RefinementAttribute",
                IsRefinementMethod,
                (attributeContext, token) =>
                    Result.Capture(
                        () => RefinedTypeBuilder.Build(attributeContext, token).Unwrap(),
                        attributeContext.TargetNode,
                        Descriptors.GeneratorFailure,
                        ((MethodDeclarationSyntax)attributeContext.TargetNode).Identifier.Text
                    )
            )
            .PartitionResults();

        context.RegisterSourceOutput(
            refinements,
            (ctx, partition) => GenerateRefinedTypes(ctx, partition)
        );
    }

    private static bool IsRefinementMethod(SyntaxNode s, CancellationToken cancellationToken)
    {
        // every method carrying the attribute is a candidate. A method the
        // generator cannot turn into a refined type is reported below rather
        // than silently dropped, so the developer does not have to guess why no
        // refined type appeared
        return s is MethodDeclarationSyntax;
    }

    private static void GenerateRefinedTypes(
        SourceProductionContext context,
        PartitionedResult<RefinedTypeDetails> partition
    )
    {
        // a refinement that could not be built is reported, the ones that could
        // are still generated
        context.ReportDiagnostics(partition);

        // two refinements named the same thing would both claim one file, which
        // Roslyn rejects. The name is claimed first so the collision is reported
        // instead of crashing the generator.
        var hintNames = new HintNameRegistry();
        var generated = new List<RefinedTypeDetails>();

        // one buffer for the whole pass. The templates are Cutout generated
        // WriteXxx(this StringBuilder builder, ...) methods, so the buffer is
        // handed down and cleared by the renderer rather than allocated per file
        var builder = new StringBuilder();

        foreach (var details in partition.Values)
        {
            // claim the name before rendering. The service below can only know
            // about the refined types that were actually emitted, otherwise two
            // refinements that collide produce two service methods with the same
            // name and the consumer gets a CS0111 in a generated file
            var hintName = $"{details.RefinedType}.g.cs";

            // the same simple refined name in a different namespace is a
            // different type, so qualify the name rather than calling it a clash
            if (!hintNames.TryClaim(hintName))
            {
                hintName = $"{details.QualifiedRefinedType.SanitizeName()}.g.cs";

                if (!hintNames.TryClaim(hintName))
                {
                    context.ReportDiagnostics(
                        Firebreak.Descriptors.DuplicateHintName.Fail(
                            details.PredicateDetails.MethodDeclaration,
                            hintName
                        )
                    );
                    continue;
                }
            }

            var source = Result.Capture(
                () => RenderRefinedType(builder, details),
                details.PredicateDetails.MethodDeclaration,
                Descriptors.GeneratorFailure,
                details.RefinedType ?? "refined type"
            );

            context.AddSourceOrReport(hintName, source);

            if (source.IsOk)
            {
                generated.Add(details);
            }
        }

        if (generated.Count > 0)
        {
            var service = Result.Capture(
                () => RenderRefinementService(builder, generated.ToImmutableArray()),
                null,
                Descriptors.GeneratorFailure,
                "RefinementService"
            );

            context.AddSourceOrReport("RefinementService.g.cs", service);
        }
    }

    private static string RenderRefinedType(
        StringBuilder builder,
        RefinedTypeDetails refinedTypeDetails
    )
    {
        builder.Clear();

        if (refinedTypeDetails.AlternativeType is not null)
        {
            builder.WriteMultiRefinedType(refinedTypeDetails);
        }
        else
        {
            builder.WriteSingleRefinedType(refinedTypeDetails);
        }

        return builder.ToString();
    }

    private static string RenderRefinementService(
        StringBuilder builder,
        ImmutableArray<RefinedTypeDetails> details
    )
    {
        builder.Clear();
        builder.WriteRefinementService(details);
        return builder.ToString();
    }
}
