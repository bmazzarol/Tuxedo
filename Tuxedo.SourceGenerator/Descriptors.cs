using Microsoft.CodeAnalysis;

namespace Tuxedo.SourceGenerator;

/// <summary>
/// Every diagnostic the Tuxedo generator reports, so a refinement that cannot be
/// generated points at the method that caused it instead of crashing the
/// generator with AD0001.
/// </summary>
/// <remarks>
/// TUX001 to TUX004 belong to the analyzers and are declared beside them, each
/// analyser owning the descriptor it reports. These four are the generator's
/// own, reported against the code the generator was working on.
/// </remarks>
internal static class Descriptors
{
    private const string Category = "Tuxedo";

    /// <summary>
    /// A refinement could not be resolved against the method it was declared
    /// on.
    /// </summary>
    internal static readonly DiagnosticDescriptor RefinementResolutionFailure = new(
        "TUX005",
        "Refinement resolution error",
        "{0}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: "https://bmazzarol.github.io/Tuxedo/rules/TUX005.html"
    );

    /// <summary>
    /// The refined type the generator would have written is not a name C# can
    /// compile.
    /// </summary>
    internal static readonly DiagnosticDescriptor InvalidRefinedTypeName = new(
        "TUX006",
        "Invalid refined type name",
        "{0}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: "https://bmazzarol.github.io/Tuxedo/rules/TUX006.html"
    );

    /// <summary>
    /// A stage of the generator threw something it should not have.
    /// </summary>
    internal static readonly DiagnosticDescriptor GeneratorFailure = new(
        "TUX007",
        "Generator failure",
        "The Tuxedo generator failed while generating {0}: {1}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: "https://bmazzarol.github.io/Tuxedo/rules/TUX007.html"
    );

    /// <summary>
    /// The predicate of a refinement cannot be reached from the refined type the
    /// generator is about to write, so the generated code would not compile.
    /// </summary>
    internal static readonly DiagnosticDescriptor UnreachablePredicate = new(
        "TUX008",
        "Unreachable refinement predicate",
        "{0} is decorated with [Refinement], but the refined type {1} cannot call the predicate "
            + "because {2}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: "https://bmazzarol.github.io/Tuxedo/rules/TUX008.html"
    );
}
