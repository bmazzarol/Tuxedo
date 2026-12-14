namespace Tuxedo.Tests;

/// <summary>
/// Refinements whose raw type is an enum.
/// </summary>
public enum Status
{
    Active,
    Inactive,
}

public static class EnumChecks
{
    [Refinement("The status must be active, but was '{value}'")]
    public static bool IsActive(Status value) => value == Status.Active;
}

/// <summary>
/// A nested enum. The refined type name is built from the enum name alone, so
/// the nesting does not leak into it.
/// </summary>
public static class Holder
{
    public enum Kind
    {
        One,
        Two,
    }
}

public static class NestedEnumChecks
{
    [Refinement("The kind must be One, but was '{value}'")]
    public static bool IsOne(Holder.Kind value) => value == Holder.Kind.One;
}

public sealed class EnumRefinementTests
{
    [Fact(DisplayName = "An enum backed refinement refines and rejects")]
    public static void Case1()
    {
        var refined = IsActiveStatus.Parse(Status.Active);
        Assert.Equal(Status.Active, refined.Value);

        var isValid = IsActiveStatus.TryParse(Status.Inactive, out _, out var message);
        Assert.False(isValid);
        Assert.Equal("The status must be active, but was 'Inactive'", message);
    }

    [Fact(DisplayName = "An enum backed refinement converts implicitly to the enum")]
    public static void Case2()
    {
        Status raw = IsActiveStatus.Parse(Status.Active);
        Assert.Equal(Status.Active, raw);
    }

    [Fact(DisplayName = "A nested enum refinement is named after the enum")]
    public static void Case3()
    {
        var refined = IsOneKind.Parse(Holder.Kind.One);

        Assert.Equal(Holder.Kind.One, refined.Value);
        Assert.False(IsOneKind.TryParse(Holder.Kind.Two, out _, out _));
    }
}
