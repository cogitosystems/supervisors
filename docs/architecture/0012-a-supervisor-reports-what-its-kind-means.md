# ADR-0012: A supervisor reports what its kind means

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #2         |
| Supersedes    | cogito2 `ProviderKind.IsMachineBound` and `HoldsOneHarness` by name, once cogito2 adopts it |
| Superseded by | ADR-0029, in part: `holds_one_harness` |

## Context

A supervisor reports its kind at enrolment, and an environment adopts it (cogito2 ADR-0254), so that "a supervisor
someone writes for another provider needs no platform change". But the platform infers two behaviours from the kind's
name: `IsMachineBound` is `local` or `process` (one supervisor per environment, cogito2 ADR-0339; a catalogue of one
environment), and `HoldsOneHarness` is `local`. A fork's machine-bound variant (ADR-0006, ADR-0009) is then treated as a
cloud provider, and `process` renamed `debug` (cogitosystems/cogito2#259) loses its machine-boundness. The supervisor
already knows both: its provider's registration (#3).

## Decision

- **Enrolment carries two optional fields**: `machine_bound` and `holds_one_harness`, booleans, from the variant's
  `ProviderRegistration` (`MachineBound`, and a new `HoldsOneHarness`, false by default).
- **An environment adopts them with its kind**, from its first enrolling supervisor, and they never change after; a
  supervisor whose kind matches but whose reported behaviour doesn't is refused as a kind mismatch
  (`urn:cogito2:supervisor:kind`).
- **A supervisor that sends neither is read as today**, by the kind's name, so supervisors already deployed keep
  working. The fields are additive (ADR-0011).
- `local` reports `machine_bound: true`, `holds_one_harness: true`.

## Consequences

- A fork's variant, and `debug`, get the right behaviour without a platform change.
- **cogito2 has work to do**: accept and store the fields at enrolment, adopt them on the environment, and read them in
  place of the names. It's tracked by a cogito2 issue linked from #2's spec. Until it's done, the platform ignores the
  fields (readers ignore what they don't know), and names decide as today.
- `ProviderRegistration` (#3) gains `HoldsOneHarness`.

## Alternatives Considered

- **Report machine-boundness only, and derive one harness from it** — fewer fields, but wrong for `debug`, which is
  machine-bound and holds several harnesses.
- **The platform keeps its list of names** — no protocol change, but every machine-bound variant needs a platform
  change.
