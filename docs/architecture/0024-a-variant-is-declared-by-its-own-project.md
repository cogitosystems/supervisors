# ADR-0024: A variant is declared by its own project, and MSBuild tells the build program

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-03 |
| Issue         | #17        |
| Supersedes    | ADR-0021, in part: which variants are container variants is no longer a list in the build program |
| Superseded by | —          |

## Context

ADR-0009 promises that a fork adds a provider as a variant "with no edit to any file of this repository". The build
program broke it: `build/Archive.cs` listed the variants and `build/Image.cs` the container variants (ADR-0021), so a
fork's variant, and this repository's own `azure` and `aws` (#9, #10), each edited C# both sides change, and every
merge conflicted there.

## Decision

- **A variant's executable project declares itself**: `<SupervisorVariant>local</SupervisorVariant>`, and a container
  variant also `<SupervisorContainer>true</SupervisorContainer>`. The name is the variant's, as its archive and image
  are named: lower-case letters and digits, in words joined by `-`.
- **MSBuild checks and provides it, during the build.** `Directory.Build.targets` runs a target after `Build` in every
  project:
  - an executable under `src/` named `cogito-supervisor` with no `SupervisorVariant` **fails the build**, naming the
    project and the property; so does `SupervisorContainer` without `SupervisorVariant` or not a boolean as MSBuild
    reads one, or a malformed name;
  - a project with `SupervisorVariant` writes `artifacts/variants/<project>.json`: its name, its project folder and
    whether it is a container variant, as MSBuild evaluated them.
- **The build program reads `artifacts/variants/`**, which its `build` target empties first, and refuses two variants
  of one name. Every target that lists variants depends on `build`.
- **The end-to-end suite's variant stays out**: it is under `tests/`, declares nothing, and the build program names it
  itself (ADR-0021: built and tested, never archived or pushed).

## Consequences

- Adding a variant, here or in a fork, is two projects of its own and a line in `Supervisors.slnx`; nothing in `build/`
  changes. `azure` and `aws` add no line to the build program either.
- A forgotten declaration can't silently leave a variant unreleased: the build stops.
- The list of variants exists only after a build. `image` and `images-push` now build the solution first; CI's
  `images` job pays one build it didn't before.
- The property's value is the evaluated one, so it may come from an import, but by convention it's written in the
  variant's own project, where a reader looks.
- `Supervisors.slnx` is still edited by a fork: a conflict in XML resolved by keeping both sides, not worth a seam.

## Alternatives Considered

- **Read each project file as XML** — instant and needing no build, but only a literal value counts, and nothing warns
  about a variant that declares nothing.
- **Ask MSBuild per project** (`dotnet msbuild -getProperty`) — exact, but an evaluation per project on every target
  that lists variants, and still no check.
- **A `variant.json` beside each project** — the same placement, with a second file and a format of its own.
- **Convention** (an executable named `cogito-supervisor` under `src/` is a variant, named from its folder) — nothing
  declared, but the name is implicit and a container variant still needs a signal.
