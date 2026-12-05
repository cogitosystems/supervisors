# ADR-0042: The contracts' versions are in `protocol/versions.json`, and the prose agrees with it

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #27        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

This repository owns two contracts, versioned by their rules and never on the wire (ADR-0011): the supervisor protocol
(`protocol/README.md`, "This document is version `1.3`") and the launcher contract (`protocol/launcher.md`, "It is
version `2.0`"). Their versions are written only in sentences. cogito2 keeps a copy of `protocol/`, naming the commit
it came from in `SOURCE`, and its `LauncherContractTests` find the launcher's version by searching for that sentence.
Nothing machine-readable says which versions a copy holds, so a copy that has fallen behind (cogito2's is at `1.2`)
goes unnoticed.

## Decision

- **`protocol/versions.json`** holds both versions:

  ```json
  { "protocol": "1.3", "launcher": "2.1" }
  ```

  Each is `MAJOR.MINOR`. It is part of `protocol/`, so it travels with every copy.
- **A change that moves a version changes the file and the prose together.** `Cogito.Supervisor.Protocol.Tests`
  checks that `README.md`'s "This document is version `X`" and `launcher.md`'s "It is version `X`" match the file, so
  neither can move alone.
- **A reader of a copy reads the file**, not the prose: cogito2's tests assert the versions they were written against
  from it (cogitosystems/cogito2#280).
- **Still not on the wire** (ADR-0011): no request, beat or `status` names a version.

## Consequences

- Which versions a copy holds is one read of a file, beside `SOURCE`'s commit.
- Every version change touches one more file; the test catches forgetting it.

## Alternatives Considered

- **The prose alone** — no new file, but readers parse sentences, and a stale copy isn't visible.
- **A version on the wire** (a header, a `status` field) — explicit at run time, but ADR-0011 rejected it: readers
  ignoring what they don't know is the compatibility rule, and a version field adds nothing a reader acts on.
- **A version in each schema's `$id`** — machine-readable, but spread over every schema, and the launcher's version is
  not a schema's.
