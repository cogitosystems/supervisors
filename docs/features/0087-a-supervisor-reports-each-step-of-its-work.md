# Feature 0087: A supervisor reports each step of its work, with its outcome and output

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #87   |
| ADRs   | ADR-0092, ADR-0093, ADR-0094, ADR-0095 |

## Narrative

> As a member of staff, or the owner of a harness
> In order to find out what happened on a machine without signing in to it
> I want the supervisor to report each thing it ran there, how it ended and what it wrote

## Problem

A work report carries a phase, a message and an outcome. When Setup fails, the platform gets its exit code and last
line (`SetupActions`); when a bootstrap fails, at most 500 characters of its log (`MachineOutput.EndingWith`). The rest
is only in the supervisor's own log, and a failed VM is deleted with its evidence. cogitosystems/cogito2#356 gives the
platform a history of each *attempt* (an assignment, or a piece of machine work, at its epoch) and its *steps*. This is
the supervisors' side: protocol `1.14`, and sending the steps.

### Grounding (2026-12-24, `main` at d511c40)

**The protocol is `1.13`** (`protocol/versions.json`). Signed routes beside the reports: `work/{harness}/report`
(`cogito2-work-report`) and `machines/work/report` (`cogito2-machine-work-report`), purposes in
`SignedRequest` (`Cogito.Supervisor.Sealing`). A report is sent by `WorkReporter` / `MachineWorkReporter`
(`Cogito.Supervisor.Host/Work`) over `ConnectionClient`; one created per attempt by `WorkService.CarryOutAsync`.

**What is run within an attempt, and where:**

| What | Seam | Implementations | Timeout today |
|---|---|---|---|
| Setup's targets (`status`, `install-key`, `install`, `start`, …, `machine-*`) | `ILauncher.RunAsync` → `LauncherResult(ExitCode, Output)` | `local` `Launcher` (over `Processes`), azure/aws `RunCommandLauncher`, gcp `SshLauncher` | **throws `WorkFailedException`, output lost** (azure, aws, gcp); `local`'s `Processes` throws `OperationCanceledException`, output lost |
| Fixed scripts (bundle fetch, `VmBundles`) | `IMachineScripts.RunAsync` → `ScriptResult(ExitCode, Output, TimedOut)` | `AzureScripts`, `AwsScripts`, `GcpScripts` | keeps output, `TimedOut` |
| Bootstrap wait and log, reboot probe/login | the cloud directly (`cloud.RunAsync`, `cloud.SendAsync`, `ssh.RunAsync`) | each `*Provider` | per call |
| Lifecycle: make, start, stop/deallocate, reboot/restart, delete | the cloud's API directly | `AzureProvider` (`CreateAsync`, `StartAsync`, `DeallocateAsync`, `RestartAsync`, `DeleteAsync`), `AwsProvider` (`RunAsync`, `StartAsync`, `StopAsync`, `RebootAsync`, `TerminateAsync`), `GcpProvider` (`GcpZones.CreateAsync`, `StartAsync`, `StopAsync`, reboot over SSH, `DeleteAsync`) | — |

Reads outside an attempt: the daily machine read (`MachineReadSignal` → `IMachineProvider.StatusAsync` →
`machine-status`) and preflight. They are not steps (issue).

**Output limits of each channel.** AWS SSM returns the first 24,000 characters of standard output; Azure managed Run
Command the last 4 KB of each stream; gcp's SSH and `local`'s process all of it.

