# Getting Started

Tuxedo is a source generator, so it is referenced as a build-time only
dependency.

```xml
<ItemGroup>
    <PackageReference Include="Tuxedo.SourceGenerator" Version="x.x.x">
        <PrivateAssets>all</PrivateAssets>
        <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
    </PackageReference>
</ItemGroup>
```

## Requirements

* A compiler that supports source generators, so C# 9 or later. Any target
  framework that does (`.NET 6` up, or `netstandard2.0`/`netstandard2.1` with
  `LangVersion` 9) works. The generator itself is built for `netstandard2.0`
  and runs inside the compiler, so it is never a runtime dependency of your
  code.
* Roslyn 4.14 or newer, which is the version of `Microsoft.CodeAnalysis.CSharp`
  the generator is built against.
* Nothing else. `Firebreak.dll`, `Cutout.dll` and `Pasted.dll` are packed into
  the package's analyzer folder, so the generator does not need them installed
  separately.

If another compilation already defines `RefinementAttribute` or
`RefinedTypeAttribute`, define `TUXEDO_EXCLUDE_ATTRIBUTES` and the generator
will leave the attributes alone.

## A refined type

A refined type is a partial struct with a predicate attached to it. The
generator reads the predicate and writes the type.

Say a password has to be at least eight characters long, and contain an
uppercase letter, a number and a special character.

[!code-csharp[](../Tuxedo.SourceGenerator.Tests/PasswordStringExample.cs#ExampleRefinement)]

The generated `PasswordString` carries the rule, and the way to use it is the
same whatever the rule is,

[!code-csharp[Example1](../Tuxedo.SourceGenerator.Tests/PasswordStringExample.cs#ExampleUsage)]

`TryParse` returns `false` and fills the failure message when the value does
not satisfy the predicate. `Parse` throws `ArgumentOutOfRangeException` with
that same message instead.

## Where the rules come from

The generator only turns predicates marked with `Tuxedo.Refinement` into types.
Everything else in the partial struct is left alone.

## The rules stop the build

Every rule Tuxedo reports - `TUX001` through `TUX008` - is an error, not a
warning. A refined type that cannot be generated, a predicate without a failure
message, or a compile time known value that fails the predicate all fail the
compile. That is deliberate: a refined type is only worth having if nothing can
get past it.

```csharp
OddInt n = OddInt.Parse(4); // error TUX003: The integer must be odd, but was '4'
```

## See also

* [Refinement Rules](rules/toc.yml) - what the generator requires of a predicate
* [Examples](articles/toc.yml) - refined types for strings, numbers, dates and
  collections
