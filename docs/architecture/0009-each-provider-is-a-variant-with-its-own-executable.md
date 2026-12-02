# ADR-0009: Each provider is a variant, with its own thin executable

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #3         |
| Supersedes    | ADR-0008, in part: the host is given one registration, not a list |
| Superseded by | —          |

## Context

ADR-0008 described providers by a registration and had the host ask one list of them. Where that list lives decides
whether a fork edits any file of this repository. Supervisors are extended by forking (ADR-0006), released from
`downloads.cogito2.ai` (#12), and run in very different places: a person's own machine (`local`), a cloud the
supervisor runs in (`azure`, `aws`), and Cogito's own (`hetzner`, `debug`).

## Decision

- **Each provider is a variant**: a thin executable over the host library that runs the host with that one provider's
  registration. `Cogito.Supervisor.Local` is `local`'s; `azure` and `aws` follow; Cogito's private repository has
  `hetzner`'s and `debug`'s.
- **The host is a library** (`Cogito.Supervisor.Host`), entered through `SupervisorProgram.RunAsync(args, registration)`.
  It holds no provider.
- **Each provider is a library of its own** (`Cogito.Supervisor.Providers.Local`, …), with its registration and its
  install steps.
- **Each variant is released on its own**: an archive per variant and runtime identifier, and an image per variant
  where it has one. A user downloads the variant that fits.

## Consequences

- A fork adds a provider as a variant of its own, with no edit to any file of this repository.
- A variant carries only its own provider's dependencies.
- The registration list of ADR-0008 becomes a single registration per executable.
- `--provider` no longer chooses anything (#3, D3), and the binary's name is now per variant (#3, D4).
- #12 releases, and signs, one archive per variant per runtime identifier. #8 builds one image per variant.
- Shared fixes reach every variant through the host library; a variant's own code is its provider and a `Main`.

## Alternatives Considered

- **A list in a host file** — a fork edits one line of this repository's file, and every build carries every
  provider.
- **One executable over the library, with every public provider in its list** — a fork adds its own executable, but
  this repository's one binary carries every public provider's dependencies, and users download providers they don't
  use.
