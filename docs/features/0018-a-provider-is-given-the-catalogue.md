# Feature 0018: A provider is given the catalogue the supervisor declares

| Field  | Value    |
|--------|----------|
| Status | In Progress |
| Issue  | #18      |
| ADRs   | ADR-0027 |

## Narrative

> As someone writing a provider that makes machines in a cloud (a fork's own, or `azure` and `aws`)
> In order to deploy the type an assignment's environment and size name, and to check my environments in preflight
> I want the catalogue the supervisor declares handed to my provider when it's built

## Problem

A provider that isn't machine-bound deploys a machine of some type into some environment. The assignment names the
environment and, optionally, a size (`WorkAssignment.Environment`, `WorkAssignment.Size`). Which type that is comes from
the catalogue the supervisor declares (`Catalogue:Environments`), by `CatalogueComposer.TypeOf` (cogitosystems/cogito2#244's
rule). The host reads the catalogue once (`CatalogueOptions.Read` in `SupervisorProgram.Run`) and keeps it to itself:
`ProviderContext` carries only `Configuration`, `DataDirectory` and `Loggers`.

So a cloud provider either reads `Catalogue` again from `Configuration`, referencing `Cogito.Supervisor.Host` for
`CatalogueOptions` and `CatalogueComposer` (two readings of one section, which drift if the host's changes), or takes
settings of its own repeating it (against Principle 8). `azure` and `aws` (#9, #10) both meet it, as does any fork's
cloud provider.

## Acceptance Signals

- A provider's `Create` reads the declared environments, and finds the type an assignment's size names, from its
  context, with no reference to `Cogito.Supervisor.Host` and no settings of its own.
- `check` and the running supervisor give the provider the same catalogue: what `check` checks is what runs.
- `local` behaves exactly as before; its catalogue, its preflight and its exit codes are unchanged.

## Architectural Fit

The provider abstractions (`Cogito.Supervisor.Providers`) and the host. ADR-0027 moves the catalogue's types to the
providers' project and adds them to `ProviderContext`, the registration's API (ADR-0008, ADR-0009), additively for every
provider that reads a context.

### Grounding (2026-12-03)

- `CatalogueOptions`, `ConfiguredEnvironment`, `ConfiguredSize`, `CatalogueException`:
  `src/Cogito.Supervisor.Host/Catalogue/CatalogueOptions.cs`. They depend only on the configuration abstractions, which
  `Cogito.Supervisor.Providers` already references.
- `CatalogueComposer` (`Compose`, `TypeOf`, `KeyOf`) and `ComposedCatalogue`:
  `src/Cogito.Supervisor.Host/Catalogue/CatalogueComposer.cs`. They depend on `CatalogueBody` (Connection) and
  `ProviderType` (Providers), both reachable from `Cogito.Supervisor.Providers`.
- `TypeOf` needs the provider's types in the environment (`IHarnessProvider.TypesAsync`): with no sizes configured,
  every type is a size and the default is the smallest.
- `ProviderContext` is built in one place, `Provide` in `SupervisorProgram.Run`, for both `check` and the run, after
  the catalogue is read and validated.
- `Cogito.Supervisor.Providers.Local` references `Cogito.Supervisor.Host` (its installer uses the host's preflight), and
  uses the catalogue only for `CatalogueOptions.DefaultKey` in `LocalProvider.TypesAsync`. It keeps the reference.
- Contexts are built nowhere else; test registrations (`FakeRegistration`, `EchoRegistration`, `SchemaTests`) only read
  them.

## Compatibility

- **Protocol, store and key names, command line, exit codes, provider kinds, package names:** none touched. The
  `Catalogue` section is read as before, by the same code, and a bad one still exits 2.
- **The registration's API (ADR-0008):** `ProviderContext` gains a fourth positional parameter, and the catalogue's
  types change namespace from `Cogito.Supervisor.Host.Catalogue` to `Cogito.Supervisor.Providers`. A fork's provider
  that only reads its context changes nothing; one that names the catalogue's types changes a `using`; a test that
  builds a context passes a catalogue. Each is a compile error, never a change at run time. Nothing is published as a
  package (ADR-0006), so there is no binary compatibility to keep.

## Requirements

### Functional

- **R1.** `CatalogueOptions`, `ConfiguredEnvironment`, `ConfiguredSize`, `CatalogueException`, `CatalogueComposer` and
  `ComposedCatalogue` are in `Cogito.Supervisor.Providers`, namespace `Cogito.Supervisor.Providers`, with their members
  and behaviour unchanged.
- **R2.** `ProviderContext` is `ProviderContext(IConfiguration Configuration, string DataDirectory, ILoggerFactory
  Loggers, CatalogueOptions Catalogue)`.
- **R3.** The host builds every context with the catalogue it read, the same instance for `check` and for the run, and
  builds none unless the catalogue was read and is valid.
- **R4.** A provider finds an assignment's type with `CatalogueComposer.TypeOf(context.Catalogue, environment, size,
  types)`; nothing else is added.
- **R5.** `local` ignores its catalogue and is otherwise unchanged.

### Non-functional

- **Reliability** — nothing new at run time: the catalogue was already read before any provider was built.
- **Security** — the catalogue holds no secret (keys, names, tiers, types).
- **Observability** — unchanged: the catalogue is logged as before, by `CatalogueService`.

## Acceptance Criteria

```gherkin
Feature: A provider is given the catalogue the supervisor declares

  Scenario: A cloud provider is given the environments its supervisor declares   # R2, R3 — Unit
    Given a provider that isn't machine-bound
    And Catalogue:Environments lists "fsn1" with the size "small" of type "cx22", and "nbg1" with none
    When "check" builds the provider
    Then its context's catalogue lists "fsn1" with "small" (type "cx22"), and "nbg1" with no sizes

  Scenario: An environment with no sizes configured offers its smallest type     # R4 — Unit
    Given a context whose catalogue lists "nbg1" with no sizes
    And the provider has "cx22" and "cx52" in "nbg1"
    When it asks for the type of no size in "nbg1"
    Then it is given "cx22"

  Scenario: A provider finds the type an assignment's size names                 # R4 — Unit
    Given a context whose catalogue lists "fsn1" with "small" (type "cx22") and "large" (type "cx52", default)
    And the provider has both types in "fsn1"
    When it asks for the type of size "small" in "fsn1", and of no size in "fsn1"
    Then it is given "cx22", and "cx52"

  Scenario: A size or environment the catalogue doesn't declare has no type      # R4 — Unit
    Given the same context
    When it asks for the type of size "huge" in "fsn1", or of any size in "hel1"
    Then it is given none

  Scenario: A provider is never built with a catalogue that isn't valid           # R3 — Unit
    Given a provider that isn't machine-bound
    And Catalogue:Environments lists "fsn1" twice
    When the supervisor starts, or "check" runs
    Then it exits 2 saying "fsn1" is listed twice
    And the provider is never built

  Scenario: A machine-bound provider is given its one environment                # R3, R5 — Unit
    Given a machine-bound provider and Catalogue:Environment "pi-2"
    When "check" builds the provider
    Then its context's catalogue is the one environment "pi-2" with no sizes

  Scenario: local is unchanged                                                    # R5 — Unit, End to end
    Given the local variant
    When its existing suites run, and the end-to-end suite
    Then they pass with no change but the catalogue's namespace
```

## Scope Boundaries

- **Not** the `azure` or `aws` provider, nor how either uses the catalogue (#9, #10).
- **Not** a change to the catalogue's rules, its section, or what the supervisor reports (cogito2 ADR-0459,
  ADR-0460).
- **Not** resolving the type per assignment in the host, nor a helper beside `TypeOf` (ADR-0027, alternatives).
- **Not** a new test project: the moved types' tests stay in `Cogito.Supervisor.Host.Tests`, which
  `Cogito.Supervisor.Providers` already makes its internals visible to.
- **Not** removing `Cogito.Supervisor.Providers.Local`'s reference to the host, which its installer still needs.

## Design

- `src/Cogito.Supervisor.Providers/CatalogueOptions.cs`: moved from the host's `Catalogue/CatalogueOptions.cs`,
  namespace `Cogito.Supervisor.Providers`; otherwise byte for byte.
- `src/Cogito.Supervisor.Providers/CatalogueComposer.cs`: likewise, from the host's `Catalogue/CatalogueComposer.cs`.
- `src/Cogito.Supervisor.Providers/ProviderContext.cs`:

  ```csharp
  /// <summary>
  /// What a provider is built from: the supervisor's configuration, its data folder (a full path), its loggers, and the
  /// catalogue it declares, as the host read and checked it (ADR-0027).
  /// </summary>
  public sealed record ProviderContext(IConfiguration Configuration, string DataDirectory, ILoggerFactory Loggers, CatalogueOptions Catalogue);
  ```

- `SupervisorProgram.Run`: `Provide` passes `catalogue`. It is already read, and exits 2 on a `CatalogueException`,
  before `Provide` is first called, for `check` and the run alike.
- A cloud provider, for illustration (not part of this feature):

  ```csharp
  var types = await this.TypesAsync(work.Assignment.Environment!, cancellationToken);
  var type = CatalogueComposer.TypeOf(context.Catalogue, work.Assignment.Environment!, work.Assignment.Size, types)
      ?? throw new WorkFailedException($"Environment '{...}' offers no size '{...}'.");
  ```

## Cross-Repository Work

None. cogito2 never depends on this repository (ADR-0005), and the platform sees nothing new.

## Implementation Plan

1. **Move the types.** `git mv` `src/Cogito.Supervisor.Host/Catalogue/CatalogueOptions.cs` and `CatalogueComposer.cs`
   to `src/Cogito.Supervisor.Providers/`; set their namespace to `Cogito.Supervisor.Providers`. Remove
   `using Cogito.Supervisor.Host.Catalogue` where only these were used, and qualify nothing else: `CatalogueService.cs`,
   `CheckCommand.cs` (`Catalogue.CatalogueOptions?` becomes `CatalogueOptions?`), `SupervisorProgram.cs`,
   `LocalProvider.cs`, `CatalogueTests.cs`, `CatalogueServiceTests.cs`, `SchemaTests.cs`. Build.
2. **Carry it.** Add `CatalogueOptions Catalogue` to `ProviderContext`, with its doc comment; pass `catalogue` in
   `SupervisorProgram.Run`'s `Provide`.
3. **Test the seam.** `FakeRegistration` records the contexts it is given (`Contexts`). In `RegistrationTests`: a
   non-machine-bound fake with `Catalogue:Environments` set is given them by `check`; a machine-bound one is given its
   one environment; a catalogue listing an environment twice exits 2 with no context built. `check` and the run build
   through the one `Provide`, so `check` stands for both; the run's is exercised by the end-to-end suite, whose variant
   is built through it.
4. **Test the rule from a provider's side.** `TypeOf` has no test today. In `CatalogueTests`: a named size, no size
   (the default), an undeclared size, an undeclared environment, and an environment with no sizes configured (the
   smallest type).
5. **Run everything:** `./build.sh test` and the end-to-end suite; `local` passes unchanged.

## Testing Strategy

`check` and the run build the provider through the one `Provide` in `SupervisorProgram.Run`, so the scenarios drive
`check`, which needs no host; the run's path is covered by that construction and by the end-to-end suite passing.

| Scenario | Layer | Automated |
|---|---|---|
| A cloud provider is given the environments its supervisor declares | Unit (`RegistrationTests`, through `SupervisorProgram.Run check`) | Yes |
| An environment with no sizes configured offers its smallest type | Unit (`CatalogueTests`) | Yes |
| A provider finds the type an assignment's size names | Unit (`CatalogueTests`) | Yes |
| A size or environment the catalogue doesn't declare has no type | Unit (`CatalogueTests`) | Yes |
| A provider is never built with a catalogue that isn't valid | Unit (`RegistrationTests`) | Yes |
| A machine-bound provider is given its one environment | Unit (`RegistrationTests`) | Yes |
| `local` is unchanged | Unit (`Providers.Local.Tests`), End to end (`Cogito.Supervisor.EndToEnd`) | Yes |

## Non-Development Tasks

None.

## Open Questions

None.

## Definition of Ready

| Item | Status | Where |
|---|---|---|
| Narrative | Met | Narrative |
| Independent | Met | Nothing here or in cogito2 it waits on; #9 and #10 come after it and use it |
| Single session | Met | Implementation Plan: five steps, a move, one parameter and tests |
| Negotiable | Met | Requirements state outcomes; Design and the plan are means |
| Testable | Met | Testing Strategy: unit tests through `check` and of `TypeOf`, and the end-to-end suite |
| Gherkin scenarios | Met | Acceptance Criteria: happy (environments given, a size's type, the default, machine-bound), sad (an invalid catalogue builds no provider, an undeclared size or environment), edge (no sizes configured, `local` unchanged) |
| Acceptance signals | Met | Acceptance Signals |
| Test layers | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design: the moved files, `ProviderContext`'s signature, `Provide` |
| Cross-repository work | Met | None (ADR-0005) |
| Compatibility surfaces | Met | Compatibility: none of the supervisor's; the registration's API changes additively for readers, and at compile time only |
| Nothing unpublishable | Met | No secret, private hostname or private code |
| Private dependencies | Met | None added or kept |
| ADRs | Met | ADR-0027 |
| Secrets | Met | The catalogue holds none |
| Access | Met | Unchanged: the context is built by the host alone |
| Observability | Met | Unchanged: `CatalogueService` logs the catalogue as before |
| Failure modes | Met | An invalid catalogue exits 2 before any provider is built, as today; nothing new at run time |
| Non-development tasks | Met | None |
| DoR walked | Met | 2026-12-03, with the developer |

## References

- #18; the epic #11; #9, #10 (the providers that use it)
- ADR-0005, ADR-0006, ADR-0008, ADR-0009, ADR-0027
- cogitosystems/cogito2#244 (sizes name a provider's type); cogito2 ADR-0459, ADR-0460 (the catalogue)
