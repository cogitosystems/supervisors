# Architecture Decision Records

Every material choice made in [refinement](../methodology/Refinement.md) is recorded here with the
[ADR template](0000-adr-template.md).

- **Numbered sequentially in this repository**, in the order they are written, not by issue number.
- **Superseded, not edited.** A revisited decision gets a new ADR; both link to each other.
- **cogito2's ADRs are cited qualified** (`cogito2 ADR-0474`). Where an ADR here replaces one of cogito2's for the
  supervisors, it says so in *Supersedes*, and cogito2 marks its own.

## Index

| # | Decision | Status | Issue |
|---|----------|--------|-------|
| [0001](0001-the-supervisors-start-here-standalone-without-hetzner-or-process.md) | The supervisors start here standalone, without `hetzner` or `process`; no dependency either way until settled | Accepted | #4 |
| [0002](0002-the-code-arrives-as-a-fresh-import.md) | The code arrives as a fresh import, naming its cogito2 commit, without history | Accepted | #4 |
| [0003](0003-a-build-program-of-its-own.md) | A build program of its own (Bullseye, nuget.org only); CI runs its targets | Accepted | #4 |
