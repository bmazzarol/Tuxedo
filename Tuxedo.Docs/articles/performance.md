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
| `string` parsed into a `Guid` | 8 bytes | 24 bytes |
| tuple refinement `(int, int)` | 8 bytes | 16 bytes |

A refined `int` is the same size as an `int?`. A refined `string` is the same
size as a `string`, because the reference is already a pointer that can be null.
The nullable field is what lets the generated type tell "not set" from a real
value, and it is why `default PositiveInt` can be caught by the analyser.

A refinement that produces an alternative value, such as parsing a string into a
`Guid`, stores both the raw value and the parsed one. The alternative value is
written by the constructor at the same time as the raw value, so it can never be
set on its own. A value-type alternative is therefore stored in a plain field,
which keeps that struct at 24 bytes rather than 32.

Run it yourself with:

```shell
dotnet run --project Tuxedo.SourceGenerator.Benchmarks -c Release -- --sizes
```

## Equality

Generated equality compares the backing fields with `Nullable.Equals`. It is
fast enough that you will not notice it in a normal program.

| operation | raw `int` | refined `int` | cost |
| --- | ---: | ---: | ---: |
| compare 1000 values | 1.24 µs | 1.91 µs | 1.54x |

## Hashing

The generated `GetHashCode` hashes the backing field directly:

```c#
public override int GetHashCode()
{
    return _value?.GetHashCode() ?? 0;
}
```

An alternative-value refinement xors the two field hashes together, and only
null-checks a field that can actually be null.

| operation | raw `int` | refined `int` | cost |
| --- | ---: | ---: | ---: |
| hash 1000 values | 566 ns | 812 ns | 1.44x |
| add 1000 values to a `HashSet` | 14.79 µs | 17.40 µs | 1.18x |

`HashCode.Combine` is what earlier versions of Tuxedo generated, and it is most
of the overhead. Three structs that differ only in their `GetHashCode` and their
backing field, each hashed 1000 times:

| `GetHashCode` | field | hash 1000 values | relative |
| --- | --- | ---: | ---: |
| `HashCode.Combine(_value)` | nullable | 3,743 ns | 1.00 |
| `_value?.GetHashCode() ?? 0` | nullable | 815 ns | 0.22 |
| `_value.GetHashCode()` | plain | 564 ns | 0.15 |

The refinement is not what costs. `HashCode.Combine` is. Hashing the field
outright brings a refined struct back to within a null check of the raw value.

The same comparison over a `string` refined into a `Guid`, which is where an
alternative value is stored:

| generated shape | hash 1000 values | add 1000 to a `HashSet` | allocated |
| --- | ---: | ---: | ---: |
| nullable field, `HashCode.Combine` | 41.89 µs | 85.70 µs | 160,232 B |
| nullable field, xored hashes | 35.31 µs | 71.03 µs | 160,232 B |
| plain field, xored hashes | 34.77 µs | 74.47 µs | 131,184 B |

Copying 1000 of those values is where the plain field pays for itself: 2.73 µs
and 24,024 B, against 3.98 µs and 32,024 B for a nullable alternative field.

Hashing on the raw value does not cause collisions. A set of 1000 sequential
ints, and a set of 1000 ints that are all multiples of 1024, insert in the same
time either way:

| values | `HashCode.Combine` | raw hash | relative |
| --- | ---: | ---: | ---: |
| 1, 2, 3 ... 1000 | 37.39 µs | 18.53 µs | 0.50 |
| 1024, 2048, 3072 ... | 37.51 µs | 18.71 µs | 0.50 |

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

Measured with that comparer, the same 1000 insertions take 16.95 µs instead of
17.40 µs, which is 1.15x the raw set rather than 1.18x.

## Creating values

Every way of making a refined value runs the predicate. Reading the value back
out is free.

| way of getting a refined value | 1000 values | relative |
| --- | ---: | ---: |
| reading a plain `int` | 565 ns | 1.00 |
| `Parse` | 839 ns | 1.48 |
| implicit conversion | 841 ns | 1.49 |
| `TryParse` | 1,258 ns | 2.23 |

`TryParse` is the outlier. It writes two `out` parameters and checks the failure
message, which costs a fraction of a microsecond per thousand values. In a loop
that only needs to know whether a value is valid, use `TryParse` anyway.

## ToString

Formatting a refined value costs about the same as formatting the value it holds,
because the generated `ToString` just calls the raw `ToString`.

| operation | raw `int` | refined `int` | cost |
| --- | ---: | ---: | ---: |
| format 1000 values | 8.28 µs | 8.60 µs | 1.04x |

## What this means in practice

For the overwhelming majority of programs, refinements are free. A refined type
used in a request handler, a domain model or a validation boundary costs a few
hundred nanoseconds per value.

Build time is the one number to keep an eye on. At 1,000 refined usages the
analyser adds roughly 50 ms to a compilation, and that is Roslyn's cost for any
analyser, not Tuxedo's. If your build is slow, check how many analysers the
project carries before blaming this one.

The other place to look is a `HashSet` or `Dictionary` keyed on refined values.
A refined `int` inserts 18% more slowly than an `int`. A refined `string` that
also holds a parsed `Guid` inserts 74.47 µs per 1000 values, against 14.79 µs for
a set of plain `int`s. If you have one with millions of entries, measure it with
the benchmark project before you decide.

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
