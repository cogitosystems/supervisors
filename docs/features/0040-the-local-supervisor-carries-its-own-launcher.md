# Feature 0040: The local supervisor carries its own launcher, which runs the Setup of the bundle it is given

| Field  | Value  |
|--------|--------|
| Status | Complete |
| Issue  | #40    |
| ADRs   | ADR-0061, ADR-0062 |

## Narrative

> As someone running a `local` supervisor
> In order that a supervisor release never has to be paired with a gateway, and installs whatever harness release the
> platform assigns
> I want the one root program its sudoers rule names to be the supervisor's own, checking each bundle against the
> supervisor's keys and running that bundle's Setup

## Problem

Today `install` places the archive's Setup (`setup/Cogito2.Gateway.Setup`, from a gateway `releases` pins) as
`/usr/local/sbin/cogito-gateway-setup` (ADR-0020, cogito2 ADR-0340), and each newer installed Setup replaces it
(cogito2 ADR-0521). That Setup only bootstraps a machine, yet ties every supervisor release to a gateway: local 0.1.0
carried a Setup speaking launcher contract `1.0` beside a supervisor driving `2.0`, and 0.1.1 existed only to carry
gateway 0.7.0's. cogitosystems/releases ADR-0008 decided that the official archive carries the supervisor's own
`cogito-launcher` instead, and that no supervisor release names a gateway. This issue builds that launcher here.

## Acceptance Signals

- A new machine installs an official `local` archive and deploys whatever harness release the platform assigns, with
  no gateway pinned anywhere in the supervisor release.
- `sudo -l -U cogito-supervisor` lists `/usr/local/sbin/cogito-launcher` and nothing else.
- A harness release whose Setup states only a launcher contract `3.x` is reported `failed` by name
  (`… speaks launcher contract 3.0, and this supervisor speaks 2.5 …`), and the harness keeps running the version it had.
- A harness removed keeping its data, and deployed again, reconnects without a new key, though it was the machine's
  only harness.

## Architectural Fit

- **A new project, `src/Cogito.Supervisor.Launcher`**, an executable `cogito-launcher` over `Cogito.Supervisor.Bundles`
  only (ADR-0061). It is part of the `local` provider's machine side, not of the host.
- **`Cogito.Supervisor.Providers.Local`**: `Launcher.DefaultPath` and the `Installer` move to the new launcher.
  `AssignmentBundles` reads the bundle's manifest (ADR-0062).
- **`Cogito.Supervisor.Providers` (`Setup/`)**: `Bundle` carries the contracts its Setup states, and `SetupActions`
  refuses one of another major. `SetupActions.LauncherPath` stays the cloud VMs' path.
- **The build**: `local`'s project publishes the launcher beside `cogito-supervisor`, and `Archive` packs it.
- **`protocol/launcher.md`** (ADR-0010): `local`'s launcher and path, the manifest's `launcher`, version `2.5`.

## Compatibility

- **The launcher contract**: `2.5`, additive (ADR-0062). Setup's targets, options, output and exit codes are unchanged.
  The launcher's path for `local` is now `/usr/local/sbin/cogito-launcher`; for `azure` and `aws` it is unchanged.
- **The command line and exit codes**: `install` and `uninstall` keep their options; `install` gains two refusals
  (exit `2`, as its other refusals): an archive with no `cogito-launcher`, and a machine set up by local 0.1.x.
- **Machines running local 0.1.x** are reinstalled (ADR-0061, Principle 8): their gateways are removed, purging, and the
  old supervisor uninstalled, before this one installs.
- **The archive**: `supervisor-local-<v>-<rid>.tar.gz` gains `cogito-launcher` (`0755`) and never holds `setup/`, as
  cogitosystems/releases ADR-0008 expects. Other variants' archives are unchanged.
- **The supervisor's store, the protocol, provider kinds**: none.

## Requirements

### Functional

- **R1 The launcher program.** `cogito-launcher <target> [options]`, a self-contained executable built from
  `src/Cogito.Supervisor.Launcher`, behaves as ADR-0061 states: with `--bundle`, extract to
  `/var/lib/cogito/launcher/staging/<guid>/`, verify (`SignatureVerifier.Default`), read the manifest
  (`BundleLayout.Read`), refuse another runtime identifier and a stated contract of another major (R6), run the
  extracted Setup with every argument but `--bundle <path>` and standard input passed through, keep the resident (R2),
  delete the staging folder; without, run the resident Setup, or with none answer `status` / refuse.
