# ADR-0008: Providers register through a descriptor, in one list

| Field         | Value      |
|---------------|------------|
| Status        | Accepted, superseded in part |
| Date          | 2026-12-02 |
| Issue         | #3         |
| Supersedes    | —          |
| Superseded by | ADR-0009, in part: the host is given one registration, not a list |

## Context

Supervisors are extended by forking (ADR-0006), so the seam a provider plugs into decides how much of this
repository's code every fork edits, and so how hard its merges are. Today a provider reaches into the host in eight
places (#3's spec, S1–S8). Only one of them, `IHarnessProvider`, is an interface. The rest are branches in
`Program.cs`, `CatalogueOptions`, `Installer` and `InstallCommand`: in cogito2, that's how `hetzner` was compiled in, with
`#if HETZNER`. None of that comes here (#4); a provider is never compiled in or out by a switch.

## Decision

- **A provider is described by a registration**, a type in `Cogito.Supervisor.Providers` that answers everything the
  host asks of a provider before and around `IHarnessProvider`: its name, its command-line switches, whether it's
  machine-bound, reading and validating its options, building its `IHarnessProvider` from a context, and what it adds
  to an install.
- **The host holds one list of registrations** and asks it at every point where it branched by provider. No provider
  name appears in the host's code.
- **`IHarnessProvider` is unchanged.**

## Consequences

- A fork adds a provider by adding its project and its registration to the list. It edits no host logic.
- The host's behaviour for "no such provider", switches and install comes from the list, so it's the same for every
  provider, Cogito's and a fork's.
- The registration is an API every fork builds against. Changing it is a change every fork merges, so it changes
  rarely, and additively.
- More abstraction than one provider (`local`) needs here; it's justified by the forks.

## Alternatives Considered

- **DI registration by convention** — command-line parsing, option validation, the catalogue and `check` all run
  before the host's container exists, so a fork would still edit `Program.cs`.
- **Keep a branch per provider** — no new abstraction, but every fork edits the same four files in several places,
  which is the merge pain ADR-0006 is avoiding.
- **Load providers from assemblies at run time** — single-file publishing fights it, and the supervisor would run
  whatever assembly sits beside it.
