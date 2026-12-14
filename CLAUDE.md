# CLAUDE.md

This repository holds Cogito²'s supervisors, open source under MIT (epic #11). It stands alone: it depends on no
other repository, and `cogitosystems/cogito2` does not depend on it (ADR-0005).

In a fork, the fork's own rules in `.claude/rules/` override this file and `docs/methodology/` where they differ
(ADR-0026). This repository adds no file to `.claude/rules/`.

## Feature methodology

Work goes issue → refinement → Ready spec → implementation (`docs/methodology/README.md`).

- **"Refine issue #N"** → invoke the `refine` skill (`/refine N`). Read `docs/methodology/Refinement.md` first.
- ADRs: `docs/architecture/NNNN-<slug>.md`, **numbered sequentially in this repository**. Specs:
  `docs/features/drafts/NNNN-<slug>.md`, **numbered by issue**, graduating to `docs/features/` when Ready.
- **Qualify cross-repository references**: `cogito2 ADR-0474`, `cogitosystems/cogito2#257`. Bare `ADR-NNNN` and `#N`
  mean this repository.
- **Public**: nothing written here may be unpublishable, and no private code is copied in unless an ADR says the
  owner has made it public (ADR-0004: the secret store). Restore from nuget.org only: no private package or feed.
- Refinement produces specs, not production code.
- Commits are prefixed with the issue number: `#N Refined <slug> to Ready`.
