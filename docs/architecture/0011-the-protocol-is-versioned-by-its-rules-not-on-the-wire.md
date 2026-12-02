# ADR-0011: The protocol is versioned by its rules, not on the wire

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #2         |
| Supersedes    | —          |
| Superseded by | —          |

## Context

Nothing on the wire names a protocol version today, and the platform serves one protocol. Supervisors are now built by
forks (ADR-0006) and upgraded by their owners, so the platform will meet supervisors older than itself, and needs rules
for how long it serves them. Principle 8 asks for nothing that isn't strictly necessary.

## Decision

- **The written protocol carries a version**, `major.minor`, starting at `1.0`. Nothing on the wire carries it.
- **Within a major version, changes are additive only**: new optional fields, new routes, new event types, new problem
  types. A required field is never added, and nothing is removed or changes meaning.
- **Every reader ignores what it doesn't know**: unknown fields, unknown event types. Both sides do so today
  (`System.Text.Json`'s default; `WorkService` acts only on the events it names), and the protocol requires it.
- **A breaking change is a new major version under a new route prefix** (`/v2/supervisors/…`), served by the platform
  beside the old one for **twelve months** from its release.
- **After that, the old prefix answers `410 Gone`** with a problem type naming the supervisor too old, on which a
  supervisor exits with a code of its own, so a service manager doesn't restart it. The type and code are defined with
  the first major version that needs them.
- Today's routes are version 1, at today's paths (no prefix).

## Consequences

- Nothing to add to the code now.
- A supervisor never learns its protocol is old until the twelve months end; its owner learns from the release notes,
  and from the platform's view of the supervisor's reported program version.
- Additive-only is a discipline on both sides, checked by the schemas: a schema change within a major version may add
  optional properties only.

## Alternatives Considered

- **A version header on every request**, checked by the platform — explicit, but a header and a refusal path on every
  request, for a change that hasn't happened yet.
- **A version at enrolment and heartbeat** — the platform knows each supervisor's protocol, but it's another field
  reported and stored, and the rules are still needed.
