# ADR-0010: The supervisor protocol is written down here, and cogito2 checks against a copy

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #2         |
| Supersedes    | —          |
| Superseded by | —          |

## Context

The protocol between a supervisor and the platform is defined only by code: cogito2's `Cogito2.Shared.Connection`
and the platform's endpoints. After ADR-0005 the client side exists twice, here and in cogito2's gateway, and after
ADR-0006 forks rely on it to connect variants of their own. cogito2 is private and never depends on this repository.

## Decision

- **The protocol is written down in this repository**, under `protocol/`: prose, JSON Schemas for every request and
  response body, samples, and test vectors for the signature and sealing. It's public with the repository.
- **This repository owns it.** A change to the protocol is a change here first, with an ADR when it's material.
- **This repository's client is tested against it**: its schemas and vectors.
- **cogito2 checks its side against a copy** — the platform's endpoints and its own client — kept in its tests and
  recorded by the commit it was taken from, as other copies are (ADR-0005). cogito2 doesn't reference this repository.

## Consequences

- A fork has one public place that says what a supervisor must do to connect.
- The platform's behaviour is still cogito2's code. A difference between it and the written protocol is a bug on
  whichever side the protocol says is wrong, found when cogito2's copy is refreshed and its tests fail.
- A protocol change needs work in both repositories: here, then cogito2 refreshes its copy and changes its endpoints.
  The order is the protocol's versioning rules (#2).

## Alternatives Considered

- **A public repository of its own** — neutral ground, but both sides depend on a third repository (Principle 7), or
  copy from it anyway.
- **In cogito2, published from there** — the platform's authors own it, but cogito2 is private, so forks can't read it.
