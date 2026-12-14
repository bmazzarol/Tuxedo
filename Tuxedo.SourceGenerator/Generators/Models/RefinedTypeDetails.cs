using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Tuxedo.SourceGenerator;

internal sealed record TupleElement(string Name, string Type);

internal sealed record RefinedTypeDetails(
    string? Namespace,
    SyntaxList<UsingDirectiveSyntax> Usings,
    PredicateDetails PredicateDetails,
    RefinementAttributeParts AttributeDetails,
    GenericPartDetails? GenericDetails,
    string? RawType,
    ITypeSymbol? RawTypeSymbol,
    string? RefinedType,
    string? AlternativeType,
    ITypeSymbol? AlternativeTypeSymbol
)
{
    public string? RefinedTypeXmlSafeName => (RefinedType + GenericDetails?.Parameters).EscapeXml();

    /// <summary>
    /// The refined type as it must be written in generated code.
    /// </summary>
    /// <remarks>
    /// A refinement in the global namespace has no namespace to qualify with,
    /// and writing <c>&lt;global namespace&gt;.Type</c> is not valid C#.
    /// </remarks>
    public string QualifiedRefinedType =>
        string.IsNullOrEmpty(Namespace) ? RefinedType! : $"{Namespace}.{RefinedType}";

    /// <summary>
    /// The name of the service method that tests this refined type.
    /// </summary>
    /// <remarks>
    /// The name is qualified by the namespace, so two refined types that share
    /// a simple name in different namespaces do not collide in the service.
    /// </remarks>
    public string ServiceMethodName => "TestAgainst" + QualifiedRefinedType.SanitizeName();

    public bool IsTuple =>
        RawType?.StartsWith("(", StringComparison.Ordinal) == true
        && RawType.EndsWith(")", StringComparison.Ordinal);

    /// <summary>
    /// The elements of a tuple raw type, in declaration order.
    /// </summary>
    public ImmutableArray<TupleElement> TupleElements =>
        RawTypeSymbol is INamedTypeSymbol symbol && symbol.IsTupleType
            ? symbol
                .TupleElements.Select(element => new TupleElement(
                    element.Name,
                    element.Type.ToDisplayString()
                ))
                .ToImmutableArray()
            : ImmutableArray<TupleElement>.Empty;

    /// <summary>
    /// The out parameters of the generated Deconstruct method for a tuple raw type.
    /// </summary>
    public string DeconstructParameters =>
        string.Join(", ", TupleElements.Select(element => $"out {element.Type} {element.Name}"));

    /// <summary>
    /// The body of the generated Deconstruct method for a tuple raw type.
    /// </summary>
    public string DeconstructBody =>
        string.Join(
            "\n    ",
            TupleElements.Select(element => $"{element.Name} = value.{element.Name};")
        );
}
