# ADR-0016: A supervisor release is the supervisor's version, published beside the harnesses

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #12, #14   |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A harness release has a version of its own because it composes parts (cogito2 ADR-0453). A supervisor release has
one part: this repository's build of a variant, versioned by its tag (ADR-0014). The program reports its version in
every heartbeat (`HostReport.Version`), and the label (#14) matches it against what was released.

## Decision

- **A supervisor release's version is the supervisor's**: this repository's tag. `releases` pins each variant in
  `supervisors/<variant>/release.json` (`{ "version": "1.2.0" }`) with `notes/<version>.md`, and a release is a pull
  request there raising it.
- **Published beside the harnesses**, reconciled with an index as they are (releases ADR-0003), create-once:

  ```
  https://downloads.cogito2.ai/supervisor/index.json
  https://downloads.cogito2.ai/supervisor/<variant>/<version>/supervisor-<variant>-<version>-<rid>.tar.gz
  https://downloads.cogito2.ai/supervisor/<variant>/<version>/NOTES.md
  https://downloads.cogito2.ai/supervisor/<variant>/<version>/bundle.pem
  ```

- **The index** (`version: 1`, fields only ever added, snake_case), as the harness's:

  ```json
  {
    "version": 1,
    "variants": [
      {
        "name": "local",
        "releases": [
          {
            "version": "1.2.0",
            "published_at": "2026-12-02T10:00:00Z",
            "commit": "…",
            "archives": [
              { "rid": "linux-x64", "path": "local/1.2.0/supervisor-local-1.2.0-linux-x64.tar.gz", "sha256": "…", "executable_sha256": "…" }
            ]
          }
        ]
      }
    ]
  }
  ```

- A release once published is never changed; a mistake is a new tag here, and a new release.

## Consequences

- One number for one thing: what the program reports, what the index lists, what people see.
- A re-release without a new build isn't possible: new notes on an old version aren't a thing.
- The index's schema is `releases`' to own, as the harness index's is.

## Alternatives Considered

- **A release version of its own**, pinning the supervisor's — re-releases without a build, but two numbers for one
  thing, and the label mapping one to the other.
