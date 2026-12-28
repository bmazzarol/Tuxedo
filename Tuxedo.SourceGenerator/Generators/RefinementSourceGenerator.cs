#pragma warning disable MA0051

using System.Collections.Generic;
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
            isEnabledByDefault: true,
            helpLinkUri: "https://bmazzarol.github.io/Tuxedo/rules/TUX005.html"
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
        isEnabledByDefault: true,
        helpLinkUri: "https://bmazzarol.github.io/Tuxedo/rules/TUX006.html"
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
        isEnabledByDefault: true,
        helpLinkUri: "https://bmazzarol.github.io/Tuxedo/rules/TUX007.html"
    );

    /// <summary>
    /// The predicate of a refinement cannot be reached from the refined type the
    /// generator is about to write, so the generated code would not compile.
    /// </summary>
    private static readonly DiagnosticDescriptor UnreachablePredicate = new DiagnosticDescriptor(
        "TUX008",
        "Unreachable refinement predicate",
        "{0} is decorated with [Refinement], but the refined type {1} cannot call the predicate "
            + "because {2}",
        DiagnosticCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: "https://bmazzarol.github.io/Tuxedo/rules/TUX008.html"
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

    /// <summary>
    /// Guards the decorated method against being a refinement predicate.
    /// </summary>
    /// <remarks>
    /// The generated <c>TryParse</c> calls the predicate with the raw value and,
    /// for a predicate that supplies its own message, an out parameter. Anything
    /// else has nowhere to go. This is the guard shape
    /// <c>Result&lt;T&gt;.Guard</c> takes: it returns the located failure that
    /// makes the method unacceptable, or null when the shape is a refinement.
    /// </remarks>
    /// <param name="methodDeclaration">The decorated method.</param>
    /// <returns>
    /// The located failure, or null when the shape is a refinement.
    /// </returns>
    private static GenerationError? RefinementShapeProblem(
        MethodDeclarationSyntax methodDeclaration
    )
    {
        var problem = DescribeShapeProblem(methodDeclaration);
        return problem is null
            ? null
            : RefinementResolutionFailure.Fail(
                $"{methodDeclaration.Identifier.Text} is decorated with [Refinement], but "
                    + problem,
                methodDeclaration
            );
    }

    /// <summary>
    /// Why the decorated method cannot be a refinement predicate, or null when
    /// it can.
    /// </summary>
    /// <param name="methodDeclaration">The decorated method.</param>
    /// <returns>
    /// A description of the problem, or null when the shape is a refinement.
    /// </returns>
    private static string? DescribeShapeProblem(MethodDeclarationSyntax methodDeclaration)
    {
        var returnType = methodDeclaration.ReturnType.ToString();
        if (
            !string.Equals(returnType, "bool", StringComparison.Ordinal)
            && !string.Equals(returnType, "string?", StringComparison.Ordinal)
        )
        {
            return $"it returns {returnType}, and a refinement predicate returns bool or string?";
        }

        var parameters = methodDeclaration.ParameterList.Parameters;
        if (parameters.Count == 0)
        {
            return "it takes no parameters, and a refinement predicate takes the value to refine";
        }

        if (parameters.Count > 2)
        {
            return $"it takes {parameters.Count} parameters, and a refinement predicate takes at most two";
        }

        if (
            parameters.Count == 2
            && !parameters[1].Modifiers.Any(m => m.IsKind(SyntaxKind.OutKeyword))
        )
        {
            return "its second parameter is not an out parameter, and a refinement predicate either "
                + "takes the value alone or the value and an out alternative";
        }

        return null;
    }

    private static RefinedTypeDetails BuildRefinedTypeDetails(
        GeneratorAttributeSyntaxContext ctx,
        CancellationToken token
    )
    {
        var methodDeclarationSyntax = (MethodDeclarationSyntax)ctx.TargetNode;

        // the shape check is a guard: it hands back the located failure when
        // the predicate cannot be a refinement, or null when the shape fits
        if (RefinementShapeProblem(methodDeclarationSyntax) is GenerationError shapeProblem)
        {
            throw new LocatedFailureException(shapeProblem);
        }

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

        var containingNamespace = methodSymbol.ContainingNamespace;
        var ns = containingNamespace.IsGlobalNamespace
            ? null
            : containingNamespace.ToDisplayString();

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

        // the predicate is called from inside the refined type, so a predicate the
        // refined type cannot reach produces generated code that does not compile.
        // Reporting it here points at the refinement instead of leaving the
        // developer with a CS0122 in a generated file
        var reachabilityProblem = PredicateReachabilityProblem(methodSymbol, refinedType, ns);
        if (reachabilityProblem is not null)
        {
            throw new LocatedFailureException(
                UnreachablePredicate.Fail(
                    methodDeclarationSyntax,
                    methodSymbol.ToDisplayString(),
                    refinedType,
                    reachabilityProblem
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

    /// <summary>
    /// Why the refined type cannot call its own predicate, or null when it can.
    /// </summary>
    /// <remarks>
    /// A refined type is a new struct written at namespace level that calls the
    /// predicate by name. When the predicate lives elsewhere and is private, is
    /// an instance method, or sits inside a nested type, the generated code
    /// cannot compile.
    /// </remarks>
    /// <param name="methodSymbol">The method behind the refinement.</param>
    /// <param name="refinedType">The name the refined type would be given.</param>
    /// <param name="ns">The namespace the refined type is written in.</param>
    /// <returns>
    /// A description of the problem, or null when the predicate is reachable.
    /// </returns>
    private static string? PredicateReachabilityProblem(
        IMethodSymbol methodSymbol,
        string refinedType,
        string? ns
    )
    {
        var containingType = methodSymbol.ContainingType;
        if (containingType is null)
        {
            return null;
        }

        var qualifiedRefinedType = string.IsNullOrEmpty(ns) ? refinedType : $"{ns}.{refinedType}";

        // the predicate sits inside the struct the generator is writing, so it
        // is reachable however tight its accessibility is. the containing type
        // name has no generic arguments, and neither does the refined type
        if (
            containingType.ContainingType is null
            && string.Equals(containingType.Name, refinedType, StringComparison.Ordinal)
        )
        {
            return null;
        }

        // refined types are written at namespace level, so a refinement declared
        // inside a nested type produces a refined type that is not that nested
        // type, and the predicate inside it is out of reach
        if (containingType.ContainingType is not null)
        {
            return (
                "the refinement is declared inside the nested type "
                + $"{containingType.ToDisplayString()}, but refined types are written at "
                + $"namespace level, so {qualifiedRefinedType} is a different type"
            );
        }

        if (!methodSymbol.IsStatic)
        {
            return $"the predicate is an instance method of {containingType.ToDisplayString()}, "
                + $"and {qualifiedRefinedType} is a different type";
        }

        if (methodSymbol.DeclaredAccessibility == Accessibility.Private)
        {
            return $"the predicate is private to {containingType.ToDisplayString()}";
        }

        return null;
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
                        ImmutableArray.Create(
                            FirebreakDescriptors.DuplicateHintName.Fail(
                                details.PredicateDetails.MethodDeclaration,
                                hintName
                            )
                        )
                    );
                    continue;
                }
            }

            var source = FirebreakPipeline.Capture(
                () => RenderRefinedType(details),
                details.PredicateDetails.MethodDeclaration,
                GeneratorFailure,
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
            var service = FirebreakPipeline.Capture(
                () => RenderRefinementService(generated.ToImmutableArray()),
                null,
                GeneratorFailure,
                "RefinementService"
            );

            context.AddSourceOrReport("RefinementService.g.cs", service);
        }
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
