# Feature NNNN: [Title]

| Field  | Value                                  |
|--------|----------------------------------------|
| Status | Draft / Ready / In Progress / Complete |
| Issue  | #N                                     |
| ADRs   | ADR-NNNN, …                            |

## Narrative

> As …
> In order to …
> I want …

## Problem

Who has it, what triggers it, how it's handled today, and why it matters.

## Acceptance Signals

How someone running a supervisor will know it works, not only that a suite passes.

## Architectural Fit

Where this sits: the host, the provider abstractions, a provider, the client libraries, the build. Reference the ADRs
written for it.

## Compatibility

The compatibility surfaces it touches (the protocol, the store and its key names, the command line and exit codes,
provider kinds, package names) and how an existing supervisor keeps working. "None" is an answer.

## Requirements

### Functional

- …

### Non-functional

- **Reliability** — platform unreachable, host reboot, download cut short, refusal.
- **Security** — secrets at rest, who can invoke it, what an unauthorised attempt looks like.
- **Observability** — what the log shows.

## Acceptance Criteria

> Given …
> When …
> Then …

## Scope Boundaries

What is not in scope, including what someone might assume is.

## Design

Projects, types and files. Message and data shapes. Sequence sketches where they help.

## Cross-Repository Work

| What cogito2 (or another repository) must do | Issue | Status |
|---|---|---|
| … | cogitosystems/cogito2#N | … |

## Implementation Plan

Ordered, file-and-method steps, deliverable in one session.

## Testing Strategy

For each scenario: its layer (Unit, Integration, End to end), automated or manual; a written procedure if manual.

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| …    | …     | …      |

## Open Questions

Anything left at Ready is a recorded, deliberate deferral.

## References

The issue, ADRs here, cogito2 ADRs and issues cited (qualified).
