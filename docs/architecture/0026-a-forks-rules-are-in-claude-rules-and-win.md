# ADR-0026: A fork's own rules are in `.claude/rules/`, and win where they differ

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-03 |
| Issue         | #17        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

This repository's agent instructions (`CLAUDE.md`, `docs/methodology/Refinement.md`, the `refine` skill) say "public
by default" and name `cogitosystems/supervisors`. A fork inherits them; a private one, Cogito's included, contradicts
them. Claude Code loads `.claude/rules/*.md` without `paths` at launch with the same priority as `CLAUDE.md`, so a
fork's rules there load, but nothing says which side wins.

## Decision

- **`.claude/rules/` belongs to forks.** This repository puts no file there.
- **This repository's instructions defer to it**: `CLAUDE.md`, `Refinement.md` and the `refine` skill each say that a
  fork's own rules, in `.claude/rules/`, override them where they differ.

## Consequences

- A fork's rules are files only it adds, so they never conflict on a merge, and they travel with the fork to every
  developer.
- This repository's own instructions stay in `CLAUDE.md` and `docs/methodology/`; a rule it wants to add goes there, not
  in `.claude/rules/`.
- What a fork's rules say (its visibility, its numbering of ADRs and specs, its repository's name) is the fork's.

## Alternatives Considered

- **`CLAUDE.local.md`** — loaded and git-ignored: one developer's, not the fork's.
- **The fork edits `CLAUDE.md`** — simplest at first, a conflict on every merge that touches it.
