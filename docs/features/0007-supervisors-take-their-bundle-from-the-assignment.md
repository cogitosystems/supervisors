# Feature 0007: Supervisors take their bundle from the assignment

| Field  | Value |
|--------|-------|
| Status | Ready |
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

## References

- #7, #3, #4, #5, #12, #11; cogito2 ADR-0282, ADR-0340, ADR-0342, ADR-0452, ADR-0454, ADR-0455, ADR-0458, ADR-0499,
  draft ADR-0500; cogitosystems/cogito2#246, #257, #259; cogitosystems/releases#6
