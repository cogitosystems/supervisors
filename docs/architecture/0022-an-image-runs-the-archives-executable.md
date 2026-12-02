# ADR-0022: An image runs the archive's executable

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #8         |
| Supersedes    | —          |
| Superseded by | —          |

## Context

The label (ADR-0018) compares a supervisor's reported `build`, the SHA-256 of `Environment.ProcessPath`, with the
supervisor index's `executable_sha256`. `hetzner`'s image runs `dotnet Supervisor.Host.dll` (cogito2 feature 0173), so
its process path is `dotnet`, the same in every image. A variant's archive executable is self-contained and single-file
(#4 R4, #3).

## Decision

- **A container variant's image runs the same self-contained, single-file `cogito-supervisor` its archive would carry**
  for the rid, published by the same build step, on `mcr.microsoft.com/dotnet/runtime-deps:10.0-noble-chiseled`.
- **Its `build` is that file's digest**, so the index's `executable_sha256` labels an image and an archive of one
  variant, version and rid alike. The index needs nothing image-specific for the label; listing official images is for
  people (ADR-0021).

## Consequences

- One way of publishing a variant's executable, wherever it runs.
- The image's application layer is the whole runtime (tens of MB), not shared with other .NET images' layers.
- A fork's `hetzner` image moves from framework-dependent to this, and its label works.

## Alternatives Considered

- **Framework-dependent, as `hetzner`'s** — smaller, shared layers, but `build` would have to hash the entry assembly,
  and the index list image digests separately.
