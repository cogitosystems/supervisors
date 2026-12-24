# ADR-0092: A step is recorded into its attempt's ambient scope, at the callers of the seams

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-24 |
| Issue         | #87        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

Protocol `1.14` (feature 0087) has a supervisor send each *step* of an *attempt*: everything run within one piece of
harness or machine work, at its epoch, and each cloud call that makes, starts, stops, reboots or deletes a machine.
What is run within an attempt is reached in three ways:

- Setup's targets through `ILauncher`, which only `SetupActions` calls (`RunAsync`, `RunMachineAsync`,
  `InstallKeyAsync`), on four launchers here (`local`, `azure`, `aws`, `gcp`) and any a fork writes;
- fixed scripts through `IMachineScripts`, which only `VmBundles` calls;
- the bootstrap's wait and log, reboots and the lifecycle calls, made by each cloud provider directly.

Several calls within an attempt carry no reporter today: `SetupActions.StatusAsync(harness)`, `MachineStatusAsync()`,
`MachineRebootAsync()`. The same `StatusAsync` and `machine-status` are also called outside any attempt (the daily
machine read, preflight), where nothing is recorded.

## Decision

- **`WorkService` opens a step scope for each attempt it carries out**, harness work and machine work alike, before
  its provider is called, and closes it when the attempt ends. The scope is ambient (`AsyncLocal`), flowing to
  everything the provider awaits within the attempt. It knows the attempt (`work`, `subject`, `epoch`) and numbers its
  steps from 1.
- **Steps are recorded by the callers of the seams, not by each implementation**: `SetupActions` around every
  `ILauncher.RunAsync`, `VmBundles` around every `IMachineScripts.RunAsync`. Every launcher and script runner, a fork's
  included, is covered with no change to either interface for recording.
- **A provider records its own direct calls** (bootstrap wait and log, reboot, make, start, stop, delete) into the
  current scope through one static entry point.
- **With no scope current, recording does nothing.** A read outside an attempt is not a step, by construction.

## Consequences

- No signature of `IHarnessProvider`, `IMachineProvider`, `ILauncher`, `IMachineScripts` or `SetupActions` changes for
  recording; a fork's provider that calls `SetupActions` reports its Setup steps unchanged, and records its own cloud
  calls only if it calls the entry point.
- The flow is implicit: a test that asserts steps opens a scope itself, and work started off the attempt's async flow
  (`Task.Run` with a suppressed context) would record nothing. Nothing does that today.
- Values that must be redacted from an attempt's output can be added to the same scope by whoever handles them.

## Alternatives Considered

- **A recorder on the reporters** (`IWorkReporter.Steps`, `IMachineWorkReporter.Steps`) passed to every call:
  explicit, but changes the signatures of the status and reboot calls in `SetupActions` and all four providers.
- **Recording decorators around `ILauncher` and `IMachineScripts`**, given the attempt's recorder: the same plumbing as
  above, since the decorator must be built with the attempt's recorder, for no more coverage than recording at the
  callers.
