# Feature 0086: The local supervisor's installer says when the machine cannot sandbox an agent

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #86   |
| ADRs   | ADR-0101, ADR-0102 |

## Narrative

> As a person installing a `local` supervisor on my own machine
> In order to have agents that start, rather than a harness that looks healthy and an agent that can't run a command
> I want the installer to tell me, while I'm there, when the machine can't sandbox an agent, and to fix it where it
> safely can

## Problem

On a Raspberry Pi, whose firmware puts `cgroup_disable=memory` on the kernel command line, the install succeeds, the
harness reports healthy, and every agent's sandbox fails to start the first time it runs a command. cogitosystems/cogito2#343
makes Setup refuse such a machine at the first deployment, with the fix; this is the installer's earlier warning, and
its offer to make the fix while the person is there.

### Grounding (2026-12-24, `wip` at 43790b8)

- **cogito2 feature 0343 is Ready, on cogito2's `subscriptions` branch** (not yet `main`), with cogito2 ADR-0695 to
  ADR-0699:
  - cogito2 ADR-0695: `cpu`, `memory` and `pids` in `/sys/fs/cgroup/cgroup.controllers` are a hard requirement of a
    machine running a version with a sandbox; no unlimited mode. The installer's check is "a copy that gives earlier
    warning"; Setup's is the rule.
  - cogito2 ADR-0696: Setup never edits boot configuration or reboots; any offer to edit is the installer's, asked
    first, before any harness is deployed. The installer "carries its own copy of the Pi recipe".
  - cogito2 feature 0343 R5: `SandboxControllerDiagnosis.Diagnose(missing, cmdline, model)`, reading
    `/proc/cmdline` and `/proc/device-tree/model`: a Pi (`model` starting `Raspberry Pi`) with `cgroup_disable=<c>` is
    told to add `cgroup_enable=<c>` to the end of the one line in `/boot/firmware/cmdline.txt`, then reboot; another
    machine with `cgroup_disable=<c>` is told to remove it or add `cgroup_enable=<c>` where its boot loader keeps it; a
    controller otherwise missing, that the kernel doesn't offer it. The exact words are in cogito2's spec.
  - cogito2 ADR-0697: delegation to the sandbox user's manager is Setup's; the installer doesn't touch it.
  - cogito2 ADR-0698: `status`'s `sandbox` gains `"unsupported"`; launcher contract `2.7` names it and the machine
    requirement, written by this issue's last step (decided 2026-12-24; #88's `logs` becomes `2.8`).
  - cogitosystems/cogito2#344 (Ready on the same branch): the gateway reports a sandbox `unsupported` to the platform, so
    people without machine access see it. The supervisor reports nothing new for it.
- **The installer** (`Providers.Local/Installation/Installer.cs`, `supervisor.sh install`, run by `install/install.sh`
  as `curl … | sudo sh -s -- --key …`): refuses (exit 2, `Refused`) before anything is made when the machine lacks
  what it needs (Linux as root, `systemd-creds`, systemd 250, sudo and visudo, the launcher beside it, a 0.1.x machine).
  Then, in order: the connection key (asked at the console when there is one: `IHostCommands.IsInputRedirected`,
  `ReadLine`), a weak host connected or the store key sealed, the user, the launcher and sudoers rule, the unit, the
  supervisor's preflight (`check`, printed, never failing the install), the service started, a closing summary.
  Everything it does to the machine goes through `IHostCommands`, faked in its tests.
- **The supervisor's preflight** (`LocalProvider.PreflightAsync`): one check, `setup` (sudo runs the launcher). A
  failed preflight means the platform gives the supervisor no work.
- **When it runs**: before any harness, and before any Setup is on the machine: `local`'s launcher answers only
  `status` until a bundle has been run. So the installer can't ask Setup, and holds its own copy of the rule.
- **Which version a harness will run** isn't known at install: the copy can't say "a version with a sandbox".

