# ADR-0081: Contributions come in under MIT, with no CLA or sign-off

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-14 |
| Issue         | #13        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

Once public (ADR-0080), anyone can open an issue or a pull request. `CONTRIBUTING.md` has to say on what terms a
contribution is taken. The repository is MIT, and Cogito's own providers live in a private fork that merges from here
(ADR-0006), which MIT already permits.

## Decision

- **Pull requests are welcome, and a contribution is licensed under MIT, as the repository is** (inbound = outbound,
  which GitHub's terms of service already provide for a public repository). No contributor licence agreement, no
  `Signed-off-by` line, no check enforcing either.
- **`CONTRIBUTING.md` says so**, and sends a contributor through this repository's methodology: an issue first, refined
  to a Ready spec before a change of substance (`docs/methodology/README.md`), commits prefixed with the issue number.

## Consequences

- The least friction for a contributor: nothing to sign and no extra check to fail.
- Contributed code can't be relicensed without its authors. Nothing calls for that: the private fork and anyone else
  may already use, change and keep private what MIT covers.
- Whether a contributor had the right to contribute rests on GitHub's terms, not on a statement per commit.

## Alternatives Considered

- **A Developer Certificate of Origin sign-off on every commit**, checked by a workflow or app — an explicit statement
  of the right to contribute, for a little friction and one more check that fails for the wrong reason.
- **Issues only, no outside pull requests, for now** — full control of the code, against the epic's narrative that
  anyone can contribute.
- **A CLA** — allows relicensing, which nothing needs, at the most friction and with a CLA service to run.
