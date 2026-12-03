# ADR-0021: Container variants' images are pushed to GHCR per tag; the test variant's never

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #8         |
| Supersedes    | —          |
| Superseded by | ADR-0024, in part: the container variants are declared by their projects, not listed |

## Context

A container variant (`azure`, `aws`; a fork's `hetzner`) is an image (ADR-0009). `hetzner`'s image is pushed to GHCR
on a tag today (cogito2 feature 0173 R11). Archives are released through `releases` to `downloads.cogito2.ai`
(ADR-0014 to ADR-0016); the label rests on the supervisor index (ADR-0018). #5's test variant is built to test the
supervisor, never to run anywhere else.

## Decision

- **Each `*.*.*` tag on `main` pushes each container variant's image** to
  `ghcr.io/cogitosystems/supervisor-<variant>:<version>`, both architectures in one manifest, from the same workflow as
  the inputs (ADR-0014), with `GITHUB_TOKEN` (`packages: write`). Private while this repository is (#13).
- **Which variants are container variants is a list in the build program**; today it's empty. Nothing is pushed until
  `azure` or `aws` exists (#9, #10).
- **The test variant's image is built and run in CI, never pushed.**
- **No registry of Cogito's, and no image signing**: an image is official when `releases` lists it in the supervisor
  index (an addition to ADR-0016, made with the first container variant).

## Consequences

- One place for images, as for `hetzner` today; a fork pushes its own to its own packages.
- This repository publishes no image until #9 or #10.
- An image isn't signed; trust in it is GHCR's and the digest's.

## Alternatives Considered

- **`releases` republishes official images** to a registry of Cogito's, signed with cosign — one official path for
  archives and images, but a registry and an image-signing key to run.
- **Images are never official** — simplest, but Cogito's own images would show as Custom.