### Approach

**A, decided 2026-12-24**: the copy of the rule lives in the installer alone, checked before anything is made. B (a
preflight check too) would duplicate the gateway's report (cogitosystems/cogito2#344) and stop all the supervisor's
work; C (no copy) leaves no moment to offer the fix.

#### Decided 2026-12-24: W1, a missing controller is refused unless fixed now

Exit 2, nothing made, with the diagnosis; unless the Pi edit is offered, accepted and made. W2 (warn and install) is
how the problem was missed; W3's flag serves no one who has asked.

#### Decided 2026-12-24: O2, asked at the terminal

Asked on `/dev/tty` when there is one, whatever standard input is; with none, the refusal names the fix. O1 would hide
the offer from the documented `curl | sh` path; O3 asks consent before the person has read why.

Options as they were:

The documented install is `curl … | sudo sh -s -- --key <key>` (`README.md`): `supervisor.sh install`'s standard input
is the pipe, so `IHostCommands.IsInputRedirected` is true and the installer asks nothing today (the connection key must
be `--key`). `sudo ./supervisor.sh install` from an archive has a console.

- **O1. Ask at the console only**: the edit offered when standard input is a terminal; with `curl | sh`, a refusal
  naming the fix. No new way of asking; but the documented path never sees the offer.
- **O2. Ask at the terminal, `/dev/tty`, when there is one**, whatever standard input is (as `curl | sh` installers
  commonly do): the person at a terminal is asked on both paths; with no terminal (automation, `ssh` without `-t`),
  the refusal names the fix. A second way to read, behind `IHostCommands`.
- **O3. A flag giving consent up front** (`--enable-cgroup-memory`), and the console as O1: works unattended, and the
  refusal names the flag to rerun with; but consent to edit boot configuration is given before the person has read why.

- **W1. Refuse** (exit 2, nothing made), with the diagnosis, unless the fix is made now (the Pi edit, accepted). The
  person learns before anything is installed, and reruns install once fixed; nothing is left that can't work. Matches
  cogito2 ADR-0695's hard requirement and the installer's other refusals. But a person who wants the supervisor in
  place first (to fix the machine later, or for a harness version without a sandbox) can't have it.
- **W2. Warn and install**: the diagnosis printed, before the closing summary, and the install goes on. The supervisor
  is in place and connected; Setup refuses the first deployment until fixed. But the warning is easy to scroll past,
  which is how the problem was missed in the first place.
- **W3. Refuse, with a flag to go on** (`--skip-sandbox-check`): W1, with W2 by choice. One more flag to document and
  test, for a case nobody has asked for.

#### Approach options

Where the supervisor's copy of the rule lives:

- **A. In the installer alone**, before anything is made: it reads the three files, and on a missing controller says
  why with cogito2's words, offers the Pi edit where it applies, and otherwise refuses or warns (a later decision).
  Smallest; the person is there; nothing new reported. A machine that loses a controller later is caught by Setup
  and the gateway (cogito2 features 0343 and 0344), not by the supervisor.
- **B. A `local` preflight check (`sandbox`) as well**, which the installer prints (it already prints the preflight)
  and the supervisor reports at every preflight. Catches a machine changed after install, in the supervisor's
  *Details*; but it duplicates what the gateway reports (cogitosystems/cogito2#344), and a failed preflight stops all the
  supervisor's work, removals included (a warning instead would be ignored beside the gateway's own report).
