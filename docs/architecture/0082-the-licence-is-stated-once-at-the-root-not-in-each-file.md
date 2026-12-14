# ADR-0082: The licence is stated once, at the root, not in each file

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-14 |
| Issue         | #13        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

Going public under MIT (ADR-0080) needs the licence stated. No file here states it today, and none of the source files
carries a header.

## Decision

- **`LICENSE` at the repository's root holds the MIT licence**, and `README.md` says the repository is MIT, linking it.
- **Source files carry no licence header**, and nothing checks for one.

## Consequences

- One file to add, nothing for the private fork to merge beyond it, and nothing for a new file to remember
  (Principle 8).
- A file copied out of the repository on its own doesn't carry its licence. MIT's condition is that the notice goes
  with substantial portions of the software, which is the copier's to meet.

## Alternatives Considered

- **A one-line SPDX header (`// SPDX-License-Identifier: MIT`) in every source file**, enforced through
  `.editorconfig`'s `file_header_template` and IDE0073 as an error — every file states its licence, for a change to
  every file, a merge for the fork, and a rule every new file must meet.
- **The full MIT notice in every file** — the same, with more noise.
