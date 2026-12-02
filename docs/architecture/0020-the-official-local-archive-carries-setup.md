# ADR-0020: The official `local` archive carries Setup, added by the releases repository

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #7         |
| Supersedes    | cogito2 ADR-0340's first bullet, for this repository |
| Superseded by | —          |

## Context

`local` reaches root only through the launcher, `/usr/local/sbin/cogito-gateway-setup`, which `install` places (cogito2
ADR-0340), and from then on each installed bundle's Setup replaces (cogito2 ADR-0282's chain). Setup is cogito2's,
built with the gateway and versioned by cogito2's tag; the same Setup is in every bundle of a gateway version, and in
that version's gateway inputs (cogito2 ADR-0458). This repository's archives carry no Setup (#4 D6). Someone building a
supervisor of their own can place a launcher themselves.

## Decision

- **The official `local` archive carries `setup/Cogito2.Gateway.Setup`.** `releases` adds it when it composes a `local`
  release (ADR-0016), from the gateway inputs of a gateway version the release pins:
  `supervisors/local/release.json` gains `"setup": { "gateway": "<version>" }`. Covered by the archive's `SHA256SUMS`
  and signature (ADR-0015).
- **`install` places it as the launcher** as cogito2 ADR-0340 has it: only when there's none, since one already there
  was placed by an installed bundle, which outranks the archive.
- **An archive without it** (this repository's own, a fork's, a local build's): `install` refuses, saying the archive
  carries no Setup and the launcher must be placed by hand at `/usr/local/sbin/cogito-gateway-setup`, unless one is
  there already.
- **`releases` checks the pinned Setup can install the releases it's meant to**: its bundle keys include the signing
  key (releases ADR-0004 already checks that of every gateway input).

## Consequences

- No download at install; the official archive is all a first install needs.
- The Setup in the archive matters for the first bundle only. A newer Setup is taken by raising the pin, a new
  supervisor release.
- A supervisor release has two parts, the supervisor and the Setup it carries; its version is still the supervisor's
  (ADR-0016), and a new Setup alone needs a new supervisor tag.

## Alternatives Considered

- **`install` fetches Setup from the current harness release**, checking it with `Cogito.Supervisor.Bundles` — works for
  any archive, but downloads a whole bundle for one file, at install, for something only official archives need.
