# Feature 0038: A fork's variant declares the cloud packages it carries

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | [#38](https://github.com/cogitosystems/supervisors/issues/38) |
| ADRs   | ADR-0060; ADR-0024, ADR-0055 |

## Narrative

> As the maintainer of a fork that adds a variant of its own
> In order that my variant can open a cloud's store through its registration (ADR-0055), or read a cloud's secrets of
> its own
> I want my variant's project to declare the cloud packages it carries, and the build to allow them

## Problem

Grounded at `c7cc9af`. ADR-0055 lets a registration name the stores its variant opens (`ProviderRegistration.Stores`)
and says "a fork's provider names its own". But `build/CloudSdks.cs` ties each cloud's packages to a variant **by the
variant's name**: `Clouds = [("Azure.", "azure"), ("AWSSDK.", "aws")]`, and `OthersOf(variant.Name, …)` answers every
package of a cloud whose variant isn't this one. `Archive.PublishAsync` calls `CloudSdks.Check` after each
`dotnet publish`, so `archive`, `smoke` and `image` fail for any other variant carrying `Azure.*` or `AWSSDK.*`:
*"The variant … carries another cloud's SDK: … (ADR-0055)."*

A fork's variant that opens `keyvault` through `Cogito.Supervisor.Secrets.Azure`, or uses a cloud's SDK for its own
secrets, can't be built unless the fork edits `build/CloudSdks.cs`, which ADR-0024 and feature 0017 promise it never
has to.

## Decisions

Made with the developer on 2026-12-06; the alternatives are in the ADR.

| Question | Decided | ADR |
|---|---|---|
| How a variant says which clouds' packages it carries | Its project declares them, `<SupervisorClouds>`; no default from its name, so `azure` and `aws` declare theirs | ADR-0060 |
| How it is tested | `./build.sh archive` in CI for this repository's variants, and a written manual procedure for a fork's; no test project for the build program | — |
| Where the declaration is checked | Its form by MSBuild (`SV0005`), as ADR-0024's are; the cloud names by the build program, which holds the list | ADR-0060 |
| A cloud the build doesn't know | Refused by every target that lists variants, naming the clouds it knows | ADR-0060 |

## Acceptance Signals

- A fork adds a variant referencing `Cogito.Supervisor.Providers.Azure` (or `Cogito.Supervisor.Secrets.Azure`),
  declares `<SupervisorClouds>azure</SupervisorClouds>`, and `./build.sh archive` writes its archives. Nothing in
  `build/` changes.
- The same variant without the declaration fails `./build.sh archive`, naming its Azure packages and the line to add.
- `./build.sh` prints each variant's clouds beside its name: `Variants: aws (src/Cogito.Supervisor.Aws, container,
  clouds aws), azure (…, container, clouds azure), local (src/Cogito.Supervisor.Local).`
- This repository's archives and images are as before: `local` carries no cloud's SDK, `azure` no AWS, `aws` no Azure.

## Architectural Fit

The build only: `Directory.Build.targets`, `build/Variants.cs`, `build/CloudSdks.cs`, and the two cloud variants'
projects. ADR-0060 replaces the part of ADR-0055 that gave a cloud's packages to the variant of its name; ADR-0024's
declaration gains a property, checked and written the way its others are.

## Compatibility

None of the named surfaces. The protocol, the store and its key names, the command line and exit codes, provider kinds,
and the archives' and images' names and contents are unchanged. `artifacts/variants/<project>.json` gains `clouds`;
only the build program reads it, and the `build` target rewrites the folder each time.

A fork whose variant was named `azure` or `aws` and carried that cloud by its name alone now fails `archive` until it
declares the cloud. No fork is known to do this, and the error names the fix.

## Requirements

### Functional

- **R1 — The declaration.** A variant's executable project may declare `<SupervisorClouds>`, a `;`-separated list of
  cloud names. Entries are trimmed, empty ones are ignored, and a repeated name counts once. Declaring none means it
  carries no known cloud's packages.
- **R2 — Its form, checked by MSBuild.** The `SupervisorVariant` target fails the build with `SV0005` when
  `SupervisorClouds` is on a project with no `SupervisorVariant`, or when an entry isn't
  `^[a-z0-9]+(-[a-z0-9]+)*$`. The error names the project and the entry. Otherwise the target writes
  `"clouds": ["azure"]` into `artifacts/variants/<project>.json` (`[]` when none is declared).
- **R3 — Known clouds.** `CloudSdks.Clouds` is `[("azure", "Azure."), ("aws", "AWSSDK.")]`: each cloud's name and the
  prefix of its packages. `Variants.Read` refuses a variant that declares a name not on it: *"src/… declares the cloud
  gcp in <SupervisorClouds>: the clouds this build knows are aws and azure (ADR-0060)."*
- **R4 — The check.** `CloudSdks.Check` fails when the variant's restored packages hold any package of a known cloud
  the variant doesn't declare. The message names the variant, its project, the packages, and the line that would allow
  them: *"The variant fork-x (src/Fork.Supervisor.X) carries Azure's SDK: Azure.Core, Azure.Security.KeyVault.Secrets.
  Declare <SupervisorClouds>azure</SupervisorClouds> in its project if it should (ADR-0060)."* A variant may carry a
  cloud it declares; declaring a cloud it doesn't carry is not an error.
- **R5 — This repository's variants.** `src/Cogito.Supervisor.Azure` declares `<SupervisorClouds>azure</SupervisorClouds>`,
  `src/Cogito.Supervisor.Aws` `<SupervisorClouds>aws</SupervisorClouds>`, and `src/Cogito.Supervisor.Local` none.
- **R6 — Documented.** README's *Adding a provider* says how a variant declares its clouds, that it carries no other,
  and names `SV0005`. The `CloudSdks` and `Variant` doc comments cite ADR-0060.

### Non-functional

- **Reliability** — the check runs after each `dotnet publish`, as today, and a stale variants folder can't satisfy it:
  `build` empties the folder first (ADR-0024), and a declaration file without `clouds` is refused, telling you to run
  `build` again.
- **Security** — none at runtime. The check keeps a variant from carrying an undeclared cloud's SDK, so a cloud's code
  is in an executable only where its project says so.
- **Observability** — the build's output lists each variant's clouds (Acceptance Signals). Each refusal names the
  project, the property and the fix.

## Acceptance Criteria

```gherkin
Feature: A variant declares the cloud packages it carries

  # R1, R4, R5 — Integration
  Scenario: This repository's variants build as before
    When ./build.sh archive runs
    Then supervisor-local, supervisor-azure and supervisor-aws archives are written
    And local carries no Azure.* or AWSSDK.* package, azure no AWSSDK.*, and aws no Azure.*

  # R1, R4 — Integration, manual (Procedure A)
  Scenario: A fork's variant that declares a cloud carries it
    Given a variant fork-x whose project references Cogito.Supervisor.Providers.Azure
    And declares <SupervisorClouds>azure</SupervisorClouds>
    When ./build.sh archive runs
    Then supervisor-fork-x archives are written

  # R4 — Integration, manual (Procedure A)
  Scenario: A variant carrying a cloud it doesn't declare is refused
    Given fork-x references Cogito.Supervisor.Providers.Azure and declares no clouds
    When ./build.sh archive runs
    Then it fails naming fork-x, its Azure packages and <SupervisorClouds>azure</SupervisorClouds>

  # R4, R5 — Integration, manual (Procedure A)
  Scenario: A variant named for a cloud doesn't carry it by its name
    Given src/Cogito.Supervisor.Azure without its <SupervisorClouds>
    When ./build.sh archive runs
    Then it fails naming the variant azure and its Azure packages

  # R3 — Integration, manual (Procedure A)
  Scenario: A cloud the build doesn't know is refused
    Given fork-x declares <SupervisorClouds>azure;gcp</SupervisorClouds>
    When ./build.sh archive runs
    Then it fails before publishing, naming gcp and the clouds aws and azure

  # R2 — Integration, manual (Procedure A)
  Scenario: A malformed declaration fails the build
    Given fork-x declares <SupervisorClouds>Azure</SupervisorClouds>
    When ./build.sh build runs
    Then it fails with SV0005 naming the project and 'Azure'

  # R2 — Integration, manual (Procedure A)
  Scenario: Clouds declared on a project that isn't a variant
    Given a library under src/ declares <SupervisorClouds>azure</SupervisorClouds> and no <SupervisorVariant>
    When ./build.sh build runs
    Then it fails with SV0005 naming the project

  # R1 — Integration, manual (Procedure A)
  Scenario: A list with spaces, an empty entry and a repeat
    Given fork-x declares <SupervisorClouds> azure; ;azure </SupervisorClouds>
    When ./build.sh build runs
    Then artifacts/variants/Fork.Supervisor.X.json holds "clouds": ["azure"]

  # R4 — Integration, manual (Procedure A)
  Scenario: Declaring a cloud a variant doesn't carry is allowed
    Given src/Cogito.Supervisor.Local declares <SupervisorClouds>aws</SupervisorClouds>
    When ./build.sh archive runs
    Then supervisor-local archives are written
