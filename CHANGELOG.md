# Changelog

All notable changes to Tuxedo are recorded here. Each release is also published
as a [GitHub release](https://github.com/bmazzarol/Tuxedo/releases) and pushed
to [NuGet](https://www.nuget.org/packages/Tuxedo.SourceGenerator).

## 1.0.3 - 15 December 2026

* Cutout and Pasted are now ordinary package dependencies instead of copies
  staged into the analyzer folder. A project that used Tuxedo together with
  Cutout, or with Pasted, ran those generators twice in one compilation and
  stopped with duplicate `TemplateAttribute`, `FileTemplateAttribute` and
  `RenderUtilities` definitions before any of its own code was compiled.
* The staging folder for the private generator dependency is emptied before
  each pack, so a stale copy from an earlier build cannot ride into the
  package.

## 1.0.2 - 15 December 2026

* Standalone builds pin Firebreak 1.0.5, the release where a generator stage
  failure is reported as a located diagnostic instead of `AD0001`.

## 1.0.1 - 15 December 2026

* `RefinementAttribute` and `RefinedTypeAttribute` are no longer compiled into
  `Tuxedo.SourceGenerator.dll`. The generator emits them into the compilation
  that uses them, so shipping them in the library as well gave every referencing
  project two copies of the same type and a `CS0436` warning.

## 1.0.0 - 15 December 2026

The generator and the analyser are feature complete. Everything below is what
changed on the way to 1.0.0 from the last published prerelease.

### Added

* `Deconstruct` on refined tuple types, so `(a, b) = safeRange` reads the
  elements out individually.
* `TUXEDO_EXCLUDE_ATTRIBUTES` - define it in a compilation that already owns
  `RefinementAttribute` and `RefinedTypeAttribute` to stop the generator from
  emitting them again.
* Refinement failures are reported instead of crashing the generator:
  * `TUX005` - the method behind a `[Refinement]` attribute could not be read
  * `TUX006` - the refined type name is not a valid C# identifier
  * `TUX007` - a generator stage threw
* `TUX003` sees the values Roslyn does not report as constants: an enum member
  is boxed back into its enum, a tuple literal is rebuilt from its element
  constants, and `string.Empty` is treated as a literal.
* `TUX003` runs the predicates of refined types that come from a referenced
  assembly, so a project consuming a refined library is checked against that
  library's refinements.
* A predicate that throws for a compile time known value is reported as a
  refinement failure, with the exception type and message, instead of crashing
  the analyser.
* A refinement with no failure message generates `"{value} is not a valid
  <RefinedType>"` rather than an empty message.
* Malformed refinement predicates are reported with `TUX005` rather than being
  skipped: no parameters, more than two parameters, a second parameter that is
  not `out`, or a `void` return.
* Duplicate refined type names are skipped with `FB0002` rather than failing
  the compilation with `CS8785`.
* A performance article covering compile time, struct size and hashing cost,
  with the benchmarks that produced the numbers.

### Changed

* Alternative values of value type refinements are stored in a plain field
  instead of a nullable one. The constructor always writes the alternative, so
  the extra null is dead weight.
* `GetHashCode` is computed with a direct xor of the raw and alternative hashes
  rather than `HashCode.Combine`, which was the dominant cost of hashing a
  refined type. See
  [performance](https://bmazzarol.github.io/Tuxedo/articles/performance.html).
* The generator's private dependencies (`Firebreak.dll`, `Cutout.dll` and
  `Pasted.dll`) travel in the package as analyzer assemblies, so the generator
  initialises in a consumer project without needing those packages installed.

### Fixed

* Packing the generator no longer fails with `NU5118`. `Cutout` and `Pasted`
  each bundle their own copy of `Firebreak.dll`, so the same file name could be
  packed three times. The copy the generator was compiled against now wins, and
  the packaged `Firebreak.dll` matches the version the calls are bound to.
* Generated refined types compile in consuming projects, including projects
  without implicit usings.
* Refinement predicates are resolved from the compiled assembly rather than
  from source text.
* Template whitespace markers survived the Cutout generator update.

## 0.0.0-beta.17 - 13 December 2026

* Refinement failures are reported as diagnostics (`TUX005`, `TUX006`,
  `TUX007`) instead of crashing the generator with `AD0001`.
* Duplicate refined type names are skipped with `FB0002` instead of failing the
  compilation with `CS8785`.
* The generated `RefinementAttribute` and `RefinedTypeAttribute` import
  `System`, so they compile without implicit usings.
* `Firebreak.dll` travels inside the package as an analyzer dependency.

## 0.0.0-beta.16 - 26 October 2025

* Refinement source generation restructured into separate generator stages.

## 0.0.0-beta.15 - 16 February 2025

* The repository moved to the bmazzarol monorepo layout, with the shared CI,
  docfx theme and lint config coming from bmazzarol/bmazzarol.

## 0.0.0-beta.1 to 0.0.0-beta.14 - December 2024 to January 2025

* The generator, the analyser rules `TUX001` to `TUX004`, alternative values,
  singleton refinements, enum refinements and generic refined types.