- **C. No copy of the rule**: the installer says nothing, Setup refuses at the first deployment with the fix
  (cogito2 ADR-0696). Nothing to keep in step; but the person is gone by then, and no offer to fix it is possible
  (the issue's ask).

#### Decided 2026-12-24: B1, edit, install, then ask to reboot

One run; the last question is *Reboot now?*, default no. B2 (stop for a reboot) takes two runs; B3 (never ask) leaves a
step to remember.

Options as they were:

The edit takes effect only at the next boot. The connection key is used only when the supervisor connects, after the
check, so stopping before that leaves the key unused.

- **B1. Edit, install, then ask to reboot**: one run. The install goes on, and its last question is *Reboot now?*
  (default no); no, or no terminal, ends with "reboot before a harness is deployed". The service is enabled, so it
  comes back with the machine. A deployment before the reboot is refused by Setup with the same fix.
- **B2. Edit, then stop** (exit 2, nothing else made): "reboot, then run install again". The machine is right before
  the supervisor exists; but two runs, and the person has to find the command again after the reboot.
- **B3. Edit and install, never reboot**: as B1 without the question; the person reboots when they choose. The
  installer never reboots anything (as Setup never does, cogito2 ADR-0696); but one more step for the person to
  remember.

A run after the edit and before the reboot (`/proc/cmdline` still disabling, `cmdline.txt` already enabling) is told to
reboot, not offered the edit again.

## Acceptance Signals

- On a Raspberry Pi with the firmware's `cgroup_disable=memory`, `curl … | sudo sh -s -- --key <key>` at a terminal
  explains the memory controller is disabled, offers to add `cgroup_enable=memory`, installs, and offers to reboot;
  after the reboot the first harness deploys and its agents run commands.
- The same install with no terminal is refused, having made nothing, with the line to add and the reboot.
- A machine whose kernel lacks a controller is refused with why, and nothing is offered.
- A machine with all three controllers installs exactly as before: no new question and no new line.

## Architectural Fit

- **The installer** (`Providers.Local/Installation/Installer.cs`): one more requirement before anything is made
  (ADR-0101), the offer and edit (ADR-0102), and the closing reboot question.
- **A new pure type** (`Providers.Local/Installation/SandboxControllers.cs`): the rule and the diagnosis, cogito2
  feature 0343 R5's words.
- **The host seam** (`IHostCommands`): the terminal, faked in `FakeHost` as the console is.
- **The launcher contract `2.7`**: `protocol/launcher.md` and `versions.json` gain `sandbox: "unsupported"` and the
  machine requirement (`cpu`, `memory`, `pids` delegated), additive, as cogito2 ADR-0698 asks.
- **Nothing else**: no protocol, preflight check or report changes; Setup holds the rule (cogito2 ADR-0695).

## Compatibility

- **Install's behaviour**: a machine without the controllers, which installed before, is now refused (exit 2, as for
  every other missing requirement). Such a machine could run no harness with a sandbox.
- **Exit codes**: none new (`Refused` 2, `Failed` 1, 0).
- **Launcher contract `2.7`, additive**: a `sandbox` value and a stated requirement; the schema already leaves `sandbox`
  open.
- **Command line, store, protocol, provider kinds, package names: none.** `install.sh` passes its
  arguments as before; it gains nothing.
- **Fork-facing types**: `IHostCommands` is internal to `Providers.Local`.

## Requirements

### Functional

- **R1 — The check** (ADR-0101). `install`, after its other machine requirements and before the connection key, reads
  `/sys/fs/cgroup/cgroup.controllers`. None: refused, *This machine has no cgroups v2 (/sys/fs/cgroup/cgroup.controllers),
  which the sandbox needs to limit each agent.* `cpu`, `memory` and `pids` all there: nothing said, the install goes
  on. `uninstall` checks nothing.
- **R2 — The diagnosis** (ADR-0101). For missing controllers, `SandboxControllers.Diagnose` over `/proc/cmdline` and
  `/proc/device-tree/model` (trailing NUL removed; either unreadable is empty) gives cogito2 feature 0343 R5's sentence
  for each: the Pi recipe, the boot loader's parameter, or a kernel that doesn't offer it; several are all named. With
  no fix made, install is refused (exit 2) with it.
