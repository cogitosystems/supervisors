# Feature 0029: A supervisor reports its machines and carries out machine work

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #29   |
| ADRs   | ADR-0043, ADR-0044 |

## Narrative

> As the owner of an environment
> In order that the machines under my harnesses are kept up to date as I choose
> I want each supervisor to report its machines' update state, and to configure, update and reboot them when the
> platform says

## Problem

cogitosystems/cogito2#267 (spec 0267, cogito2 ADR-0533 to ADR-0537) keeps the machines under harnesses up to date at a
level the environment's owner chooses: `off`, `security` (the distribution's own automatic security updates) or
`managed` (a weekly window of 1 to 8 hours). The platform decides; the supervisor carries it out; Setup changes the
machine. A **machine** is the environment where the kind is machine-bound (`local`) and each harness where the kind
makes a machine per harness (`azure` here; `hetzner` in Cogito's private fork).

### Where cogito2 is

- **Phase 1, Setup's machine targets, is built** (cogito2 `929e1fe3`): `machine-status`, `machine-configure
  --maintenance off|security|managed`, `machine-update`, `machine-reboot`, taking no `--harness`, each exiting 2 on a
  machine with neither `apt` nor `dnf`.
- **Phase 2, the setting and the machine's state**, and **phase 3, machine work**, are refined and not built. The
  platform's test supervisor stands in for this repository until it lands.

### What the code does today

- **The work loop** (`Host/Work/WorkService`) reads `GET work`'s harness assignments, wakes on the stream's `work`
  event, and gives each to `IHarnessProvider`'s method for its action through a `WorkReporter`.
- **The preflight** (`Host/Preflight/PreflightService`) runs every 15 minutes (`Preflight:Every`), on the stream's
  `preflight` and after a failed action, and is reported with `POST preflight`.
- **The provider seam** (`IHarnessProvider`) has six harness actions, a preflight and types; nothing of a machine.
- **Setup-driven providers** share `SetupActions` over an `ILauncher`: `local` runs it with `sudo -n` on its own
  machine; `azure` over managed Run Command on each harness's VM (ADR-0030).
- **The contracts**: protocol `1.3`, `1.4` when Feature 0024 lands; launcher contract `2.0`, `2.1` when Feature 0027
  lands (ADR-0042's `versions.json`).

## Phases

One spec, one issue, built in two phases of one session each, as cogito2's phases 2 and 3:

1. **The supervisor reports its machines**: the machine report (protocol), `machine-status` (launcher contract), the
   seam's report half, the report loop, `local` and `azure`. Useful alone, once the platform's phase 2 stores it.
2. **The supervisor carries out machine work**: `machines` in `GET work` and the machine work report (protocol),
   `machine-configure`, `machine-update`, `machine-reboot` (launcher contract), the work half, `local` and `azure`.

### Which machines a supervisor has

`GET work` lists only live assignments, so it doesn't say which harnesses a supervisor holds. The provider does:
`local`'s one machine is its environment, the one its catalogue declares (`CatalogueOptions`, machine-bound); `azure`'s
are its VMs, named and tagged by harness in its resource group (ADR-0031), which it already lists (`IAzureCloud`).

### The seam

Decided: **an optional interface, `IMachineProvider`** (ADR-0043, which records the options weighed).

- **One target at a time on a machine** (launcher contract): a `machine-status` must not run beside a harness action on
  the same machine. Each provider guards its own machines: `local` takes the `acting` semaphore it already holds for
  every action; `azure` gains a lock per VM, taken by harness actions and machine reads alike.

### When a machine is read

Decided: **once a day, after any harness or machine work on the machine, and at the supervisor's start** (ADR-0043),
for every provider. `machine-status`'s facts change about daily (package lists refresh daily) or through work, which is
followed by a read anyway; on `azure` each read is a Run Command. A deallocated VM (a stopped harness) can't be read
and is skipped. The platform's staleness becomes 26 hours to match, asked of cogitosystems/cogito2#267's phase 3
(comment 7439675590).

Rejected: every 15 minutes (the platform's one hour, but a Run Command per VM four times an hour for facts that change
daily); only after work (stale between work).

### Phase 2: machine work

As cogito2 spec 0267's R13, R14 and R17 have it: `GET work` also answers `machines`, each `{ environment | harness,
epoch, expires_at, action, maintenance }`; the supervisor carries out each through `IMachineProvider`'s work methods
and reports it at `POST /supervisors/{id}/machines/work/report` (`pending`, `running`, `rebooting`, `done`, `failed`),
answered as a harness's report is. Machine and harness work never run at once on one machine: the platform assigns so,
and each provider's machine lock enforces it anyway.

- `configure`: `machine-configure --maintenance <level>`, then a read and report; `done`.
- `update`: `machine-update`, then a read and report; `done`. Exit 2 (a dependency below its minimum) fails it with
  Setup's line.
- `reboot`: report `rebooting`, reboot, and send no `done`: the platform ends it on a later `booted_at` and the
  harnesses beating again (R17).
  - **`local`** reboots its own machine: `machine-reboot` prints the status and exits 0 before the reboot takes the
    supervisor with it. Its next start reads and reports the machine (ADR-0043), with the new `booted_at`.

#### `azure`'s reboot

Decided: **Azure's own restart** (B below; ADR-0044). The phases' contract versions: protocol `1.5` and launcher
`2.2` in phase 1, `1.6` and `2.3` in phase 2.

- **A. Setup's `machine-reboot` through Run Command**, as `local`; then wait for the VM agent, read and report. One
  path for both providers, but a Run Command whose VM goes down under it may end as a failure or not return cleanly,
  and that must be told apart from a real failure.
- **B. Azure's own restart** (`IAzureCloud.RestartAsync`, the VM's `restart` operation, a graceful OS restart that
  completes when the VM runs again); then read and report. Reliable and observable, but `machine-reboot` goes unused
  on `azure`.

## Acceptance Signals

- **Phase 1**: on the platform (once cogito2#267's phase 2 shows it), a `local` environment shows its machine: `ubuntu
  24.04`, 12 updates pending, 3 of them security, no reboot needed, booted on Monday; an `azure` harness shows its VM's.
- **Phase 1**: restarting the supervisor sends a report for each of its machines within a minute; after a deploy, the
  harness's machine is reported again.
- **Phase 2**: an owner's *Update now* on a `managed` environment shows its machine updating, then done, and its
  pending count at zero; one that needed a reboot reboots, and the environment's harnesses come back.
- **Phase 2**: setting the environment to `security` writes Setup's drop-in on the machine, and the next report says
  `maintenance: security`.

## Architectural Fit

- **The protocol and the launcher contract** (`protocol/`): protocol `1.5` and launcher `2.2` in phase 1, `1.6` and
  `2.3` in phase 2, `versions.json` with each (ADR-0042).
- **The client** (`Cogito.Supervisor.Connection`): the machine report, `machines` in `GET work`, the machine work report.
- **The provider abstractions** (`Cogito.Supervisor.Providers`): `IMachineProvider`, `Machine`, `MachineStatus`,
  `IMachineWorkReporter`; `SetupActions` gains the machine targets.
- **The host** (`Cogito.Supervisor.Host`): `MachineReportService` (phase 1), `WorkService` takes machine work (phase 2).
- **`local`** and **`azure`** implement `IMachineProvider` (ADR-0043, ADR-0044).

## Compatibility

- **The protocol: `1.5` and `1.6`, additive.** Two new routes with new purposes, and `machines` in `GET work`'s answer.
  A platform that doesn't know the routes answers `404`, which a supervisor logs and doesn't retry until its next read;
  a supervisor that doesn't know `machines` ignores it.
- **The launcher contract: `2.2` and `2.3`, additive.** Four targets that take no `--harness`. A supervisor of a newer
  contract against an older Setup gets Setup's refusal of an unknown target (exit 2): a read is skipped, and a piece of
  machine work fails, saying Setup is too old for it.
- **The provider seam**: a new optional interface; nothing on `IHarnessProvider` changes. `IAzureCloud` gains
  `ListAsync` and `RestartAsync` (internal).
- **Settings, the command line, exit codes, the store, provider kinds**: unchanged.

## Requirements

### Functional: phase 1, the supervisor reports its machines

- **R1** `protocol/` `1.5`: `machines.md` (new page) describes `POST /supervisors/{id}/machines/report` as cogito2
  spec 0267's R9 has it: exactly one of `environment` or `harness`, `os`, `updates_pending`,
  `security_updates_pending`, `reboot_required`, `last_updated_at`, `booted_at`, `maintenance`; `204`; `400` for both
  or neither; `404` for a machine not the supervisor's; the signed request's refusals. `schemas/machine-report`,
  `samples/machine-report.json`; `signing.md` gains `cogito2-machine-report`; `README.md` and `versions.json` say `1.5`.
- **R2** `launcher.md` `2.2`: `machine-status` takes no `--harness`, prints one line of JSON, every field written:
  `os`, `updates_pending`, `security_updates_pending`, `reboot_required`, `last_updated_at`, `booted_at`,
  `maintenance`; exit 2 on a machine with neither `apt` nor `dnf`; `schemas/machine-status`, its sample;
  `versions.json` says `2.2`.
- **R3** `IMachineProvider` with `MachinesAsync` and `StatusAsync` (ADR-0043). `SetupActions.MachineStatusAsync` runs
  `machine-status` and parses its last JSON line.
- **R4** `local` has one machine, `Machine(environment: <its catalogue's environment>, harness: null)`, read under its
  `acting` semaphore.
- **R5** `azure` has a machine per VM in its group with a harness tag; `StatusAsync` answers `null` for one not running,
  and reads under a lock per VM that its harness actions also take.
- **R6** `MachineReportService` reads and reports every machine at the supervisor's start (once it is enrolled) and
  then once a day (fixed; no setting, and tests use a fake clock), and a machine after any harness action on
  it ends (`azure`: the harness's; `local`: its one). A machine not read (`null`, or Setup refusing) is skipped and
  logged. A report answered `404` is logged as a warning; any other failure is retried at the next read.

### Functional: phase 2, the supervisor carries out machine work

- **R7** `protocol/` `1.6`: `machines` in `work-assignments` (`environment` | `harness`, `epoch`, `expires_at`,
  `action` `configure`/`update`/`reboot`, `maintenance`); `POST /supervisors/{id}/machines/work/report`
  (`machine-work-report` schema and sample; `signing.md`'s `cogito2-machine-work-report`), answered as a harness's
  report is; `versions.json` says `1.6`.
- **R8** `launcher.md` `2.3`: `machine-configure --maintenance off|security|managed`, `machine-update` (stops no
  harness; exit 2 naming a package below its minimum), `machine-reboot` (prints the status line, then reboots, exiting 0
  first); `versions.json` says `2.3`.
- **R9** `WorkService` takes each live machine assignment it isn't carrying out, keyed apart from harnesses, under the
  same epoch, newer-epoch and lost-assignment rules; with a provider that isn't an `IMachineProvider`, it reports the
  assignment `failed` at once.
- **R10** `configure` and `update` report `running`, run Setup's target under the machine's lock, read and report the
  machine, and end `done`; a target that fails ends `failed` with Setup's last line.
- **R11** `reboot` reports `rebooting` and sends no `done`: `local` runs `machine-reboot`; `azure` restarts the VM
  through Azure and then reads and reports the machine.

### Non-functional

- **Reliability** — a machine report that can't be sent is retried at the next read, never in a tight loop; a read
  never runs beside a harness action on the same machine; a reboot that doesn't come back is the platform's to fail.
- **Security** — the routes are signed for purposes of their own; the targets run through the one launcher the
  sudoers rule names, and change only what Setup writes (cogito2 ADR-0536).
- **Observability** — each read logs the machine and what it found (`Machine environment default: ubuntu 24.04, 12
  pending (3 security), no reboot needed.`); each piece of machine work logs as harness work does.

## Acceptance Criteria

```gherkin
Feature: A supervisor reports its machines (phase 1)

  Scenario: A local supervisor reports its machine at start
    Given a local supervisor whose catalogue declares the environment "default"
    And Setup's machine-status says ubuntu 24.04, 12 pending, 3 security, no reboot required
    When the supervisor starts and is enrolled
    Then it posts a machine report for environment "default" with those facts

  Scenario: An azure supervisor reports each running VM and skips a deallocated one
    Given an azure supervisor whose group holds VMs for harnesses A (running) and B (deallocated)
    When the supervisor starts
    Then it posts a machine report for harness A
    And none for harness B, and logs that B's machine couldn't be read

  Scenario: A machine is reported again after work on it
    Given a deploy of harness A has just ended
    When the action is reported done
    Then the supervisor reads and reports harness A's machine

  Scenario: A day later
    Given a supervisor that reported its machines at start
    When a day has passed with no work
    Then it reads and reports every machine again

  Scenario: A read never overlaps a harness action on the same machine
    Given a local supervisor deploying a harness
    When the daily read falls due
    Then machine-status runs only once the deploy has ended

  Scenario: A platform that doesn't know the route
    Given a platform that answers the machine report with 404
    When the supervisor reports
    Then it logs a warning, and reports again at its next read

  Scenario: An older Setup
    Given a Setup that refuses machine-status as an unknown target
    When the supervisor reads its machine
    Then it logs that Setup is too old to report the machine, and sends no report

Feature: A supervisor carries out machine work (phase 2)

  Scenario: Configure
    Given a machine assignment to configure environment "default" at "security"
    When the supervisor carries it out
    Then it reports running, runs "machine-configure --maintenance security", reports the machine, and ends done

  Scenario: Update
    Given a machine assignment to update harness A's machine
    When the supervisor carries it out
    Then it runs machine-update on harness A's VM, reports the machine, and ends done

  Scenario: An update below a dependency's minimum
    Given machine-update exits 2 naming "podman"
    When the supervisor carries out an update
    Then it ends failed with Setup's line naming podman

  Scenario: A local reboot
    Given a machine assignment to reboot a local supervisor's machine
    When the supervisor carries it out
    Then it reports rebooting and runs machine-reboot
    And sends no done
    And after the machine comes back, its start reports the machine with a later booted_at

  Scenario: An azure reboot
    Given a machine assignment to reboot harness A's machine
    When the supervisor carries it out
    Then it reports rebooting, restarts the VM through Azure, then reports the machine with a later booted_at
    And sends no done

  Scenario: A provider without machines
    Given the end-to-end echo variant, whose provider has no machines
    When it is given a machine assignment
    Then it reports it failed, saying its provider has no machines

  Scenario: The assignment is lost
    Given the platform answers a machine work report with 409 assignment-lost
    When the supervisor reports
    Then it stops acting on the machine

  Scenario: A newer epoch while working
    Given an update of a machine at epoch 3 is running
    When the assignment at epoch 4 arrives
    Then it is taken up when epoch 3's work ends
```

## Scope Boundaries

- **The platform** (the setting, the window, deciding what is due, the reboot's end): cogitosystems/cogito2#267.
- **Setup's targets**: built in cogito2 (phase 1, `929e1fe3`); here only their contract.
- **`hetzner`**: Cogito's private fork implements `IMachineProvider` itself.
- **`process` and the echo variant**: no machines.
- **Rolling back an update**, or holding a package: not asked for.
- **A machine report on the preflight's cadence**: replaced by the daily read (ADR-0043).

## Design

### Contracts

```json
// machine report (POST /supervisors/{id}/machines/report), and machine-status's line without the key
{ "environment": "default", "os": "ubuntu 24.04", "updates_pending": 12, "security_updates_pending": 3,
  "reboot_required": false, "last_updated_at": "2026-12-01T03:12:00Z", "booted_at": "2026-11-30T08:00:00Z",
  "maintenance": "security" }

// GET work's machines[]
{ "harness": "0f8e7d6c5b4a49388271605f4e3d2c1b", "epoch": 2, "expires_at": "2026-12-06T03:00:00Z",
  "action": "update", "maintenance": "managed" }

// machine work report (POST /supervisors/{id}/machines/work/report)
{ "harness": "0f8e7d6c5b4a49388271605f4e3d2c1b", "epoch": 2, "phase": "done", "outcome": "done" }
```

### Types

- `Cogito.Supervisor.Providers`: `IMachineProvider` (phase 1: `MachinesAsync`, `StatusAsync`; phase 2:
  `ConfigureAsync`, `UpdateAsync`, `RebootAsync`), `Machine(string? Environment, string? Harness)` with `Key`
  (`environment:<key>` or `harness:<id>`), `MachineStatus` (the seven fields), `IMachineWorkReporter`
  (`MachineAssignment Assignment`, `ReportAsync(string phase, string? message)`), `MachinePhases`.
- `SetupActions`: `MachineStatusAsync`, and in phase 2 `MachineConfigureAsync(level)`, `MachineUpdateAsync`,
  `MachineRebootAsync`: the launcher run without `--harness` (`RunMachineAsync`).
- `Cogito.Supervisor.Connection`: `MachineReport`, `MachineAssignment`, `MachineWorkReport` (contracts and
  `ConnectionJsonContext`); `ConnectionClient.Machines.cs`: `ReportMachineAsync`, `ReportMachineWorkAsync`;
  `WorkAssignments` gains `Machines`.
- `Cogito.Supervisor.Host`: `Machines/MachineReportService` (a hosted service: at start once enrolled, then daily, and on
  a `MachineReadSignal` the work loop raises after an action), `Work/MachineWorkReporter`; `WorkService` takes
  `Machines`.
- `local`: `LocalProvider : IHarnessProvider, IMachineProvider`. `azure`: `AzureProvider : …, IMachineProvider`,
  `IAzureCloud.ListAsync` (VMs with a harness tag), `IAzureCloud.RestartAsync`, a `ConcurrentDictionary<string,
  SemaphoreSlim>` of VM locks.

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| The platform's side: the setting, the report, machine work (phases 2 and 3) | cogitosystems/cogito2#267 | Phase 2 in progress |
| Report daily, after work and at start; stale after 26 hours (ADR-0534, R10, R15, R19) | cogitosystems/cogito2#267, comment 7439675590 | Asked, for phase 3 |
| Refresh the protocol copy to `1.5`/`2.2`, then `1.6`/`2.3` | cogitosystems/cogito2#267 (its phases adopt them, as #280's refresh rule says) | — |

## Implementation Plan

### Phase 1: the supervisor reports its machines (one session, after Features 0027 and 0024) — implemented

1. **Contracts** — `protocol/machines.md` (new), `schemas/machine-report`, `schemas/machine-status`, their samples,
   `signing.md`, `launcher.md` (`machine-status`), `README.md`, `versions.json` (`1.5`, `2.2`).
2. **Providers** — `IMachineProvider`, `Machine`, `MachineStatus`; `SetupActions.MachineStatusAsync`.
3. **Client** — `MachineReport`, `ConnectionClient.ReportMachineAsync`.
4. **Host** — `MachineReportService`, `MachineReadSignal` raised by `WorkService` after an action.
5. **`local`** — `IMachineProvider` under `acting`. **`azure`** — `ListAsync`, VM locks, `IMachineProvider`.
6. **Tests** — below.

### Phase 2: the supervisor carries out machine work (one session) — implemented

1. **Contracts** — `machines.md` (machine work), `work-assignments` (`machines`), `schemas/machine-work-report`, its
   sample, `signing.md`, `launcher.md` (three targets), `versions.json` (`1.6`, `2.3`).
2. **Providers** — `IMachineWorkReporter`, `MachinePhases`, the three work methods; `SetupActions`' three targets.
3. **Client** — `MachineAssignment`, `WorkAssignments.Machines`, `ReportMachineWorkAsync`.
4. **Host** — `WorkService` takes machine assignments; `MachineWorkReporter`.
5. **`local`** — configure, update, reboot. **`azure`** — configure, update over Run Command; `RestartAsync`.
6. **Tests** — below.

## Testing Strategy

| Scenario | Layer | How |
|---|---|---|
| Schemas and samples | Unit | `Cogito.Supervisor.Protocol.Tests` (`SchemaTests`, `VersionsTests`) |
| `machine-status` parsed; targets run without `--harness` | Unit | `SetupActions` tests through the fake launcher |
| `local`'s machine and its lock | Unit | `LocalProviderTests` |
| `azure`'s machines, a deallocated VM, VM locks, restart | Unit | `AzureProviderTests` with `FakeVms` (gains a list and a restart) |
| Reads at start, daily (a `FakeTimeProvider`) and after work; `404`; older Setup | Unit | `Host.Tests` (`MachineReportServiceTests`) |
| Machine work: each action, failure, lost, newer epoch, no machines | Unit | `Host.Tests` (`WorkServiceTests`) |
| End to end against the stand-in platform | End to end | `Cogito.Supervisor.EndToEnd`: the stand-in platform records a machine report at start (phase 1) and gives a `configure` and an `update` the echo variant's provider fails as having no machines (phase 2) |
| A real machine | Manual | A `local` supervisor on Ubuntu 24.04 and one on Fedora: the start's report against `apt list --upgradable`/`dnf check-update`; with cogito2's phase 3 deployed, *Update now* updates and reboots, and the harness comes back. An `azure` harness: the same, its reboot through Azure |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| The manual runs, once per phase, against a platform with cogito2#267's matching phase deployed | Owner | Open |

## Open Questions

None.

## Definition of Ready

| Item | | |
|---|---|---|
| Narrative | Met | |
| Independent | Met | Setup's targets are built (cogito2 `929e1fe3`); the platform's phases are cogitosystems/cogito2#267's, and nothing here needs them to build or test (the stand-in platform); implemented after Features 0027 and 0024, which move `versions.json` first |
| Single session | Met | Two phases, one session each, no further issues (the owner's choice) |
| Negotiable | Met | |
| Testable | Met | Unit, end to end against the stand-in platform, and written manual runs |
| Gherkin | Met | Both phases: happy (reports, each action), sad (`404`, older Setup, a failed update, lost), edge (deallocated VM, overlapping read, newer epoch, no machines) |
| Acceptance signals | Met | |
| Test layers | Met | |
| Out of scope | Met | |
| Design committed | Met | |
| Cross-repository work | Met | cogitosystems/cogito2#267, with the amendment asked in comment 7439675590 |
| Compatibility | Met | Protocol `1.5`/`1.6`, launcher `2.2`/`2.3`, all additive; an optional seam |
| Nothing unpublishable | Met | `hetzner` named only as the private fork's |
| Private dependencies | Met | None added |
| ADRs | Met | ADR-0043, ADR-0044 |
| Secrets | Met | None carried; reports are machine facts |
| Access | Met | Signed routes with purposes of their own; the one launcher the sudoers rule names; Azure through the supervisor's group role |
| Observability | Met | Each read and each piece of machine work logged |
| Failure modes | Met | Unreachable or `404` retried at the next read; Setup too old; a reboot that doesn't come back is the platform's to fail |
| Non-development tasks | Met | |

## References

- #29; cogitosystems/cogito2#267 (spec 0267); cogito2 ADR-0533, ADR-0534, ADR-0535, ADR-0536, ADR-0537
- ADR-0009, ADR-0011, ADR-0030, ADR-0042
