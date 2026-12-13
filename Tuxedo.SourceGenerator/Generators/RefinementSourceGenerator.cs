#pragma warning disable MA0051

using System.Collections.Immutable;
using System.Text;
using Firebreak;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Pasted;
using SF = Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Tuxedo.SourceGenerator;

/// <summary>
/// Primary source generator that builds refined types from predicate methods
/// </summary>
[Generator]
public sealed partial class RefinementSourceGenerator : IIncrementalGenerator
{
    private const string DiagnosticCategory = "Tuxedo";

    /// <summary>
    /// A method decorated with <c>RefinementAttribute</c> could not be turned
    /// into a refined type.
    /// </summary>
    private static readonly DiagnosticDescriptor RefinementResolutionFailure =
        new DiagnosticDescriptor(
            "TUX005",
            "Refinement resolution error",
            "{0}",
            DiagnosticCategory,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true
        );

    /// <summary>
    /// The refined type the generator would have written is not a name C# can
    /// compile.
    /// </summary>
    private static readonly DiagnosticDescriptor InvalidRefinedTypeName = new DiagnosticDescriptor(
        "TUX006",
        "Invalid refined type name",
        "{0}",
        DiagnosticCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>
    /// A stage of the generator threw something it should not have.
    /// </summary>
    private static readonly DiagnosticDescriptor GeneratorFailure = new DiagnosticDescriptor(
        "TUX007",
        "Generator failure",
        "The Tuxedo generator failed while generating {0}: {1}",
        DiagnosticCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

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
        // surfacing as the generic AD0001 warning.
        var refinements = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                "Tuxedo.RefinementAttribute",
                IsRefinementMethod,
                (attributeContext, token) =>
                    FirebreakPipeline.Capture(
                        () => BuildRefinedTypeDetails(attributeContext, token),
                        attributeContext.TargetNode,
                        GeneratorFailure,
                        ImmutableArray.Create(
                            ((MethodDeclarationSyntax)attributeContext.TargetNode).Identifier.Text
                        )
                    )
            )
            .Collect();

        context.RegisterSourceOutput(
            refinements,
            (ctx, results) => GenerateRefinedTypes(ctx, results)
        );
    }

    private static bool IsRefinementMethod(SyntaxNode s, CancellationToken cancellationToken)
    {
        return s is MethodDeclarationSyntax mds
            // the method is either static or within the struct we are refining
            && IsStaticOrWithinGeneratedType(mds)
            // and returns a bool or a string
            && (
                string.Equals(mds.ReturnType.ToString(), "bool", StringComparison.Ordinal)
                || string.Equals(mds.ReturnType.ToString(), "string?", StringComparison.Ordinal)
            )
            // and has at least one parameter and no more than two
            && mds.ParameterList.Parameters.Count is >= 1 and <= 2
            // and if there are two parameters, the second is an out parameter
            && (
                mds.ParameterList.Parameters.Count == 1
                || mds.ParameterList.Parameters[1]
                    .Modifiers.Any(m => m.IsKind(SyntaxKind.OutKeyword))
            );
    }

