# Feature 0004: The supervisors are built and tested here

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #4 |
| ADRs   | ADR-0001, ADR-0002, ADR-0003 |

## Narrative

> As the owner of Cogito²
> In order that the supervisors are developed, built and tested in the open, apart from cogito2
> I want their code, its client libraries and its build here, standing alone

## Problem

The supervisor's code, the client libraries it builds against and its build all live in cogito2, tangled with
cogito2's build program and with two providers that are to stay private. The epic (#11) moves the code first and
reshapes it here (#1, #3). Until the code is here and building on its own, none of that reshaping can start.

## Acceptance Signals

- A clean clone, given a `read:packages` token for the private feed, builds and passes its tests with `./build.sh`, on
  Linux x64 and arm64, with no other repository checked out beside it.
- The linux-arm64 archive, built and run on an arm64 runner, starts and refuses with exit code 2 when given no key
  source.
- A store written by a cogito2-built supervisor opens with a supervisor built here (same package, same key names).
- `grep` finds no `hetzner`, `IncludeHetzner`, `ProcessProvider` or `GatewayBuilds` in the tree.

## Architectural Fit

The import of the code that #1 and #3 will reshape, unchanged except for what leaves with `hetzner` and `process`
([ADR-0001](../architecture/0001-the-supervisors-start-here-standalone-without-hetzner-or-process.md)), arriving
without its history ([ADR-0002](../architecture/0002-the-code-arrives-as-a-fresh-import.md)), and built by a build
program of its own ([ADR-0003](../architecture/0003-a-build-program-of-its-own.md)). It keeps names (D4) and
cogito2's own decisions as they stand; this spec makes no design change to the supervisor itself.

## Compatibility

None changed, by intent:

- **Store:** the same `Cogito.Extensions.Secrets` package and version as cogito2 at the import commit, and the same key
  names (`supervisor-private-key`, `supervisor-platform-url`, `-node-id`, `-enrollment-token`). Existing stores open.
- **Protocol:** `Cogito2.Shared.Connection` arrives unchanged, problem types (`urn:cogito2:…`) included.
- **Command line and exit codes:** unchanged, except that `--provider process` is gone (it exits 1, `NoProvider`, as
  any unknown provider does), and with it `--gateway`, `--gateways` and `--runtime`, which only `process` read.
  `hetzner` was already compiled out of the release archives.
- **Provider kinds:** `local` only.
- **Reported version:** the supervisor's version now comes from this repository's tags (MinVer, minimum `0.1`), not
  cogito2's. Nothing built here is released until #12, which settles the version line.

## Requirements

### Functional

- **R1 — The import.** The projects below are in this repository, building against each other and nuget.org, plus
  `Cogito.Extensions.Secrets` from the private feed, and nothing else.
- **R2 — Without `hetzner` and `process`.** No code, test, setting, message or comment refers to them, except
  `IProcesses` and `Processes`, which `local` uses.
- **R3 — The build.** `build.sh`/`build.cmd` run `build/Build.csproj` with the targets `build`, `test`, `archive`,
  `smoke` and `standalone`; the default runs `standalone`, `test` and `archive`.
- **R4 — Archives.** `archive` writes `artifacts/archives/supervisor-<version>-<rid>.tar.gz` for `linux-x64` and
  `linux-arm64`: `Supervisor.Host` (self-contained, single file, executable), `appsettings.json` and `supervisor.sh`
  (executable). No Setup (D6).
- **R5 — Smoke.** `smoke` extracts this machine's archive, runs `Supervisor.Host --data <temporary folder>` with no key
  source in the environment, and expects exit code 2 within a minute.

**Amended by the owner (2026-12-03): smoke passes a provider's refusal, and `supervisor.sh` is optional.**

- **R5.** `smoke` runs each variant's archive for this machine with `--data` and no settings, and passes when the
  supervisor exits within a minute, having printed a reason, with **2** (no key source) or **1** (`BadArgument`: its
  provider refused its options). `SupervisorProgram` checks the provider's options (`provider.Validate`) before it
  resolves the key source, so a variant whose provider requires a setting (`azure` and `aws`, #9 and #10, or a fork's)
  exits 1, though it started, read its settings and refused just as the test means. Either code proves the start: the
  runtime loaded on this machine and the program ran to a refusal it would give anywhere. Any other code, no exit within
  the minute, or nothing printed still fails, showing the code and the output. The target's summary names the code it
  got and why that proves the start.
- **R4.** An archive holds `supervisor.sh` only when the variant's publish writes one, so a container-only variant
  ships no script that nothing runs. `cogito-supervisor`, `appsettings.json` and `inputs.json` stay required. `local`
  ships one, so its archives are unchanged, and the installer (feature 0012) still refuses an archive without one.
- **R6 — Standalone.** `standalone` fails if any `ProjectReference` or `Import` resolves outside the repository, or if
  any package comes from a source other than nuget.org except those on an allow-list in `build/`
  (today: `Cogito.Extensions.Secrets`, removed by #1). It's the check #13 relies on.
- **R7 — CI.** `.github/workflows/build.yml` runs on pushes to `main` and on pull requests: an `x64` job
  (`ubuntu-latest`, `./build.sh`) and an `arm64` job (`ubuntu-24.04-arm`, `./build.sh test smoke`), uploading the
  archives and test reports.

### Non-functional

- **Reliability** — the arm64 job runs natively, not under emulation. A restore that can't reach the private feed fails
  with NuGet's own error naming the source.
- **Security** — the feed token is a repository secret, read only by restore, with `packages: read`. It isn't exposed
  to pull requests from forks: the repository is private now, and #13 removes the feed before it goes public. The
  store stays encrypted (Principle 1); nothing here changes how.
- **Observability** — the build logs each archive's path and SHA-256; CI keeps the TUnit reports.

## Acceptance Criteria

> **R1, R3 — a clean build**
> Given a clean clone of this repository, and no other repository beside it
> And a token that can read the private feed
> When `./build.sh` runs
> Then every project builds, every test passes, and two archives are written

> **R1 — no feed access**
> Given a clean clone and no token for the private feed
> When `./build.sh` runs
> Then restore fails, naming the `cogitosystems` source, and nothing is built

> **R2 — the private providers are gone**
> Given the imported tree
> When it is searched for `hetzner`, `IncludeHetzner`, `HETZNER`, `ProcessProvider` and `GatewayBuilds`
> Then nothing is found

> **R2 — `process` is an unknown provider**
> Given a supervisor built here
> When it is started with `--provider process`
> Then it exits with code 1 (`NoProvider`), naming `local` as the provider it knows

> **R4 — the archive's contents**
> Given `./build.sh archive` has run
> When `supervisor-<version>-linux-x64.tar.gz` is listed
> Then it holds exactly `Supervisor.Host`, `appsettings.json` and `supervisor.sh`, and the first and last are executable

> **R5 — smoke on arm64**
> Given the linux-arm64 archive, on an arm64 machine
> When `Supervisor.Host --data <empty folder>` runs with no key source
> Then it exits with code 2 within a minute

> **R5 — smoke when the provider refuses its options** (amended)
> Given a variant whose provider requires an option
> When `smoke` runs its archive with no settings
> Then it exits with code 1 within a minute, printing the provider's message
> And the target passes, saying it got 1 because the provider refused its options

> **R5 — smoke when it refuses without a reason** (amended)
> Given an archive whose program exits 1 printing nothing
> When `smoke` runs
> Then the target fails, saying it printed nothing

> **R4 — a container-only variant's archive** (amended)
> Given a variant whose project writes no `supervisor.sh`
> When `./build.sh archive` runs
> Then its archives hold `cogito-supervisor`, `appsettings.json` and `inputs.json`, and no `supervisor.sh`

> **R5 — smoke when it doesn't start**
> Given an archive whose program cannot start on this machine
> When `smoke` runs
> Then the target fails, showing the program's output and its exit code

> **R6 — a reference out of the repository**
> Given a project with a `ProjectReference` to `../../cogito2/…`
> When `./build.sh standalone` runs
> Then it fails, naming the project and the reference

> **R6 — a private package not on the allow-list**
> Given a project referencing `Cogito.Extensions.Build`
> When `./build.sh standalone` runs
> Then it fails, naming the package

> **Compatibility — an existing store**
> Given a data folder written by a supervisor built from cogito2, with its store key
> When a supervisor built here starts on it with the same key source
> Then it opens the store and connects as the same supervisor, without asking for a connection key

## Scope Boundaries

Not in scope:

- Renaming projects, namespaces or packages, publishing packages, or removing `Cogito.Extensions.Secrets` (#1).
- Any change to the supervisor's behaviour, its plug-in shape or the `IncludeHetzner` replacement (#3).
- An end-to-end suite; `Supervisor.Tests.Docker` doesn't move (#5).
- Releasing, signing or publishing archives, and where the archive's Setup comes from (#12, #7).
- LICENSE, CONTRIBUTING, CODEOWNERS, branch protection, going public (#13).
- Any change to cogito2 (ADR-0001).
- Windows archives (`win-x64`): the supervisor installs under systemd; the key source `dpapi` still builds and is
  unit-tested.

## Design

### Layout

```
Supervisors.slnx
global.json                 SDK 10.0.301, latestFeature; Microsoft.Testing.Platform (as cogito2)
NuGet.config                nuget.org; cogitosystems mapped to Cogito.Extensions.Secrets only
Directory.Build.props       MinVer (minimum 0.1), Microsoft.SourceLink.GitHub, SourceLink.props (from the two
                            Directory.Build.props of supervisor/src and shared/src, which are identical)
Directory.Build.targets     DropNativeSymbols (as cogito2)
Directory.Packages.props    the versions the imported projects use, and no others
SourceLink.props
build.sh, build.cmd         dotnet run --project build -- "$@"
build/
  Build.csproj              Bullseye, SimpleExec
  Program.cs                the targets
  Archive.cs                R4
  Smoke.cs                  R5
  Standalone.cs             R6, with its allow-list
src/
  Supervisor.Host/          from supervisor/src (R2 applied)
  Supervisor.Providers/
  Cogito2.Shared.Connection/   from shared/src
  Cogito2.Shared.Sealing/
  Cogito2.Shared.Secrets/
  Cogito2.Shared.Secrets.Azure/
tests/
  Supervisor.Host.Tests/       (R2 applied)
  Cogito2.Shared.Connection.Tests/   with Eventually.cs imported from Cogito2.Tests.Sdk
  Cogito2.Shared.Sealing.Tests/
  Cogito2.Shared.Secrets.Tests/
.github/workflows/build.yml
README.md                   the repository's; the supervisor's README below it, under src/Supervisor.Host
```

`src/` and `tests/` are flat: cogito2's `supervisor/` and `shared/` split existed to separate areas of one repository,
and here there is one. Project folders and names are unchanged (D4), so a file compares with its cogito2 original by
path below `src/` or `tests/`.

### Removals for R2

| File | Change |
|---|---|
| `src/Supervisor.Host/Supervisor.Host.csproj` | Drop `IncludeHetzner`, `HETZNER` and the conditional `ProjectReference`; fix the remaining `ProjectReference` paths. |
| `src/Supervisor.Host/Program.cs` | Drop the seven `#if HETZNER` blocks (keeping each `#else` side); drop the `process` branch from argument handling (lines 112–135), `ProviderOf` (399–403), the catalogue's `machineBound` test (177) and `Providers` (62–64, now `"local"`); drop `--gateway`, `--gateways` and `--runtime`, which only `process` reads. |
| `src/Supervisor.Host/Providers/Process/ProcessProvider.cs`, `GatewayBuilds.cs` | Delete. `IProcesses.cs` and `Processes.cs` stay. |
| `src/Supervisor.Host/Installation/Installer.cs` | Line 232's refusal no longer suggests `--provider process`. |
| The remaining mentions (26 across the host's `.cs` files) | Each comment or message naming `process` or `hetzner` is reworded or removed. |
| `tests/Supervisor.Host.Tests/HetznerCompositionTests.cs`, `Work/ProcessProviderTests.cs` | Delete. |
| `tests/Supervisor.Host.Tests/Preflight/PreflightTests.cs` | Drop the `process` tests (163–231) and the `using`. |
| `tests/Supervisor.Host.Tests/Preflight/CheckCommandTests.cs` | Drop the `process` test (57); add one for `--provider process` exiting as unknown. |
| `tests/Supervisor.Host.Tests/Work/FakeProcesses.cs` | Replace `ProcessProvider.IdentityFile` with what `local`'s tests need, or drop the line. |
| `src/Supervisor.Host/README.md` | Remove `hetzner`, `process` and the container suite; qualify cogito2 ADRs (`cogito2 ADR-0300`) and drop links into cogito2's `docs/`. |

Test helpers that only exist for `process` go with it.

### The import commit

One commit, `#4 Imported the supervisors from cogitosystems/cogito2@<sha>`, holding the import with R2 applied. The
build, CI and docs follow in later commits, so the import commit's diff against cogito2 is only the removals.

## Cross-Repository Work

None (ADR-0001). cogito2's rebuild of its private supervisors on this code, and retiring its `supervisor/`, are
cogito2's, later.

## Implementation Plan

1. Import (one commit): copy the projects in the layout above from cogito2 at a recorded commit, excluding `bin/`,
   `obj/` and `TestResults/`; fix `ProjectReference` paths; add `Supervisors.slnx`, `global.json`, `NuGet.config`,
   `Directory.Build.props`, `Directory.Build.targets`, `Directory.Packages.props` (trimmed to what's referenced),
   `SourceLink.props`; apply the R2 removals; import `Eventually.cs` into `Cogito2.Shared.Connection.Tests` and drop its
   `Cogito2.Tests.Sdk` reference. `dotnet build` and `dotnet test` pass.
2. Build program: `build/Build.csproj`, `Program.cs` with `build`, `test` (over `Supervisors.slnx`, TUnit reports to
   `artifacts/test-results`), and the default target.
3. `Archive.cs` (R4): `dotnet publish src/Supervisor.Host -c Release -r <rid>`, then pack with tar modes set,
   logging path and SHA-256.
4. `Smoke.cs` (R5): extract this machine's rid's archive, run with `KeySource` and `Connection__*` removed from the
   environment, and expect exit 2 within a minute.
5. `Standalone.cs` (R6): evaluate each project's `ProjectReference`/`Import` paths and the restore's
   `project.assets.json` package sources against the allow-list.
6. `build.sh`, `build.cmd`; `.github/workflows/build.yml` (R7) with `NuGetPackageSourceCredentials_cogitosystems` from
   `vars.NUGET_AUTH_ACTOR` and `secrets.NUGET_AUTH_TOKEN`.
7. README at the root: what this is, how to build (the token), and the epic.

## Testing Strategy

| Scenario | Layer | How |
|---|---|---|
| Clean build; archive contents | Integration | CI's `x64` job on every push |
| Smoke on arm64 | Integration | CI's `arm64` job |
| Smoke passes a provider's refusal; refuses a silent exit; no `supervisor.sh` (R5, R4, amended) | Integration | Manual, as the build program has no test project (feature 0017): add a scratch container variant under `src/` with no `supervisor.sh` whose `Validate` throws `ProviderOptionsException` without `--region`; run `./build.sh build archive smoke` on Linux; expect its archives without `supervisor.sh`, `local` passing on 2 and the scratch variant on 1, each naming why. Make its `Main` return 1 before `SupervisorProgram.Run`; expect the target to fail, saying it printed nothing. Delete it. Done 2026-12-03 in `mcr.microsoft.com/dotnet/sdk:10.0` (linux-x64). |
| No feed access | Manual | Run `./build.sh` in a clean clone with no token; expect the restore error |
| Private providers gone | Manual | `git grep -i -E "hetzner\|ProcessProvider\|GatewayBuilds"` returns nothing |
| `process` is unknown | Unit | `CheckCommandTests` |
| `standalone` failures | Manual | Add a reference out of the repository, and `Cogito.Extensions.Build`, to a scratch branch; run the target; expect each failure named. Revert. |
| An existing store | Manual | On a Linux machine with a supervisor installed from a cogito2 archive: stop it, run a supervisor built here with `--data` on its folder and the same `--key-source`; expect "connecting to" with the same node id and no prompt. |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Repository variable `NUGET_AUTH_ACTOR` and secret `NUGET_AUTH_TOKEN` (a `read:packages` token) | Owner | Pending |
| Confirm `ubuntu-24.04-arm` runners are available to this repository | Owner | Pending |
| Record the cogito2 commit the import is taken from | Implementer | Done: cogitosystems/cogito2@54d2323 |
| The existing-store check above | Owner | After implementation |

## Open Questions

- **The archive's Setup (D6).** Archives here carry none, so `install --provider local` from them refuses. Where the
  launcher comes from is settled in #7, before #12 releases anything.
- **The version line.** Versions restart at `0.1` from this repository's tags. Whether the first release continues
  cogito2's numbering is #12's.

## Decisions

| # | Decision | Record |
|---|---|---|
| D1 | `hetzner` and `process` don't move, and the target state has neither; no dependency on cogito2 either way until the code is settled | [ADR-0001](../architecture/0001-the-supervisors-start-here-standalone-without-hetzner-or-process.md) |
| D2 | A fresh import, naming its cogito2 commit, without history | [ADR-0002](../architecture/0002-the-code-arrives-as-a-fresh-import.md) |
| D3 | A build program of its own, from nuget.org only | [ADR-0003](../architecture/0003-a-build-program-of-its-own.md) |
| D4 | Names are kept; #1 renames | Here: it defers a choice |
| D5 | Archives are built here, unpublished; #12 publishes | Here: a scope choice |
| D6 | Archives carry no Setup; its source is settled in #7 before #12 | Here: a scope choice |

## Definition of Ready

Walked 2026-12-02 with the owner.

| Item | | Where |
|---|---|---|
| Narrative | Met | Narrative |
| Independent | Met | No incomplete feature here or in cogito2 is needed (ADR-0001). The feed token is a non-development task. `ubuntu-24.04-arm` already runs cogito2's private CI in the same organization. |
| Single session | Met | Implementation Plan: seven steps, the first and largest mechanical |
| Negotiable | Met | Requirements state outcomes; the layout and targets may change in implementation without changing them |
| Testable | Met | Testing Strategy |
| Gherkin scenarios | Met | Acceptance Criteria: happy (clean build, archive, smoke), sad (no feed, smoke failure, references out, private package), edge (`--provider process`, an existing store) |
| Acceptance signals | Met | Acceptance Signals |
| Test layers | Met | Testing Strategy. There's no end-to-end layer: #5. |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design: layout, the removals table, the import commit |
| Cross-repository work | Met | None (ADR-0001) |
| Compatibility surfaces | Met | Compatibility: the store, protocol and exit codes are unchanged; `--provider process` and its three options are gone; the reported version restarts at `0.1`, unreleased until #12 |
| Nothing unpublishable | Met | No private code copied in; `Eventually.cs` is cogito2's own test code, not `extensions`'. The 26 mentions are swept by R2. |
| Private dependencies named | Met | `Cogito.Extensions.Secrets`, from the private feed, removed by #1; the gate is #13, checked by `standalone` (R6) |
| ADRs | Met | ADR-0001, ADR-0002, ADR-0003; D4–D6 recorded here |
| Secrets | Met | The store is unchanged; the feed token is a repository secret with `packages: read` |
| Access | Met | Unchanged for the supervisor. CI runs on pushes and pull requests in a private repository; no fork can reach the token. |
| Observability | Met | Archive paths and SHA-256 logged; TUnit reports kept |
| Failure modes | Met | Feed unreachable, smoke failure and a reference out of the repository each fail with a named cause |
| Non-development tasks | Met | Non-Development Tasks |

## References

- #4, #11 (epic), #1, #3, #5, #7, #12, #13
- cogito2 ADR-0049, ADR-0277, ADR-0278, ADR-0340, ADR-0341, ADR-0474
- cogito2: `supervisor/`, `shared/src`, `pipelines/Build/Distribution/SupervisorArchive.cs`, `Arm64Smoke.cs`
