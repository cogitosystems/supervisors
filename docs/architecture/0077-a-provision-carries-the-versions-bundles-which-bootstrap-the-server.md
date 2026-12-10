# ADR-0077: A `provision` carries the version's bundles, which bootstrap the server

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-10 |
| Issue         | #61        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A cloud server's cloud-init places the assignment's bundle's Setup as the launcher (`CloudInit.Render`,
`VmBundles.Choose`), and each newer Setup installed replaces it, only forward (cogito2 ADR-0521). ADR-0075 moves the
server's making to machine work, which names no harness and so carries no bundle.

## Decision

**A `provision` carries `version` and `bundles` as a `deploy` does (the platform's current version), and `size`, the
machine's size in its environment. The bootstrap is unchanged: it places that bundle's Setup as the launcher.**

- A `provision` with no `version` fails: no version is current.
- The server's runtime identifier is its size's architecture; the bundle is chosen for it as today.

## Consequences

- The platform says everything a server needs; `deploy` has one meaning wherever it runs.
- A harness of an older version than the server's launcher installs through a newer Setup, which cogito2 ADR-0521
  already requires to work.

## Alternatives Considered

- **The first `deploy` places the launcher**: a smaller `provision`, but `deploy` would depend on whether it is the
  server's first, which the supervisor would have to judge.
- **The server carries the supervisor's own launcher**, as `local` does (ADR-0061): one launcher everywhere, but every
  server depends on the supervisor's release, and moving ADR-0061's verification onto servers is a feature of its own.
