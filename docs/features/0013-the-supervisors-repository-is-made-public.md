# Feature 0013: The supervisors repository is made public

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #13   |
| ADRs   | ADR-0080, ADR-0081, ADR-0082, ADR-0083, ADR-0084 |

## Narrative

> As the owner of Cogito²
> In order that anyone can read, build and contribute to the supervisors
> I want this repository made public under MIT, once nothing in it is private

## Problem

The repository is private and has no licence, so nobody outside Cogito can read, build or fork it, which
the epic (#11) and the extension model (ADR-0006: supervisors are extended by forking) both assume. Its last private
dependency (`Cogito.Extensions.Secrets` from the private feed) went with #1, and the first releases from here went with
#12 and #14, so the order the issue sets is met.

## Grounding (2026-12-14)

What the repository is, against the gate the issue sets.

**Already met**

- **No private package or feed.** `NuGet.config` clears every source and maps everything to nuget.org. No
  `Cogito.Extensions.*` reference remains in a project, props or targets file.
- **No secret a public workflow can reach.** The repository has no Actions secrets, variables or environments.
  `build.yml` uses only `github.token`; it runs on `push` and `pull_request` (never `pull_request_target`), with
  `contents: read` by default. Its publishing jobs (`inputs`, `images`) are guarded to tags on this repository, so a
  pull request from a fork publishes nothing.
- **Container images are already public.** `supervisor-aws`, `supervisor-azure` and `supervisor-gcp` on GHCR are public
  and linked to this repository.
- **One author** in the history (151 commits).

**Not met**

- **No `LICENSE`.** No licence anywhere: not in `README.md`, not in `Directory.Build.props`, no source file headers
  (337 `.cs` files, none with a header).
- **No `CONTRIBUTING`, no `CODEOWNERS`.**
- **Forking is disabled** (`allow_forking: false`). The extension model is forking, so this must be on.
- **`main` is unprotected.** A ruleset `default` (no deletion, no force push) exists, `enforcement: disabled`.
- **Security features are off**: secret scanning, push protection, Dependabot security updates. Secret scanning is free
  only once the repository is public.
- **Wiki and Projects are on**, unused.
- **The history has not been audited.** A rough search of every patch for private keys, cloud access keys and GitHub
  tokens finds only placeholder text (`Password=<token>`, in a since-removed note on the private feed).
- **Documents still describe a private repository**:
  - `docs/methodology/Refinement.md` (*Inputs*: the code lives in cogito2 until #4 lands);
  - `docs/product/Principles.md` 7 (today's exception: `Cogito.Extensions.Secrets`, removed by #1);
  - `docs/methodology/DefinitionOfReady.md` (*Private dependencies named*: as it does `Cogito.Extensions.Secrets`);
  - `.claude/skills/refine/SKILL.md` guardrail (a private dependency allowed while private).
  `CLAUDE.md` and the skill's *Ground it* step were brought up to date on this branch.

**Around it**

- The private fork `cogitosystems/supervisors-internal` tracks this repository as `upstream` by URL (not a GitHub
  fork), so it is unaffected by the switch, and keeps working whatever the visibility.
- The releases repository reads this repository's releases with `INPUTS_READ_TOKEN`. Once public, it needs no token to
  read this repository's releases; it may still need one for cogito2's harness inputs.

## Approach

**This repository is switched to public with its whole history, after an audit, and forking is enabled**
(ADR-0080). A new squashed repository, or a rewritten history, would break the private fork's `upstream` merges, the
release tags and the GHCR images' links.

Contributions come in under MIT, with no CLA or sign-off; `CONTRIBUTING.md` sends a contributor through the
methodology (ADR-0081).

The licence is stated once: `LICENSE` at the root, linked from `README.md`; no header in each file (ADR-0082). Its copyright line is `Copyright (c) 2026 Cogito Systems AG`: the owner, with
contributions under MIT by ADR-0081.

`main` changes by pull request with `x64` and `arm64` green; release tags can't be moved or deleted; `CODEOWNERS` names
the maintainer (ADR-0083).

Vulnerabilities are reported privately through GitHub, and secret scanning, push protection and Dependabot are on
(ADR-0084).

## Acceptance Signals

- Someone with no access to Cogito opens `https://github.com/cogitosystems/supervisors`, reads the code under MIT, forks
  it, and builds and tests it with `./build.sh` from a clean clone, restoring from nuget.org alone.
- They open a pull request from their fork: CI runs both jobs (after the maintainer approves a first-time contributor's
  run), with a read-only token and no secret, publishes nothing, and asks the maintainer for a review.
- They find how to report a vulnerability privately, and their report arrives as a draft advisory, not an issue.
- Cogito's private fork merges from `upstream` as before, and the next release is composed by the releases repository
  as before.

## Architectural Fit

The repository itself: its root files, its settings and the documents that describe how it is worked on. No project,
type or behaviour of a supervisor changes. It completes Principle 5 (*open source, with a private edge*) and Principle 7
(*this repository stands alone*), whose temporary exception (#1) is gone. ADR-0080 to ADR-0084.

## Compatibility

None. The protocol, the store and its key names, the command line and exit codes, provider kinds, the release tags and
the image names are unchanged. A connected supervisor never reaches this repository. The private fork tracks it by
URL, which public visibility doesn't change, and the releases repository reads its releases as before (its token still
works; it is no longer needed for this repository).

## Requirements

### Functional

- **R1 — The audit is clean before the switch** (ADR-0080). Every commit on every ref passes a secret scan; the tree's
  documents, the issues, pull requests and their comments, and the retained Actions run logs hold nothing
  unpublishable (no secret, private infrastructure's hostname, private package internals or customer name). A finding
  stops the switch: a secret is revoked first, and the history is decided in an ADR superseding ADR-0080.
- **R2 — The licence is stated** (ADR-0082). `LICENSE` holds the MIT licence, `Copyright (c) 2026 Cogito Systems AG`.
  `README.md` says the repository is MIT, and links `LICENSE`, `CONTRIBUTING.md` and `SECURITY.md`.
- **R3 — Contributing is written down** (ADR-0081). `CONTRIBUTING.md`: pull requests welcome, under MIT, with no CLA or
  sign-off; an issue first, refined to a Ready spec before a change of substance; commits prefixed with the issue
  number; `./build.sh` green before a pull request; a provider of one's own belongs in a fork (ADR-0006, the README's
  *Adding a provider*). `.github/CODEOWNERS` is `* @cameronfletcher`.
- **R4 — Vulnerabilities are reported privately** (ADR-0084). `SECURITY.md`: report through *Report a vulnerability*,
  never an issue; the latest release is supported; what a reporter can expect.
- **R5 — The documents describe a public repository.** Nothing current says the code lives elsewhere, or that a private
  package may be consumed while private: `docs/methodology/Refinement.md` (*Inputs*),
  `docs/methodology/DefinitionOfReady.md` (*Private dependencies named* becomes: none is added),
  `docs/product/Principles.md` 7 (no exception today), and the refine skill's guardrail. `CLAUDE.md` and the skill's
  *Ground it* step were done during refinement. Records of their time (`drafts/0011-epic-grounding.md`, earlier specs
  and ADRs) are left as they are.
- **R6 — The repository is switched and set** (ADR-0080, ADR-0083, ADR-0084), after R1 to R5 are on `main`:
  visibility public; forking allowed (which a public repository always is); wiki and projects off; the `default` ruleset enforced with pull requests and the
  `x64` and `arm64` checks required; a `releases` ruleset on `*.*.*` tags; private vulnerability reporting, secret
  scanning, push protection, Dependabot alerts and security updates on.

### Non-functional

- **Reliability** — Nothing a supervisor does changes. The switch is a setting, made once R1 is clean; the settings in
  R6 that need a public repository are made right after it.
- **Security** — No secret is in the repository or reachable by its workflows: `build.yml` uses `github.token` alone,
  read-only by default, on `push` and `pull_request` (never `pull_request_target`), and its publishing jobs are guarded
  to tags on this repository. A pull request from a fork gets a read-only token and no secret. A first-time
  contributor's workflow run waits for the maintainer's approval (GitHub's default for a public repository, kept).
  Push protection blocks a recognised secret before it lands.
- **Observability** — Secret scanning and Dependabot alerts appear on the repository's *Security* tab; a vulnerability
  report appears as a draft advisory.

## Acceptance Criteria

**R1 — the audit**

> Given every commit on every ref of the repository
> When the secret scan runs over the history
> Then it reports no finding, or each finding is shown to be a placeholder or test value and listed as such

> Given the scan finds a live secret
> When the audit is reviewed
> Then the switch does not happen, the secret is revoked, and an ADR superseding ADR-0080 decides the history (sad)

> Given the documents, issues, pull requests, comments and retained run logs
> When they are read for private hostnames, private package internals, customer names and secrets
> Then nothing is found, or what is found is removed (edited, or the run deleted) before the switch

**R2 to R5 — the files**

> Given the repository's root
> When someone opens it
> Then `LICENSE` is the MIT licence with `Copyright (c) 2026 Cogito Systems AG`, and `README.md` links it,
> `CONTRIBUTING.md` and `SECURITY.md`

> Given the current documents (`CLAUDE.md`, `docs/methodology/`, `docs/product/`, `.claude/skills/`)
> When they are searched for `until #4 lands`, `Cogito.Extensions.Secrets` as a dependency, and a private package
> allowed while private
> Then none says the code lives elsewhere or that a private package may be consumed

**R6 — the switch and its settings**

> Given the repository is public
> When someone without access clones it and runs `./build.sh`
> Then it restores from nuget.org alone, and builds and tests

> Given someone forks the repository and opens a pull request
> When its CI runs
> Then `x64` and `arm64` run with a read-only token and no secret, and `inputs` and `images` are skipped

> Given a direct push to `main`, a force push, or a pull request with a check failing
> When it is attempted
> Then GitHub refuses it (sad)

> Given a release tag `0.2.9`
> When anyone tries to delete it or move it
> Then GitHub refuses it (sad)

> Given a commit holding a recognised secret, such as a GitHub token
> When it is pushed
> Then push protection blocks it (sad)

> Given someone has found a vulnerability
> When they report it through *Report a vulnerability*
> Then it is a draft advisory only the maintainer sees, and no issue is opened (edge)

> Given Cogito's private fork tracks this repository as `upstream`
> When it fetches and merges after the switch
> Then it works as before, with no change to its remote (edge)

## Scope Boundaries

- **Not a supervisor change.** No code, protocol, store, command line, provider or image changes.
- **Not the private fork.** `cogitosystems/supervisors-internal` stays private and is not changed.
- **Not the releases repository.** Its `INPUTS_READ_TOKEN` keeps working; narrowing it now that this repository is
  public is the releases repository's choice, not needed here.
- **Not publishing packages.** Nothing is published as a package (ADR-0006).
- **Not a code of conduct, issue templates or discussions.** Added when contributions call for them.
- **Not a history rewrite.** Only if the audit finds something, by a later ADR.
- **Not rewriting records.** Earlier specs, ADRs and the epic's grounding keep what was true when written.

## Design

**Files** (one pull request, before the switch):

| File | Content |
|---|---|
| `LICENSE` | The MIT licence text, `Copyright (c) 2026 Cogito Systems AG` |
| `CONTRIBUTING.md` | R3 |
| `SECURITY.md` | R4 |
| `.github/CODEOWNERS` | `* @cameronfletcher` |
| `README.md` | A *Licence* section at the end: MIT, links to `LICENSE`, `CONTRIBUTING.md`, `SECURITY.md` |
| `docs/methodology/Refinement.md` | *Inputs*: the code is here; cogito2's ADRs are read in `../cogito2` |
| `docs/methodology/DefinitionOfReady.md` | *Private dependencies named* becomes: no private package or feed is added |
| `docs/product/Principles.md` | 7: exceptions are temporary, named, with an issue; none today |
| `.claude/skills/refine/SKILL.md` | The guardrail: no private package dependency |

**The audit** (R1): `gitleaks` from its official container image, at a pinned release, over every ref:

```sh
docker run --rm -v "$PWD:/repo" ghcr.io/gitleaks/gitleaks:<pinned> git /repo --log-opts="--all" --redact -v
```

Then a read of what the scan can't judge: `git log --all -p` searched for hostnames and names beyond the public ones
(`cogito2.ai`, `downloads.cogito2.ai`, `ghcr.io/cogitosystems`, the cloud providers' own); `gh issue list --state all`
and `gh pr list --state all` with their comments; and the retained Actions runs. The result goes in the pull request
for R2 to R5: what was checked, and what (if anything) was found.

**Settings** (R6), with `gh`, in this order, after the files are merged:

1. `gh repo edit cogitosystems/supervisors --visibility public --accept-visibility-change-consequences`
2. `gh repo edit cogitosystems/supervisors --enable-wiki=false --enable-projects=false` (not `--allow-forking`: GitHub
   refuses it for a public repository, which can always be forked; the switch to public turned `allow_forking` on)
3. `gh api -X PUT repos/cogitosystems/supervisors/rulesets/29098526`: enforcement `active`, rules `deletion`,
   `non_fast_forward`, `pull_request` (0 approvals) and `required_status_checks` (`x64`, `arm64`)
4. `gh api -X POST repos/cogitosystems/supervisors/rulesets`: `releases`, target `tag`, include `refs/tags/*.*.*`,
   rules `deletion` and `update`
5. `gh api -X PATCH repos/cogitosystems/supervisors` with `security_and_analysis` enabling `secret_scanning`,
   `secret_scanning_push_protection` and `dependabot_security_updates`; `PUT …/vulnerability-alerts`;
   `PUT …/private-vulnerability-reporting`

## Cross-Repository Work

None. cogito2 is untouched (ADR-0005). The releases repository and the private fork keep working unchanged.

## Implementation Plan

One session, two phases.

**Phase 1 — the pull request** (branch `13`):

1. Run the audit (R1) and record its result. Stop if it finds anything live.
2. Add `LICENSE`, `CONTRIBUTING.md`, `SECURITY.md`, `.github/CODEOWNERS`.
3. `README.md`: the *Licence* section.
4. The documents in R5.
5. `./build.sh` green; open the pull request with the audit's result; merge.

**Phase 2 — the switch** (the maintainer, after the merge): *Design*'s settings 1 to 5, then the manual checks in
*Testing Strategy*, recorded on #13.

## Testing Strategy

Nothing here is behaviour a suite can test; each scenario is checked by hand after the switch, and recorded on #13.

| Scenario | Layer | How |
|---|---|---|
| The audit | Manual | The commands in *Design*; the result in the pull request |
| The files and documents | Manual | Read on GitHub; `git grep` for the phrases in R5 |
| A clean build without access | Manual | In a container with no credentials: `git clone`, `./build.sh test` |
| A fork's pull request | Manual | From a second account: a trivial pull request; CI runs `x64` and `arm64`, skips publishing |
| `main` refuses a direct push | Manual | `git push origin HEAD:main` with a trivial commit: refused |
| A release tag can't move | Manual | `git push --force origin <commit>:refs/tags/0.2.9`, and `--delete`: both refused |
| Push protection | Manual | On a throwaway branch, a commit holding a GitHub test token: the push is blocked |
| Private reporting | Manual | *Security* → *Report a vulnerability* is offered |
| The private fork | Manual | In `supervisors-internal`: `git fetch upstream` and a merge |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| The audit (R1) | Maintainer, with Claude | Done 2026-12-14: clean (#69) |
| Switch visibility and settings (R6) | Maintainer (repository admin) | Done 2026-12-14: verified through the API |
| Manual checks after the switch | Maintainer | Partly: see *Verification* |

## Verification (2026-12-14)

Read back through the API after the switch:

- `visibility: public`, `allow_forking: true`, `has_wiki: false`, `has_projects: false`; the repository, its `main`
  and its licence (`MIT`) read without credentials.
- Ruleset `default`: `active` on `~DEFAULT_BRANCH`, no bypass actors, rules `deletion`, `non_fast_forward`,
  `pull_request` (0 approvals) and `required_status_checks` (`x64`, `arm64`). GitHub added
  `require_extra_approval_for_unattributed_changes: true` to the pull request rule, which with no approval required
  changes nothing.
- Ruleset `releases`: `active` on `refs/tags/*.*.*`, no bypass actors, rules `deletion` and `update`.
- Secret scanning, push protection, Dependabot alerts and security updates, and private vulnerability reporting: on.
- `main`'s CI on the merge of #69: green.

Not run: a fork's pull request, a refused direct push to `main`, a refused tag move, push protection blocking a test
token, a clean build in a container without credentials, and the private fork's `git fetch upstream`. The settings
that make them hold are verified above; each can be run when next convenient.

## Open Questions

None.

## References

- #13, #11 (epic), #1, #4, #12, #14
- ADR-0004, ADR-0005, ADR-0006, ADR-0014, ADR-0025, ADR-0080, ADR-0081, ADR-0082, ADR-0083, ADR-0084
