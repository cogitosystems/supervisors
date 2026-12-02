# ADR-0017: The installer is written here and published by the releases repository

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #12, #14   |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A machine variant reaches a machine by a downloaded archive and `sudo ./supervisor.sh install`, or by a one-line
installer (epic notes E10). Official archives are published by `releases` (ADR-0016) and signed with the bundle key
(ADR-0015). This repository is to be public, and is extended by forking (ADR-0006).

## Decision

- **`install/install.sh` is written here**: POSIX `sh`, needing only `curl`, `tar`, `openssl` and `sha256sum`.

  ```
  curl -fsSL https://downloads.cogito2.ai/supervisor/install.sh | sudo sh -s -- --key <connection key> [--version <v>] [--data <folder>]
  ```

  It reads `supervisor/index.json`, picks the `local` release named, or the latest, for this machine's rid; downloads
  the archive; checks its SHA-256 against the index, and `SHA256SUMS.sig` and `SHA256SUMS` against **the bundle
  public keys written into the script** (not the `bundle.pem` beside the archive, which comes from the same host);
  extracts it to `/opt/cogito-supervisor/<version>/`; and runs its `supervisor.sh install` with the arguments it was
  given. It fails before installing anything if a check fails, naming it.
- **It's shipped in this repository's inputs** (ADR-0014), as `install-<v>.sh`, and **published by `releases`** at
  `supervisor/install.sh` (replaced with each `local` release, as the index is) and
  `supervisor/local/<version>/install.sh` (never replaced).
- **Its keys are the bundle keys** (`Cogito.Supervisor.Bundles`, ADR-0007), written into it by the build from the same
  list, so a key change here changes both.
- **Tested here** against a stand-in download host.

## Consequences

- A fork reads and adapts the installer it ships, pointed at its own host and keys.
- The script is the trust anchor of a one-line install: whoever can replace `supervisor/install.sh` can install
  anything. Only the releases pipeline can write the host (cogito2 ADR-0452).
- The connection key is an argument, as `install --key` takes it today; it's single-use (an enrolment token).

## Alternatives Considered

- **Written in `releases`** — beside the index it reads, but private: a fork can't see or adapt it, and it's tested away
  from what it installs.
- **No installer** — three commands and a check by hand for every install.
