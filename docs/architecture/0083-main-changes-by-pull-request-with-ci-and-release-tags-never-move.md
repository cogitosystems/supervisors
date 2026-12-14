# ADR-0083: `main` changes by pull request with CI green, and release tags never move

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-14 |
| Issue         | #13        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

Public (ADR-0080), anyone can open a pull request, and contributions are welcome (ADR-0081). `main` is unprotected: a
ruleset `default` (no deletion, no force push) exists but is disabled. A `*.*.*` tag on `main` publishes a release of
the tag's name, which is never changed (ADR-0014), but nothing stops the tag itself being moved or deleted. The
repository has one maintainer, and GitHub doesn't let an author approve their own pull request.

## Decision

- **The `default` ruleset is enforced on `main`**: no deletion, no force push, changes only through a pull request
  (no approval required), and the `build` workflow's `x64` and `arm64` jobs must pass.
- **A ruleset `releases` on tags `*.*.*`**: no deletion, no update. A wrong release is fixed by a new version, as
  ADR-0014 already has it.
- **No bypass actors.** The maintainer works through pull requests like anyone else.
- **`.github/CODEOWNERS` names the maintainer for everything** (`* @cameronfletcher`), so an outside pull request asks
  them for a review. Only those with write access can merge, so no approval is required for the protection to hold.

## Consequences

- Nothing reaches `main` without CI green on both architectures, the maintainer's own changes included.
- A release's tag and its release stay together for good, so the releases repository's inputs can't change under it.
- A second maintainer is a change to `CODEOWNERS`, and requiring an approval then is a change to this ruleset.
- The private fork is unaffected: it has its own rules.

## Alternatives Considered

- **Requiring a code owner's approval, with the maintainer as a bypass actor** — an outside pull request can't merge
  unapproved, but only those with write access can merge anyway, and the maintainer would bypass on every merge of
  their own.
- **Only the existing rules (no deletion, no force push)** — a direct push to `main` skips CI.
