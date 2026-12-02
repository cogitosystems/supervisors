# ADR-0002: The code arrives as a fresh import, without its history

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #4         |
| Supersedes    | —          |
| Superseded by | —          |

## Context

The moved code has years of history in cogito2. Its earlier revisions carry what ADR-0001 leaves behind (`process`,
the `#if HETZNER` blocks) and comments written for a private repository. This repository is to go public (#13).

## Decision

The code arrives in one commit, whose message names the cogito2 commit it was taken from. No history is imported.

## Consequences

- The history here starts clean, so going public (#13) needs an audit of the current tree, not of every revision.
- `git blame` here starts at the import. Earlier reasoning is found through the cogito2 commit named in the import
  and through cogito2's ADRs, cited as `cogito2 ADR-NNNN`. That's a pointer for Cogito's own developers; outside
  contributors can't follow it, so anything they need is restated here.

## Alternatives Considered

- **Import with history** (`git filter-repo` down to the moved paths) — blame survives, but older revisions of the
  moved files still hold `process`, `hetzner` and private detail, so #13 would need a history audit or a rewrite.