**Secrets in play within an attempt:** the connection key (stdin on local/azure/gcp; sealed on aws), the harness's store
key (sealed, `--store-key-sealed`), the install key's sealed value (`--key-sealed`), and the supervisor's own identity
and store keys. Setup prints none of these (`KeyNeverWrittenTests`), but programs it passes output on from can print
anything (cogitosystems/cogito2#356, *Constraints*).


### Approach

Decided with the developer, 2026-12-24:

- **An ambient recorder** (ADR-0092). `WorkService` opens a step scope per attempt; `SetupActions` and `VmBundles`
  record around the seams; providers record their direct cloud calls into the current scope. Rejected: a recorder on
  the reporters (it changes the status and reboot calls' signatures in `SetupActions` and all four providers), and
  decorators at the seams (the same plumbing, no more coverage).
- **A sender per attempt** (ADR-0093). Recording enqueues and returns; the attempt's own task sends in order; the
  ending report isn't held; the queue drains for at most 30 seconds after. Rejected: sending inline (a slow platform
  delays the work) and one sender for the supervisor (per-attempt state anyway, and head-of-line blocking).
- **A launcher returns what it read** (ADR-0094). `LauncherResult` gains `TimedOut` and `Cut`; every `aws` command
  keeps the end of its output. Rejected: an exception carrying the output.
- **Redaction as the issue sets it** (ADR-0095): the scope's known values and passwords in addresses, before cutting.
- **Whole, not split.** The cloud providers' direct calls are mechanical once the entry point exists, and they carry
  #327's case (cogitosystems/cogito2#327): a failed `provision`'s bootstrap log.

## Acceptance Signals

- For a `provision` whose bootstrap fails on `azure`, `aws` or `gcp`, the platform's *Activity* tab
  (cogitosystems/cogito2#356) lists the attempt's steps: *make*, the bootstrap's wait (`failed`), its log with the
  failing lines, *delete*. Nobody signs in to a VM.
- A deploy on any provider shows `status`, `install-key` (where used), `install`, `start` as steps 1 to 4, each with
  its exit code and output.
- A Setup `install` that runs out of its 15 minutes shows `timed_out`, with what it wrote up to then.
- With the platform down, deploys take as long as before; the supervisor's log says how many steps were not sent.
- Against a platform before `1.14`, each attempt logs one `404` for its first step at Debug, and sends no more.

## Architectural Fit

- **The protocol** (`protocol/`): a new page section, route, purpose, schema and sample; `1.14` (ADR-0093).
- **The client** (`Cogito.Supervisor.Connection`): `ConnectionClient.SendStepAsync`, the purpose in `SignedRequest`.
- **The provider abstractions** (`Cogito.Supervisor.Providers`): the step scope, its redaction and cutting (`Steps/`);
  recording in `SetupActions` and `VmBundles` (ADR-0092); `LauncherResult` and `ScriptResult` gain `TimedOut`/`Cut`
  (ADR-0094).
- **The host** (`Cogito.Supervisor.Host`): `WorkService` opens a scope per attempt and starts its `StepSender`
  (ADR-0093); the supervisor's own keys are given to every scope (ADR-0095).
- **Each provider**: its launcher returns on a timeout (ADR-0094); `local`'s `Processes` keeps what it read; the cloud
  providers record their direct calls; `aws`'s `SdkAwsCloud.SendAsync` keeps the end of its output.

## Compatibility

- **The protocol: `1.14`, additive.** A new route and purpose; nothing existing changes. A platform before `1.14`
  answers `404`, on which the attempt's sender stops: one request per attempt. The platform must keep accepting
  supervisors that send no steps (cogitosystems/cogito2#356).
- **The launcher contract: unchanged** (`2.6`). Setup is not changed; `aws`'s wrapper is the supervisor's own command
  around it, and leaves short output as it was.
- **Fork-facing types**: `LauncherResult`, `ScriptResult` and `ProcessResult` gain optional last parameters, default
  `false`. A fork's launcher that throws on a timeout still works; its step is `failed` with the exception's message.
  `IHarnessProvider`, `IMachineProvider`, `ILauncher`, `IMachineScripts` and `SetupActions`' public signatures are
  unchanged.
- **Store, command line, exit codes, provider kinds, package names: none.**

## Requirements

### Functional

- **R1 — The route** (`1.14`). `POST /supervisors/{id}/steps`, signed for `cogito2-steps`, body `step`, answered as
  ADR-0093 says, written in `protocol/work.md` (*Steps*), `signing.md` (the purpose), `README.md` (`1.14`), the schema
  and sample; `versions.json` `1.14`.
- **R2 — An attempt is a scope.** Each harness assignment and piece of machine work carried out has a step scope from
  before its provider is called until it ends, `work` `harness` or `machine`, `subject` its harness's or machine's id,
  at its epoch. Steps are numbered from 1 in the order they end. Nothing is recorded outside a scope.
- **R3 — Setup's targets are steps.** Every launcher run within an attempt, `status` reads included, is a `program`
  step: `name` the launcher's file name and target (`cogito-gateway-setup install`, `cogito-launcher status`),
  `arguments` the rest, with `--key-sealed` and `--store-key-sealed` values `[sealed]`; outcome `done` for exit 0,
  `failed` otherwise, `timed_out` when it ran out of time; `exit_code`, absent when it timed out; standard input never
  recorded. A launcher that throws is a `failed` step with no `exit_code`, the exception's message as output, and the
  exception goes on as now.
- **R4 — Fixed scripts are steps.** Every `IMachineScripts` run within an attempt is a `script` step: `name` what
  `VmBundles` calls it (`fetch bundle`, `check bundle`), `arguments` its environment as `NAME=value`, space-separated.
- **R5 — The cloud providers' direct calls are steps.** On `azure`, `aws` and `gcp`, within an attempt:
  - `cloud` steps, no `exit_code`, output the error if any: *make* (with the server's name, size and region or zone;
    on `gcp` one per zone tried), *start*, *stop* (`azure`'s deallocate), *reboot* (`azure`'s restart, `aws`'s
    reboot), *delete* (including the delete of a server whose making failed), and the read of the serial or console
    output when nothing can be run (output: what it returned);
  - `script` steps: the bootstrap's wait (`MachineBootstrap.ReadyScript`), the bootstrap's log
    (`MachineBootstrap.LogScript`), and `gcp`'s reboot and login probes over SSH.
  `name` is the kind and the verb (`azure make`, `gcp bootstrap wait`). Polls for an agent or login are not steps.
- **R6 — A launcher keeps what it read on a timeout** (ADR-0094) on all four providers; `SetupActions` fails the work
  with today's message after recording the step.
- **R7 — `aws` keeps the end.** Every SSM command keeps its output's last 24,000 bytes with its own exit code; short
  output is exactly as before; a cut output sets `Cut`.
- **R8 — Output** is both streams, redacted (R9), control characters other than newline and tab removed, cut to its last
  64 KiB of UTF-8, `cut` when anything is missing, here or by the channel.
- **R9 — Redaction** (ADR-0095): the supervisor's store key and identity key's private half; the attempt's connection
  key and held store key; passwords in any `scheme://user:password@host`; in `output` and `arguments`, before cutting.
- **R10 — Sending never holds the work** (ADR-0093): queued, sent in order by the attempt's sender, retried twice on a
  transport failure or `5xx`, `413` sent once more halved, `404` stopping the attempt's sender, any other refusal giving
  up that step; drained for at most 30 seconds after the attempt ends.

### Non-functional

- **Reliability** — Platform unreachable: steps are given up after their retries; the work's speed is unchanged (R10).
  Host reboot or supervisor stop: queued steps are lost, logged as a count; `number` shows the gap. A queue full at 64
  drops the step, logged. A step never renews the assignment and never ends it.
- **Security** — No new secret at rest: steps live in memory until sent. Standard input is never recorded; sealed
  values are left out; known secrets and address passwords are redacted before anything leaves (ADR-0095). The route is
  signed with the supervisor's identity key, its own purpose, so a step can't be replayed as a report.
- **Observability** — Debug: each step sent (`Step {Number} of {Work} {Subject} at epoch {Epoch}: {Name} {Outcome}`)
  and a `404` stopping an attempt's sender. Warning: a step given up after its retries, or refused (`400`, `401`, `403`,
  `409`, a second `413`); a full queue; steps left unsent when an attempt's drain ends or the supervisor stops, as a
  count. The supervisor's own log keeps the whole output, as today.

## Acceptance Criteria

```gherkin
Feature: A supervisor reports each step of its work

  # R1
  Scenario: The step sample is valid against its schema
    Given protocol/samples/step.json
    When it is checked against protocol/schemas/step.schema.json
    Then it is valid, and versions.json says protocol 1.14

  # R2, R3
  Scenario: A deploy on local reports its Setup targets as numbered steps
    Given a local supervisor and a stand-in platform at protocol 1.14
    When it is assigned deploy of harness H at epoch 3 on a fresh machine
    Then the platform receives steps 1 to 4 for work "harness", subject H, epoch 3
    And they are "cogito-launcher status", "install-key", "install", "start", each "done" with exit_code 0

  # R3
  Scenario: A failed install is a failed step with its output
    Given a launcher whose install exits 1 writing "E: Unable to locate package podman"
    When harness work deploys
    Then a step "… install" is sent with outcome "failed", exit_code 1, and that line in its output
    And the work report ends failed as it does today

  # R3, R9
  Scenario: Sealed values and standard input are never recorded
    Given an install with --key-sealed and --store-key-sealed and a connection key on standard input
    When its step is recorded
    Then its arguments show "--key-sealed [sealed]" and "--store-key-sealed [sealed]"
    And nothing in the step holds the connection key

  # R2
  Scenario: A read outside an attempt is not a step
    Given the daily machine read runs machine-status
    Then no step is sent

  # R6
  Scenario Outline: A launcher that runs out of time keeps what it read
    Given the <provider> launcher whose install writes "unpacking…" then runs past its timeout
    When harness work deploys
    Then a step is sent with outcome "timed_out" and "unpacking…" in its output
    And the work fails with "Setup's install on … did not finish within 00:15:00."
    Examples:
      | provider |
      | local    |
      | azure    |
      | aws      |
      | gcp      |

  # R6
  Scenario: A fork's launcher that throws on a timeout still works
    Given a launcher that throws WorkFailedException("timed out") from install
    When harness work deploys
    Then a step is sent with outcome "failed", no exit_code, and output "timed out"
    And the work fails with that message

  # R7
  Scenario: aws leaves short output exactly as it was
    Given an SSM command that writes a 2 KB status JSON and exits 0
    Then the launcher's output is that JSON byte for byte, Cut false

  # R7
  Scenario: aws keeps the end of long output
    Given an SSM command that writes 100,000 bytes ending "FATAL: disk full" and exits 3
    Then the output is at most 24,000 bytes and ends "FATAL: disk full", exit code 3, Cut true

  # R5
  Scenario Outline: A failed provision's bootstrap is in its steps
    Given the <provider> provider whose bootstrap fails, writing "bundle checksum mismatch" to its log
    When machine work provisions machine M at epoch 2
    Then steps are sent for work "machine", subject M, epoch 2: "<provider> make" done,
      "<provider> bootstrap wait" failed, "<provider> bootstrap log" done with "bundle checksum mismatch",
      "<provider> delete" done
    Examples:
      | provider |
      | azure    |
      | aws      |
      | gcp      |

  # R5
  Scenario: A cloud call the cloud refuses is a failed cloud step
    Given azure refuses to make the VM: "QuotaExceeded: … standardBSFamily …"
    When machine work provisions
    Then a step "azure make" is sent with outcome "failed", no exit_code, and that message as output

  # R8
  Scenario: Long output is cut from its start and control characters removed
    Given a step writing 200 KiB ending "last line", with ESC and NUL characters in it
    Then its output is its last 64 KiB, ends "last line", holds no ESC or NUL, keeps newlines and tabs, and cut is true

  # R9
  Scenario: Known secrets and address passwords are redacted
    Given a Setup install whose output prints the connection key, and "https://bob:hunter2@proxy.example/"
    Then the step's output holds "[redacted]" for each, and neither the key nor "hunter2"

  # R9 edge
  Scenario: A secret straddling the cut is still redacted
    Given output whose last 64 KiB begins halfway through the connection key
    Then no part of the key is in the step

  # R10
  Scenario: A platform that doesn't answer never slows the work
    Given a stand-in platform that holds every steps request open
    When harness work deploys
    Then the work reports done as quickly as with no steps
    And the steps are given up, a Warning logged with their count

  # R10
  Scenario: An older platform stops an attempt's steps after one
    Given a stand-in platform answering 404 to /steps
    When harness work deploys
    Then one steps request is sent for the attempt, and none after it

  # R10
  Scenario: Too large is sent again with less output
    Given a stand-in platform answering 413 to a step's first send
    Then it is sent once more, with its output's last half and cut true

  # R10
  Scenario: A transport failure is tried again, then given up
    Given steps requests fail to connect
    Then each step is tried three times in all, two seconds apart, then given up
    And the next step is still sent

  # R10 edge
  Scenario: Steps still queued after the ending report are sent
    Given the attempt ends with two steps unsent
    Then the ending report is sent first, and the two steps after it, within 30 seconds
```

## Scope Boundaries

- **Not** the platform's history, display, retention or who sees it: cogitosystems/cogito2#356.
- **Not** output as a step runs (following a long install): output is sent when a step ends (cogito2#356's decision).
- **Not** a gateway's own steps (cogitosystems/cogito2#360), nor output in blob storage (cogitosystems/cogito2#361).
- **Not** preflight, the daily machine read, catalogue or enrolment: they are outside any attempt.
- **Not** polls (agent online, login ready, image copy) or reads of the cloud (find, quota, sizes), nor network
  creation: only calls that make, start, stop, reboot or delete a machine, and the serial or console read that stands
  in for the bootstrap's log.
- **Not** a change to Setup or the launcher contract; not Run Command's S3 output.
- **Not** a change to work reports: their `message` and `MachineOutput`'s 500 characters stay as they are.

## Design

### The protocol

`protocol/schemas/step.schema.json` (2020-12): required `work` (`enum harness, machine`), `subject` (pattern
`^[0-9a-f]{32}$`), `epoch` (integer ≥ 0), `number` (integer ≥ 1), `kind` (`enum program, script, cloud`), `name`
(string, ≤ 200), `started_at`, `ended_at` (`date-time`), `outcome` (`enum done, failed, timed_out`); optional
`arguments` (string, ≤ 4096), `exit_code` (integer), `output` (string), `cut` (boolean). `protocol/samples/step.json`:
the issue's example. `protocol/work.md` gains *`POST /supervisors/{id}/steps`*: the properties, the answers, the
sender's rules, and what is a step. `signing.md`'s purposes gain `cogito2-steps` (since `1.14`). `README.md` names
`1.14`, lists the body, and `versions.json` says `1.14`.

### `Cogito.Supervisor.Connection`

- `SignedRequest.Steps = "cogito2-steps"` (`Cogito.Supervisor.Sealing/SignedRequest.cs`).
- `ConnectionClient.Steps.cs`: `public sealed record Step(string Work, string Subject, int Epoch, int Number, string
  Kind, string Name, string? Arguments, DateTimeOffset StartedAt, DateTimeOffset EndedAt, string Outcome, int?
  ExitCode, string? Output, bool Cut)`; `public enum StepOutcome { Recorded, NoAttempt, TooLarge, Refused, Unreachable }`;
  `Task<StepOutcome> SendStepAsync(string nodeId, Step step, CancellationToken)`. Serialised `snake_case`, nulls
  omitted, with `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` so output isn't inflated by escapes.

### `Cogito.Supervisor.Providers/Steps`

```csharp
// One attempt's steps (ADR-0092): its identity, its numbering, its redaction, and the queue its sender reads.
public sealed class StepScope : IDisposable
{
    public static StepScope? Current { get; }                       // AsyncLocal
    public static StepScope Open(string work, string subject, int epoch, IEnumerable<string> secrets, TimeProvider clock);
    public string Work { get; } public string Subject { get; } public int Epoch { get; }
    public ChannelReader<Step> Queue { get; }                       // bounded 64, DropWrite, a drop logged by the sender's count
    public void Redact(string? value);                              // ignored under 8 characters
    internal void Add(StepEntry entry);                             // redacts, cleans, cuts, numbers, enqueues
    public void Dispose();                                          // completes the queue, clears Current
}

// What a caller records; the scope turns it into a wire Step.
public sealed record StepEntry(string Kind, string Name, string? Arguments, DateTimeOffset StartedAt,
    DateTimeOffset EndedAt, string Outcome, int? ExitCode, string? Output, bool Cut);

// The one entry point (no-ops without a scope).
public static class Steps
{
    public const string Program = "program", Script = "script", Cloud = "cloud";
    public static void Redact(string? value);
    public static void Record(StepEntry entry);
    // Runs a cloud call as a step: done when it returns, failed with the exception's message when it throws (rethrown).
    public static Task<T> CloudAsync<T>(string name, string? arguments, Func<Task<T>> call);
    public static Task CloudAsync(string name, string? arguments, Func<Task> call);
    // Records a script run from its ScriptResult-like parts.
    public static void Script(string name, string? arguments, DateTimeOffset startedAt, int exitCode, string output,
        bool timedOut, bool cut);
}

// Redaction, cleaning and cutting (ADR-0095), pure.
public static class StepOutput
{
    public const int MaxBytes = 64 * 1024;
    public static string Arguments(IReadOnlyList<string> arguments);  // [sealed] after --key-sealed, --store-key-sealed
    public static (string Text, bool Cut) Prepare(string output, IReadOnlyCollection<string> secrets, bool cutAlready);
}
```

`SetupActions`: one private `RunLauncherAsync(arguments, input, timeout, ct)` used by `RunAsync`, `RunMachineAsync` and
`InstallKeyAsync`, which times the run, records the `program` step (R3) from the `LauncherResult` or the exception, and
on `TimedOut` throws `WorkFailedException($"Setup's {target} on {machine} did not finish within {timeout}.")`. Where it
reads a `HeldKey`, `Steps.Redact(key.Value)`. `VmBundles`: each `scripts.RunAsync` recorded with `Steps.Script`.

`LauncherResult(int ExitCode, string Output, bool TimedOut = false, bool Cut = false)`;
`ScriptResult(int ExitCode, string Output, bool TimedOut, bool Cut = false)`.

### `Cogito.Supervisor.Host`

- `Work/StepSender.cs`: `internal static Task RunAsync(ConnectionClient client, string nodeId, StepScope scope,
  ILogger logger, TimeProvider clock, CancellationToken stopping)`: reads the queue in order; sends with R10's rules;
  after the queue completes, keeps sending for at most 30 seconds, then logs what was left.
- `WorkService.CarryOutAsync` (both overloads): `using var steps = StepScope.Open(...)` with `StepSecrets` before the
  provider is called; the sender started beside the work and tracked in a `draining` set (not `running`, so taking the
  next attempt isn't held); `steps.Dispose()` after `EndAsync`.
- `WorkReporter.GetConnectionKeyAsync`: `Steps.Redact(key)` before returning it.
- `StepSecrets`: a singleton holding the supervisor's own keys' text forms, filled where `SupervisorProgram` builds the
  `IdentityKey` and opens the store; `WorkService` gives them to each scope.

### The providers

- `local`: `Processes.RunAsync` reads both streams into buffers as they come; on its timeout it kills the process and
  returns `ProcessResult(exitCode: -1, what was read, TimedOut: true)`; `Launcher` maps it to `LauncherResult(…,
  TimedOut: true)`.
- `azure`: `RunCommandLauncher` returns `LauncherResult(result.ExitCode, result.Output, result.TimedOut, result.Cut)`;
  `RunResult` gains `Cut`, set by `ArmAzureCloud.RunAsync` when a stream is at 4,096 bytes. `AzureProvider`: `CreateAsync`,
  `StartAsync`, `DeallocateAsync`, `RestartAsync`, `DeleteAsync`, `SerialLogAsync` through `Steps.CloudAsync`; the
  bootstrap's `RunAsync` calls recorded with `Steps.Script`.
- `aws`: `SdkAwsCloud.SendAsync` wraps the command (ADR-0094) and returns `RunResult(…, Cut)`; `RunCommandLauncher`
  returns as `azure`'s does. `AwsProvider`: `RunAsync` (make), `StartAsync`, `StopAsync`, `RebootAsync`, `TerminateAsync`,
  `ConsoleOutputAsync` through `Steps.CloudAsync`; the bootstrap's `SendAsync` calls recorded with `Steps.Script`.
- `gcp`: `SshLauncher` returns as `azure`'s does (SSH doesn't cut). `GcpProvider`: each zone's create in
  `GcpZones.CreateAsync`, `StartAsync`, `StopAsync`, `DeleteAsync`, `SerialPortOutputAsync` through `Steps.CloudAsync`;
  the bootstrap's wait and log, the reboot and the login probe over SSH recorded with `Steps.Script`.

`aws`'s wrapper, the `commands` given to `SendAsync`:

```sh
o=$(mktemp) || exit 125; trap 'rm -f "$o"' EXIT
( <commands> ) >"$o" 2>&1; c=$?
n=$(wc -c <"$o")
if [ "$n" -le 24000 ]; then cat "$o"; else h="[cut: $((n-23950)) bytes left out]"; echo "$h"; tail -c 23950 "$o"; fi
exit $c
```

### Sequence (a deploy)

```
WorkService ─ open scope(harness, H, 3) ─ start StepSender
  provider.DeployAsync ─ SetupActions.StatusAsync ─ launcher status ─ Steps.Record #1 ─▶ queue ─▶ POST steps #1
                       ─ install-key #2, install #3, start #4      ─▶ queue ─▶ POST steps #2..#4
  reporter.EndAsync(done) ─▶ POST work/H/report (not held)
  scope.Dispose ─ sender drains ≤ 30 s
```

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| Accept `POST /supervisors/{id}/steps` (`cogito2-steps`), record steps by attempt, answer as `1.14` says, and keep accepting supervisors that send none; copy `protocol/` at `1.14` | cogitosystems/cogito2#356 | Ready, its route waiting on this spec's protocol pages |

No new cogito2 issue: #356's spec was written against this issue's route.

## Implementation Plan

1. **Protocol `1.14`.** `protocol/schemas/step.schema.json`, `samples/step.json`; `work.md` *Steps*; `signing.md`
   purpose; `README.md` `1.14` and the body table; `versions.json`. `Cogito.Supervisor.Protocol.Tests`: `SchemaTests`
   picks up the sample; `VersionsTests` at `1.14`.
2. **Client.** `SignedRequest.Steps`; `ConnectionClient.Steps.cs` (`Step`, `StepOutcome`, `SendStepAsync`); tests in
   `Cogito.Supervisor.Connection.Tests` against `FakePlatform` for each answer.
3. **Scope.** `Cogito.Supervisor.Providers/Steps/StepScope.cs`, `StepEntry.cs`, `Steps.cs`, `StepOutput.cs`; unit tests
   for numbering, no-op without a scope, redaction (whole, straddling the cut, address passwords, short values
   ignored), cleaning and cutting, sealed arguments.
4. **Results and launchers.** `LauncherResult`/`ScriptResult` gain `TimedOut`/`Cut`; `SetupActions.RunLauncherAsync`
   records and throws on timeout; `HeldKey` redacted; `VmBundles` records its scripts. `Processes` keeps output on a
   timeout; `Launcher` maps it. `azure`/`aws`/`gcp` launchers return on a timeout; `azure`'s and `aws`'s `RunResult`
   gain `Cut`; `SdkAwsCloud.SendAsync` wraps the command. Tests: `SetupActions` steps with the fake launcher;
   `LauncherContractTests` for the timeout; `Processes` with a real process; `aws`'s wrapper run under `/bin/sh` where
   there is one.
5. **Sender and host.** `Host/Work/StepSender.cs`; `WorkService` opens scopes and drains senders; `WorkReporter`
   redacts the connection key; `StepSecrets` filled in `SupervisorProgram`. Tests in `Cogito.Supervisor.Host.Tests`:
   ordering, retries, `413` halving, `404` stop, a held-open platform not slowing work, the drain.
6. **Cloud providers' direct calls.** `AzureProvider`, `AwsProvider`, `GcpProvider` (and `GcpZones`): each call in R5
   through `Steps.CloudAsync` or `Steps.Script`. Tests in each provider's test project: a failed bootstrap's steps; a
   refused make.
7. **End to end.** `StandIn/SupervisorRoutes.cs` gains the steps route, recording what it receives, and a mode
   answering `404`; tests that a `local` deploy sends steps 1–4 and that a `404` platform gets one.
8. **Docs.** Spec status, feature index, ADR index; `CHANGELOG`/release notes if the repository keeps them.

## Testing Strategy

| Requirement | Layer | How |
|---|---|---|
| R1 | Unit | `SchemaTests` (sample valid), `VersionsTests` (`1.14` in prose and `versions.json`) |
| R2 | Unit, End to end | `StepScope` numbering and no-op; `WorkService` opens a scope per attempt (Host.Tests); stand-in sees `work`/`subject`/`epoch` |
| R3 | Unit, End to end | `SetupActions` with the fake launcher: names, arguments, outcomes, a throwing launcher; `local` deploy against the stand-in |
| R4 | Unit | `VmBundles` with fake scripts |
| R5 | Unit | Each cloud provider's fake cloud: a failed bootstrap and a refused make yield the steps |
| R6 | Unit, Integration | Each launcher with its fake cloud timing out; `Processes` with a real process that writes then sleeps |
| R7 | Integration | The wrapper run under `/bin/sh` (skipped where there is none): short output byte for byte, long output cut with its exit code |
| R8, R9 | Unit | `StepOutput.Prepare` |
| R10 | Unit (Host) | `StepSender` against a fake client: order, retries, `413`, `404`, refusals, a held-open send, the drain |
| Acceptance signal (#327) | Manual | Procedure M1 below |

**Procedure M1 (manual, once cogitosystems/cogito2#356 is deployed).** On a test account with an `azure`, `aws` or
`gcp` supervisor at this build: provision a machine with a bundle whose SHA-256 is wrong in the stand-in version (or
any version whose bootstrap fails); in the back office, open the machine's *Activity*: the attempt lists *make*,
*bootstrap wait* `failed`, *bootstrap log* with the checksum line, *delete*. Then deploy a harness to a working machine
and check `status`, `install-key`, `install`, `start` are there, numbered 1–4.

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Procedure M1 on one cloud supervisor after cogitosystems/cogito2#356 ships | Cameron Fletcher | To do |
| Tell cogito2 that protocol `1.14` is merged, so its copy of `protocol/` is refreshed | Cameron Fletcher | To do |

## Open Questions

None. Retention, visibility and following output live are cogitosystems/cogito2#356's, and settled there.

## Definition of Ready

| Item | Status | Note |
|---|---|---|
| Narrative | Met | |
| Independent | Met | Needs nothing from cogito2: an older platform answers `404` and the sender stops (R10). cogitosystems/cogito2#356 depends on this, not the reverse |
| Single session | Met | Implementation Plan, eight steps; long, kept whole by the developer's choice |
| Negotiable | Met | The outcome is R1–R10; the scope's API is a means |
| Testable | Met | Unit, Integration, End to end; Procedure M1 |
| Gherkin scenarios | Met | Happy, sad and edge across R1–R10 |
| Acceptance signals | Met | |
| Test layers named | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design, with the schema, types and the `aws` wrapper |
| Cross-repository work | Met | cogitosystems/cogito2#356, no new issue |
| Compatibility surfaces | Met | Protocol `1.14`, additive; launcher contract unchanged; fork-facing records gain optional parameters |
| Nothing unpublishable | Met | |
| No private dependency | Met | |
| ADRs | Met | ADR-0092 to ADR-0095 |
| Secrets | Met | Nothing new at rest; stdin never recorded; sealed values omitted; known secrets and address passwords redacted |
| Access | Met | Sent only under the supervisor's signature, purpose `cogito2-steps`; who reads them is cogitosystems/cogito2#356's |
| Observability | Met | Non-functional: Debug per step, Warnings for what isn't sent |
| Failure modes | Met | Reliability: platform out of reach, older platform, stop, full queue, too large |
| Non-development tasks | Met | Listed with owners |
| DoR walked | Met | 2026-12-24 |

## Amendments at implementation (2026-12-24)

Small choices the spec left open, decided in its spirit:

- **The purpose is `Purposes.Steps`** (`cogito2-steps`), beside the others in `Cogito.Supervisor.Sealing`'s `Purposes`;
  the design's `SignedRequest.Steps` named the file, not the class.
- **The step types are in the namespace `Cogito.Supervisor.Providers`**, in the folder `Steps/`: a namespace `…Steps`
  would clash with the class `Steps`. For the same reason the script helper is `Steps.ScriptRan`, and there are two
  more helpers, `Steps.Threw` (a seam that threw: failed, its message as output, no exit code) and
  `Steps.CloudReadAsync` (a cloud read whose answer is the step's output: the serial and console logs).
- **`ILauncher` gains `Machine`**, a default member (`"the machine"`), so that `SetupActions` fails a timed-out target
  with *Setup's {target} on {machine} did not finish within {timeout}.*: the VM's name for azure, aws and gcp, *this
  machine* for local. A fork's launcher that still throws on a timeout is recorded failed with its message.
- **The aws wrapper also enforces the command's timeout** with `timeout -k 10 <seconds>` and a first line `[timed out]`,
  and SSM's own `executionTimeout` is the command's plus a minute: with the output redirected into the wrapper's file, an
  SSM timeout would otherwise answer nothing of what was written.
- **gcp's reboot is a script step `gcp reboot`**, and each wait for its login around it one script step `gcp login`;
  its polls are not steps. VmBundles' steps are `fetch bundle` and `delete bundle` (the design's *check bundle* is no
  script of VmBundles').
- **The supervisor's own keys are redacted in each form a program might print them**: the store key as base64,
  base64url and hex; the identity's PKCS#8 as base64, base64url and its 64-character PEM lines.
- **Steps dropped from a full queue are logged once, as a count, when the attempt's sender ends**, beside any left
  unsent at the drain's limit or at the supervisor's stop.
- **The launcher contract stays `2.7`**; the spec's Compatibility section, written against `2.6`, is read as *unchanged*.
- **The end-to-end scenarios** `ADeploySendsItsStepsInOrder` and `APlatformThatKnowsNoStepsIsSentOneAnAttempt` run on
  Linux, against the stand-in's `steps` route and its 404 mode. The end-to-end variant's echo provider runs no Setup, so
  it records its own programs as steps (`gateway connect`, its key on standard input and never recorded, and `gateway
  start`), standing for Setup's targets.

## References

- Issue #87; epic #11.
- ADR-0092, ADR-0093, ADR-0094, ADR-0095; ADR-0011 (versioning), ADR-0056 (no secret in SSM), ADR-0063 (machine
  scripts), ADR-0087 (deploy messages), ADR-0089 (the bootstrap's status file).
- cogitosystems/cogito2#356 and its feature 0356; cogitosystems/cogito2#327, #360, #361 (all cogito2).
