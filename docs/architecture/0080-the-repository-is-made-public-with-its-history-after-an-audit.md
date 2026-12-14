# ADR-0080: The repository is made public with its history, after an audit

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-14 |
| Issue         | #13        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

The epic (#11) has this repository public under MIT. Its last private dependency was removed by #1, and its releases
come from here (#12, #14). Going public could keep the repository and its history as they are, or start a new public
history. The history so far has one author. The issues, ADRs, specs, release tags (`0.2.x`), GHCR images and Cogito's
private fork (`cogitosystems/supervisors-internal`, which tracks this repository as `upstream`, ADR-0006) all refer to
it by name and by commit.

## Decision

- **This repository, `cogitosystems/supervisors`, is switched to public, with its whole history.** No new repository,
  no squash, no rewrite.
- **The history is audited first**, and the switch waits on a clean audit: a secret scan of every commit, and a read of
  the documents for anything unpublishable (feature 0013 R1).
- **If the audit finds something**, the switch waits. A secret found is revoked first, whatever else happens. What to
  do about the history is then decided for that finding, in an ADR that supersedes this one.
- **Forking is enabled** when it goes public, because the supervisors are extended by forking (ADR-0006). A public
  repository can always be forked: the switch to public is what enables it, and GitHub refuses the setting for one.

## Consequences

- Issue and pull request links, release tags, the GHCR images and the private fork's `upstream` keep working. The
  private fork merges from upstream as it does today.
- The ADRs and specs keep their history, which is the record of why the supervisors are as they are.
- Everything ever committed here becomes readable, so the audit has to cover every commit, not only `main`'s tree.
- Going back is not possible: a clone made while public keeps what it has.

## Alternatives Considered

- **A new public repository with one squashed commit** — nothing in the history to audit, but the private fork's
  `upstream` merges break, the release tags and images would have to be made again, and the ADRs and specs lose their
  history.
- **Keep this repository but rewrite the history** to remove what the audit finds, before switching — every commit id
  changes, which breaks the private fork's merges. Kept as the fallback for a finding, not the plan.
