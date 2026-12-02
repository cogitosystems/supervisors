# Feature 0007: Supervisors take their bundle from the assignment

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #7 |
| ADRs   | ADR-0019, ADR-0020 |

## Narrative

> As anyone running a supervisor
> In order to see a harness release deployed the way a customer's machine deploys it
> I want a supervisor to fetch the current release's bundle from its assignment

## What has changed since the issue was written

- **Only `local` is here** (ADR-0001). `debug` (cogito2's `process`) is cogito2's half, cogitosystems/cogito2#257; it
  takes its own copy of whatever this decides (ADR-0005), so nothing here is shared with it.
- **The archive carries no Setup** (#4 D6), so `install` can't place the launcher from `setup/` beside the binary as
  cogito2 ADR-0340 has it. Where the launcher comes from (epic notes E5) is this issue's to settle.
- **The bundle check is here** (`Cogito.Supervisor.Bundles`, ADR-0007), with Setup's `bundle-1`.
- **Releases are on `downloads.cogito2.ai`** (cogito2 ADR-0452, ADR-0454): echo 1.0.0 is published, its bundles at
  `harness/echo/1.0.0/echo-1.0.0-<rid>.tar.gz`, each with `setup/`, `gateway/`, `runtime/`.

## Grounding (cogito2 `wip`, 2026-12-02)

- **`Bundles`** (`Providers/Local/Bundles.cs`, cogito2 ADR-0342): derives
  `{releases}/download/{v}/gateway-{v}-{rid}.tar.gz` from `--releases` (default
  `https://github.com/cogitosystems/releases/releases`, which has no such files), or `{folder}/gateway-{v}-{rid}.tar.gz`
  from a folder. Downloads to `<data>/bundles/` under a temporary name, renamed whole, reused while there. Checks
  nothing: Setup checks the signature before anything runs (cogito2 ADR-0282).
- **The assignment** (`WorkAssignment`) carries `bundles: [{ rid, address, sha256 }]`, each address resolved against the
  download host by the platform (cogito2 ADR-0454).
- **The launcher** (cogito2 ADR-0340): `install` copies the archive's `setup/Cogito2.Gateway.Setup` to
  `/usr/local/sbin/cogito-gateway-setup` (root, `0755`) when there's none; from then on each installed bundle's Setup
  replaces it (cogito2 ADR-0282's chain). Every bundle, the first included, is checked by the installed Setup.
- **cogito2's draft ADR-0500** (uncommitted, `wip`): every provider takes the assignment's bundle through one
  `IBundleSource`; `process` runs a bundle itself. Rejected: a new provider for bundles; fixing `local` alone.

## Decisions

### D1 — Approach *(decided: [ADR-0019](../architecture/0019-local-takes-the-assignments-bundle.md))*

`local` takes the assignment's bundle for its rid, checks its SHA-256; `--releases` and the derived address go.

### D2 — Where the launcher comes from (E5) *(decided: [ADR-0020](../architecture/0020-the-official-local-archive-carries-setup.md))*

The official `local` archive carries Setup, added by `releases` from a pinned gateway version's inputs. `install`
places it as cogito2 ADR-0340 does. An archive without one refuses, unless a launcher is there: someone building their
own supervisor places it by hand. Needs `releases` to pin and add it (an addition to cogitosystems/releases#6).

### D3 — Downloaded bundles *(decided: (a), deleted once used)*

A bundle is deleted from `<data>/bundles/` once Setup has installed or upgraded from it, and after a failure; a retry
downloads again.

## Problem

`local` looks for a bundle at an address no release has, so it can't deploy any published release: with echo 1.0.0
current, a `local` supervisor fails to find its bundle. And a first install from an archive built here has no Setup to
place as the launcher.

## Acceptance Signals

- With echo 1.0.0 current, a `local` supervisor deploys it from the address its assignment names.
- A bundle whose SHA-256 doesn't match is refused before Setup runs, and reported.
- `<data>/bundles/` is empty when no deploy is under way.
- `install` from an archive without Setup says what to do, unless a launcher is already there.

## Architectural Fit

[ADR-0019](../architecture/0019-local-takes-the-assignments-bundle.md) (the assignment's bundle) and
[ADR-0020](../architecture/0020-the-official-local-archive-carries-setup.md) (the official archive carries Setup).
Setup stays the only thing that runs as root, and it checks every bundle's signature (cogito2 ADR-0282).

## Compatibility

- **Command line:** `--releases` goes. A unit installed with it (cogito2 ADR-0340 writes a provider's options into
  `ExecStart`) still starts: the host reads configuration with `AddCommandLine`, which keeps a key nothing reads (#3's
  D3 finding). Reinstalling drops it from the unit.
- **Data:** bundles already in `<data>/bundles/` are deleted at the next deploy.
- **The protocol:** unchanged; the assignment's `bundles` are already sent.

## Requirements

### Functional

- **R1 — The assignment's bundle.** `AssignmentBundles` (`IBundleSource`, `Cogito.Supervisor.Providers.Local`) picks
  the assignment's bundle whose `rid` is this machine's (`linux-x64` or `linux-arm64`), downloads its `address` to
  `<data>/bundles/<sha256>.tar.gz.part`, checks its SHA-256 against the assignment's, and renames it to
  `<sha256>.tar.gz`. It replaces `Bundles`.
- **R2 — Failures, reported.** The work fails, with a report naming the release, when: the assignment has no bundle for
  this rid ("echo 1.0.0 has no bundle for linux-arm64"); the download fails (the address and the status); the SHA-256
  differs (expected and actual). The partial file is deleted. Nothing is given to Setup.
- **R3 — Deleted once used.** After Setup's `install` or `upgrade` with the bundle, whether it succeeded or not, the
  bundle is deleted, and so is anything else in `<data>/bundles/` (`local` holds one harness, so one deploy at a time;
  this clears bundles kept by earlier versions).
- **R4 — No derived address.** `--releases`, `Releases`, `DefaultReleases`, the folder form and `ReleasesKey` go, with
  `LocalRegistration`'s switch.
- **R5 — Install without Setup.** `install` from an archive without `setup/Cogito2.Gateway.Setup`, when there's no
  launcher at `/usr/local/sbin/cogito-gateway-setup`, refuses: "This archive carries no Setup, so it can't place the
  launcher. Install an official archive from downloads.cogito2.ai, or place Setup at
  /usr/local/sbin/cogito-gateway-setup (root, 0755) and install again." With a launcher there, it installs, as today.

### Non-functional

- **Security** — the SHA-256 is checked before Setup is given the file; the signature is Setup's to check. A
  download goes to a temporary name, so a cut-short download is never taken for a bundle.

## Acceptance Criteria

> **R1 — deploys the assignment's bundle**
> Given an assignment for echo 1.0.0 with bundles for `linux-x64` and `linux-arm64`, on a `linux-x64` machine
> When `local` deploys it
> Then it downloads the `linux-x64` address, and Setup is run with that file

> **R2 — no bundle for this machine** (sad)
> Given an assignment whose bundles are `linux-x64` and `win-x64`, on a `linux-arm64` machine
> When `local` deploys it
> Then the work fails, reported as "echo 1.0.0 has no bundle for linux-arm64", and nothing is downloaded

> **R2 — a digest that differs** (sad)
> Given a download whose SHA-256 isn't the assignment's
> When `local` deploys it
> Then the work fails naming both digests, Setup isn't run, and nothing is left in `<data>/bundles/`

> **R2 — a download that fails** (sad)
> Given the address answers 404
> Then the work fails naming the address and status, and nothing is left in `<data>/bundles/`

> **R3 — deleted once used**
> Given a deploy where Setup installs the bundle
> Then `<data>/bundles/` is empty afterwards; and likewise when Setup fails

> **R3 — a redeploy downloads again** (edge)
> Given version 1.0.0 deployed, then a restart that reinstalls it
> Then it's downloaded again

> **R4 — `--releases` is gone** (edge)
> Given `--releases https://example.com`
> When the supervisor starts
> Then it's not a switch `local` takes, and nothing reads it

> **R5 — no Setup, no launcher** (sad)
> Given an archive without `setup/`, and no launcher on the machine
> When `sudo ./supervisor.sh install --key K` runs
> Then it refuses with R5's message, and changes nothing

> **R5 — no Setup, a launcher there** (edge)
> Given an archive without `setup/`, and a launcher already placed
> When it installs
> Then it installs, keeping the launcher

> **R5 — Setup in the archive**
> Given an official archive with `setup/`, and no launcher
> When it installs
> Then the launcher is placed from it (cogito2 ADR-0340)

## Scope Boundaries

Not in scope:

- `debug`'s half: running a bundle without Setup (cogitosystems/cogito2#257).
- `local` running the runtime from a bundle: Setup's work (cogitosystems/cogito2#246).
- Adding Setup to the official archive: `releases`' work (cogitosystems/releases#6, ADR-0020).
- An offline install: no replacement for the folder form.
- Windows: `local` is Linux only.

## Design

```
src/Cogito.Supervisor.Providers.Local/
  Bundles.cs              → AssignmentBundles.cs: pick by rid; download to .part; SHA-256; rename (R1, R2)
  LocalProvider.cs        delete the bundle after install/upgrade (R3)
  LocalRegistration.cs    no --releases switch (R4)
  Installation/Installer.cs   R5's refusal when no setup/ and no launcher
tests/Cogito.Supervisor.Providers.Local.Tests/
  AssignmentBundlesTests.cs   over a stub HttpMessageHandler
  LocalProviderTests.cs       + deleted once used
  InstallerTests.cs           + R5, over IHostCommands fakes
```

## Cross-Repository Work

| What must be done | Issue | Status |
|---|---|---|
| `releases` pins a gateway version for `local`'s Setup and adds `setup/Cogito2.Gateway.Setup` to the official `local` archive (ADR-0020) | cogitosystems/releases#6 (an addition, by comment) | To comment |

## Implementation Plan

1. `AssignmentBundles` replacing `Bundles`; its tests (R1, R2).
2. `LocalProvider`: use it; delete after install or upgrade (R3).
3. `LocalRegistration` and configuration: `--releases` gone (R4).
4. `Installer`: R5's refusal; its tests.
5. A manual deploy of echo 1.0.0 on a Linux machine with a launcher placed by hand.

## Testing Strategy

| Scenario | Layer | How |
|---|---|---|
| Picking, downloading, checking | Unit | `AssignmentBundlesTests` |
| Deleted once used | Unit | `LocalProviderTests`, over a fake launcher |
| Install without Setup | Unit | `InstallerTests` |
| A real deploy | Manual | On Ubuntu, place Setup from echo 1.0.0's bundle at the launcher's path, install from this repository's archive, assign echo 1.0.0; it deploys, and `<data>/bundles/` is empty |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Comment ADR-0020's addition on cogitosystems/releases#6 | Owner, at link-back | Pending |

## Open Questions

None.

## Definition of Ready

Walked 2026-12-02 with the owner.

| Item | | Where |
|---|---|---|
| Narrative | Met | Narrative (the issue's) |
| Independent | Met | Depends on #4 and #3 (`Cogito.Supervisor.Providers.Local`), Ready and earlier in the order. `releases` adding Setup (releases#6) isn't a dependency: until then the launcher is placed by hand (R5). |
| Single session | Met | Implementation Plan: four small steps and a manual check |
| Negotiable | Met | Requirements state outcomes |
| Testable | Met | Testing Strategy |
| Gherkin scenarios | Met | Acceptance Criteria: happy (deploys the assignment's bundle, deleted once used, Setup in the archive), sad (no bundle for this rid, a digest that differs, a download that fails, no Setup and no launcher), edge (redeploy, `--releases`, a launcher there) |
| Acceptance signals | Met | Acceptance Signals |
| Test layers | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design |
| Cross-repository work | Met | An addition to cogitosystems/releases#6, by comment at link-back |
| Compatibility surfaces | Met | Compatibility: `--releases` in an installed unit, kept bundles |
| Nothing unpublishable | Met | Nothing copied; Setup isn't in this repository |
| Private dependencies named | Met | None |
| ADRs | Met | ADR-0019, ADR-0020; D3 recorded here |
| Secrets | Met | None |
| Access | Met | Unchanged: root only through the launcher |
| Observability | Met | Every failure is reported, naming the release, rid, address or digests |
| Failure modes | Met | No bundle for this rid, download failure, digest mismatch, no Setup |
| Non-development tasks | Met | Non-Development Tasks |

## Implementation Notes

- **The layout** is the Design's. `Bundles.cs` is gone; `AssignmentBundles.cs` replaces it. The tests share
  `FakeDownloads.cs`: a download host and an `echo` release, `{ rid, address, sha256 }` for each rid. Each bundle's
  content is its own file name, so the fake launcher can read which bundle Setup was given.
- **`AssignmentBundles`:**
  - Its reports name the release as `<runtime> <version>`, which is `echo 1.0.0` for the assignment's `runtime`
    and `version`. With no runtime, they say "The release 1.0.0".
  - Before downloading anything, it refuses an address that isn't absolute `http(s)` and a SHA-256 that isn't 64 hex
    digits. The digest names the file, so this keeps it to one name in `<data>/bundles/`. An upper-case digest is
    treated as the same digest; the file is named in lower case.
  - It hashes the bundle as it streams to `.part`. A failed download, a cancelled one, or one whose digest differs
    deletes the `.part`.
  - The messages: "`echo 1.0.0 has no bundle for linux-arm64.`" "`echo 1.0.0's bundle for linux-x64 could not be
    downloaded: <address> answered 404 (Not Found).`" "`… downloaded from <address>, is not the one assigned: its
    SHA-256 is <actual>, not <expected>.`" A machine that isn't Linux x64 or arm64 fails as before.
  - `InstalledAsync` empties `<data>/bundles/`, including any folders in it. `SetupActions` already called it after
    `install` or `upgrade`, whether that succeeded or failed, so it needed no change.
- **`Bundle` lost `Downloaded`.** Every bundle is now a download, so the flag said nothing. The comments in
  `IBundleSource` say so.
- **Version check removed.** The check of the version's form (`RequireVersion`'s pattern) is gone. The version is no
  longer part of a path or an address.
- **Not in the spec: the `releases` preflight check is gone.** It sent a `HEAD` to `--releases`, or checked the
  folder. With no address until an assignment arrives, there's nothing to check beforehand. ADR-0019 says `local`
  knows nothing of the download host. `local`'s preflight is now `setup` alone. The protocol doesn't change, since
  which checks run is the supervisor's choice.
- **Not in the spec: `install` lost its provider options.** `--releases` was the only one. `InstallOptions.Releases`,
  `SystemdUnit.Render`'s arguments and the arguments passed to the install's `check` are removed, so the unit is
  `--data … --key-source systemd` again.
  - `install --releases …` is now refused like any argument `install` doesn't know.
  - A unit already installed with `--releases` still starts (R4). `LocalCheckTests` runs `check --releases
    https://example.com`: it doesn't fail, and no check mentions it. `LocalRegistration.Switches` is empty.
- **R5:**
  - The refusal is one of `local`'s checks before anything is made, so nothing is written. The message is R5's, word
    for word.
  - A launcher already there is kept. The message now says "placed by hand or by an installed version".
  - Uninstall hasn't changed: with no gateway installed, it removes the launcher, even one placed by hand.
- **Docs:** the variant README (`src/Cogito.Supervisor.Local/README.md`) describes the assignment's bundle, the one
  preflight check, and placing Setup by hand. It no longer mentions `--releases`.
- **Verified:**
  - `./build.cmd`: 578 tests, 550 passed, 28 Linux-only skipped. `Cogito.Supervisor.Providers.Local.Tests` (140) was
    run three times.
  - On Linux, in the .NET 10 SDK image, from a fresh clone sharing the Docker socket and the host network: `./build.sh
    default inputs smoke` three times. Each run: 578 tests, 572 passed, 6 Windows-only skipped.
  - Against the real echo 1.0.0: a throwaway program ran `AssignmentBundles` with the addresses and digests from
    `downloads.cogito2.ai/harness/index.json`.
    - The linux-x64 bundle (137,144,123 bytes) downloaded to `<sha256>.tar.gz` and its digest matched.
    - `InstalledAsync` left the folder empty.
    - A wrong digest failed naming both digests, and a missing address failed naming it and 404. Each left nothing.
  - R5 in an `ubuntu:24.04` container with systemd and sudo installed, as root, from this build's linux-x64 archive:
    - With no launcher, `./supervisor.sh install` printed R5's message and exited 2. It made no user, unit, rule,
      launcher or data folder.
    - With a launcher placed by hand, it got past that check and kept the launcher. It stopped at `systemctl
      daemon-reload`, because the container has no systemd as PID 1.
- **Not done (the owner):**
  - The Implementation Plan's manual step 5: deploy echo 1.0.0 on a real Ubuntu machine with Setup placed by hand. It
    needs a machine that boots systemd, with a platform that assigns echo 1.0.0.
  - The comment on cogitosystems/releases#6 (Non-Development Tasks).

## References

- #7, #3, #4, #5, #12, #11; cogito2 ADR-0282, ADR-0340, ADR-0342, ADR-0452, ADR-0454, ADR-0455, ADR-0458, ADR-0499,
  draft ADR-0500; cogitosystems/cogito2#246, #257, #259; cogitosystems/releases#6
