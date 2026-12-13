using System;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using Microsoft.CodeAnalysis;

namespace Tuxedo.SourceGenerator.Analysers;

public sealed partial class InvalidConstAssignmentAnalyser
{
    /// <summary>
    /// Provides access to the runtime refinement predicates for refined types.
    /// </summary>
    /// <remarks>
    /// The generator writes a <c>RefinementService</c> into the compilation that
    /// carries every predicate the user declared. The analyzer compiles the
    /// compilation once, loads that service, and calls the predicate for the
    /// refined type it is looking at.
    /// <para>
    /// Service methods are named after the fully qualified refined type, so two
    /// refined types that share a simple name in different namespaces stay
    /// distinct. Generic refined types are closed over their type arguments before
    /// the delegate is built.
    /// </para>
    /// </remarks>
    private sealed class RefinementService
    {
        private readonly Type _serviceType;
        private readonly Assembly _assembly;

        private readonly ConcurrentDictionary<string, Func<object, string?>?> _refinementDelegates =
            new(StringComparer.Ordinal);

        private RefinementService(Type serviceType, Assembly assembly)
        {
            _serviceType = serviceType;
            _assembly = assembly;
        }

        public static RefinementService? Build(Compilation compilation, CancellationToken token)
        {
            using var ms = new MemoryStream();
            var result = compilation.Emit(ms, cancellationToken: token);

            if (!result.Success)
            {
                return null;
            }

            ms.Seek(0, SeekOrigin.Begin);
#pragma warning disable RS1035 // we need to load it here, as we want to run code against the current state of the compilation
            var assembly = Assembly.Load(ms.ToArray());
#pragma warning restore RS1035
            var type = assembly.GetType("Tuxedo.RefinementService");

            return type is null ? null : new RefinementService(type, assembly);
        }

        public string? TestAgainst(ITypeSymbol refinedType, object value)
        {
            var refinementDelegate = _refinementDelegates.GetOrAdd(
                refinedType.ToDisplayString(),
                _ => BuildRefinementDelegate(refinedType)
            );

            return refinementDelegate?.Invoke(value);
        }

        private Func<object, string?>? BuildRefinementDelegate(ITypeSymbol refinedType)
        {
            var name = refinedType.ToDisplayString().RemoveGenerics().SanitizeName();
            var methodInfo = _serviceType.GetMethod(
                $"TestAgainst{name}",
#pragma warning disable S3011 // an internal helper does not need to be public
                BindingFlags.NonPublic | BindingFlags.Static
#pragma warning restore S3011
            );

            if (methodInfo is null)
            {
                return null;
            }

            if (methodInfo.IsGenericMethod)
            {
                methodInfo = CloseGenericMethod(refinedType, methodInfo);
                if (methodInfo is null)
                {
                    return null;
                }
            }

            return methodInfo.CreateDelegate(typeof(Func<object, string?>))
                as Func<object, string?>;
        }

        private MethodInfo? CloseGenericMethod(ITypeSymbol refinedType, MethodInfo methodInfo)
        {
            if (refinedType is not INamedTypeSymbol named || named.TypeArguments.Length == 0)
            {
                return null;
            }

            var arguments = new Type[named.TypeArguments.Length];
            for (var i = 0; i < named.TypeArguments.Length; i++)
            {
                var argument = ResolveType(_assembly, named.TypeArguments[i]);
                if (argument is null)
                {
                    return null;
                }
                arguments[i] = argument;
            }

            return methodInfo.MakeGenericMethod(arguments);
        }

        /// <summary>
        /// Turns a type symbol into a runtime type.
        /// </summary>
        /// <remarks>
        /// The types involved are either in the assembly the analyzer just loaded,
        /// or already loaded by the analyzer process. A type that cannot be found
        /// makes the check silently unavailable rather than throwing.
        /// </remarks>
        /// <param name="assembly">The assembly the refined types live in.</param>
        /// <param name="symbol">The symbol to resolve.</param>
        /// <returns>The runtime type, or null when it cannot be found.</returns>
        private static Type? ResolveType(Assembly assembly, ITypeSymbol symbol)
        {
            if (symbol is not INamedTypeSymbol named)
            {
                return null;
            }

            var special = ResolveSpecialType(named.SpecialType);
            if (special is not null)
            {
                return special;
            }

            // a generic type argument such as List&lt;int&gt; cannot be closed from
            // a name, so it is left unresolved and the check is skipped
            if (named.TypeArguments.Length > 0)
            {
                return null;
            }

            var name = TypeName(named);
            return assembly.GetType(name) ?? FindLoadedType(name);
        }

        private static string TypeName(INamedTypeSymbol type)
        {
            // a nested type is written Outer+Inner in the CLR
            var name = type.Name;

            var containing = type.ContainingSymbol;
            if (containing is INamedTypeSymbol nested)
            {
                return TypeName(nested) + "+" + name;
            }

            if (
                containing is INamespaceSymbol containingNamespace
                && !containingNamespace.IsGlobalNamespace
            )
            {
                return containingNamespace.ToDisplayString() + "." + name;
            }

            return name;
        }

        private static Type? FindLoadedType(string name)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var type = assembly.GetType(name);
                if (type is not null)
                {
                    return type;
                }
            }

            return null;
        }

        private static Type? ResolveSpecialType(SpecialType specialType) =>
            specialType switch
            {
                SpecialType.System_Boolean => typeof(bool),
                SpecialType.System_Char => typeof(char),
                SpecialType.System_Int16 => typeof(short),
                SpecialType.System_Int32 => typeof(int),
                SpecialType.System_Int64 => typeof(long),
                SpecialType.System_UInt16 => typeof(ushort),
                SpecialType.System_UInt32 => typeof(uint),
                SpecialType.System_UInt64 => typeof(ulong),
                SpecialType.System_Single => typeof(float),
                SpecialType.System_Double => typeof(double),
                SpecialType.System_String => typeof(string),
                SpecialType.System_Object => typeof(object),
                SpecialType.System_Byte => typeof(byte),
                SpecialType.System_SByte => typeof(sbyte),
                SpecialType.System_Decimal => typeof(decimal),
                _ => null,
            };
    }
}