    private static bool IsStaticOrWithinGeneratedType(MethodDeclarationSyntax mds)
    {
        var attributeParts = new RefinementAttributeParts(mds);
        return
            // either the method is static
            mds.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword))
            // or the method is within the struct we are refining
            || mds.Ancestors()
                .OfType<StructDeclarationSyntax>()
                .Any(tds =>
                    string.Equals(
                        tds.Identifier.Text,
                        attributeParts.Name,
                        StringComparison.Ordinal
                    )
                );
    }

    private static RefinedTypeDetails BuildRefinedTypeDetails(
        GeneratorAttributeSyntaxContext ctx,
        CancellationToken token
    )
    {
        var methodDeclarationSyntax = (MethodDeclarationSyntax)ctx.TargetNode;

        // get the namespace
        var methodSymbol = ctx.SemanticModel.GetDeclaredSymbol(
            methodDeclarationSyntax,
            cancellationToken: token
        );
        if (methodSymbol is null)
        {
            throw new LocatedFailureException(
                RefinementResolutionFailure.Fail(
                    $"{methodDeclarationSyntax.Identifier.Text} is decorated with [Refinement], but the "
                        + "method behind it could not be resolved",
                    methodDeclarationSyntax
                )
            );
        }

        var ns = methodSymbol.ContainingNamespace.ToDisplayString();

        // is it returning a string or a bool?
        var returnType = methodDeclarationSyntax.ReturnType.ToString();
        var returningFailureMessage = !string.Equals(returnType, "bool", StringComparison.Ordinal);

        // get all usings
        var usings = methodDeclarationSyntax
            .TryGetUsings()
            .Add(SF.UsingDirective(SF.ParseName(" System")))
            .Add(SF.UsingDirective(SF.ParseName(" System.Diagnostics.CodeAnalysis")))
            .Add(SF.UsingDirective(SF.ParseName(" Tuxedo")));

        // get the predicate details
        var containingType = methodSymbol.ContainingType;
        var @class = containingType.ToDisplayString();
        var name = methodDeclarationSyntax.Identifier.Text;
        var isStatic = methodSymbol.IsStatic;

        // get the attribute details
        var attributeParts = new RefinementAttributeParts(methodDeclarationSyntax);

        // extract the generic parts
        var genericDetails = ExtractGenericPartDetails(methodSymbol, methodDeclarationSyntax);

        // get the first parameter type
        var firstParam = methodDeclarationSyntax.ParameterList.Parameters[0].Type!;
        var firstParameterTypeInfo = ctx
            .SemanticModel.GetTypeInfo(firstParam, cancellationToken: token)
            .Type;
        var rawType = firstParameterTypeInfo!.ToDisplayString();

        // build the name of the refined type
        var refinedType = BuildSafeStructName(
            attributeParts.Name ?? name,
            attributeParts.Name is not null
                ? null
                : rawType.UppercaseFirst()?.RemoveNamespace().RemoveGenerics()
        );

        // the refined type name becomes both a type in the generated file and
        // the hint name of that file, so an unusable one is reported rather than
        // handed to Roslyn to crash on
        if (!IsValidTypeName(refinedType))
        {
            throw new LocatedFailureException(
                InvalidRefinedTypeName.Fail(
                    $"{methodSymbol.ToDisplayString()} is decorated with [Refinement], but "
                        + $"'{refinedType}' is not a valid name for a refined type",
                    methodDeclarationSyntax
                )
            );
        }

        var predicate = isStatic
            ? $"{@class}.{name}"
            : $"default({refinedType}{genericDetails?.Parameters}).{name}";

        // try and see if there is a second out parameter
        string? altType = null;
        ITypeSymbol? altTypeSymbol = null;
        if (methodDeclarationSyntax.ParameterList.Parameters.Count > 1)
        {
            var secondParam = methodDeclarationSyntax.ParameterList.Parameters[1].Type!;
            var secondParameterTypeInfo = ctx
                .SemanticModel.GetTypeInfo(secondParam, cancellationToken: token)
                .Type;
            altType = secondParameterTypeInfo!.ToDisplayString();
            altTypeSymbol = secondParameterTypeInfo;
        }

        return new RefinedTypeDetails(
            Namespace: ns,
            Usings: usings,
            PredicateDetails: new PredicateDetails(
                Name: predicate,
                MethodDeclaration: methodDeclarationSyntax,
                MethodSymbol: methodSymbol,
                ReturnsFailureMessage: returningFailureMessage
            ),
            AttributeDetails: attributeParts,
            GenericDetails: genericDetails,
            RawType: rawType,
            RawTypeSymbol: firstParameterTypeInfo,
            RefinedType: refinedType,
            AlternativeType: altType,
            AlternativeTypeSymbol: altTypeSymbol
        );
    }

    private static GenericPartDetails? ExtractGenericPartDetails(
        IMethodSymbol methodSymbol,
        MethodDeclarationSyntax methodDeclaration
    )
    {
        var genericTypeArguments = methodSymbol.TypeArguments;
        if (genericTypeArguments.Length != 0)
        {
            return new GenericPartDetails(
                ParameterSymbols: genericTypeArguments,
                ConstraintSyntaxes: methodDeclaration.ConstraintClauses
            );
        }

        // if the method has no generic type arguments, try to extract them from the enclosing type
        // this allows for generic constraints to be inherited from the containing class
        var enclosingType = methodSymbol.ContainingType;
        if (enclosingType is null)
        {
            return null;
        }

        genericTypeArguments = enclosingType.TypeArguments;
        if (genericTypeArguments.Length == 0)
        {
            return null;
        }

        return new GenericPartDetails(
            ParameterSymbols: genericTypeArguments,
            // extract constraints from the enclosing type's declaration syntax
            ConstraintSyntaxes: new SyntaxList<TypeParameterConstraintClauseSyntax>(
                methodDeclaration
                    .Ancestors()
                    .OfType<TypeDeclarationSyntax>()
                    .SelectMany(x => x.ConstraintClauses)
            )
        );
    }

    private static string BuildSafeStructName(string name, string? parameterType)
    {
        return parameterType == null ? name : $"{name}{parameterType}";
    }

    private static void GenerateRefinedTypes(
        SourceProductionContext context,
        ImmutableArray<Result<RefinedTypeDetails>> results
    )
    {
        var partition = FirebreakPipeline.Partition(results);

        // a refinement that could not be built is reported, the ones that could
        // are still generated
        context.ReportDiagnostics(partition);

        // two refinements named the same thing would both claim one file, which
        // Roslyn rejects. The name is claimed first so the collision is reported
        // instead of crashing the generator.
        var hintNames = new HintNameRegistry();

        foreach (var details in partition.Values)
        {
            var source = FirebreakPipeline.Capture(
                () => RenderRefinedType(details),
                details.PredicateDetails.MethodDeclaration,
                GeneratorFailure,
                ImmutableArray.Create(details.RefinedType ?? "refined type")
            );

            context.AddSourceOrReport(
                hintNames,
                $"{details.RefinedType}.g.cs",
                source,
                details.PredicateDetails.MethodDeclaration
            );
        }

        var service = FirebreakPipeline.Capture(
            () => RenderRefinementService(partition.Values),
            null,
            GeneratorFailure,
            ImmutableArray.Create("RefinementService")
        );

        context.AddSourceOrReport("RefinementService.g.cs", service);
    }

    private static string RenderRefinedType(RefinedTypeDetails refinedTypeDetails)
    {
        var builder = new StringBuilder();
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

    private static string RenderRefinementService(ImmutableArray<RefinedTypeDetails> details)
    {
        var builder = new StringBuilder();
        builder.WriteRefinementService(details);
        return builder.ToString();
    }

    private static bool IsValidTypeName(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        var parsed = SyntaxFactory.ParseTypeName(name);
        return parsed is IdentifierNameSyntax identifier
            && string.Equals(identifier.Identifier.Text, name, StringComparison.Ordinal);
    }
}
