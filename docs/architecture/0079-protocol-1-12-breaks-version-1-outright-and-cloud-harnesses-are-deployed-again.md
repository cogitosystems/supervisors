# ADR-0079: Protocol `1.12` breaks version 1 outright, and cloud harnesses are deployed again

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-10 |
| Issue         | #61        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

ADR-0075 and ADR-0076 change machine work, machine reports and harness assignments incompatibly. cogito2 ADR-0580
takes the change outright, as `1.9` was (ADR-0066), every supervisor installed again with the platform; it names it
`1.10`, which #52 had taken, and `1.11` #59. A cloud server made before is `harness-<harness>`, tagged as that harness's,
and holds its data; cogito2's backfill gives its machine a new id (cogito2 ADR-0581).

## Decision

**The change is `1.12`, taken outright at today's routes. A server made before `1.12` is not adopted: each cloud
harness is deployed again, or restored from its archive (feature 0036), and an operator deletes the old servers.**

- A `1.12` server is `machine-<id>`, tagged (labelled) `cogito-machine=<id>`; nothing reads `harness-<id>` or
  `cogito-harness` again.
- A `1.12` supervisor needs a `1.12` platform, and the reverse.

## Consequences

- No supervisor carries an old name or an adoption path.
- A harness's data not in an archive is lost; few cloud harnesses exist, all Cogito's or its first customers'.
- The README's version history says so and why; cogito2's spec 0313 and ADR-0580 are corrected to `1.12`.

## Alternatives Considered

- **`provision` names a server to adopt** (`adopt: <harness>`): every server and its data kept, but the old name
  carried on both sides for as long as a platform may send it.
- **The backfill gives each machine its harness's id**, the supervisor falling back to `harness-<id>`: no new field, but
  two names forever and an id meaning two things.
- **Version 2 under `/v2/`**: the protocol's own rule, but two route sets for a handful of supervisors (ADR-0066).
