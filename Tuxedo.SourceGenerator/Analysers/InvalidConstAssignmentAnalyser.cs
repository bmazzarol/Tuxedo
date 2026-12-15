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

        var service = RefinementServiceOrNull(refinementService);
        if (service is null)
        {
            return;
        }

        var firstArgument = operation.Arguments[0];
        var constantValue = RefinableConstant(
            firstArgument.Value,
            operation.TargetMethod.Parameters[0].Type,
            service
        );
        if (constantValue is null)
        {
            return;
        }

        TryTestAndReport(ctx, service, operation.TargetMethod.ContainingType, constantValue);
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

        var service = RefinementServiceOrNull(refinementService);
        if (service is null)
        {
            return;
        }

        var constantValue = RefinableConstant(
            operation.Operand,
            operation.Conversion.MethodSymbol?.Parameters[0].Type,
            service
        );
        if (constantValue is null)
        {
            return;
        }

        TryTestAndReport(ctx, service, refinedType, constantValue);
    }

    /// <summary>
    /// The service for the compilation, or null when it cannot be built.
    /// </summary>
    /// <remarks>
    /// Building the service means emitting the compilation and running the code in
    /// it. When that is not possible the check is unavailable, and the analyser
    /// must not take the compiler down with it.
    /// </remarks>
    /// <param name="refinementService">The service for this compilation.</param>
    /// <returns>The service, or null when there is none.</returns>
    private static RefinementService? RefinementServiceOrNull(
        Lazy<RefinementService?> refinementService
    )
    {
        try
        {
            return refinementService.Value;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// The value to run the predicate against, or null when the operand is not
    /// something the predicate can be run against at compile time.
    /// </summary>
    /// <remarks>
    /// Roslyn does not make every compile time known value a constant:
    /// <list>
    ///   <item>an enum member is a constant of the underlying integral type, so
    ///   it has to be boxed back into the enum before the predicate sees it</item>
    ///   <item>a tuple literal is not a constant at all, but its elements are, so
    ///   the tuple is rebuilt when every element is known</item>
    ///   <item><c>string.Empty</c> is a static readonly field rather than a
    ///   literal, and is as fixed as a literal is</item>
    /// </list>
    /// </remarks>
    /// <param name="operand">The argument or operand being refined.</param>
    /// <param name="rawType">The type the predicate takes.</param>
    /// <param name="service">The service for this compilation.</param>
    /// <returns>
    /// A boxed value to test, or null when the value is only known at run time.
    /// </returns>
    private static object? RefinableConstant(
        IOperation? operand,
        ITypeSymbol? rawType,
        RefinementService service
    )
    {
        try
        {
            return ConstantValue(operand, rawType, service);
        }
        catch
        {
            // the value is known but the runtime type of the raw type could not
            // be resolved, so there is nothing to say about it
            return null;
        }
    }

    private static object? ConstantValue(
        IOperation? operand,
        ITypeSymbol? rawType,
        RefinementService service
    )
    {
        if (operand is null)
        {
            return null;
        }

        if (operand.ConstantValue.HasValue)
        {
            return service.Box(rawType, operand.ConstantValue.Value);
        }

        // a tuple literal is often wrapped in the conversion that gives it its
        // element names, so look through implicit conversions for the literal
        if (operand is IConversionOperation conversion && conversion.IsImplicit)
        {
            return RefinableConstant(conversion.Operand, rawType, service);
        }

        // (1, 2) is not a constant, but every element of it can be
        if (
            operand is ITupleOperation tuple
            && rawType is INamedTypeSymbol { IsTupleType: true } tupleType
            && tuple.Elements.Length == tupleType.TupleElements.Length
        )
        {
            var elements = new object[tuple.Elements.Length];
            for (var i = 0; i < elements.Length; i++)
            {
                var element = RefinableConstant(
                    tuple.Elements[i],
                    tupleType.TupleElements[i].Type,
                    service
                );

                if (element is null)
                {
                    // one element is only known at run time, so the whole tuple is
                    return null;
                }

                elements[i] = element;
            }

            return service.BoxTuple(rawType, elements);
        }

        // string.Empty is a static readonly field, and is as constant as a literal
        if (
            operand is IFieldReferenceOperation field
            && field.Field.IsStatic
            && string.Equals(field.Field.Name, "Empty", StringComparison.Ordinal)
            && field.Field.ContainingType?.SpecialType == SpecialType.System_String
        )
        {
            return string.Empty;
        }

        return null;
    }

    private static void TryTestAndReport(
        OperationAnalysisContext ctx,
        RefinementService service,
        ITypeSymbol refinedType,
        object constantValue
    )
    {
        try
        {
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
            // the service could not be built or run, which is not the developer's
            // code being wrong. A predicate that throws is caught inside the
            // service and comes back as a failure message
        }
    }
}
