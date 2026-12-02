# ADR-0018: A supervisor reports its build digest, and the platform labels it Official or Custom

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #12, #14   |
| Supersedes    | —          |
| Superseded by | —          |

## Context

The platform is to label a supervisor **Official** (released by `releases`, ADR-0016) or **Custom** (a fork's, or a
local build). The platform hears only what the running program sends; nothing it sends can prove what it is
(Principle 3): a signature is public, any secret in a public download is anyone's, and only hardware attestation can
vouch for running code. So the label is for people, and grants nothing. A fork carries this repository's tags, so a
version alone would label an honest fork's build Official.

## Decision

- **The host report gains `build`**: the SHA-256 of the supervisor's own executable (`Environment.ProcessPath`),
  lower-case hex, computed once at start. Optional (ADR-0011); omitted if the file can't be read.
- **The supervisor index lists each archive's `executable_sha256`** (ADR-0016), the digest of `cogito-supervisor` in it.
- **The platform labels a supervisor Official** when its kind, reported `version` and `build` match a release in the
  index for that variant and the supervisor's runtime identifier; **Custom** otherwise, including when it reports no
  `build`. The label is shown, and nothing else depends on it.

## Consequences

- An honest fork, a local build, or an official version rebuilt from source shows as Custom.
- A dishonest fork can report an official digest and show as Official, to its own owner, about its own supervisor;
  nothing is gained by it.
- The platform's side (reading the index, matching, showing the label) is cogito2's work.

## Alternatives Considered

- **Kind and version only** — nothing new to report, but honest forks built from a tagged commit show as Official.
- **A signature or secret in the build** — a signature is public and replayable, and a secret in a public download is
  anyone's.
- **Hardware attestation** — proves what runs, but needs a TPM or confidential computing that `local` machines don't
  have.
