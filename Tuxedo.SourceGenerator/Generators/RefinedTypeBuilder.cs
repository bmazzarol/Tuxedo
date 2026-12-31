using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using Firebreak;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SF = Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Tuxedo.SourceGenerator;

/// <summary>
/// Builds the refined type a predicate method asks for, or returns the located
/// failure that stops it being generated.
/// </summary>
/// <remarks>
/// Every reason a refinement cannot be generated is a value: a shape problem,
/// an unresolved symbol, a name C# cannot compile, or a predicate the refined
/// type cannot reach. The generator captures the result rather than catching a
/// throw, so the located payload survives into the diagnostic.
/// </remarks>
internal static class RefinedTypeBuilder
{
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
            : Descriptors.RefinementResolutionFailure.Fail(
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

    /// <summary>
    /// The refined type the predicate asks for, or the located failure that
    /// stops it being generated.
    /// </summary>
    /// <param name="ctx">The attribute context the refinement was found on.</param>
    /// <param name="token">The cancellation token from the driver.</param>
    /// <returns>Ok with the model, or Err with the reason there is none.</returns>
    /// <remarks>
    /// Every refusal is a value rather than a throw, so the shape check, the
    /// unresolved symbol, the unusable name and the unreachable predicate all
    /// travel as located failures. The generator unwraps the result at its
    /// capture boundary, which is what turns it back into a diagnostic with the
    /// payload intact.
    /// </remarks>
    public static Result<RefinedTypeDetails> Build(
        GeneratorAttributeSyntaxContext ctx,
        CancellationToken token
    )
    {
        var methodDeclarationSyntax = (MethodDeclarationSyntax)ctx.TargetNode;

        // the shape check is a guard: it hands back the located failure when
        // the predicate cannot be a refinement, or null when the shape fits
        if (RefinementShapeProblem(methodDeclarationSyntax) is GenerationError shapeProblem)
        {
            return shapeProblem;
        }

        // get the namespace
        var methodSymbol = ctx.SemanticModel.GetDeclaredSymbol(
            methodDeclarationSyntax,
            cancellationToken: token
        );
        if (methodSymbol is null)
        {
            return Descriptors.RefinementResolutionFailure.Fail(
                $"{methodDeclarationSyntax.Identifier.Text} is decorated with [Refinement], but the "
                    + "method behind it could not be resolved",
                methodDeclarationSyntax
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
            return Descriptors.InvalidRefinedTypeName.Fail(
                $"{methodSymbol.ToDisplayString()} is decorated with [Refinement], but "
                    + $"'{refinedType}' is not a valid name for a refined type",
                methodDeclarationSyntax
            );
        }

        // the predicate is called from inside the refined type, so a predicate the
        // refined type cannot reach produces generated code that does not compile.
        // Reporting it here points at the refinement instead of leaving the
        // developer with a CS0122 in a generated file
        var reachabilityProblem = PredicateReachabilityProblem(methodSymbol, refinedType, ns);
        if (reachabilityProblem is not null)
        {
            return Descriptors.UnreachablePredicate.Fail(
                methodDeclarationSyntax,
                methodSymbol.ToDisplayString(),
                refinedType,
                reachabilityProblem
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
