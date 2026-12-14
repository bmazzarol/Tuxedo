# Dependent Types

Tuples can be used to create limited dependent types.

A tuple refinement needs an explicit `Name`. The default refined type name is
built from the predicate and the raw type, and a tuple is not a type name C#
can compile, so the generator reports `TUX006` without one.

For example, we can create a range type that ensures both values are correct
in terms of each other,

[!code-csharp[Example1](../../Tuxedo.SourceGenerator.Tests/SafeRangeExample.cs#DependentTypeExample)]

Which can be used like so,

[!code-csharp[Example1](../../Tuxedo.SourceGenerator.Tests/SafeRangeExample.cs#DependentTypeUsage)]

The elements of the refined tuple are reachable by name, by position, through an
implicit conversion back to the raw tuple, or through `Deconstruct`.
