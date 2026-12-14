#pragma warning disable RS1041
#pragma warning disable RS1036
#pragma warning disable RS2008

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Tuxedo.SourceGenerator.Benchmarks;

/// <summary>
/// Registers the same operation kinds as the Tuxedo analyser and does nothing
/// with them. The difference between this and the real analyser is Tuxedo's own
/// logic. The difference between this and no analyser at all is Roslyn's, and
/// every analyser in the world pays it.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class NoOpAnalyser : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Marker = new(
        "NOOP",
        "No-op analyser",
        "No-op analyser",
        "Usage",
        DiagnosticSeverity.Info,
        true
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Marker];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(compilationContext =>
        {
            if (
                compilationContext.Compilation.GetTypeByMetadataName("Tuxedo.RefinedTypeAttribute")
                is not null
            )
            {
                compilationContext.RegisterOperationAction(
                    operationContext => _ = operationContext.Operation,
                    OperationKind.Invocation
                );
                compilationContext.RegisterOperationAction(
                    operationContext => _ = operationContext.Operation,
                    OperationKind.Conversion
                );
            }
        });
    }
}
