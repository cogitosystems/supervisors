# ADR-0025: Only this repository's tags publish; a fork publishes its own variants from a workflow of its own

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-03 |
| Issue         | #17        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

`build.yml` publishes on every `*.*.*` tag on `main`: `inputs` makes a release of the tag for the releases repository
(ADR-0014), and `images` pushes each container variant to `ghcr.io/<owner>/supervisor-<variant>` (ADR-0021). A fork
carries the workflow. Cogito's private repository is in the same organisation as this one (ADR-0006), so its tag would
make a release meant for no one and push this repository's image names, for the container variants it merged from here
(`azure`, `aws`) as much as for its own. Guarding the job doesn't settle it: a fork publishes from a workflow of its
own, and if that runs `images-push`, which pushes every container variant the build finds, it pushes this repository's
variants into this repository's packages, at a version from the fork's own tags, so it can overwrite an official tag
(`1.0.0`). Supervisors are extended by forking, so a fork must publish its own variants, and only those, without
editing this repository's workflow.

## Decision

- **`inputs` and `images` run only in this repository**: their `if` also requires
  `github.repository == 'cogitosystems/supervisors'`. In a fork, `x64` and `arm64` build and test unchanged, and the two
  publish jobs are skipped.
- **A fork publishes from a workflow file of its own**, calling the same build targets (ADR-0003).
- **`images-push` takes an optional `--variant <project>`**, as `image` does, repeatable: given, it pushes only those,
  refusing an unknown or non-container project before any image is built, naming the ones it knows; without it, every
  container variant found, as this repository's `images` job does. A fork's workflow names its own. The image name is
  unchanged: `ghcr.io/<owner>/supervisor-<variant>:<version>`.
- **ADR-0021's "each tag pushes each container variant's image" stays true for this repository**: its `images` job
  passes no `--variant`.

## Consequences

- A fork's tag publishes nothing unless the fork's own workflow says so, and it then pushes only what it names, to its
  owner's packages.
- The check names this repository, so a rename or transfer edits it, as it would the installer's source.
- A fork that wants this repository's whole release process (inputs for a releases repository of its own) writes that
  workflow itself; nothing here is shared as a reusable workflow.

## Alternatives Considered

- **An opt-in repository variable** — a fork could reuse this workflow, but a same-organisation fork would push every
  merged container variant under this repository's names, and the setting doesn't travel with the code.
- **GHCR's package permissions** — a push to an image another repository owns is refused, but not the first push of a
  new one, and the release is still made.
- **Images named by repository** (`ghcr.io/<owner>/<repository>/supervisor-<variant>`) — no collision and no option,
  but longer names, and `hetzner`'s image moves.