- **R2 The resident Setup.** Kept at `/var/lib/cogito/launcher/setup/Cogito2.Gateway.Setup`, its version in
  `/var/lib/cogito/launcher/launcher.json` (`{ "version": "…" }`), replaced only by a higher SemVer version, written to
  a temporary name and renamed, after a bundled run whatever its exit code.
- **R3 Refusals of its own** (exit `2`, one last line saying why): not root; its own file, the resident or a folder
  above either not root's or group- or other-writable; a bundle that doesn't verify, isn't for the machine's runtime
  identifier, or states no contract of the launcher's major; no resident for a target other than `status`; no target.
- **R4 Output and exit codes**: a delegated run's output and exit code are passed on unchanged; its own lines start
  `cogito-launcher:` and never `sudo:`.
- **R5 The archive.** `local`'s project publishes `cogito-launcher` beside `cogito-supervisor` for the same runtime
  identifier; `Archive` packs it (`0755`) when the publish wrote it. No other variant's publish writes it.
- **R6 The contract check.** `AssignmentBundles` reads `manifest.json`'s `launcher` from the downloaded archive into
  `Bundle.LauncherContracts` (`null` when absent or unreadable as a list of `MAJOR.MINOR`); `SetupActions` fails an
  `install` or `upgrade` whose list holds no entry of `SetupActions.LauncherContract`'s major, naming the release, its
  contracts and the supervisor's, before the launcher is run; the bundle is deleted as on any failure.
- **R7 `install`** places `/usr/local/sbin/cogito-launcher` from beside the supervisor every time (root, `0755`,
  temporary name renamed), writes the rule naming it, and refuses (exit `2`, nothing changed) an archive without it,
  and a machine with any `/etc/cogito/gateway/*/setup.json` and no `/var/lib/cogito/launcher/launcher.json`, naming the
  harnesses and the steps (remove each harness purging, uninstall the old supervisor, install again).
- **R8 `uninstall`** removes the rule; and `/usr/local/sbin/cogito-launcher` and `/var/lib/cogito/launcher/` when no
  `/etc/cogito/gateway/*/setup.json` remains. It never touches `/usr/local/sbin/cogito-gateway-setup`.
- **R9 The supervisor runs the new path**: `Launcher.DefaultPath` is `/usr/local/sbin/cogito-launcher`; a refusal by
  `sudo` still names `install` as the remedy.
- **R10 The contract document**: `protocol/launcher.md` at `2.5`, `versions.json`'s `launcher` `2.5`, ADR-0020
  superseded.

### Non-functional

- **Reliability** — a bundled run cut short (killed, reboot) leaves at most a staging folder, deleted by the next
  bundled run (every folder under `staging/` older than the run); the resident is renamed into place whole. A download
  cut short never reaches the launcher (ADR-0019).
- **Security** — the sudoers rule names one root-owned program, which runs only a Setup from a bundle verified against
  `BundleKeys`, or the resident it kept from one; no option, variable or build adds a key. Standard input (the
  connection key) is passed to Setup and never written or logged. Setup still verifies the same bundle with its own keys
  (cogito2 ADR-0282).
- **Observability** — the launcher writes one line per step (`verified <version> for <rid> with bundle-1`,
  `kept Setup <version> as resident`, `running Setup <version>`) before Setup's own; the supervisor logs them at Debug as
  it logs Setup's (`Launcher.RunAsync`). The contract refusal is the action's `failed` report.

## Acceptance Criteria

> **R1, R2: a first deploy on a new machine**
> Given a machine where `install` has placed `cogito-launcher` and no bundle has been run
> When the supervisor deploys harness `h1` at echo 1.0.0
> Then `status --harness h1` answers that nothing is installed, the launcher verifies the bundle, runs its Setup, which
> stages and installs it, and keeps that Setup as resident at version 1.0.0

> **R2: the resident only moves forward**
> Given a resident Setup at 1.2.0
> When harness `h2` is installed at 1.1.0 through the launcher
> Then `h2` runs 1.1.0 and the resident stays 1.2.0

> **R2: a kept connection is still seen**
> Given harness `h1`, the machine's only one, removed keeping its data, so no version remains under `/opt`
> When it is deployed again
> Then `status` (run by the resident) says it is connected, no connection key is fetched, and it is installed keeping
> its connection

