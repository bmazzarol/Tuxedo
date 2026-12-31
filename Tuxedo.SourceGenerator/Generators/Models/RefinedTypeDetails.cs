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
    /// <summary>
    /// The refined type as it must be written in generated code.
    /// </summary>
    /// <remarks>
    /// A refinement in the global namespace has no namespace to qualify with,
    /// and writing <c>&lt;global namespace&gt;.Type</c> is not valid C#.
    /// <para>
    /// The templates read this several times per model, so it is computed once.
    /// There is no lock: the generator builds each model on one thread per
    /// pass, and a racing double compute would produce the same value.
    /// </para>
    /// </remarks>
    public string QualifiedRefinedType
    {
        get { return _qualifiedRefinedType ??= ComputeQualifiedRefinedType(); }
    }

    /// <summary>
    /// The name of the service method that tests this refined type.
    /// </summary>
    /// <remarks>
    /// The name is qualified by the namespace, so two refined types that share
    /// a simple name in different namespaces do not collide in the service.
    /// Sanitising it is not free, so it is computed once per model.
    /// </remarks>
    public string ServiceMethodName
    {
        get { return _serviceMethodName ??= "TestAgainst" + QualifiedRefinedType.SanitizeName(); }
    }

    private string ComputeQualifiedRefinedType() =>
        string.IsNullOrEmpty(Namespace) ? RefinedType! : $"{Namespace}.{RefinedType}";

    private string? _qualifiedRefinedType;

    private string? _serviceMethodName;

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
    /// The value assigned to the failure message when the refinement fails.
    /// </summary>
    /// <remarks>
    /// A predicate that returns the message itself is passed straight through.
    /// Otherwise the message from the attribute is interpolated with the value.
    /// An attribute that gave no message still has to produce compilable code,
    /// so a generic one is written instead of an empty interpolated string.
    /// </remarks>
    public string FailureMessageExpression
    {
        get
        {
            if (PredicateDetails.ReturnsFailureMessage)
            {
                return "fm";
            }

            var message = AttributeDetails.FailureMessage;
            if (
                string.IsNullOrWhiteSpace(message)
                || string.Equals(message, "\"\"", StringComparison.Ordinal)
            )
            {
                return "\"{value} is not a valid " + RefinedType + "\"";
            }

            return "$" + message;
        }
    }

    /// <summary>
    /// Whether the alternative value can be stored in a plain field.
    /// </summary>
    /// <remarks>
    /// The alternative value is only ever written by the constructor, at the
    /// same time as the raw value, so a default refined type has a default
    /// alternative value. A value type therefore does not need a nullable
    /// field to tell "not set" from "set".
    /// </remarks>
    public bool AlternativeIsValueType =>
        AlternativeTypeSymbol is INamedTypeSymbol symbol
        && symbol.IsValueType
        && !string.Equals(symbol.Name, "Nullable", StringComparison.Ordinal);

    /// <summary>
    /// The GetHashCode body of the refined type.
    /// </summary>
    /// <remarks>
    /// HashCode.Combine is expensive for two calls, and the fields are enough
    /// to hash on their own. See the performance article for the measurements.
    /// </remarks>
    public string HashExpression
    {
        get
        {
            if (AlternativeTypeSymbol is null)
            {
                return "_value?.GetHashCode() ?? 0";
            }

            return AlternativeIsValueType
                ? "(_value?.GetHashCode() ?? 0) ^ _altValue.GetHashCode()"
                : "(_value?.GetHashCode() ?? 0) ^ (_altValue?.GetHashCode() ?? 0)";
        }
    }

    /// <summary>
    /// The body of the generated Deconstruct method for a tuple raw type.
    /// </summary>
    public string DeconstructBody =>
        string.Join(
            "\n    ",
            TupleElements.Select(element => $"{element.Name} = value.{element.Name};")
        );
}