```

## Scope Boundaries

- **Not a cloud of a fork's own.** The known clouds stay `azure` and `aws`. A package of another cloud isn't checked,
  as today. Teaching the build a third cloud is an edit to `CloudSdks.Clouds`, here, by a decision of its own.
- **Not a key source a fork's variant adds** (ADR-0055's consequence). This only lets the packages be carried.
- **No change to what any of this repository's executables carry**, nor to their archives or images.
- **No unit-test project for the build program.** It has none today; see Testing Strategy.
- **The end-to-end test variant** (`tests/Cogito.Supervisor.EndToEnd.Variant`) declares nothing and isn't checked
  (ADR-0024).

## Design

### `Directory.Build.targets`

Within the `SupervisorVariant` target, `$(SupervisorClouds)` becomes an item `_SupervisorCloud` (an item's `Include`
already splits on `;` and drops empty entries). Each entry is trimmed, and duplicates are removed (`RemoveDuplicates`).
Then:

- `SV0005` when `'$(SupervisorClouds)' != '' and '$(SupervisorVariant)' == ''`: *"… declares <SupervisorClouds> but no
  <SupervisorVariant>: only a variant's executable project carries a cloud's packages (ADR-0060)."*
- `SV0005` for each item that doesn't match `^[a-z0-9]+(-[a-z0-9]+)*$`: *"… declares the cloud '…' in
  <SupervisorClouds>: a cloud's name is lower-case letters and digits, in words joined by '-' (ADR-0060)."*
- The JSON line gains `, "clouds": [ @(… -> '&quot;%(Identity)&quot;', ', ') ]`. The names are checked, so they need no
  escaping, as the variant's name doesn't.

### `build/Variants.cs`

```csharp
internal sealed record Variant(string Name, string Project, bool Container, IReadOnlyList<string> Clouds);
```

`ReadOne` reads `clouds`, an array of strings. If it's missing or not an array, it's refused as any other malformed
declaration is. `Read` refuses any cloud not in `CloudSdks.Known` (R3) and adds `, clouds a, b` to the variants line
when there are any.

### `build/CloudSdks.cs`

```csharp
public static readonly IReadOnlyList<(string Name, string Prefix)> Clouds = [("azure", "Azure."), ("aws", "AWSSDK.")];
public static IReadOnlyList<string> Known => [.. Clouds.Select(cloud => cloud.Name).Order(StringComparer.Ordinal)];