> **R3: a bundle not signed by a key the supervisor holds**
> When the launcher is given a bundle whose `SHA256SUMS.sig` no `BundleKeys` key verifies
> Then it exits `2` saying the signature is not Cogito's, runs nothing from it, keeps no resident, and leaves no staging
> folder

> **R3: no resident**
> Given no bundle has been run through the launcher
> When `machine-status` is run
> Then it exits `2` saying no harness bundle has been run on this machine yet, and the supervisor skips the read with
> that line

> **R3: the launcher's file is writable by another**
> Given `/usr/local/sbin/cogito-launcher` is group-writable
> When it is run
> Then it exits `2` naming the file, and runs nothing

> **R6: a Setup of another major**
> Given an assignment at a release whose bundle's manifest states `"launcher": ["3.0"]`
> When the supervisor deploys it
> Then the action fails naming the release, `3.0` and `2.5`, the launcher is not run, the bundle is deleted, and the
> harness's gateway is as it was

> **R6: a Setup stating two majors, and one stating none**
> Given a bundle stating `["2.6", "3.0"]`, and another with no `launcher`
> When each is deployed
> Then each is installed

> **R7: install over local 0.1.x**
> Given a machine with `/etc/cogito/gateway/<h1>/setup.json` and no `/var/lib/cogito/launcher/launcher.json`
> When `supervisor.sh install` runs
> Then it exits `2` naming `h1` and the steps to reinstall, and changes nothing

> **R7: an archive without the launcher**
> When `install` runs from an archive with no `cogito-launcher` beside the supervisor
> Then it exits `2` saying the archive carries no launcher, and changes nothing

> **R7: reinstalling replaces the launcher**
> Given a launcher placed by an older supervisor
> When a newer supervisor is installed
> Then `/usr/local/sbin/cogito-launcher` is the newer one, root's, `0755`

> **R8: uninstall with a gateway still installed**
> Given `/etc/cogito/gateway/<h1>/setup.json`
> When `uninstall` runs
> Then the rule is removed, and the launcher, `/var/lib/cogito/launcher/` and the gateway are kept

> **R5: the archive**
> When `./build.sh archives` runs
> Then `supervisor-local-<v>-<rid>.tar.gz` holds `cogito-supervisor`, `cogito-launcher`, `appsettings.json`,
> `supervisor.sh` and `inputs.json`, both programs `0755`, and no `setup/`; no other variant's archive holds
> `cogito-launcher`

## Scope Boundaries

- **Not `azure` or `aws`.** Their machines' launcher stays a gateway's Setup at
  `/usr/local/sbin/cogito-gateway-setup`; they don't read the manifest's `launcher` (ADR-0062).
