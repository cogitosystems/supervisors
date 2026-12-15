# ADR-0091: Only this repository's build gathers inputs, so a fork may version its own variants apart

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-15 |
| Issue         | #82        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

`build.yml`'s x64 job ran `./build.sh default inputs` in every repository. The `inputs` target gathers every variant and
refuses unless all are built at one version, since a tag's inputs are of one version (ADR-0014). A fork that adds
variants and versions them on a tag line of its own, with its own `MinVerTagPrefix`, builds them at a different version
from this repository's variants as soon as it tags one, and from then on its x64 job fails on every push and pull
request. In a fork the `inputs` job, the only reader of what the target writes, is already skipped (ADR-0025).

## Decision

- **The x64 job runs `default inputs` in this repository and `default` in a fork**, keyed on
  `github.repository == 'cogitosystems/supervisors'`, as ADR-0025's publishing jobs are.
- **The `inputs` target is unchanged**: it still refuses variants of more than one version. Here it runs on every push and
  pull request, so the refusal comes before a tag publishes anything.

## Consequences

- A fork whose variants are on a tag line of their own builds and tests green without editing this repository's files.
- A fork that publishes inputs of its own (ADR-0025) runs the target from its own workflow, and has its variants at one
  version there.
- The check names this repository, as ADR-0025's do, so a rename or transfer edits it.

## Alternatives Considered

- **The target gathers only the variants of this repository's version line** — the target would have to know which
  variants are a fork's, and a tag here could then leave a variant out unnoticed.
- **The target warns instead of refusing in a fork** — the build would pass on inputs no one reads; skipping it is
  simpler and says the same.
