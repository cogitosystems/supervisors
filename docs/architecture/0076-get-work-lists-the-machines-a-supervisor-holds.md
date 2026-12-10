# ADR-0076: `GET work` lists the machines a supervisor holds, and it reports those alone

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-10 |
| Issue         | #61        |
| Supersedes    | The part of ADR-0043 in which a provider lists its own machines |
| Superseded by | —          |

## Context

A provider lists its own machines (`IMachineProvider.MachinesAsync`): `local` its environment's, a cloud provider
every server tagged as a harness's. Protocol `1.12` names every machine by its id (cogito2 ADR-0580, ADR-0075). A
`local` supervisor has no way to learn its machine's id before its first harness: the catalogue's answer carries
nothing, and cogito2 makes that machine at the claim so that it is reported from then (cogito2 ADR-0574). Listing
servers by tag would be a cloud supervisor's own view of its machines, which ADR-0075 gives to the platform.

## Decision

**`GET /supervisors/{id}/work` answers with `held` beside `assignments` and `machines`: every machine the platform has
the supervisor hold, `{ "machine": "<32 hex>", "location": "<32 hex>" }`. A supervisor reads and reports those, and no
other.**

- A machine-bound environment's machine is held from the claim; a cloud machine from its `provision` until its
  `deprovision` ends.
- A supervisor reads its machines at start, daily and after work on one (ADR-0043's rhythm, unchanged), taking the
  list from its latest `GET work`. One it holds that can't be read now (a stopped server, no server yet) isn't
  reported, as today.
- `location` is the machine's environment in the supervisor's catalogue: how a provider finds the machine's region.
- `IMachineProvider.MachinesAsync` goes; the host passes each held machine to `StatusAsync`.

## Consequences

- One list of machines, the platform's; `local` learns its machine's id at its first poll.
- A supervisor that has not yet read its work reports nothing at start until it has; it reads its work at once.

## Alternatives Considered

- **The catalogue's answer maps a machine-bound location to its machine**, cloud providers listing their servers by
  tag: smaller in cogito2, but two ways to find a machine, one of them the supervisor's own view.
