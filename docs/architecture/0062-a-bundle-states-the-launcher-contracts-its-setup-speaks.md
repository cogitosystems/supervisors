# ADR-0062: A bundle states the launcher contracts its Setup speaks, and a supervisor refuses one it can't drive

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-06 |
| Issue         | #40        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A supervisor learns that a Setup doesn't speak its launcher contract only when a target fails: an unknown target
(exit `2`), or, as with local 0.1.0, an `install` that fails. With no Setup in the supervisor archive
(cogitosystems/releases ADR-0008), a harness release reaches every supervisor, so a Setup that breaks the contract must
be refused by name before it is driven. The supervisor already holds the bundle before it runs anything: downloaded,
its SHA-256 checked against the assignment (ADR-0019).

## Decision

**A bundle's `manifest.json` gains `launcher`: the launcher contract versions its Setup speaks, one per major
(`["2.5"]`). A supervisor reads it from the bundle before running the launcher, and fails the action, naming the
release and both contracts, when no entry shares its own major. Launcher contract `2.5`.**

- **The field** is written by cogito2's build (cogitosystems/cogito2#289), a list of `MAJOR.MINOR` strings. A Setup
  speaking two majors (keeping supervisors working through a break) lists both.
- **The supervisor reads it where it holds the bundle.** `local`'s `AssignmentBundles` reads `manifest.json` from the
  downloaded `.tar.gz` (nothing else extracted, nothing run) into `Bundle.LauncherContracts`; `SetupActions` checks it
  before `install` or `upgrade`, for any provider whose bundle source fills it. `azure` and `aws` fetch the bundle on
  the VM and never hold it (`VmBundles`), so they leave it unknown, and are unchanged by this issue. A list with no entry of its major
  (`2`) fails the action: `Harness release 1.4.0's Setup speaks launcher contract 3.0, and this supervisor speaks 2.5:
  a supervisor release that speaks 3 installs it.`
- **No field** (every bundle released before it): the action goes ahead as today, and Setup's own refusals stand. Its
  minor isn't known, so nothing is refused on it.
- **A lower minor of the same major** is driven as today: each target added in a minor already fails by name on a
  Setup before it (`launcher.md`).
- **The `local` launcher checks the same** after verifying a bundle (ADR-0061), refusing (`2`) with the same words: it
  is what root runs, and a second line costs one comparison. It is built from the same constant.
- **`2.5` is additive**: a bundle without the field is read as before, and a Setup ignores what it doesn't write.
  `protocol/versions.json`'s `launcher` becomes `2.5` (ADR-0042).

## Consequences

- A contract break reaches no supervisor that can't drive it: the action fails by name, and the harness keeps the
  version it has.
- cogito2 records the contracts its Setup speaks in its build, from the same source its Setup checks itself against.
- Until a harness release carries the field, nothing is checked; the first check is as good as the first release with
  it.

## Alternatives Considered

- **Only the launcher checks**: one place, but its refusal reaches the supervisor as an exit `2` whose line it must
  recognise, after the supervisor has decided to act.
- **`azure` and `aws` read it too**, their fetch script printing the manifest: additive, and left for when their
  launcher is changed; today a gateway's Setup is their launcher, and it runs the bundle it is given.
- **A Setup target that says its contract**: no manifest change, but a program is run to learn whether it may be run,
  and cogito2 still adds the target.
- **Refusing a bundle without the field**: certain, but every harness release so far would be refused until cogito2
  ships it.
