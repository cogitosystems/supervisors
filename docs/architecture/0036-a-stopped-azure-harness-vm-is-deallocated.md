# ADR-0036: A stopped Azure harness's VM is deallocated

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-04 |
| Issue         | #9         |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A harness is stopped by a `stop`, or left stopped by an `update` or `deploy` whose target is stopped (a disabled
harness). `SetupActions` stops its gateway, and the machine runs on: for `local` and `hetzner` a machine costs the same
running or idle. An Azure VM that is running is billed for compute; a deallocated one only for its disk and public
address (ADR-0032). Every action decides from Setup's `status`, which needs the VM running (ADR-0030).

## Decision

- **Whenever an action leaves a harness stopped, `azure` deallocates its VM** after Setup has stopped the gateway: a
  `stop`, and an `update` or `deploy` whose target is stopped.
- **Any other action finds the VM's power state first and starts a deallocated or stopped VM**, waits for its agent,
  and then runs `SetupActions` as for a running one: a `start`, a `restart`, an `update` (whatever its target), a
  `deploy` of a harness whose VM exists.
- **A `stop` that finds the VM deallocated is done**, reporting `stopped`, without starting it.
- **A `remove` deletes the VM in whatever state** (ADR-0031).
- `SetupActions` is unchanged: `azure` wraps it with the VM's power.

## Consequences

- A disabled harness costs its disk and address, a few dollars a month, not its compute.
- Starting a stopped harness takes a minute or two longer (the VM boots before Setup runs), and an update of a stopped
  one boots it, upgrades it and deallocates it again.
- A deallocated VM keeps its disk, so the gateway's data and connection survive a stop, as on any machine.
- A VM a person started by hand while its harness is stopped is deallocated again by the next action that leaves it
  stopped, not before.

## Alternatives Considered

- **Leave the VM running**, as `local` and `hetzner` do — one call to start, but a disabled harness costs as much as a
  running one.
- **Deallocate only after a while stopped** — cheaper for long stops only, and a timer the supervisor keeps, which a
  restart loses.
