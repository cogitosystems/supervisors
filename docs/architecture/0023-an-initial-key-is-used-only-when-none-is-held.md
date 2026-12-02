# ADR-0023: An initial connection key is used only when none is held

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #8         |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A supervisor is given its connection key with `--key` (configuration `Connection:Key`), which replaces any key it
holds, on every start (cogito2 #138): that's how a person moves a supervisor to a new key. A connection key is single
use. A container started by a cloud template (Container Apps, ECS) has its configuration on every start and no person
to run a first step, so a key left there re-enrols at each restart and is refused. `hetzner` relies on a person running
the image once with `--key`.

## Decision

- **A second setting, `Connection:InitialKey`** (environment `Connection__InitialKey`), is read **only when the store
  holds no connection**: the supervisor enrols with it and saves the connection, as with `--key`. Once a connection is
  held, it's ignored, whatever it says, and never logged.
- **`--key` is unchanged**: it replaces.
- **Both given**: `--key` wins.
- A template takes the initial key from its cloud's secret store, and may leave it there.

## Consequences

- A container variant is deployed in one step, and restarts freely.
- A supervisor whose store is lost (a new volume) enrols again with the initial key, which has been spent, and is
  refused: it waits (`--on-refusal wait`) until given a new one, as any refused supervisor does (cogito2 ADR-0333).
- One more setting (Principle 8), for something nothing else gives.

## Alternatives Considered

- **A run-once step** — no change, but every template needs a first-run job.
- **`--key` enrols only when none is held, `--replace` to replace** — one setting, but it changes `--key` for every
  variant, `local`'s `install` included.
