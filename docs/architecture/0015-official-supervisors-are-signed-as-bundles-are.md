# ADR-0015: Official supervisors are signed as bundles are, with the bundle key

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #12, #14   |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A harness bundle is signed in `releases` by the bundle key (`bundle-1`, Bitwarden *Signing*; cogito2 ADR-0282,
ADR-0283; releases ADR-0004) and checked by Setup against the keys compiled into it. A supervisor has nothing on the
machine to check it before it runs: it's what installs Setup's launcher and runs harnesses. Whoever downloads it has
to check it: the installer, or a person.

## Decision

- **An official supervisor archive carries `SHA256SUMS`** over every file in it **and `SHA256SUMS.sig`**, an ECDSA
  P-256 / SHA-256 signature over `SHA256SUMS` (DER) **by the bundle key**, exactly as a bundle does.
- **`bundle.pem` is published beside each release**, as for harnesses; `releases` signs only with a key in the
  `bundle.pem` it checks against (releases ADR-0004).
- **It's checked by the installer**, and by hand with the same `openssl` steps the releases README gives for bundles.
- The archive this repository publishes (ADR-0014) is unsigned; `releases` adds the two files when it composes.

## Consequences

- One key to guard and rotate, one check to document.
- A supervisor archive given to Setup as a bundle is refused: it has no manifest (cogito2 ADR-0455).
- `Cogito.Supervisor.Bundles` (ADR-0007) can check an official supervisor archive too, if anything here ever needs to.

## Alternatives Considered

- **A supervisor key of its own** — separates the two purposes, at the cost of a second key to generate, rotate and
  publish, checked only by the installer.
