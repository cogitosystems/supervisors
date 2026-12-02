# ADR-0014: Each tag publishes the supervisors' builds as unsigned inputs for the releases repository

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #12, #14   |
| Supersedes    | —          |
| Superseded by | —          |

## Context

Official supervisors are composed, signed and published by `cogitosystems/releases`, as harnesses are (#14, epic notes
E13). `releases` takes published builds as inputs: cogito2 publishes its gateway, Setup and echo runtime as a GitHub
Release per tag, unsigned (cogito2 ADR-0458), and `releases` fetches them by tag. cogito2 also publishes the
supervisor's archives there for now, until the supervisors are released on their own.

## Decision

- **Each `*.*.*` tag on `main` publishes a GitHub Release of the same name in this repository**, holding, per machine
  variant and runtime identifier, `supervisor-<variant>-<v>-<rid>.tar.gz` (as `archive` makes it, plus an
  `inputs.json`: `{ "kind": "supervisor", "variant", "version", "rid", "commit" }`), and `SHA256SUMS` over them.
  Today that's `local` for `linux-x64` and `linux-arm64`.
- **The version is this repository's tag** (MinVer), as the gateway's is cogito2's.
- **Nothing here signs.** The release job uses the workflow's own `GITHUB_TOKEN` (`contents: write`) and needs no
  secret, and refuses a release that exists.
- **`releases` fetches by tag**: with a read token while this repository is private, anonymously once it's public (#13).
- **cogito2 stops publishing `supervisor-<v>-<rid>.tar.gz`** in its inputs (a cogito2 issue).

## Consequences

- An input is pinned by tag and fetchable as long as its release exists.
- Anyone can download an unsigned build from this repository's releases once it's public; only `downloads.cogito2.ai`
  carries official, signed ones.
- A fork tags and publishes its own inputs the same way, and releases them however it likes.

## Alternatives Considered

- **`releases` builds from source** at a pinned commit: no release here, but `releases` would build another
  repository's code, unlike every other input it takes.
