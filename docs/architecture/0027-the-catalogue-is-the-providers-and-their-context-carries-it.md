# ADR-0027: The catalogue is the providers', and their context carries it

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-03 |
| Issue         | #18        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A provider that isn't machine-bound deploys the type an assignment's environment and size name. The catalogue the
supervisor declares (`Catalogue:Environments`) says which type that is, by `CatalogueComposer.TypeOf`. A provider's
preflight also wants the declared environments. The host reads the catalogue once, in `SupervisorProgram.Run`, but the
types it reads into live in `Cogito.Supervisor.Host`, and `ProviderContext` doesn't carry them. A cloud provider
(`azure`, `aws`, a fork's) would read the section a second time, or take settings repeating it (Principle 8).

## Decision

- **The catalogue's types move to `Cogito.Supervisor.Providers`, namespace `Cogito.Supervisor.Providers`**, unchanged:
  `CatalogueOptions` (with `Read`), `ConfiguredEnvironment`, `ConfiguredSize`, `CatalogueException`,
  `CatalogueComposer` (`Compose`, `TypeOf`, `KeyOf`) and `ComposedCatalogue`. They sit beside `ProviderType` and
  `SizeSpecification`, which they're used with. What composes and reports the catalogue (`CatalogueSource`,
  `CatalogueService`) stays in the host.
- **`ProviderContext` gains a fourth positional parameter, `CatalogueOptions Catalogue`**: the catalogue as the host
  read it and validated it, before anything is built. The host passes the same one to `check` and to the run.
- **A provider finds a type with `CatalogueComposer.TypeOf(context.Catalogue, environment, size, types)`**, where
  `types` is its own `TypesAsync(environment)`. No helper is added.

## Consequences

- A cloud provider reads its environments and the type to deploy from its context: no reference to
  `Cogito.Supervisor.Host`, no settings of its own, one reading of the section.
- Code that named `Cogito.Supervisor.Host.Catalogue` changes its `using` (here: `LocalProvider`, the host, and tests).
  A fork that builds a `ProviderContext`, in a test, passes a catalogue; the compiler says so. A fork that only reads
  one changes nothing: the change is additive for readers, as ADR-0008 asks of the registration.
- `local` is handed its catalogue too, and ignores it.
- `Cogito.Supervisor.Providers` holds the catalogue's rules (R1's validation, R3's composition), which are part of
  what a provider builds against.

## Alternatives Considered

- **A narrower view in `Providers`, mapped by the host** — the host's types stay put, but there are two models of one
  section and a mapping to keep in step.
- **The host resolves the type per assignment** and hands it to the provider on its reporter — the provider needs no
  rule, but `IWorkReporter` grows, the host calls `TypesAsync` per action, and preflight still needs the environments.
- **An optional, nullable `Catalogue`** — nothing that builds a context breaks, but every cloud provider handles a null
  the host never sends.
- **A `required init` property** — breaks the same callers as a parameter, with a second way to build the record.
- **A `Cogito.Supervisor.Providers.Catalogue` namespace** — mirrors the host's folder, but collides with the
  `Catalogue` property in code inside `Cogito.Supervisor.Providers`.
