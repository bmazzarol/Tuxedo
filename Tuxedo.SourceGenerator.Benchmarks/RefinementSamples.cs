using Tuxedo;

namespace Tuxedo.SourceGenerator.Benchmarks;

/// <summary>
/// The refinements the benchmarks are generated from. These are compiled by the
/// source generator, so every measurement runs against real generated code.
/// </summary>
public static class RefinementSamples
{
    [Refinement(
        "The value must be greater than zero, but was '{value}'",
        HasImplicitConversionFromRaw = true
    )]
    public static bool IsPositive(int value) => value > 0;

    [Refinement("The value must not be empty")]
    public static bool IsNonEmpty(string value) => value.Length > 0;

    [Refinement("The value must be a valid GUID, but was '{value}'")]
    public static bool IsValidGuid(string value, out Guid parsed) =>
        Guid.TryParse(value, out parsed);

    [Refinement("The start must be less than the end", Name = "SafeRange")]
    public static bool IsValidRange((int Start, int End) value) => value.Start < value.End;
}
