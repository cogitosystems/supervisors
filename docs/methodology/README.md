# Methodology

How work on the supervisors gets from an issue to a specification ready to implement. It follows cogito2's
methodology, trimmed to this repository.

| Stage | Driven by | Output |
|---|---|---|
| 1: Problem space | the issue, written by a person or with Claude Code | A GitHub issue: narrative, problem, technical notes |
| 2: Refinement | [Refinement](Refinement.md), `/refine <issue>` | A Ready spec in `docs/features/` and its ADRs in `docs/architecture/` |
| 3: Implementation | the Ready spec | Code and tests; the spec's Status becomes Complete |

- **[Refinement](Refinement.md)** — Stage 2: inputs, outputs and the conventions specific to this repository.
- **[Definition of Ready](DefinitionOfReady.md)** — the gates a spec passes before it leaves `drafts/`.

Refinement produces specifications, not production code. Implementation is a separate session, driven by the spec.
