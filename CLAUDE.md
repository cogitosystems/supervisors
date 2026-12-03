# CLAUDE.md

This repository is to hold Cogito²'s supervisors, open source under MIT (epic #11). Until #4 lands, the code still
lives in `cogitosystems/cogito2` (`supervisor/`, `shared/src/Cogito2.Shared.*`), checked out beside this one at
`../cogito2`.

In a fork, the fork's own rules in `.claude/rules/` override this file and `docs/methodology/` where they differ
(ADR-0026). This repository adds no file to `.claude/rules/`.

## Feature methodology

Work goes issue → refinement → Ready spec → implementation (`docs/methodology/README.md`).

- **"Refine issue #N"** → invoke the `refine` skill (`/refine N`). Read `docs/methodology/Refinement.md` first.
- ADRs: `docs/architecture/NNNN-<slug>.md`, **numbered sequentially in this repository**. Specs:
  `docs/features/drafts/NNNN-<slug>.md`, **numbered by issue**, graduating to `docs/features/` when Ready.
- **Qualify cross-repository references**: `cogito2 ADR-0474`, `cogitosystems/cogito2#257`. Bare `ADR-NNNN` and `#N`
  mean this repository.
- **Public by default**: nothing written here may be unpublishable, and no private code is copied in unless an ADR
  says the owner has made it public (ADR-0004: the secret store). While the
  repository is private it may consume private packages (`Cogito.Extensions.Secrets` from the private feed), but every
  one must be removed before it goes public.
- Refinement produces specs, not production code.
- Commits are prefixed with the issue number: `#N Refined <slug> to Ready`.
