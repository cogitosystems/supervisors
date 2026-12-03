# Architecture Decision Records

Every material choice made in [refinement](../methodology/Refinement.md) is recorded here with the
[ADR template](0000-adr-template.md).

- **Numbered sequentially in this repository**, in the order they are written, not by issue number.
- **Superseded, not edited.** A revisited decision gets a new ADR; both link to each other.
- **cogito2's ADRs are cited qualified** (`cogito2 ADR-0474`). Where an ADR here replaces one of cogito2's for the
  supervisors, it says so in *Supersedes*, and cogito2 marks its own.

## Index

| # | Decision | Status | Issue |
|---|----------|--------|-------|
| [0001](0001-the-supervisors-start-here-standalone-without-hetzner-or-process.md) | The supervisors start here standalone, without `hetzner` or `process`; no dependency either way until settled | Accepted | #4 |
| [0002](0002-the-code-arrives-as-a-fresh-import.md) | The code arrives as a fresh import, naming its cogito2 commit, without history | Accepted | #4 |
| [0003](0003-a-build-program-of-its-own.md) | A build program of its own (Bullseye, nuget.org only); CI runs its targets | Accepted | #4 |
| [0004](0004-the-secret-store-is-copied-from-cogito-extensions-secrets.md) | The secret store is copied in from `Cogito.Extensions.Secrets`, same format, its origin recorded; it drifts | Accepted | #1 |
| [0005](0005-cogito2-does-not-consume-this-repository.md) | cogito2 never consumes this repository; only private supervisor hosts do; the libraries here are named `Cogito.Supervisor.*` | Accepted — superseded in part by [0006](0006-nothing-is-published-as-a-package-supervisors-are-extended-by-forking.md) | #1 |
| [0006](0006-nothing-is-published-as-a-package-supervisors-are-extended-by-forking.md) | Nothing is published as a package; supervisors with providers of their own are built from forks; the private host tracks this repository | Accepted | #1 |
| [0007](0007-the-bundle-check-is-copied-from-setup.md) | The bundle check is copied in from Setup as `Cogito.Supervisor.Bundles`, free of Setup's host; a second copy of the trust root | Accepted | #1 |
| [0008](0008-providers-register-through-a-descriptor-in-one-list.md) | Providers register through a descriptor, in one list the host asks; no provider name in the host | Accepted — superseded in part by [0009](0009-each-provider-is-a-variant-with-its-own-executable.md) | #3 |
| [0009](0009-each-provider-is-a-variant-with-its-own-executable.md) | Each provider is a variant with its own thin executable over the host library, released on its own | Accepted | #3 |
| [0010](0010-the-protocol-is-written-down-here.md) | The supervisor protocol is written down here (`protocol/`: prose, schemas, vectors); cogito2 checks against a copy | Accepted | #2 |
| [0011](0011-the-protocol-is-versioned-by-its-rules-not-on-the-wire.md) | The protocol is versioned by its rules: additive within a major; a new major under a new route prefix, the old served twelve months | Accepted | #2 |
| [0012](0012-a-supervisor-reports-what-its-kind-means.md) | A supervisor reports what its kind means (`machine_bound`; `holds_one_harness` until ADR-0029) at enrolment; the platform stops inferring them from the name | Accepted | #2 |
| [0013](0013-the-supervisor-is-tested-end-to-end-against-a-stand-in-platform.md) | The supervisor is tested end to end against a stand-in platform speaking `protocol/`; the system end to end stays in cogito2 | Accepted | #5 |
| [0014](0014-each-tag-publishes-the-supervisors-builds-as-unsigned-inputs.md) | Each tag publishes the supervisors' builds as unsigned inputs (a GitHub Release) for the releases repository | Accepted | #12, #14 |
| [0015](0015-official-supervisors-are-signed-as-bundles-are.md) | Official supervisors are signed as bundles are, with the bundle key; checked by the installer or by hand | Accepted | #12, #14 |
| [0016](0016-a-supervisor-release-is-the-supervisors-version.md) | A supervisor release is the supervisor's version, published beside the harnesses under `supervisor/`, with an index | Accepted | #12, #14 |
| [0017](0017-the-installer-is-written-here-and-published-by-releases.md) | The one-line installer is written here, checks against keys written into it, and is published by the releases repository | Accepted | #12, #14 |
| [0018](0018-a-supervisor-reports-its-build-digest.md) | A supervisor reports its build digest; the platform labels it Official or Custom against the index, and nothing depends on the label | Accepted | #12, #14 |
| [0019](0019-local-takes-the-assignments-bundle.md) | `local` takes the assignment's bundle, checking its SHA-256; the derived address and `--releases` go | Accepted | #7 |
| [0020](0020-the-official-local-archive-carries-setup.md) | The official `local` archive carries Setup, added by the releases repository from a pinned gateway version; other archives place the launcher by hand | Accepted | #7 |
| [0021](0021-container-variants-images-are-pushed-to-ghcr-per-tag.md) | Container variants' images are pushed to GHCR per tag; the test variant's never; official when the supervisor index lists them | Accepted | #8 |
| [0022](0022-an-image-runs-the-archives-executable.md) | An image runs the archive's self-contained single-file executable on `runtime-deps`, so its build digest labels it | Accepted | #8 |
| [0023](0023-an-initial-key-is-used-only-when-none-is-held.md) | `Connection:InitialKey` is used only when no connection is held, so a container is deployed in one step; `--key` still replaces | Accepted | #8 |
| [0024](0024-a-variant-is-declared-by-its-own-project.md) | A variant is declared by its own project (`SupervisorVariant`, `SupervisorContainer`); MSBuild checks it and tells the build program, so nothing in `build/` lists variants | Accepted | #17 |
| [0025](0025-only-this-repository-publishes-a-fork-publishes-its-own.md) | Only this repository's tags publish; a fork publishes its own variants from a workflow of its own, with `images-push --variant` | Accepted | #17 |
| [0026](0026-a-forks-rules-are-in-claude-rules-and-win.md) | A fork's own rules are in `.claude/rules/`, which this repository leaves empty, and win where they differ | Accepted | #17 |
| [0027](0027-the-catalogue-is-the-providers-and-their-context-carries-it.md) | The catalogue's types move to `Cogito.Supervisor.Providers`, and `ProviderContext` carries the catalogue the host read, so a cloud provider finds its type with `CatalogueComposer.TypeOf` | Accepted | #18 |
| [0028](0028-setup-holds-a-gateway-per-harness.md) | Setup holds a gateway per harness (launcher `2.0`, `--harness`), each with its own folder, ports and credential; `local` drives each by its harness, honours `KeepData` per harness, one action at a time | Accepted | #20 |
| [0029](0029-no-kind-holds-one-harness.md) | No kind holds one harness: `holds_one_harness` and `too-many-harnesses` go, and a machine-bound environment's `Capacity` says how many harnesses its machine takes | Accepted | #20 |
