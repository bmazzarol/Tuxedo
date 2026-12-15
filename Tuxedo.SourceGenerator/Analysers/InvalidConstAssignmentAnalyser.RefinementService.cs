using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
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
    /// <para>
    /// A refined type declared in another assembly has no service in this
    /// compilation, so its own public <c>TryParse</c> is called instead. That is
    /// the same code the program runs, so the answer is the same one the call
    /// would get at run time.
    /// </para>
    /// </remarks>
    private sealed class RefinementService
    {
        private readonly Type? _serviceType;
        private readonly Assembly _assembly;
        private readonly Compilation _compilation;

        private readonly ConcurrentDictionary<string, Func<object, string?>?> _refinementDelegates =
            new(StringComparer.Ordinal);

        private readonly ConcurrentDictionary<string, Assembly?> _foreignAssemblies = new(
            StringComparer.Ordinal
        );

        private RefinementService(Type serviceType, Assembly assembly, Compilation compilation)
        {
            _serviceType = serviceType;
            _assembly = assembly;
            _compilation = compilation;
        }

        public static RefinementService? Build(Compilation compilation, CancellationToken token)
        {
            using var ms = new MemoryStream();

            // the compilation being analysed may be an executable, or a snippet
            // with no entry point, and emitting needs neither
            var emit =
                compilation.Options.OutputKind == OutputKind.DynamicallyLinkedLibrary
                    ? compilation
                    : compilation.WithOptions(
                        compilation.Options.WithOutputKind(OutputKind.DynamicallyLinkedLibrary)
                    );

            var result = emit.Emit(ms, cancellationToken: token);

            if (!result.Success)
            {
                return null;
            }

            ms.Seek(0, SeekOrigin.Begin);
#pragma warning disable RS1035 // we need to load it here, as we want to run code against the current state of the compilation
            var assembly = Assembly.Load(ms.ToArray());
#pragma warning restore RS1035
            var type = assembly.GetType("Tuxedo.RefinementService");

            // a compilation that declares no refinement has no service, but it can
            // still use refined types from elsewhere, and those are reached through
            // the refined type itself
            return new RefinementService(type, assembly, compilation);
        }

        public string? TestAgainst(ITypeSymbol refinedType, object value)
        {
            var refinementDelegate = _refinementDelegates.GetOrAdd(
                refinedType.ToDisplayString(),
                _ => BuildRefinementDelegate(refinedType) ?? BuildTryParseDelegate(refinedType)
            );

            return refinementDelegate?.Invoke(value);
        }

        /// <summary>
        /// Boxes a compile time constant into the shape the predicate expects.
        /// </summary>
        /// <remarks>
        /// Roslyn reports an enum member as a constant of its underlying integral
        /// type, and widens numeric literals, so the value handed to the predicate
        /// is not always the value the code wrote.
        /// </remarks>
        /// <param name="rawType">The type the predicate takes.</param>
        /// <param name="value">The constant as Roslyn reports it.</param>
        /// <returns>The value to test, or null when it cannot be boxed.</returns>
        public object? Box(ITypeSymbol? rawType, object? value)
        {
            if (value is null || rawType is not INamedTypeSymbol named)
            {
                return value;
            }

            var type = RuntimeType(named);
            if (type is null)
            {
                return value;
            }

            if (type.IsEnum)
            {
                return Enum.ToObject(type, value);
            }

            if (value.GetType() == type)
            {
                return value;
            }

            try
            {
                return Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
            }
            catch (Exception exception)
                when (exception is OverflowException
                    || exception is InvalidCastException
                    || exception is FormatException
                )
            {
                // the constant does not fit the raw type, so the predicate is
                // not going to see it
                return null;
            }
        }

        /// <summary>
        /// Builds the boxed tuple the predicate expects from its elements.
        /// </summary>
        /// <remarks>
        /// A tuple literal is not a Roslyn constant, so the analyser rebuilds it
        /// from the element constants. Arities above seven are nested tuples in
        /// the CLR and are left alone rather than guessed at.
        /// </remarks>
        /// <param name="rawType">The tuple type the predicate takes.</param>
        /// <param name="elements">The boxed element values.</param>
        /// <returns>
        /// A boxed <c>ValueTuple</c>, or null when the tuple cannot be built.
        /// </returns>
        public object? BoxTuple(ITypeSymbol? rawType, object[] elements)
        {
            if (rawType is not INamedTypeSymbol { IsTupleType: true } tupleType)
            {
                return null;
            }

            var elementTypes = tupleType.TupleElements;
            if (elementTypes.Length != elements.Length || elementTypes.Length > 7)
            {
                return null;
            }

            var types = new Type[elements.Length];
            for (var i = 0; i < elements.Length; i++)
            {
                types[i] = RuntimeType(elementTypes[i].Type) ?? elements[i].GetType();
            }

            try
            {
                return Activator.CreateInstance(
                    OpenTupleType(types.Length).MakeGenericType(types),
                    elements
                );
            }
            catch (Exception exception)
                when (exception is InvalidOperationException || exception is ArgumentException)
            {
                return null;
            }
        }

        private static Type OpenTupleType(int arity) =>
            arity switch
            {
                1 => typeof(ValueTuple<>),
                2 => typeof(ValueTuple<,>),
                3 => typeof(ValueTuple<,,>),
                4 => typeof(ValueTuple<,,,>),
                5 => typeof(ValueTuple<,,,,>),
                6 => typeof(ValueTuple<,,,,,>),
                _ => typeof(ValueTuple<,,,,,,>),
            };

        private Type? RuntimeType(ITypeSymbol symbol) => ResolveType(symbol);

        private Func<object, string?>? BuildRefinementDelegate(ITypeSymbol refinedType)
        {
            if (_serviceType is null)
            {
                return null;
            }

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

        /// <summary>
        /// Calls the refined type's own <c>TryParse</c>.
        /// </summary>
        /// <remarks>
        /// This is the route for refined types that came from another assembly:
        /// there is no service in the compilation being analysed, but the refined
        /// type itself is loaded and knows how to refine.
        /// </remarks>
        /// <param name="refinedType">The refined type to refine against.</param>
        /// <returns>
        /// A delegate returning the failure message, or null when the type has no
        /// <c>TryParse</c> to call.
        /// </returns>
        private Func<object, string?>? BuildTryParseDelegate(ITypeSymbol refinedType)
        {
            var type = RuntimeType(refinedType);
            if (type is null)
            {
                return null;
            }

#pragma warning disable S3011 // a refined type can be internal when the access modifier is customised
            var tryParse = type.GetMethod(
                "TryParse",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static
            );
#pragma warning restore S3011

            var parameters = tryParse?.GetParameters();
            if (parameters is null || parameters.Length != 3)
            {
                return null;
            }

            return value =>
            {
                var arguments = new object?[] { value, null, null };

                try
                {
                    tryParse!.Invoke(null, arguments);
                    return arguments[2] as string;
                }
                catch (Exception exception)
                    when (exception is InvalidCastException || exception is ArgumentException)
                {
                    // the value does not fit the raw type, so there is nothing to
                    // say about it
                    return null;
                }
                catch (Exception exception)
                {
                    return $"the refinement for {refinedType.ToDisplayString()} threw "
                        + $"{exception.GetType().Name} for the value {value}: {exception.Message}";
                }
            };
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
                var argument = RuntimeType(named.TypeArguments[i]);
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
        /// The types involved are in the assembly the analyzer just loaded, in an
        /// assembly the compilation references, or already loaded by the analyzer
        /// process. A type that cannot be found makes the check silently
        /// unavailable rather than throwing.
        /// </remarks>
        /// <param name="symbol">The symbol to resolve.</param>
        /// <returns>The runtime type, or null when it cannot be found.</returns>
        private Type? ResolveType(ITypeSymbol symbol)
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

            var name = TypeName(named);
            var type = _assembly.GetType(name) ?? FindLoadedType(name) ?? ForeignType(name, named);
            if (type is null)
            {
                return null;
            }

            if (named.TypeArguments.Length == 0)
            {
                return type;
            }

            // List&lt;int&gt; is a generic definition until the arguments are
            // resolved, so close it over them
            if (!type.IsGenericType)
            {
                return null;
            }

            var arguments = new Type[named.TypeArguments.Length];
            for (var i = 0; i < arguments.Length; i++)
            {
                var argument = ResolveType(named.TypeArguments[i]);
                if (argument is null)
                {
                    return null;
                }
                arguments[i] = argument;
            }

            try
            {
                return type.MakeGenericType(arguments);
            }
            catch (Exception exception)
                when (exception is InvalidOperationException || exception is ArgumentException)
            {
                return null;
            }
        }

        /// <summary>
        /// Finds a type in one of the assemblies the compilation references.
        /// </summary>
        /// <remarks>
        /// A refined type declared in a library is refined by the library, so the
        /// analyzer has to reach into the library to run its predicate. Assemblies
        /// are loaded once, and only when a refined type actually needs one.
        /// </remarks>
        /// <param name="name">The CLR name of the type.</param>
        /// <param name="symbol">The type symbol to find.</param>
        /// <returns>The runtime type, or null when it cannot be found.</returns>
        private Type? ForeignType(string name, INamedTypeSymbol symbol)
        {
            var assembly = ForeignAssembly(symbol.ContainingAssembly);
            if (assembly is null)
            {
                return null;
            }

            try
            {
                // a refined type can be internal when the access modifier is
                // customised, so non public types are included
                return assembly.GetType(name, true);
            }
            catch (Exception exception)
                when (exception is InvalidOperationException || exception is ArgumentException)
            {
                return null;
            }
        }

        private Assembly? ForeignAssembly(IAssemblySymbol? assemblySymbol)
        {
            if (assemblySymbol is null)
            {
                return null;
            }

            var name = assemblySymbol.Name;
            if (_foreignAssemblies.TryGetValue(name, out var cached))
            {
                return cached;
            }

            Assembly? loaded = null;
            foreach (var path in CandidatePaths(name))
            {
                try
                {
#pragma warning disable RS1035 // the referenced assembly is read so its refinement can be run
                    loaded = Assembly.Load(File.ReadAllBytes(path));
#pragma warning restore RS1035
                    break;
                }
                catch (Exception exception)
                    when (exception is BadImageFormatException || exception is FileNotFoundException
                    )
                {
                    // this reference carries no code to run, so try the next one
                }
            }

            _foreignAssemblies[name] = loaded;
            return loaded;
        }

        /// <summary>
        /// The files a referenced assembly could be read from.
        /// </summary>
        /// <remarks>
        /// A referenced project is often seen through its reference assembly, which
        /// carries metadata but no code. The implementation sits beside it, so both
        /// are offered and the first one that loads wins.
        /// </remarks>
        /// <param name="assemblyName">The name of the referenced assembly.</param>
        /// <returns>The candidate paths, most likely first.</returns>
        private IEnumerable<string> CandidatePaths(string assemblyName)
        {
            foreach (var reference in _compilation.References)
            {
                var referenceSymbol = _compilation.GetAssemblyOrModuleSymbol(reference);
                if (
                    referenceSymbol is not IAssemblySymbol assembly
                    || !string.Equals(assembly.Name, assemblyName, StringComparison.Ordinal)
                )
                {
                    continue;
                }

                var path = ReferencePathOf(reference);
                if (path is null)
                {
                    continue;
                }

                yield return path;

                // a reference assembly is in a ref folder next to the code, so try
                // the implementation beside it, and the lib folder in a package
                yield return path.Replace("/ref/", "/").Replace("\\ref\\", "\\");
                yield return path.Replace("/ref/", "/lib/").Replace("\\ref\\", "\\lib\\");
            }
        }

        private static string? ReferencePathOf(MetadataReference reference)
        {
#pragma warning disable S3011 // the path is on the reference the compilation built for us
            foreach (var propertyName in new[] { "FilePath", "Path", "Display" })
            {
                try
                {
                    var value =
                        reference.GetType().GetProperty(propertyName)?.GetValue(reference)
                        as string;
                    if (
                        value is not null
                        && value.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                    )
                    {
                        return value;
                    }
                }
                catch (Exception exception)
                    when (exception is MissingFieldException || exception is NullReferenceException)
                {
                    // this reference carries no path, try the next one
                }
            }
#pragma warning restore S3011

            return null;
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
