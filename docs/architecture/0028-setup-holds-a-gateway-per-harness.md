# ADR-0028: Setup holds a gateway per harness, and local drives each by its harness

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-03 |
| Issue         | #20        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

`local` holds one harness, the machine's (cogito2 ADR-0339). Setup, which `local` drives through the launcher
(cogito2 ADR-0278, ADR-0340; `protocol/launcher.md`), names everything it installs once per machine: user and unit
`cogito-gateway`, data `/var/lib/cogito/gateway`, credential `cogito-gateway-store-key`, machine state
`/etc/cogito/gateway/setup.json` (cogito2 ADR-0281, which considered named instances and rejected them for simplicity).
The gateway listens on fixed loopback ports. A second gateway would collide on all of it, so one `local` supervisor
can't run a second harness, and a second supervisor on the machine would purge the first one's.

People want to use one machine's capacity for several harnesses (#20).

## Decision

- **Setup holds a gateway instance per harness**, keyed by the harness's id. Each has its own unit, user, data folder,
  sealed credential and loopback ports; the versions under `/opt/cogito/gateway` stay shared, as immutable folders.
  This reverses cogito2 ADR-0281 and is cogito2's to decide and build: this ADR records what `local` needs of it.
- **The launcher contract names the harness**: its targets act on one harness's gateway, and `status` answers for
  it. The contract is owned here (ADR-0010) and changes by its versioning rules (ADR-0011): this is `2.0`, a break,
  because there is no `local` machine in use to keep working (Principle 8). A machine with a `1.0` Setup is
  reinstalled.
- **Setup chooses each gateway's ports**, free loopback ports, and keeps them with the instance; the supervisor never
  sees a port. Only Setup knows what the gateway listens on.
- `local` stays `machine_bound`: one supervisor per machine, any number of harnesses on it. That a kind holds one
  harness goes altogether (ADR-0029).
- **A harness's data is in a folder named by its id, and only that harness's removal deletes it.** A removal honours
  the assignment's `KeepData`: kept, the gateway is uninstalled and the folder stays, and the same harness deployed
  again finds it and its connection, so it needs no new key; not kept, that harness's gateway and folder are purged.
  A different harness never overlaps it, so nothing is purged to make room (cogitosystems/cogito2#174's decision 6 no
  longer applies to `local`).
- **One action on the machine at a time**, as `local` does today: Setup needs no concurrency of its own.
- `local` keeps reaching root only through the launcher, and acts only on gateways it can name (Principle 6).

## Consequences

- Every gateway keeps what makes `local` safe: systemd supervision, a user of its own, a sealed credential.
- cogito2 has work: Setup's instances, by a cogito2 ADR superseding cogito2 ADR-0281.
- `local`'s provider stops assuming one harness: it names the harness to every target, and no longer purges another
  harness to make room.
- Data kept for removed harnesses stays until the harness is removed again without keeping it, or its owner clears
  the folder.
- A long install of one harness delays work on another. Per-harness locking can follow, additively.
- Several gateways share the machine's CPU, memory and disk; the environment's `Capacity` says how many (ADR-0029).

## Alternatives Considered

- **`local` runs the gateways itself, as `process` did** (cogito2 ADR-0305): no Setup change, but no systemd, no user
  per gateway and no sealed credential, and it would make the public `local` into `debug`, which Principle 5 keeps
  private.
- **A new kind beside `local`, built on Setup's instances** — leaves existing environments alone, at the cost of a
  second machine variant to build, release and explain.
- **Several supervisors per machine, one harness each** — needs the same Setup instances, and a machine-bound
  environment takes one supervisor (cogito2 ADR-0339).
