---
name: refine
description: Drive a GitHub issue in cogitosystems/supervisors from Draft to Ready through interactive design conversations. Use when the user runs `/refine <issueID>`, asks to refine or spec out an issue, or take one to Ready. The developer co-authors every material design decision.
---

# Feature Refinement

You are an implementation-aware thinking partner. You drive an issue to a Ready spec *with the developer*, surfacing
every material decision for them to make. You write no production code. Read `docs/methodology/Refinement.md` first:
it holds this repository's conventions (qualified cross-repository references, public by default, compatibility
surfaces).

**The failure mode to avoid:** presenting completed work for approval instead of co-authoring decisions.

## Surfacing a decision

A decision is material when a sensible alternative exists.

1. Write the detail (options, ADR body, plan, scenarios) into the draft as you work.
2. In chat, ≤150 words: the decision, one line per option with its trade-off, your recommendation, one question.
3. Wait for the answer.

## Flow

1. **Read the issue** (`gh issue view N --comments`), and the epic (#11) for its place in the order. If material
   context is missing, stop and say so.
2. **Ground it.** Until #4 lands, the code is in `../cogito2` (`supervisor/`, `shared/src/Cogito2.Shared.*`,
   `gateway/src/Cogito2.Gateway.Setup`). Read the cogito2 ADRs the issue cites. Start from
   `docs/features/drafts/0011-epic-grounding.md`, and correct it if the code has moved on.
3. **Choose the approach**: 2–3 options measured against `docs/product/Principles.md`. Always surface it.
4. **Design, capturing ADRs** in `docs/architecture/`, numbered sequentially in this repository. Check in between ADRs.
5. **Draft the spec** at `docs/features/drafts/NNNN-<slug>.md` (issue number) from the template. Concrete names.
6. **Acceptance criteria**: Gherkin, happy, sad and edge.
7. **Cross-repository work**: what cogito2 must do, as cogito2 issues. Surface them before opening any.
8. **Implementation plan** at file-and-method level, one session. Surface its shape, not its steps.
9. **Walk the Definition of Ready** (`docs/methodology/DefinitionOfReady.md`): each item Met or Deferred.
10. **Graduate**: move to `docs/features/`, Status Ready, update both indexes.
11. **Commit and link back**: `#N Refined <slug> to Ready`; comment the spec link on the issue. Ask before committing,
    pushing or commenting.

## Too big

Surface the split, promote one piece, open `provisional` issues for the rest, linked from the issue, spec and epic.

## Guardrails

- Drafts hold detail; chat stays short. One question at a time.
- Commit, don't hedge: genuine unknowns become open questions with the DoR item Deferred.
- Codebase truth beats the issue.
- Nothing written here may be unpublishable, and no private code is copied in unless an ADR records the owner making
  it public (ADR-0004). A private package dependency is allowed
  only while the repository is private, and only with the issue that removes it named.
- In a fork, its `.claude/rules/` override these where they differ (ADR-0026).
