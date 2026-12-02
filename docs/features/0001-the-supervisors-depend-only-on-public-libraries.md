# Feature 0001: The supervisors depend only on public libraries

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #1 |
| ADRs   | ADR-0004, ADR-0005, ADR-0006, ADR-0007 |

## Narrative

> As someone building or running a supervisor from this repository
> In order to restore, build and test it with no access to Cogito's private code or feeds
> I want every library it depends on to be public, with its source

## What has changed since the issue was written

The issue predates the epic's decisions of 2026-12-02. Against them:

| The issue's question | Where it stands |
|---|---|
| Homes for the client libraries (a/b/c) | **Settled by #4**: `Connection`, `Sealing`, `Secrets` and `Secrets.Azure` move here (option a). |
| cogito2 consuming them back as packages; the gateway as a store user | **Never** ([ADR-0005](../architecture/0005-cogito2-does-not-consume-this-repository.md)): cogito2 keeps its own copies, and the gateway keeps `Cogito.Extensions.Secrets`. Only private supervisor hosts consume this repository. |
| Names | Decided here (D3): `Cogito.Supervisor.*`. |
| The bundle check (`BundleKeys`, `BundleSignature`, checksums, manifest) | Decided here (D5, ADR-0007): copied in as `Cogito.Supervisor.Bundles`. |
| The store (a/b/c) | Decided here (D2, ADR-0004): copied in, same format. |
| Feed (nuget.org or GitHub Packages) | Decided here (D4, ADR-0006): nothing is published; forks extend. |

## Grounding

### Private dependencies after #4

Only one: **`Cogito.Extensions.Secrets`**, referenced by `Cogito2.Shared.Secrets` (`SecretStoreComposition.cs`, its
only use), `Supervisor.Host` (`Program.cs`, `Preflight/CheckCommand.cs`) and the tests of `Supervisor.Host` and
`Cogito2.Shared.Connection`. `Sealing` and `Connection` depend on nuget.org only; `Secrets.Azure` on `Azure.Identity`
and `Azure.Security.KeyVault.Secrets`. (`Cogito.Extensions.Build` is already gone: ADR-0003.)

### What the supervisor keeps in its store

Four entries: `supervisor-private-key` (its identity, made at first connect, `Program.cs:283`) and
`supervisor-platform-url`, `-node-id`, `-enrollment-token` (its saved connection, `SavedConnection.LoadOrSave`).
Nothing else; no provider uses the store.

With the key source `cogito2` (cogito2 ADR-0271, ADR-0276), the identity and connection are in `identity.json` beside
the store instead, protected only by its `0600` mode. That's the one stated exception to Principle 1, bounded by the
platform refusing a disabled or replaced node, and the store then holds nothing the supervisor reads.

### The store's format

From cogito2 ADR-0001, ADR-0002, ADR-0011 to ADR-0013, and the package's behaviour:

- `secrets.dat`: `[version 0x01][nonce, 12 bytes][tag, 16 bytes][ciphertext]`, AES-256-GCM, with the version byte as
  associated data. The plaintext is a JSON object of string names to string values.
- Key: 32 bytes, from the key source.
- File mode `0600`. Writes go to a sibling `.tmp` file, renamed over the store.
- Single writer: an exclusive OS lock on a sibling `secrets.lock`, held while open; a second open fails fast.
- API used: `Get`, `Set`, `Remove`, `Names`, `Open(path, key)`, and `SecretsStoreException`.

### The bundle check

`local` doesn't verify bundle signatures: Setup does, before anything in a bundle runs (cogito2 ADR-0282). #7 checks
a download's SHA-256, which needs no signature library. The only consumer of a bundle-signature library would be
cogito2's `debug` (cogitosystems/cogito2#257), which ADR-0001 leaves to cogito2, later.

### What would be published

Nothing here is consumed as a package (ADR-0001), and nothing will be (D4, ADR-0006): a supervisor with providers of its
own is built from a fork.

## Decisions

### D1 — Scope *(decided: as written)*

