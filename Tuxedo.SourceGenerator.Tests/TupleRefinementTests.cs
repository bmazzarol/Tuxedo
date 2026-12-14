namespace Tuxedo.Tests;

/// <summary>
/// A tuple refinement. Tuple refinements need an explicit Name, because the
/// raw type is a tuple and cannot be part of a type name.
/// </summary>
public static class TupleChecks
{
    [Refinement("The start must be less than the end", Name = "ValidRange")]
    public static bool IsValid((int Start, int End) value) => value.Start < value.End;
}

public sealed class TupleRefinementTests
{
    [Fact(DisplayName = "A tuple refinement can be parsed")]
    public static void Case1()
    {
        var refined = ValidRange.Parse((Start: 1, End: 4));

        Assert.Equal(1, refined.Value.Start);
        Assert.Equal(4, refined.Value.End);
    }

    [Fact(DisplayName = "A tuple refinement rejects an invalid tuple")]
    public static void Case2()
    {
        var isValid = ValidRange.TryParse((Start: 4, End: 1), out _, out var message);

        Assert.False(isValid);
        Assert.Equal("The start must be less than the end", message);
    }

    [Fact(DisplayName = "Tuple elements are reachable by name and by position")]
    public static void Case3()
    {
        var refined = ValidRange.Parse((Start: 1, End: 4));

        Assert.Equal(1, refined.Value.Item1);
        Assert.Equal(4, refined.Value.Item2);
    }

    [Fact(DisplayName = "Two equal tuples refine to equal values")]
    public static void Case4()
    {
        var left = ValidRange.Parse((Start: 1, End: 4));
        var right = ValidRange.Parse((Start: 1, End: 4));

        Assert.Equal(left, right);
        Assert.True(left == right);
        Assert.False(left != right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
    }

    [Fact(DisplayName = "Different tuples refine to different values")]
    public static void Case5()
    {
        var left = ValidRange.Parse((Start: 1, End: 4));
        var right = ValidRange.Parse((Start: 2, End: 5));

        Assert.NotEqual(left, right);
        Assert.False(left == right);
        Assert.True(left != right);
    }

    [Fact(DisplayName = "A refined tuple converts back to the raw tuple")]
    public static void Case6()
    {
        var refined = ValidRange.Parse((Start: 1, End: 4));
        (int Start, int End) raw = refined;

        Assert.Equal(1, raw.Start);
        Assert.Equal(4, raw.End);
    }

    [Fact(DisplayName = "A refined tuple can be deconstructed")]
    public static void Case7()
    {
        var refined = ValidRange.Parse((Start: 1, End: 4));
        var (Start, End) = refined;

        Assert.Equal(1, Start);
        Assert.Equal(4, End);
    }

    [Fact(DisplayName = "A refined tuple prints as its raw tuple")]
    public static void Case8()
    {
        var refined = ValidRange.Parse((Start: 1, End: 4));

        Assert.Equal("(1, 4)", refined.ToString());
    }
}