public static void Check(string root, Variant variant);                 // as today, using Undeclared
public static IReadOnlyList<(string Cloud, IReadOnlyList<string> Packages)> Undeclared(
    IReadOnlyCollection<string> declared, IEnumerable<string> packages); // replaces OthersOf
```

`Check` fails once, naming every undeclared cloud's packages, grouped by cloud, and the `<SupervisorClouds>` value
that would allow them all (the declared clouds plus the missing ones, `;`-separated).

## Cross-Repository Work

None. The build is this repository's alone (Principle 7), and cogito2 doesn't consume it (ADR-0005).

## Implementation Plan

One session.

1. **`build/CloudSdks.cs`**: `Clouds` as `(Name, Prefix)`, `Known`, `Undeclared` replacing `OthersOf`, and `Check`'s
   message (R3, R4).
2. **`build/Variants.cs`**: `Variant.Clouds`; `ReadOne` reads `clouds`; `Read` refuses unknown clouds and prints them
   (R3).
3. **`Directory.Build.targets`**: split, trim and de-duplicate `SupervisorClouds`; `SV0005` for both cases; `clouds` in
   the JSON line (R1, R2). Update the comment above the target.
4. **`src/Cogito.Supervisor.Azure`, `src/Cogito.Supervisor.Aws`**: declare their cloud, with a comment citing ADR-0060
   (R5).
5. **`README.md`** *Adding a provider*: the declaration, and `SV0005` added to the list of errors (R6).
6. **Verify**: `./build.sh` (default: standalone, test, archive), then Procedure A, then revert the temporary fork-x
   project.

## Testing Strategy

| Scenario | Layer | Automated |
|---|---|---|
| This repository's variants build as before (R1, R4, R5) | Integration (`./build.sh archive`; CI) | Yes |
| A fork's variant declaring, not declaring, an unknown cloud, malformed, on a non-variant, list normalised, declared but not carried (R1–R4) | Integration, manual (Procedure A) | No |
| `azure` without its declaration fails (R5) | Integration, manual (Procedure A) | No |

The build program has no test project of its own. Its checks are proved by running it, as ADR-0024's were (feature 0017).

**Procedure A — a fork's variant, by hand.** On a scratch branch:

1. Copy `src/Cogito.Supervisor.Local` to `src/Fork.Supervisor.X`. Set `<SupervisorVariant>fork-x</SupervisorVariant>`,
   add a `ProjectReference` to `Cogito.Supervisor.Providers.Azure`, and add it to `Supervisors.slnx`.
2. `./build.sh archive`: fails per R4, naming the Azure packages and `<SupervisorClouds>azure</SupervisorClouds>`.
3. Add `<SupervisorClouds>azure</SupervisorClouds>`, then `./build.sh archive`: `supervisor-fork-x` archives are
   written.
4. Change it to `azure;gcp`: fails per R3 before publishing. Change it to `Azure`: `./build.sh build` fails with
   `SV0005`. Change it to ` azure; ;azure `: `artifacts/variants/Fork.Supervisor.X.json` holds `"clouds": ["azure"]`.
5. Put `<SupervisorClouds>azure</SupervisorClouds>` on `src/Cogito.Supervisor.Providers.Azure`: `SV0005`. Remove it.
6. Remove `azure`'s own `<SupervisorClouds>`: `archive` fails naming `azure`. Restore it. Add
   `<SupervisorClouds>aws</SupervisorClouds>` to `local`: its archives are still written.
7. Discard the branch.

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Run Procedure A once, before merging | Implementer | Done 2026-12-06: every step as specified |

## Open Questions

None.

## Definition of Ready

| Item | | |
|---|---|---|
| Narrative | Met | |
| Independent | Met | Written against feature 0010's store seam and cloud check (ADR-0055), which are in the code at `c7cc9af`. Nothing in cogito2 is needed |
| Single session | Met | Six steps, *Implementation Plan* |
| Negotiable | Met | |
| Testable | Met | Integration in CI, and Procedure A, written |
| Gherkin | Met | Happy (this repository's variants, a fork's declared cloud), sad (undeclared, `azure` without its declaration, unknown cloud, malformed, on a non-variant), edge (spaces, empty entries and repeats; declared but not carried) |
| Acceptance signals | Met | |
| Test layers | Met | *Testing Strategy* |
| Out of scope | Met | A fork's own cloud, a fork's key source, a test project for the build program, the test variant |
| Design committed | Met | *Design*, R1–R6 |
| Cross-repository work | Met | None |
| Compatibility | Met | No named surface; a fork carrying a cloud by its variant's name alone must declare it |
| Nothing unpublishable | Met | |
| Private dependencies | Met | None added |
| ADRs | Met | ADR-0060 |
| Secrets | Met | Not applicable: build-time only, no secret involved |
| Access | Met | Not applicable: who may build is unchanged |
| Observability | Met | The build lists each variant's clouds; each refusal names the project, the property and the fix |
| Failure modes | Met | A stale or old variants file is refused, telling you to run `build`; the check runs after each publish, as today |
| Non-development tasks | Met | Procedure A, by the implementer |

## References

- [#38](https://github.com/cogitosystems/supervisors/issues/38); epic [#11](https://github.com/cogitosystems/supervisors/issues/11)
- ADR-0060; ADR-0024, ADR-0055 (in part superseded), ADR-0005, ADR-0009
- Feature 0010 R1, R18; feature 0017
- `build/CloudSdks.cs`, `build/Variants.cs`, `build/Archive.cs`, `Directory.Build.targets`