- **Not Setup.** Staging into `/opt`, version dispatch, `status` and the machine targets stay Setup's.
  Setup no longer placing `/usr/local/sbin/cogito-gateway-setup` on `local`, and the manifest field, are cogito2's
  (cogitosystems/cogito2#289).
- **Not the releases pipeline.** Dropping the `setup` pin, refusing `setup/` and pinning the first tag are
  cogitosystems/releases#12's, in the pull request that pins it.
- **No migration of 0.1.x machines**: reinstalled.
- **Not `debug`** (a fork's) and not a launcher for Windows.

## Design

### `src/Cogito.Supervisor.Launcher`

- `Cogito.Supervisor.Launcher.csproj`: `Exe`, `AssemblyName` `cogito-launcher`, `InvariantGlobalization`,
  self-contained single file when a runtime identifier is given; references `Cogito.Supervisor.Bundles` only (an
  `InternalsVisibleTo` for its tests' keys).
- `Program.Main(args)` → `LauncherProgram.RunAsync(args, ILauncherHost, TextWriter output, Stream input, IBundleVerifier
  verifier)`: the tests' entry.
- `LauncherPaths`: `Self = /usr/local/sbin/cogito-launcher`, `Root = /var/lib/cogito/launcher`, `Staging`,
  `ResidentSetup`, `Record`.
- `ILauncherHost` / `LinuxLauncherHost`: `IsRoot`, `OwnerAndMode(path)`, `RunAsync(file, args, stdin)`, the file
  operations, `RuntimeIdentifier`; a fake for the tests.
- `Arguments.Split(args)` → `(target, bundle?, rest)`: `--bundle <path>` taken out, all else passed through as given.
- `Resident.Read()` / `Resident.KeepAsync(BundleLayout)`: the record and SemVer comparison (`SemVer.Compare`, written
  here from SemVer 2.0.0's precedence).
- `ContractCheck.Speaks(IReadOnlyList<string>? stated, string speaks)`, shared with the supervisor by a linked source
  file (`src/Cogito.Supervisor.Bundles/LauncherContracts.cs`, so both read the same rule) and the manifest's
  `launcher` read by `BundleLayout` (`LauncherContracts`, `null` when absent).
- `LauncherException(code, message)`; refusals are `2`, the unexpected `1`.

### `Cogito.Supervisor.Bundles`

- `BundleLayout` gains `LauncherContracts` (`IReadOnlyList<string>?`), read from `manifest.json`'s `launcher`.
- `LauncherContracts.Speaks(stated, speaks)`: `true` when `stated` is `null`, or holds an entry whose major is
  `speaks`'s; `LauncherContracts.Describe(...)` for the refusal's words.
- `BundleArchive.ReadManifest(string tarGz)`: `manifest.json` out of a `.tar.gz` (`System.Formats.Tar` over a
  `GZipStream`), nothing written to disk, `null` when absent.

### `Cogito.Supervisor.Providers`

- `Bundle(string Path, IReadOnlyList<string>? LauncherContracts = null)`.
- `SetupActions.LauncherContract = "2.5"` (from `versions.json`'s `launcher`, as today's constants are); before
  `install`/`upgrade` in `DeployAsync` and the update path: `LauncherContracts.Speaks` or `WorkFailedException`
  (`Harness release echo 1.4.0's Setup speaks launcher contract 3.0, and this supervisor speaks 2.5: a supervisor
  release that speaks 3 installs it.`).

### `Cogito.Supervisor.Providers.Local`

- `AssignmentBundles.GetAsync`: after the SHA-256, `BundleArchive.ReadManifest` → `Bundle.LauncherContracts`.
- `Launcher.DefaultPath = "/usr/local/sbin/cogito-launcher"` (its own constant, no longer `SetupActions.LauncherPath`).
- `Installer`: `LauncherBeside = "cogito-launcher"`; `RequireLauncherPrerequisites` refuses an archive without it and
  a 0.1.x machine (`GatewayStates`, `/var/lib/cogito/launcher/launcher.json`); `LauncherAsync` always places it;
  `Uninstall` removes `/var/lib/cogito/launcher/` with the launcher.

### The build

- `src/Cogito.Supervisor.Local/Cogito.Supervisor.Local.csproj`: a target after `Publish` that publishes
  `Cogito.Supervisor.Launcher` for the same `RuntimeIdentifier` into the publish folder (declared by the variant's
  project, ADR-0024: a fork's local-based variant does the same).
- `build/Archive.cs`: `Files` gains `("cogito-launcher", true, true)`. `build/Smoke.cs`: the local archive's smoke runs
  `cogito-launcher` with no target and expects exit `2` and its usage.

### The launcher's run with a bundle

```
supervisor ──sudo -n /usr/local/sbin/cogito-launcher install --harness h --bundle b.tar.gz──▶ launcher (root)
launcher: refuse unless root and its files root's
launcher: tar -xzf b.tar.gz -C /var/lib/cogito/launcher/staging/<guid> --no-same-owner
launcher: SignatureVerifier.Default.Verify; BundleLayout.Read; rid; LauncherContracts.Speaks
launcher ──<guid>/setup/Cogito2.Gateway.Setup install --harness h (stdin: key)──▶ Setup (in a bundle)
Setup: stages <guid> into /opt/cogito/gateway/<v>/ (its own check), runs that version's install
launcher: resident ← <guid>/setup/Cogito2.Gateway.Setup if <v> > record; delete <guid>; exit with Setup's code
```

## Cross-Repository Work

| What another repository must do | Issue | Status |
|---|---|---|
| Setup writes `"launcher": [<the contracts it speaks>]` in every bundle's `manifest.json` (ADR-0062) | cogitosystems/cogito2#289 | Open: to be added to it |
| Setup stops converging `/usr/local/sbin/cogito-gateway-setup` (and `launcher.json`) on a machine whose launcher is `/usr/local/sbin/cogito-launcher`; cogito2 ADR-0340, ADR-0278 and ADR-0521 marked superseded for `local` | cogitosystems/cogito2#289 | Open |
| Setup run from an extracted bundle by another root program keeps staging itself and running the staged version (cogito2 ADR-0278, unchanged: stated so it stays) | cogitosystems/cogito2#289 | Open: to be added to it |
| A harness release carrying the field is published | cogitosystems/cogito2 (release) | After #289 |
| `releases`: drop the `setup` pin and pin the first tag carrying `cogito-launcher` | cogitosystems/releases#12 | Waits on this tag |

**The first tag waits on cogito2 (decision 5: T2).** The first supervisors tag whose `local` input carries
`cogito-launcher` is cut only after cogitosystems/cogito2#289 has shipped in a harness release the platform makes
current, so that the contract check is live from the first install and no stray launcher is placed. The code lands
before, untagged.

## Implementation Plan

One session, in this order:

1. `Cogito.Supervisor.Bundles`: `BundleLayout.LauncherContracts`, `LauncherContracts`, `BundleArchive.ReadManifest`,
   with tests.
2. `src/Cogito.Supervisor.Launcher` and `tests/Cogito.Supervisor.Launcher.Tests`: `Arguments`, `SemVer`, `Resident`,
   `LauncherProgram` over a fake host and test keys; one Integration test on Linux (skipped elsewhere) that runs the
   published launcher as a non-root user and expects the refusal.
3. `Providers`: `Bundle.LauncherContracts`, `SetupActions.LauncherContract` and the check, tests in
   `Providers.Tests`.
4. `Providers.Local`: `AssignmentBundles` reads the manifest; `Launcher.DefaultPath`; `Installer` changes; tests in
   `Providers.Local.Tests` (`LocalInstallTests`, `LocalProviderTests`).
5. Build: the local project's publish target, `Archive.Files`, `Smoke`; `Supervisors.slnx`.
6. `protocol/launcher.md` (2.5, the `local` launcher section, the manifest field), `versions.json`, `src/Cogito.Supervisor.Local/README.md`,
   ADR-0020's *Superseded by*, the ADR index.
7. `./build.sh` (all targets, archives), and the end-to-end suite.

## Testing Strategy

| Requirement | Layer | How |
|---|---|---|
| R1–R4 | Unit | `LauncherProgram` over a fake host: staging, verification (test keys), arguments, delegation, resident, refusals |
| R1, R3 | Integration | The published launcher run on Linux as a non-root user: refused, exit `2` |
| R5 | Integration | `./build.sh archives`: the local archive's file list and modes; `Smoke` runs the launcher |
| R6 | Unit | `LauncherContracts.Speaks`; `BundleArchive.ReadManifest` over generated archives; `SetupActions` deploy with each |
| R7–R9 | Unit | `Installer` over its fake host (`InstallerTestBase`) |
| R1, R2 | Manual | On a Debian 13 VM, once cogito2#289 ships: install the archive built here, deploy echo through a stand-in platform, remove keeping data with no other harness, deploy again (no new key), install an older release for a second harness (resident unchanged). Written up in the PR. |

## Non-Development Tasks

| Task | Owner | Status |
|---|---|---|
| Add the manifest field and the third row above to cogitosystems/cogito2#289 | Cameron | To do (asked before commenting) |
| Reinstall any machine running local 0.1.x | Cameron | When the first tag is out |
| Cut the first tag after cogito2#289's harness release is current, and tell releases#12 | Cameron | Waits |
| The manual procedure above on a Debian 13 VM | Cameron | With the PR |

## Open Questions

None.

## Definition of Ready

| Item | | |
|---|---|---|
| Narrative | Met | |
| Independent | Met | The code needs nothing from cogito2: a manifest without `launcher` is driven as today. The first tag is gated on cogitosystems/cogito2#289 (T2), a release step, not the implementation. |
| Single session | Met | Seven steps, one new small project |
| Negotiable | Met | |
| Testable | Met | Unit and integration automated; one written manual procedure on a VM |
| Gherkin | Met | Happy, sad and edge per requirement |
| Acceptance signals | Met | |
| Test layers | Met | *Testing Strategy* |
| Out of scope | Met | |
| Design committed | Met | |
| Cross-repository work | Met | cogitosystems/cogito2#289 (to be extended), cogitosystems/releases#12 |
| Compatibility | Met | Launcher contract 2.5 (additive), new path for `local`, two `install` refusals, 0.1.x reinstalled |
| Nothing unpublishable | Met | No private detail; cogito2 ADRs cited by number |
| Private dependencies | Met | None added |
| ADRs | Met | ADR-0061, ADR-0062 |
| Secrets | Met | The connection key passes on standard input only; no new secret at rest |
| Access | Met | One root program named by the rule; refusals listed (R3) |
| Observability | Met | |
| Failure modes | Met | Cut-short runs, bad bundles, no resident, contract mismatch |
| Non-development tasks | Met | |

## References

- #40; cogitosystems/releases#12, releases ADR-0008; cogitosystems/cogito2#289
- ADR-0007, ADR-0019, ADR-0020 (superseded), ADR-0028, ADR-0042, ADR-0061, ADR-0062
- cogito2 ADR-0278, ADR-0282, ADR-0298, ADR-0340, ADR-0341, ADR-0521

## Decisions taken in refinement

## Grounding (2026-12-06)

- **The sudo path** is `SetupActions.LauncherPath` (`src/Cogito.Supervisor.Providers/Setup/SetupActions.cs`), shared
  by `local`, `azure` and `aws`; `local`'s `Launcher` runs `sudo -n <path>`. The azure and aws providers run a bundle's
  Setup as root on a VM, and keep a gateway's Setup as their launcher (releases ADR-0008): nothing changes for them.
- **`Installer`** (`Providers.Local/Installation/Installer.cs`) refuses an archive with neither `setup/` nor a launcher
  already placed, copies `setup/Cogito2.Gateway.Setup` to the launcher path only when there is none, writes the
  sudoers rule naming it, and on `uninstall` removes the launcher only when no `/etc/cogito/gateway/*/setup.json`
  remains.
- **`Cogito.Supervisor.Bundles`** (ADR-0007) is already the bundle check, copied from Setup: `SignatureVerifier`,
  `Checksums`, `BundleLayout`, and `BundleKeys`, the list `supervisor.pem` is written from. Unused by `local` today.
- **Setup's own dispatch** (cogito2 `Program.SetupToRunAsync`): a Setup decides by where it runs.
  - *Launcher* (beside no bundle): with `--bundle` it stages the archive into `/opt/cogito/gateway/<version>/` (its
    own verifier, its compiled keys) and runs that version's Setup; without, it runs the Setup of the version
    `/etc/cogito/gateway/<id>/setup.json` names; `status`, `install-key` and the machine targets it answers itself.
  - *Bundle* (in an extracted bundle outside `/opt`): stages that folder, then runs the staged version's Setup.
  - *Version* (in `/opt/cogito/gateway/<version>/setup/`): runs the target itself. `install` and `upgrade` converge
    `/usr/local/sbin/cogito-gateway-setup` to themselves when newer (cogito2 ADR-0521), recorded in
    `/etc/cogito/gateway/launcher.json`.
- **Every deploy reads `status` first**, on a new machine too, and its `connected` decides whether a connection key is
  fetched (a fetch retires the identity a kept data folder holds, cogito2 ADR-0298). Setup's `connected` depends on
  the key source the gateway was installed with: not something to re-implement.
- **Versions under `/opt` go** when no instance names them (cogito2 ADR-0521): a harness removed keeping its data,
  with no other harness on the machine, leaves no version, yet its data folder still holds its connection.
- `local` uses neither `install-key` nor the sealed options (it carries the key on standard input, and holds no store
  key); azure and aws do.

## Approach (decision 1: B, 2026-12-06)

**A. A thin launcher over the Setups under `/opt`.** It verifies a given bundle, runs the extracted bundle's Setup
(which stages itself), and without a bundle runs the Setup of the harness's installed version, else the newest under
`/opt`. With none, it answers `status` itself. Small, keeps no state, but a removed harness's kept connection is
invisible once its last version goes (so its next deploy fetches a new key), and the launcher answers `status` by
copying Setup's rules.

**B. A thin launcher that keeps the newest Setup it has verified (recommended).** As A with a bundle, and each time it
runs one it keeps that bundle's Setup as its own *resident* Setup when it is newer (forward only, as cogito2 ADR-0521
had the launcher). Without a bundle it runs the resident Setup, which behaves as today's launcher does (it answers
`status` and the machine targets, or runs the harness's installed version). Only a machine where no bundle has ever
been run has none: the launcher answers `status` with nothing installed, and refuses everything else. Today's
behaviour, kept behind a sudo-named program that is ours.

**C. The launcher takes over staging and dispatch.** It stages into `/opt` itself, reads instance state, and answers
`status` and the machine targets itself. No gateway program on the root path at all, but it re-implements Setup's
layout and readings here, and every Setup change to them is a launcher change.

## Where the launcher is (decision 2: P1, 2026-12-06)

**P1. A path of its own, `/usr/local/sbin/cogito-launcher` (recommended).** The sudoers rule names it; the resident
Setup is kept at `/var/lib/cogito/launcher/setup/Cogito2.Gateway.Setup` (root, `0700` folder), its version in
`/var/lib/cogito/launcher/launcher.json`. Setup's `install` and `upgrade` go on converging
`/usr/local/sbin/cogito-gateway-setup` (cogito2 ADR-0521) until cogitosystems/cogito2#289 stops them: a root program no
rule names, harmless, so nothing here waits on cogito2. A 0.1.x machine's install rewrites its rule to the new path.

**P2. Keep `/usr/local/sbin/cogito-gateway-setup`.** One fewer name, the contract's path unchanged; but every Setup
`install` overwrites the launcher with itself until cogitosystems/cogito2#289 ships, so this can't be released before
it, and every Setup already released would still overwrite it if installed.

**P3. P1, with Setup's own converged copy as the resident.** No resident kept here: the launcher runs
`/usr/local/sbin/cogito-gateway-setup` when it exists. Less code, but it turns cogito2#289 around (Setup must keep
placing it), and the resident is then whatever Setup chose to keep, not what this launcher verified.

## Refusing a Setup that speaks no contract the supervisor speaks (decision 3: K1, 2026-12-06)

A Setup must say what launcher contract it speaks before anything runs it. Today nothing does: a supervisor finds out
only when a target fails (exit `2`, "unknown target"), or, as local 0.1.0 did, when `install` fails.

**K1. A manifest field, read by the supervisor before it runs the launcher (recommended).** cogito2's build writes
`"launcher": ["2.4"]` in the bundle's `manifest.json`: the versions Setup speaks, one per major (cogitosystems/cogito2#289).
The supervisor already has the bundle (downloaded, its SHA-256 checked against the assignment), reads `manifest.json`
out of it without running anything, and fails the action naming the release and both contracts when no entry shares
its major (`2`). A manifest without the field (every bundle released so far) is taken as before: the run goes ahead,
and Setup's own refusals stand. The launcher checks the same, as a second line, since it is what root runs.

**K2. The launcher alone checks it.** One place, root's, but its refusal reaches the supervisor as an exit `2` with a
line it has to recognise to report it by name, and the supervisor has already decided to act.

**K3. Ask the Setup** (a `contract` target run from the verified extracted bundle). No manifest change, but it runs a
program to learn whether it may run it, and still needs cogito2 to add the target.

## A machine already running local 0.1.x (decision 4: M3, 2026-12-06)

Its sudoers rule names `/usr/local/sbin/cogito-gateway-setup`, a gateway's Setup, and its gateways' versions are under
`/opt`. The launcher has no resident Setup yet.

**M1. The launcher falls back to the newest Setup under `/opt` (recommended).** Without a bundle: the resident Setup;
else the newest `/opt/cogito/gateway/<version>/setup/Cogito2.Gateway.Setup` (staged there by a verified Setup, root's);
else it answers `status` itself and refuses the rest. `install` over 0.1.x places `cogito-launcher` and rewrites the
rule, and every gateway keeps working with no reinstall; the old file stays, Setup's (removed by cogito2#289's
successor, or by hand). The fallback also covers a resident lost or never made.

**M2. `install` seeds the resident from the old launcher.** Copies `/usr/local/sbin/cogito-gateway-setup` (version from
`/etc/cogito/gateway/launcher.json`) as the resident. Exact continuity, but trusts a file this launcher never verified
and adds a migration step kept only for 0.1.x.

**M3. Reinstall.** 0.1.x machines are uninstalled and installed again (Principle 8: nothing kept for compatibility when
a reinstall will do). But a kept harness's data and connection survive only if nobody purges, and its gateways go down.