- **R3 — When the edit is offered** (ADR-0102): every missing controller disabled by `cgroup_disable=<c>`, a model
  starting `Raspberry Pi`, and `/boot/firmware/cmdline.txt` one non-empty line. If that line already holds
  `cgroup_enable=<c>` for each: refused, *… already enables the <c> controller: reboot, then install again.*
- **R4 — Asked at the terminal**: on `/dev/tty` when there is one, whatever standard input is; `y` or `yes` (any case)
  accepts. No terminal: R2's refusal and *Run the install at a terminal to have the installer make this change.* Declined:
  R2's refusal.
- **R5 — The edit**: the file copied once to `cmdline.txt.before-cogito`; ` cgroup_enable=<c>` appended to its line for
  each, its other words and line ending kept; written to `cmdline.txt.new` and renamed over it; said. It stays if the
  install fails later, and the refusal says so.
- **R6 — Then the reboot**: the install goes on as usual; after its closing summary, on the terminal, *Reboot now, so
  that a harness can be deployed? [y/N]*. Yes: *Rebooting.*, then `systemctl reboot`. Otherwise: *Reboot this machine
  before a harness is deployed: until then Setup refuses it.* Exit 0 either way. Asked only after an edit in the same run.

### Non-functional

- **Reliability** — The edit is written beside and renamed, so a power cut leaves the old line or the new, never half
  of one; the copy is kept. A failure writing it (`/boot/firmware` read-only, full) is `Failed` (1), with what failed,
  before anything else is made. A reboot asked for and refused by systemd: its output printed, exit 0, and the reboot
  line said.
- **Security** — Runs as root already (install requires it). Touches one file under `/boot`, only on a recognised Pi,
  only after a yes at the terminal. Reads nothing secret; writes no key. The terminal question never carries the
  connection key.
- **Observability** — Everything is said on the installer's output and terminal: what is missing, why, what was changed,
  where the copy is, and what is left to do.

## Acceptance Criteria

```gherkin
Feature: The local installer says when the machine cannot sandbox an agent

  Background:
    Given install runs as root on Linux with systemd 250, sudo and the launcher beside it

  # R1
  Scenario: A machine with the controllers installs as before
    Given /sys/fs/cgroup/cgroup.controllers is "cpuset cpu io memory pids"
    When install runs
    Then it asks nothing new and installs

  # R1 sad
  Scenario: A machine without cgroups v2 is refused
    Given there is no /sys/fs/cgroup/cgroup.controllers
    When install runs
    Then it exits 2 saying the machine has no cgroups v2, and nothing is made

  # R2 sad
  Scenario: A kernel without a controller is refused, nothing offered
    Given the controllers are "cpu io memory" and /proc/cmdline disables nothing
    When install runs
    Then it exits 2 saying the kernel does not offer the pids controller, asks nothing, and nothing is made

  # R2 sad
  Scenario: Another machine's command line is named, not guessed at
    Given a model "Some Board" whose controllers lack memory, and /proc/cmdline holds cgroup_disable=memory
    When install runs
    Then it exits 2 naming cgroup_disable=memory and the boot loader, never /boot/firmware/cmdline.txt, and asks nothing

  # R2 edge
  Scenario: Several missing controllers are all named
    Given a Pi whose controllers lack memory and pids, memory disabled by the command line and pids not offered
    When install runs
    Then it exits 2 naming both, and asks nothing

  # R3, R4, R5, R6
  Scenario: On a Pi at a terminal the edit is made, the install done and a reboot offered
    Given a "Raspberry Pi 5 Model B Rev 1.0" whose controllers lack memory and /proc/cmdline holds cgroup_disable=memory
    And /boot/firmware/cmdline.txt is "console=serial0,115200 root=PARTUUID=1234-02 rootwait"
    And standard input is a pipe and there is a terminal
    When install runs and the person answers "y", then "y"
    Then cmdline.txt is "console=serial0,115200 root=PARTUUID=1234-02 rootwait cgroup_enable=memory"
    And cmdline.txt.before-cogito holds the old line
    And the supervisor is installed, and "systemctl reboot" is run after the closing summary

  # R6
  Scenario: The reboot declined
    Given the edit was made in this run
    When the person answers "n" to the reboot
    Then it says to reboot before a harness is deployed, and exits 0

  # R4 sad
  Scenario: No terminal on a Pi
    Given the Pi as above, and no terminal
    When install runs
    Then it exits 2 with the Pi recipe and "Run the install at a terminal", and cmdline.txt is unchanged

  # R4 sad
  Scenario: The edit declined
    Given the Pi as above, at a terminal
    When the person answers "" to the edit
    Then it exits 2 with the Pi recipe, and nothing is made

  # R3 edge
  Scenario: Edited and not yet rebooted
    Given the Pi as above, whose cmdline.txt already ends with cgroup_enable=memory
    When install runs
    Then it exits 2 saying to reboot, then install again, and asks nothing

  # R3 edge
  Scenario: A cmdline.txt of more than one line is not edited
    Given the Pi as above, whose cmdline.txt holds two non-empty lines
    When install runs
    Then it exits 2 with the Pi recipe, and asks nothing

  # R5 edge
  Scenario: The copy is never overwritten
    Given cmdline.txt.before-cogito already exists
    When the edit is made
    Then the existing copy is left as it was

  # R5 sad
  Scenario: The edit can't be written
    Given /boot/firmware is read-only
    When the person accepts the edit
    Then install exits 1 saying what failed, and nothing else is made

  # R5 edge
  Scenario: A failure after the edit says the edit stays
    Given the edit was made, and the platform refuses the connection key
    Then install exits with the key's refusal, and says cmdline.txt was changed and is kept, and a reboot is still needed

  # R1
  Scenario: Uninstall checks nothing
    Given a machine without the memory controller
    When uninstall runs
    Then it uninstalls as before
```

