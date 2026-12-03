# ADR-0029: No kind holds one harness: an environment's Capacity says how many a machine takes

| Field         | Value      |
|---------------|------------|
| Status        | Proposed   |
| Date          | 2026-12-03 |
| Issue         | #20        |
| Supersedes    | ADR-0012, in part: `holds_one_harness` and `ProviderRegistration.HoldsOneHarness` |
| Superseded by | —          |

## Context

ADR-0012 has a supervisor report two behaviours of its kind at enrolment: `machine_bound` and `holds_one_harness`.
Only `local` reported `holds_one_harness: true`, and only because Setup could hold one gateway per machine (cogito2
ADR-0281). With Setup holding a gateway per harness (ADR-0028), `local` holds several, and no kind, here or in a fork
we know of (`debug` holds several; cloud kinds make a machine per harness), holds one.

The platform enforces the rule in two places (cogito2 ADR-0339): it refuses a second harness in such an environment at
placement, and refuses such a supervisor to an environment holding more (`409
urn:cogito2:supervisor:too-many-harnesses`). It also already has a per-environment `Capacity`, owner-set and unlimited
by default (cogito2 ADR-0316), which the one-harness rule overrides today.

There is no `local` environment in use (owner, 2026-12-03), so nothing has adopted the field.

## Decision

- **The concept goes.** Enrolment no longer carries `holds_one_harness`; `ProviderRegistration.HoldsOneHarness` and
  `Connector.HoldsOneHarness` are removed; the problem type `urn:cogito2:supervisor:too-many-harnesses` leaves the
  protocol (`refusals.md`, `problem.schema.json`) and the client.
- **How many harnesses a machine-bound environment takes is its `Capacity`**, set by its owner on the platform, as for
  any environment (cogito2 ADR-0316). The supervisor declares nothing about it. A machine-bound environment is one
  machine (cogito2 ADR-0339; its catalogue declares one environment), so its `Capacity` is that machine's: ten `local`
  machines are ten environments, each with its own. For a kind that makes a machine per harness, the same `Capacity`
  counts machines in a place, and no machine is shared.
- `machine_bound` stays: one supervisor per environment, one environment per supervisor's machine (cogito2 ADR-0339).

## Consequences

- One fewer behaviour for a fork's variant to declare, and one fewer refusal for a supervisor to handle.
- The protocol and the provider registration lose a member: a break (ADR-0011, ADR-0008), taken while nothing uses
  them. A fork that overrode `HoldsOneHarness` stops compiling, and deletes the override.
- cogito2 has work: drop `ProviderKind.HoldsOneHarness`, its two refusals and the problem type, and leave `Capacity`
  as the only limit (a cogito2 ADR superseding the one-harness part of cogito2 ADR-0339 and of ADR-0513/0514).
- Until an owner sets it, a machine's environment takes any number of harnesses, and a machine that runs short fails
  deploys as any overloaded machine would.

## Alternatives Considered

- **Keep the field, and `local` reports `false`** — a field nothing reports `true`, kept only in case (Principle 8).
- **The supervisor declares a harness limit in its catalogue** — a protocol field and a setting, for a number only the
  owner, who knows how heavy their harnesses are, can choose.
- **The supervisor refuses a deploy when the machine is short** — the platform learns only from a failed deploy.
