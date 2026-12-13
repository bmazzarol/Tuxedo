#pragma warning disable RS2008

using System;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Tuxedo.SourceGenerator.Analysers;

/// <summary>
/// An analyser that prevents assignment of constant values that do not pass the
/// refinement predicates of the refined types
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed partial class InvalidConstAssignmentAnalyser : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Rule = new(
        RuleIdentifiers.InvalidConstAssignment,
        "Assigning compile time known values that do not pass refinement will fail",
        "{0}",
        RuleCategories.Usage,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Assigning compile time known values that do not pass refinement will result in runtime failure, so alter the value or the code.",
        helpLinkUri: $"https://bmazzarol.github.io/Tuxedo/rules/{RuleIdentifiers.InvalidConstAssignment}.html"
    );

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compilationContext =>
        {
            if (!compilationContext.Compilation.HasRefinedTypeAttribute())
            {
                return;
            }

            // the service belongs to this compilation. A field on the analyzer
            // would be shared by every compilation the analyzer instance runs
            // over, and the predicates would come from the wrong one.
            // Building it means emitting the compilation, so it is built on first
            // use: a project that refines nothing never pays for the emit
            var refinementService = new Lazy<RefinementService?>(
                () =>
                    RefinementService.Build(
                        compilationContext.Compilation,
                        compilationContext.CancellationToken
                    ),
                LazyThreadSafetyMode.ExecutionAndPublication
            );

            compilationContext.RegisterOperationAction(
                analysisContext => AnalyzeInvocation(analysisContext, refinementService),
                OperationKind.Invocation
            );
            compilationContext.RegisterOperationAction(
                analysisContext => AnalyzeConversion(analysisContext, refinementService),
                OperationKind.Conversion
            );
        });
    }

    private static bool IsStaticParseMethod(IInvocationOperation operation)
    {
        return operation.TargetMethod is { IsStatic: true, Name: "Parse" or "TryParse" } tm
            && tm.ContainingType.IsRefinedType();
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext ctx,
        Lazy<RefinementService?> refinementService
    )
    {
        var operation = (IInvocationOperation)ctx.Operation;
        if (!IsStaticParseMethod(operation))
        {
            return;
        }

        var firstArgument = operation.Arguments[0];
        var constantValue =
            firstArgument.Value.ConstantValue.Value ?? firstArgument.ConstantValue.Value;
        if (constantValue is null)
        {
            return;
        }

        TryTestAndReport(
            ctx,
            refinementService,
            refinedType: operation.TargetMethod.ContainingType,
            constantValue
        );
    }

    private static ITypeSymbol? RefinedTypeBeingConvertedTo(IConversionOperation operation)
    {
        if (
            operation.Conversion
            is not { IsUserDefined: true, MethodSymbol: { ContainingType: { } ct } }
        )
        {
            return null;
        }

        return ct.IsRefinedType() ? ct : null;
    }

    private static void AnalyzeConversion(
        OperationAnalysisContext ctx,
        Lazy<RefinementService?> refinementService
    )
    {
        var operation = (IConversionOperation)ctx.Operation;
        var refinedType = RefinedTypeBeingConvertedTo(operation);
        if (refinedType is null)
        {
            return;
        }

        var constantValue = operation.Operand.ConstantValue.Value;
        if (constantValue is null)
        {
            return;
        }

        TryTestAndReport(ctx, refinementService, refinedType, constantValue);
    }

    private static void TryTestAndReport(
        OperationAnalysisContext ctx,
        Lazy<RefinementService?> refinementService,
        ITypeSymbol refinedType,
        object constantValue
    )
    {
        try
        {
            var service = refinementService.Value;
            if (service is null)
            {
                return;
            }

            var failureMessage = service.TestAgainst(refinedType, constantValue);

            if (failureMessage is null)
            {
                return;
            }

            var diagnostic = Diagnostic.Create(
                descriptor: Rule,
                location: ctx.Operation.Syntax.GetLocation(),
                messageArgs: failureMessage
            );

            ctx.ReportDiagnostic(diagnostic);
        }
        catch
        {
            // we just give up, we tried
        }
    }
}
