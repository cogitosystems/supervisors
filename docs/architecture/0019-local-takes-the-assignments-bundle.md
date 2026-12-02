# ADR-0019: `local` takes the assignment's bundle

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #7         |
| Supersedes    | cogito2 ADR-0342, for this repository |
| Superseded by | —          |

## Context

`local` derives a bundle's address, `{releases}/download/{v}/gateway-{v}-{rid}.tar.gz` (cogito2 ADR-0342), a layout no
release has: releases are on `downloads.cogito2.ai` at `harness/<runtime>/<version>/<runtime>-<version>-<rid>.tar.gz`
(cogito2 ADR-0454). Every assignment already carries its release's bundles, `[{ rid, address, sha256 }]`, the address
resolved by the platform. cogito2 decides the same for its own providers (its draft ADR-0500).

## Decision

- **`local` takes the assignment's bundle** for this machine's runtime identifier, through `AssignmentBundles`, an
  `IBundleSource` in `Cogito.Supervisor.Providers.Local`.
- **It downloads it** to `<data>/bundles/` under a temporary name, renamed whole, as today, **and checks its SHA-256**
  against the assignment's before Setup is given it. Setup still checks its signature before anything in it runs
  (cogito2 ADR-0282).
- **The derived address goes**: `--releases`, `DefaultReleases` and the folder form.

## Consequences

- Whatever the platform hands out, `local` deploys: echo 1.0.0 today.
- `local` knows nothing of the download host's layout; the platform does (cogito2 ADR-0454).
- A machine offline from the download host can't deploy. Nothing replaces the folder form.

## Alternatives Considered

- **Keep deriving, with the download host's layout** — duplicates what the assignment says, and checks no SHA-256.