#1 keeps the store, names, the feed and the bundle-check library. If the plan won't fit one session, the split is
surfaced at the plan.

### D2 — The store *(decided: [ADR-0004](../architecture/0004-the-secret-store-is-copied-from-cogito-extensions-secrets.md))*

`Cogito.Extensions.Secrets`' source is copied in, same format, with its origin recorded and a fixture pinning
compatibility. The package and the private feed go. The copy drifts from `extensions`, which keeps its package for
cogito2's gateway.

### D3 — Names, and who consumes them *(decided: [ADR-0005](../architecture/0005-cogito2-does-not-consume-this-repository.md))*

cogito2's platform and gateway never consume this repository; they keep their own `Cogito2.Shared.*`, and the copies
here are this repository's own. Only private supervisor hosts (in cogito2, or a repository such as
`supervisors-private`) consume it. So the libraries are named for the supervisor:

| Today | Becomes |
|---|---|
| `Cogito2.Shared.Connection` | `Cogito.Supervisor.Connection` |
| `Cogito2.Shared.Sealing` | `Cogito.Supervisor.Sealing` |
| `Cogito2.Shared.Secrets` + the copied `Cogito.Extensions.Secrets` | `Cogito.Supervisor.Secrets` |
| `Cogito2.Shared.Secrets.Azure` | `Cogito.Supervisor.Secrets.Azure` |
| `Supervisor.Host` (namespace `Cogito.Supervisor.Host`) | `Cogito.Supervisor.Host` |
| `Supervisor.Providers` (namespace `Cogito.Supervisor.Providers`) | `Cogito.Supervisor.Providers` |

Project, folder, assembly, package and namespace names all match; tests follow (`Cogito.Supervisor.Connection.Tests`,
…). The copied store's types join `Cogito.Supervisor.Secrets`; the copy's header names its origin under its old name.

