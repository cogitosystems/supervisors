# Refinement

Stage 2 of the [methodology](README.md): take a GitHub issue in `cogitosystems/supervisors`, ground it in the code, make
its design decisions **with the developer**, and produce a feature spec that passes the
[Definition of Ready](DefinitionOfReady.md). The `refine` skill (`.claude/skills/refine/SKILL.md`) drives it; start a
session with `/refine <issue>`.

## Inputs

- **The issue** (`gh issue view N --comments`). Its technical notes are open considerations, not commitments.
- **The code.** Until [#4](https://github.com/cogitosystems/supervisors/issues/4) lands, the supervisor's code still
  lives in `cogitosystems/cogito2` (`supervisor/`, `shared/src/Cogito2.Shared.*`, `gateway/src/Cogito2.Gateway.Setup`),
  so ground there. Codebase truth beats the issue.
- **[Principles](../product/Principles.md)** and the **[Ubiquitous Language](../product/UbiquitousLanguage.md)**.
- **cogito2's ADRs and features** that the issue cites. Read them; don't copy them here (see *Public by default*).
- **The templates:** [feature](../features/0000-feature-template.md), [ADR](../architecture/0000-adr-template.md).

## Outputs

- ADRs at `docs/architecture/NNNN-<slug>.md`, **numbered sequentially in this repository in the order they are
  written**, not by issue number.
- A spec at `docs/features/drafts/NNNN-<slug>.md` (`NNNN` = the issue number, zero-padded), graduated to
  `docs/features/` when Ready, and listed in [the index](../features/README.md).
- For work that has to happen in cogito2: an issue there, linked from the spec's *Cross-repository work*. A spec here
  never plans changes to cogito2's code; it names what it needs from cogito2 and the issue that delivers it.
- Commit `#N Refined <slug> to Ready`, and a comment on the issue linking the spec.

## Conventions

- **References across repositories are qualified.** This repository has ADRs of its own, so a cogito2 decision is
  written `cogito2 ADR-0474` and a cogito2 issue `cogitosystems/cogito2#257`. A bare `ADR-0001` or `#1` means this
  repository.
- **Public by default.** This repository is to be public under MIT. A spec or ADR here says nothing that cannot be
  published: no secrets, hostnames of private infrastructure, private package internals or customer names. Citing a
  cogito2 ADR by number is fine; quoting its private detail is not.
- **Compatibility surfaces are named.** The supervisor protocol, the stored data a supervisor keeps (its store and the
  key names in it), its command line and exit codes, and provider kinds are all stored or relied on elsewhere. A spec
  that touches one says so in its *Compatibility* section.
- **A fork's rules win.** In a fork, the fork's own rules in `.claude/rules/` override these conventions and
  `CLAUDE.md` where they differ (ADR-0026). This repository adds no file to `.claude/rules/`.

## When the feature is too big

Identify the natural split, surface it to the developer, promote one piece to Ready, and open `provisional`-labelled
issues for the rest, linked from the original issue, the Ready spec and the epic (#11).