## Scope Boundaries

- **In**: the check, the diagnosis, the Pi offer and edit, the reboot question, in `local`'s installer.
- **Out**: delegation (Setup's, cogito2 ADR-0697); a preflight check or report (rejected, Approach); other machines'
  boot loaders; any change for the clouds (their images are cogito2's and run Setup).

## Design

### `Cogito.Supervisor.Providers.Local.Installation`

- `SandboxControllers.cs` (new, `internal static`):

  ```csharp
  internal static class SandboxControllers
  {
      public const string ControllersPath = "/sys/fs/cgroup/cgroup.controllers";
      public const string CommandLinePath = "/proc/cmdline";
      public const string ModelPath = "/proc/device-tree/model";
      public const string PiCommandLinePath = "/boot/firmware/cmdline.txt";
      public static readonly string[] Required = ["cpu", "memory", "pids"];

      public static IReadOnlyList<string> Missing(string controllers);                       // R1
      public static string Diagnose(IReadOnlyList<string> missing, string cmdline, string model); // R2
      public static bool IsPiFixable(IReadOnlyList<string> missing, string cmdline, string model); // R3, without the file
      public static PiCommandLine? ReadPiLine(string contents);                              // one non-empty line, or null
  }

  internal sealed record PiCommandLine(string Line, string Ending)
  {
      public bool Enables(string controller);                   // cgroup_enable=<c> among its words
      public string WithEnabled(IReadOnlyList<string> controllers); // R5: appended, ending kept
  }
  ```

- `IHostCommands` gains `ITerminal? OpenTerminal()`: `/dev/tty` opened for reading and writing, or `null` when it can't
  be (no controlling terminal). `internal interface ITerminal : IDisposable { void Write(string text); string? ReadLine(); }`.
  `HostCommands` implements it over a `FileStream` on `/dev/tty`; `FakeHost` scripts answers.
- `Installer`:
  - `private async Task RequireSandboxControllersAsync()` (R1–R5), called after `RequireLocalAsync`, before the
    existing-unit check: reads the three files through `host`; on missing controllers, `IsPiFixable` and the Pi line
    decide; `OfferPiFixAsync` asks on the terminal and makes the edit (`host.CopyFile` for the copy when absent,
    `host.WriteFile` to `.new`, `host.MoveFile` over); sets `this.edited` (the controllers enabled) or throws `Refuse`.
    A write failure is `InstallException(Failed, …)`.
  - `InstallAsync`'s catch: when `this.edited` is set, the refusal is followed by */boot/firmware/cmdline.txt was
    changed and is kept: reboot this machine before a harness is deployed.*
  - After the closing summary: when `this.edited` is set, `AskToReboot()` on the terminal (R6); yes runs
    `host.RunAsync("systemctl", ["reboot"])`.
  - The terminal is opened once, when first needed, and disposed at the end of `Install`.

### Docs

- `src/Cogito.Supervisor.Local/README.md`, *Installing on Linux*: the controllers among what install refuses, and the
  Pi offer and reboot (ADR-0101, ADR-0102).
- `README.md`, *Installing*: a line that a Raspberry Pi is offered the fix at the terminal.

### Flow

requirements → controllers read → all there: on | missing: Pi-fixable? → already enabled: refuse (reboot) | terminal?
→ yes: edit, on | else refuse with diagnosis → … install as today … → summary → edited? ask to reboot.

## Cross-Repository Work

None to open. cogito2 ADR-0695 and ADR-0696 already name this issue as the installer's side; The launcher contract's
`2.7` is written here, by this issue's last step, in place of the separate request cogito2 feature 0343 once named. cogito2 feature 0343 is on cogito2's `subscriptions`
branch: this spec cites its words, which are the same wherever it merges.

## Implementation Plan

One session; independent of #87, #88 and #89.

1. **The rule.** `SandboxControllers` and `PiCommandLine`. `Providers.Local.Tests/Installation/SandboxControllersTests`:
   `Missing`; each of R2's sentences pinned word for word; several controllers; `IsPiFixable`; `ReadPiLine` (one line,
   trailing newline, CRLF, two lines, empty); `WithEnabled` and `Enables`.
2. **The terminal.** `ITerminal`, `IHostCommands.OpenTerminal`, `HostCommands`' `/dev/tty`; `FakeHost` gains the files'
   contents (controllers, cmdline, model, cmdline.txt) and scripted terminal answers.
3. **The installer.** `RequireSandboxControllersAsync`, `OfferPiFixAsync`, the catch's line, `AskToReboot`.
   `InstallTests`/`LocalInstallTests`: every scenario above against `FakeHost`, including that nothing is made before
   the edit, and the order (the edit before the connection key).
4. **Docs.** Both READMEs; the spec's status and both indexes.
5. **Launcher contract `2.7`.** `protocol/launcher.md`: `2.7` in the history, `status`'s `sandbox` gains `"unsupported"`
   (the installed version has a sandbox and `cpu`, `memory` or `pids` is missing or undelegated, cogito2 ADR-0698), and
   the machine requirement; the status schema's description and sample; `versions.json` `{ "protocol": "1.13", "launcher": "2.7" }`.
   The protocol tests that pin `versions.json` follow. It lands before #87's `1.14` and #88's `2.8`.

`Cogito.Supervisor.Install.Tests` runs `install.sh` against a stand-in `supervisor.sh` and is unaffected.

## Testing Strategy

| Requirement | Layer | How |
|---|---|---|
| R1, R2 | Unit | `SandboxControllersTests`; `InstallTests` with `FakeHost`'s files |
| R3–R6 | Unit | `InstallTests` with `FakeHost`'s scripted terminal and its record of files written, moved and commands run |
| All | Manual | Procedure M1 below |

**Procedure M1** (a Raspberry Pi 5 with Raspberry Pi OS, as delivered): run the one-line install at its terminal;
accept the edit and the reboot; after it, `cat /sys/fs/cgroup/cgroup.controllers` lists `memory`; deploy a harness and
have an agent run a command. Then, on a second Pi or after restoring `cmdline.txt.before-cogito`, run it over `ssh`
without `-t`: refused with the recipe, `cmdline.txt` unchanged.

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Procedure M1 on a Raspberry Pi 5, with this released | Cameron Fletcher | To do |

## Open Questions

None.

## Amendments at implementation (2026-12-24)

Small choices the spec left open, decided in its spirit:

- **Several controllers make one sentence per kind, as cogito2's implementation does.** R2's "the sentence for each" is
  cogito2's `SandboxControllerDiagnosis` grouping: the disabled ones in one sentence (`This machine's memory and pids
  controllers are disabled … (cgroup_disable=memory,pids). Add cgroup_enable=memory cgroup_enable=pids …`), the ones the
  kernel doesn't offer in another, so that the two copies say the same words. R3's refusal and the questions follow
  (`already enables the memory and pids controllers`).
- **A line that already enables some missing controllers and not others** is offered only those it doesn't enable;
  the refusal to reboot is for a line enabling all of them (R3).
- **When `cmdline.txt.before-cogito` already exists**, the line said is *Added … (the copy made before,
  cmdline.txt.before-cogito, is kept).*
- **The refusal with no terminal** puts *Run the install at a terminal …* on the line after the diagnosis; the question
  is written to the terminal after the diagnosis, and *Added …*, *Rebooting.* and the reboot line to the installer's
  output.
- **A refused reboot** prints *'systemctl reboot' failed with exit code N: …* before the reboot line.
- **The installer's methods are synchronous** (`RequireSandboxControllers`, `OfferPiFix`): nothing they do awaits.
- **`IHostCommands.WriteFile` flushes to disk** before it returns, for every file it writes, so that the edit renamed
  over `cmdline.txt` is on the disk first (Reliability).
- **The status sample stays `ready`**: the schema's description names `unsupported`, and a protocol test validates and
  reads a `2.7` line saying it.

## Definition of Ready

| Item | Status | Note |
|---|---|---|
| Narrative | Met | |
| Independent | Met | Nothing from #87–#89 or cogito2: Setup's own refusal (cogitosystems/cogito2#343) is independent of it |
| Single session | Met | Implementation Plan, four steps |
| Negotiable | Met | The outcome is R1–R6; `SandboxControllers`' shape is a means |
| Testable | Met | Unit with `FakeHost`; Procedure M1 |
| Gherkin scenarios | Met | Happy, sad and edge across R1–R6 |
| Acceptance signals | Met | |
| Test layers named | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design |
| Cross-repository work | Met | None to open; cogito2 ADR-0695, ADR-0696 name this issue |
| Compatibility surfaces | Met | A machine without the controllers is now refused; nothing else |
| Nothing unpublishable | Met | cogito2's user-facing sentences and the Pi recipe, already public in this issue; no cogito2 code |
| No private dependency | Met | None added |
| ADRs | Met | ADR-0101, ADR-0102 |
| Secrets | Met | None read or written; the terminal never carries the key |
| Access | Met | Root, as install already requires; the edit only after a yes at the terminal |
| Observability | Met | Non-functional: every outcome said on the output and terminal |
| Failure modes | Met | Reliability: a power cut mid-edit, a read-only `/boot/firmware`, a failure after the edit, a refused reboot |
| Non-development tasks | Met | Procedure M1 |
| DoR walked | Met | 2026-12-24 |

## References

- Issue #86; epic #11.
- ADR-0101, ADR-0102; ADR-0061 (`local`'s launcher); cogito2 ADR-0264 (the install as a service).
- cogitosystems/cogito2#343 and its feature 0343 (R5), cogito2 ADR-0695 to ADR-0698; cogitosystems/cogito2#344.