**What that leaves for the protocol (#2):** the client side of the wire, `Sealing`'s HPKE included, now exists twice:
here and in cogito2's gateway, with the platform opening what either seals. #2's schemas and test vectors are what
keep them in step.

### D4 — The feed *(decided: [ADR-0006](../architecture/0006-nothing-is-published-as-a-package-supervisors-are-extended-by-forking.md))*

Nothing is published as a package. A supervisor with providers of its own is built from a fork; Cogito's private host
is a private repository tracking this one as `upstream`. #3's seam is designed for forks. Rejected: nuget.org,
GitHub Packages, and deciding later.

### D5 — The bundle check *(decided: [ADR-0007](../architecture/0007-the-bundle-check-is-copied-from-setup.md))*

Copied from Setup's `Bundles/` as `Cogito.Supervisor.Bundles`: `BundleKeys` (27 lines), `BundleSignature` (45),
`SignatureVerifier` (40), `IBundleVerifier` (11), `Checksums` (121), `BundleLayout` (99). `Staging` (132) stays
behind. `IHostCommands` gives way to `System.IO`, `SetupException` to `BundleException`. The comment in `BundleKeys.cs`
naming where the private half is held is left out (it isn't publishable). Tests: `ChecksumsTests`,
`SignatureVerifierTests`, `TestBundleKeys` from `Cogito2.Gateway.Setup.Tests`, adapted.

## Problem

After #4, building this repository still needs Cogito's private package feed, for `Cogito.Extensions.Secrets`. The
repository can't go public (#13) while it does. Its libraries also carry cogito2's names (`Cogito2.Shared.*`), which
read as cogito2's internal code, and the bundle check that #7's launcher bootstrap and Cogito's `debug` need lives
only inside Setup.

## Acceptance Signals

- A clean clone builds and passes its tests with no token and no feed but nuget.org.
- A supervisor built here opens a `secrets.dat` written by one built from cogito2, and connects as the same supervisor.
- Every library is `Cogito.Supervisor.*`; nothing in the tree is named `Cogito2.Shared` or `Cogito.Extensions`, except
  in the headers recording where copies came from.

## Architectural Fit

Removes the last dependency outside this repository (Principle 7) by copying the store in
([ADR-0004](../architecture/0004-the-secret-store-is-copied-from-cogito-extensions-secrets.md)), names the
libraries as this repository's own ([ADR-0005](../architecture/0005-cogito2-does-not-consume-this-repository.md)),
publishes no package ([ADR-0006](../architecture/0006-nothing-is-published-as-a-package-supervisors-are-extended-by-forking.md)),
and adds the bundle check as a library of its own
([ADR-0007](../architecture/0007-the-bundle-check-is-copied-from-setup.md)). No behaviour of the supervisor changes.

## Compatibility

- **Store:** the same format and the same key names, so existing stores open; pinned by a fixture written by the
  package (R3).
- **`identity.json`** (key source `cogito2`): unchanged.
- **Protocol, command line, exit codes, provider kinds:** unchanged.
- **Names:** assemblies and namespaces change, which only matters to code built against them. Nothing is published
  (ADR-0006), and no fork exists yet.
- **Bundles:** the copy accepts what Setup accepts, with the same keys.

## Requirements

### Functional

- **R1 — Names.** The projects, folders, assemblies and namespaces are renamed per D3, tests included.
  `Supervisors.slnx`, the build program and the README follow.
- **R2 — The store copied in.** `Cogito.Extensions.Secrets`' `ISecretsStore`, `EncryptedFileSecretsStore`,
  `SecretsStoreException` and its JSON context join `Cogito.Supervisor.Secrets`, with its tests
  (`EncryptedFileSecretStoreTests`, and `ServiceCollectionExtensionsTests` if its subject is copied) in
  `Cogito.Supervisor.Secrets.Tests`. Each copied file's header names `cogitosystems/extensions@<commit>` and its
  original path.
- **R3 — The compatibility fixture.** `tests/Cogito.Supervisor.Secrets.Tests/Fixtures/secrets.dat` and its key
  (`secrets.key`, hex, a test key), written by `Cogito.Extensions.Secrets` with the four supervisor entries before the
  package is removed. One test opens it with the copy and reads all four; another writes, reopens and reads.
- **R4 — No private feed.** The `Cogito.Extensions.Secrets` references, the `cogitosystems` source and its mapping in
  `NuGet.config`, CI's feed credentials and `packages: read`, and the allow-list entry in `build/Standalone.cs` are
  removed. The allow-list is left empty.
- **R5 — The bundle check.** `src/Cogito.Supervisor.Bundles`, per D5, with its tests in
  `tests/Cogito.Supervisor.Bundles.Tests`, rewritten over temporary folders in place of Setup's `FakeHost` and
  `SetupTestBase`.

### Non-functional

- **Security** — the store's encryption, file mode and single-writer lock are unchanged (copied, not rewritten). The
  bundle keys are public halves. No secret enters the repository: the fixture's key is a test key that guards nothing.
- **Reliability, observability** — unchanged.

## Acceptance Criteria

> **R4 — no feed**
> Given a clean clone, and no NuGet credentials on the machine
> When `./build.sh` runs
> Then it restores from nuget.org alone, builds, and every test passes

> **R4 — standalone stays strict**
> Given a project referencing a package from any source but nuget.org
> When `./build.sh standalone` runs
> Then it fails, naming the package, because the allow-list is empty

> **R3 — an existing store opens**
> Given the fixture `secrets.dat`, written by `Cogito.Extensions.Secrets`, and its key
> When `Cogito.Supervisor.Secrets` opens it
> Then `supervisor-private-key`, `supervisor-platform-url`, `supervisor-node-id` and `supervisor-enrollment-token`
> read back as written

> **R3 — the wrong key**
> Given the fixture and a different 32-byte key
> When the store is opened
> Then it throws `SecretsStoreException`, and the message holds no secret

> **R2 — single writer**
> Given a store open in one process
> When a second opens the same path
> Then the second fails fast, saying the store is already open

> **R5 — a signed bundle**
> Given a bundle whose `SHA256SUMS` is signed by a key in `BundleKeys`, and whose files match it
> When it is verified
> Then it passes

> **R5 — a tampered file**
> Given a signed bundle with one file changed after signing
> When it is verified
> Then it is refused, naming the file that doesn't match

> **R5 — an unknown key, or a link**
> Given a bundle signed by a key not in `BundleKeys`, or one holding a symbolic link
> When it is verified
> Then it is refused, saying why

> **R1 — the names**
> Given the tree
> When it is searched for `Cogito2.Shared` and `Cogito.Extensions`
> Then the only matches are the origin headers of copied files

> **Compatibility — a real supervisor's store** *(manual, as #4's)*
> Given a data folder written by a supervisor built from cogito2
> When a supervisor built here starts on it with the same key source
> Then it connects as the same supervisor without asking for a connection key

## Scope Boundaries

Not in scope:

- Using the bundle check anywhere (#7).
- Changing the store's format, or replacing `identity.json`.
- Publishing packages (ADR-0006), and the seam forks extend (#3).
- Any change to cogito2 or `extensions` code (ADR-0001, ADR-0005), beyond the non-development task below.

## Design

| After | From |
|---|---|
| `src/Cogito.Supervisor.Connection/` | `src/Cogito2.Shared.Connection/` (#4) |
| `src/Cogito.Supervisor.Sealing/` | `src/Cogito2.Shared.Sealing/` |
| `src/Cogito.Supervisor.Secrets/` | `src/Cogito2.Shared.Secrets/`, plus `Store/` from `extensions/src/Cogito.Extensions.Secrets` |
| `src/Cogito.Supervisor.Secrets.Azure/` | `src/Cogito2.Shared.Secrets.Azure/` |
| `src/Cogito.Supervisor.Host/` | `src/Supervisor.Host/` |
| `src/Cogito.Supervisor.Providers/` | `src/Supervisor.Providers/` |
| `src/Cogito.Supervisor.Bundles/` | `cogito2/gateway/src/Cogito2.Gateway.Setup/Bundles/`, less `Staging.cs` |
| `tests/Cogito.Supervisor.*.Tests/` | the matching test projects, plus the copied store and bundle tests |

The store's types keep their names (`ISecretsStore`, `EncryptedFileSecretsStore`, `SecretsStoreException`) in the
namespace `Cogito.Supervisor.Secrets`, beside the key sources. `ServiceCollectionExtensions` is copied only if
something here calls it; `SecretStoreComposition` already registers the store.

`Cogito.Supervisor.Bundles`' public surface: `BundleLayout.Read(string root)`, `Checksums.Verify(string folder)`,
`SignatureVerifier.Verify(string folder)` (through `IBundleVerifier`), and `BundleException`. The keys stay
`internal`; tests reach them through `InternalsVisibleTo`.

## Cross-Repository Work

No code (ADR-0001, ADR-0005). One process change in cogito2, as a non-development task: its bundle-key rotation
(cogito2 ADR-0282) names this repository's `BundleKeys.cs` as a second place a key is added or retired.

## Implementation Plan

1. **Fixture first**, while #4's package reference still exists: a throwaway console in a scratch folder, referencing
   `Cogito.Extensions.Secrets`, writes `secrets.dat` with the four entries under a fresh test key. Both go into
   `tests/Cogito2.Shared.Secrets.Tests/Fixtures/`.
2. **Copy the store** into `src/Cogito2.Shared.Secrets/Store/`, with origin headers and the namespace changed. Move its
   tests in, drop every `Cogito.Extensions.Secrets` reference, and add the fixture tests (R3).
3. **Remove the feed** (R4): `NuGet.config`, `Directory.Packages.props`, `.github/workflows/build.yml`, the allow-list.
4. **Rename** (R1): `git mv` each project and test folder and its `.csproj`; update `RootNamespace`, `AssemblyName`,
   `InternalsVisibleTo`, `ProjectReference`s, `namespace` and `using` lines, `Supervisors.slnx`, the build program's
   project paths, and the README.
5. **The bundle check** (R5): copy; replace `IHostCommands` with `System.IO` and `SetupException` with
   `BundleException`; strip the private comment; write the tests over temporary folders, with test keys passed to an
   internal verifier constructor.
6. `./build.sh` and `./build.sh standalone` pass, and R1's search is clean.

## Testing Strategy

| Scenario | Layer | How |
|---|---|---|
| No feed; standalone | Integration | CI, which no longer has feed credentials |
| An existing store; wrong key; single writer | Unit | `Cogito.Supervisor.Secrets.Tests` |
| Signed, tampered, unknown key, link | Unit | `Cogito.Supervisor.Bundles.Tests` |
| The names | Manual | `git grep -E "Cogito2\.Shared\|Cogito\.Extensions"` finds only origin headers |
| A real supervisor's store | Manual | #4's procedure, with a build of this feature |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Delete the repository variable `NUGET_AUTH_ACTOR` and secret `NUGET_AUTH_TOKEN` | Owner | After implementation |
| cogito2's bundle-key rotation names this repository's `BundleKeys.cs` | Owner | Pending |
| The epic (#11) says `Cogito.Extensions.Secrets` is the one `extensions` library made public (ADR-0004) | At link-back | Pending |
| Record the `extensions` and cogito2 commits copied from | Implementer | Done: cogitosystems/extensions@073cbdd (0.10.0), cogitosystems/cogito2@54d2323 |

## Open Questions

None.

## Definition of Ready

Walked 2026-12-02 with the owner.

| Item | | Where |
|---|---|---|
| Narrative | Met | Narrative (the issue's, unchanged) |
| Independent | Met | Depends on #4, which is Ready and earlier in the epic's order; written against its spec, implemented after it. No cogito2 dependency. |
| Single session | Met | Implementation Plan: six steps, about 950 copied lines, the rest mechanical |
| Negotiable | Met | Requirements state outcomes |
| Testable | Met | Testing Strategy |
| Gherkin scenarios | Met | Acceptance Criteria: happy (no feed, existing store, signed bundle), sad (wrong key, tampered file, unknown key), edge (single writer, a link, the strict allow-list) |
| Acceptance signals | Met | Acceptance Signals |
| Test layers | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design: the rename table, the store's placement, the bundle library's public surface |
| Cross-repository work | Met | No code; one cogito2 process task, listed |
| Compatibility surfaces | Met | Compatibility: store format and key names unchanged and pinned by a fixture; names change, with nothing published to break |
| Nothing unpublishable | Met | The store is copied under ADR-0004; the bundle check under ADR-0007, without the comment on where the private key is held; the fixture's key is a test key |
| Private dependencies named | Met | None remain: this feature removes the last |
| ADRs | Met | ADR-0004 to ADR-0007 |
| Secrets | Met | Store unchanged; bundle keys are public halves; no secret added |
| Access | Met | Unchanged |
| Observability | Met | Unchanged |
| Failure modes | Met | Wrong key, a store already open, a tampered or unknown-key bundle: each refused with a stated reason |
| Non-development tasks | Met | Non-Development Tasks |

## Implementation Notes

- **The host's program keeps its name.** `Cogito.Supervisor.Host` sets `AssemblyName` `Supervisor.Host`, so the
  archive, `supervisor.sh` and installed systemd units are unchanged (Compatibility: the command line is). Feature
  0003 renames the program once, to `cogito-supervisor`.
- **The bundle check's surface.** `IBundleVerifier.Verify(folder)` returns the id of the key that signed, where Setup
  logged it. `BundleLayout` leaves `Current` and `SetupLocation` behind, and `Checksums` leaves `Matches`: they serve
  only the running Setup and its staging.
- **Single writer** is tested in one process: the lock is the OS's, on the file, whichever process holds it.

## References

- #1, #4, #7, #11, #13
- cogito2 ADR-0001, ADR-0002, ADR-0011 to ADR-0013, ADR-0271, ADR-0276, ADR-0282; cogitosystems/cogito2#257
