using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Tuxedo.SourceGenerator;

internal sealed record RefinementAttributeParts
{
    public string? FailureMessage { get; }
    private bool IsInternal { get; }
    public string AccessModifier => IsInternal ? "internal" : "public";
    public string? Name { get; }
    public bool HasImplicitConversionFromRaw { get; }

    public RefinementAttributeParts(MethodDeclarationSyntax methodDeclaration)
    {
        var arguments = methodDeclaration
            .AttributeLists.SelectMany(list => list.Attributes)
            .Single(attribute => IsRefinementAttribute(attribute.Name.ToString()))
            .ArgumentList!.Arguments;

        var nameToArgs = arguments
            .Where(x => x.NameEquals is not null)
            .ToDictionary(
                x => x.NameEquals?.Name.ToString(),
                syntax => syntax.Expression.ToString(),
                StringComparer.OrdinalIgnoreCase
            );
        FailureMessage = nameToArgs.TryGetValue(nameof(FailureMessage), out var failureMessage)
            ? failureMessage
            : arguments
                .Where(x => x.NameEquals is null)
                .Select(x => x.Expression.ToString())
                .FirstOrDefault();
        Name = nameToArgs.TryGetValue(nameof(Name), out var nameToName)
            ? nameToName.StripExpressionParts()
            : null;
        IsInternal = IsEnabled(nameof(IsInternal), nameToArgs);
        HasImplicitConversionFromRaw = IsEnabled(nameof(HasImplicitConversionFromRaw), nameToArgs);
    }

    private static bool IsRefinementAttribute(string name) =>
        string.Equals(name, "Refinement", StringComparison.Ordinal)
        || string.Equals(name, "Tuxedo.Refinement", StringComparison.Ordinal)
        || string.Equals(name, "RefinementAttribute", StringComparison.Ordinal)
        || string.Equals(name, "Tuxedo.RefinementAttribute", StringComparison.Ordinal);

    private static bool IsEnabled(string value, Dictionary<string?, string> nameToArgs) =>
        nameToArgs.TryGetValue(value, out var v)
        && string.Equals(v, "true", StringComparison.Ordinal);
}
