using System;
using System.Linq;
using System.Security;

namespace Tuxedo.SourceGenerator;

internal static class StringExtensions
{
    public static string RemoveNamespace(this string value)
    {
        var parts = value.Split('.');
        return parts[parts.Length - 1];
    }

    public static string RemoveGenerics(this string value)
    {
        var parts = value.Split('<');
        return parts[0];
    }

    /// <summary>
    /// A name that can be used as an identifier, with everything that is not a
    /// letter or a digit removed.
    /// </summary>
    /// <remarks>
    /// A refined type name has to survive two trips: it is written to a file as
    /// a hint name, and it is turned into a method name in the generated
    /// <c>RefinementService</c>. Nested types, generics and the global
    /// namespace all produce names that are not identifiers on their own.
    /// </remarks>
    /// <param name="value">The name to make usable.</param>
    /// <returns>The letters and digits of <paramref name="value" />.</returns>
    public static string SanitizeName(this string? value)
    {
        if (value is null || value.Length == 0)
        {
            return string.Empty;
        }

        return new string(value.Where(char.IsLetterOrDigit).ToArray());
    }

    public static string? EscapeXml(this string? value)
    {
        return value == null ? null : SecurityElement.Escape(value);
    }

    public static string StripExpressionParts(this string value)
    {
        if (
            value.StartsWith("nameof(", StringComparison.Ordinal)
            && value.EndsWith(")", StringComparison.Ordinal)
        )
        {
            return value.Substring(7, value.Length - 8);
        }
        return value.Replace("\"", string.Empty);
    }

    public static string? LowercaseFirst(this string? value)
    {
        return value == null ? null : char.ToLowerInvariant(value[0]) + value.Substring(1);
    }

    public static string? UppercaseFirst(this string? value)
    {
        return value == null ? null : char.ToUpperInvariant(value[0]) + value.Substring(1);
    }

    public static string? JoinBy(this IEnumerable<string> values, string separator)
    {
        var result = string.Join(separator, values);
        return result.Length == 0 ? null : result;
    }
}
