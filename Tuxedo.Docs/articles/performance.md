# Performance

Tuxedo runs at compile time. The types it generates are ordinary structs, so
there is no runtime interpreter and no reflection. What a refinement costs you
is a little memory, a little hashing, and a few milliseconds of build time.

This page measures all three. Every number below comes from
`Tuxedo.SourceGenerator.Benchmarks` in this repository, running on
BenchmarkDotNet 0.15.8, .NET 10, Release, over 1000 values, on a four core
Haswell laptop. Ratios are stable; the absolute times move with the machine.

## Compile time

The generator is not the cost. The analyser that ships with the package is the
part worth understanding.

Roslyn charges every analyser for building operation trees over the whole
compilation. That charge belongs to Roslyn, not to the analyser. To separate the
two, the benchmark compiles the same source four ways: the generator alone, the
generator plus ordinary semantic analysis, the generator plus a do-nothing
analyser that registers the same operation kinds as Tuxedo's, and the generator
plus Tuxedo's analyser. The table is the best of three runs, and it moves a few
percent between runs.

| refined usages | generator only | semantic only | + no-op analyser | + Tuxedo analyser |
| --- | ---: | ---: | ---: | ---: |
| 0 | 0 ms | 10 ms | 11 ms | 15 ms |
| 1,000 | 0 ms | 190 ms | 260 ms | 190 ms |
| 10,000 | 1 ms | 310 ms | 900 ms | 670 ms |
| 50,000 | 0 ms | 1,720 ms | 3,500 ms | 3,500 ms |
| 100,000 | 0 ms | 4,530 ms | 8,400 ms | 8,300 ms |

Read the last two columns together. Tuxedo's analyser is no slower than one that
does nothing. The jump from the second column to the third is Roslyn building
operation trees for an analyser, and every analyser in your compilation pays it,
Tuxedo's included.

The generator itself is not the cost. One refinement produces one struct, however
many times you use it.

There is nothing in Tuxedo's analyser to optimise. It registers two operation
kinds, and it returns immediately from any compilation that has no refined types
in it. If your project has no refinements, the analyser costs nothing.

Run it yourself with:

```shell
dotnet run --project Tuxedo.SourceGenerator.Benchmarks -c Release -- --compile-time
```

## Memory

A refined value is a struct that stores the raw value and remembers whether it
was set. That is the whole cost.

| raw type | raw size | refined size |
| --- | ---: | ---: |
| `int` | 4 bytes | 8 bytes |
| `string` | 8 bytes | 8 bytes |
| `string` parsed into a `Guid` | 8 bytes | 32 bytes |
| tuple refinement `(int, int)` | 8 bytes | 16 bytes |

A refined `int` is the same size as an `int?`. A refined `string` is the same
size as a `string`, because the reference is already a pointer that can be null.
The nullable field is what lets the generated type tell "not set" from a real
value, and it is why `default PositiveInt` can be caught by the analyser.

A refinement that produces an alternative value, such as parsing a string into a
`Guid`, stores both the raw value and the parsed one, so it costs more.

Run it yourself with:

```shell
dotnet run --project Tuxedo.SourceGenerator.Benchmarks -c Release -- --sizes
```

## Equality

Generated equality compares the backing fields with `Nullable.Equals`. It is
fast enough that you will not notice it in a normal program.

| operation | raw `int` | refined `int` | cost |
| --- | ---: | ---: | ---: |
| compare 1000 values | 1.26 µs | 1.90 µs | 1.51x |

## Hashing

This is where refinements are genuinely more expensive, and it is worth
understanding why.

| operation | raw `int` | refined `int` | cost |
| --- | ---: | ---: | ---: |
| hash 1000 values | 564 ns | 3,766 ns | 6.68x |
| add 1000 values to a `HashSet` | 15.02 µs | 37.15 µs | 2.47x |

The generated `GetHashCode` is `HashCode.Combine(_value)` over a nullable field.
`HashCode.Combine` does real work even for a single argument, and the null check
adds more.

The benchmark isolates the cause by hashing three structs that are identical
except for how they hash:

| hashing strategy | hash 1000 values | relative |
| --- | ---: | ---: |
| `HashCode.Combine` over a nullable field (what Tuxedo generates) | 3,844 ns | 1.00 |
| raw `GetHashCode` over a nullable field | 810 ns | 0.21 |
| raw `GetHashCode` over a plain field | 564 ns | 0.15 |

The refinement is not what costs. `HashCode.Combine` is. Dropping the null check
and hashing the field outright returns the refined struct to the speed of the raw
value, so the penalty is a choice in the generated code, not an unavoidable part
of refinement.

If you hash refined values in a hot loop, pass a comparer that hashes the raw
value:

```c#
public sealed class PositiveIntComparer : EqualityComparer<PositiveInt>
{
    public override bool Equals(PositiveInt left, PositiveInt right) =>
        left.Value == right.Value;

    public override int GetHashCode(PositiveInt value) => value.Value.GetHashCode();
}

var set = new HashSet<PositiveInt>(new PositiveIntComparer());
```

Measured with that comparer, the same 1000 insertions take 18.08 µs instead of
37.15 µs, which is 1.20x the raw set rather than 2.47x.

## Creating values

Every way of making a refined value runs the predicate. Reading the value back
out is free.

| way of getting a refined value | 1000 values | relative |
| --- | ---: | ---: |
| reading a plain `int` | 566 ns | 1.00 |
| `Parse` | 837 ns | 1.48 |
| implicit conversion | 840 ns | 1.48 |
| `TryParse` | 1,258 ns | 2.22 |

`TryParse` is the outlier. It returns a `(bool, value?, message?)` tuple, so it
allocates. In a loop that only needs to know whether a value is valid, use
`TryParse` anyway - the cost is a fraction of a microsecond per thousand values.

## ToString

Formatting a refined value costs about the same as formatting the value it holds,
because the generated `ToString` just calls the raw `ToString`.

| operation | raw `int` | refined `int` | cost |
| --- | ---: | ---: | ---: |
| format 1000 values | 8.28 µs | 9.35 µs | 1.13x |

## What this means in practice

For the overwhelming majority of programs, refinements are free. A refined type
used in a request handler, a domain model or a validation boundary costs a few
hundred nanoseconds per value.

Build time is the one number to keep an eye on. At 1,000 refined usages the
analyser adds roughly 50 ms to a compilation, and that is Roslyn's cost for any
analyser, not Tuxedo's. If your build is slow, check how many analysers the
project carries before blaming this one.

The other place to look is a `HashSet` or `Dictionary` keyed on refined values,
where hashing dominates. If you have one with millions of entries, measure it
with the benchmark project before you decide.

## Reproducing these numbers

```shell
dotnet run --project Tuxedo.SourceGenerator.Benchmarks -c Release -- --filter "*"
```

The benchmark defines its own refinements, so the numbers come from generated
code rather than hand-written approximations:

```c#
[Refinement("The value must be greater than zero, but was '{value}'",
    HasImplicitConversionFromRaw = true)]
public static bool IsPositive(int value) => value > 0;
```

## See also

* [Getting Started](../getting-started.md) - write your first refinement
* [Alternative Values](alternative-values.md) - refinements that produce a
  second value, and what they cost
* [Dependent Types](dependent-types.md) - tuple refinements
