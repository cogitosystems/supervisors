# Feature 0088: A supervisor fetches a machine's latest logs when it is asked to

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #88   |
| ADRs   | ADR-0096, ADR-0097, ADR-0098 |

## Narrative

> As the owner of a machine, or staff
> In order to find out why it isn't working when its gateway can't say
> I want its supervisor to fetch its latest logs when I ask

## Problem

cogitosystems/cogito2#358 shows a machine's logs in the web app. A running gateway sends them through its tunnel; when
it is down, or never started, only the supervisor can reach the machine. It fetches **the latest lines alone, and only
when a person asks**: no search, no filter, nothing sent unasked (cogito2 feature 0358, R5 to R9; cogito2 ADR-0678 to
ADR-0685). This is the supervisors' side: protocol `1.15`, launcher contract `2.8`, and the read.

### Grounding (2026-12-24, `wip` at c030ea5, after #87's refinement)

- **cogito2's spec is Ready on its `main`** (`docs/features/0358-a-machines-logs-are-read-in-the-web-app.md`). Its ADRs
  are numbered ADR-0678 to ADR-0685, not the ADR-0664/0665/0671 the issue cites: the spec's numbers are cited here.
  It wants this repository's protocol and launcher pages on `main` before its phase 1, step 3.
- **Protocol** is `1.13` on `main`; #87 (Ready, not built) makes it `1.14`. This is `1.15`, written against #87's spec.
- **Launcher contract** is `2.6`. Setup is cogito2's; this repository writes the contract (ADR-0010), cogito2 builds
  `logs` (cogito2 feature 0358 R5). `local`'s `cogito-launcher` runs the resident Setup with any target, so it passes
  `logs` through; before any bundle has run through it, it refuses (`2`) every target but `status`, its line starting
  `cogito-launcher:`.
- **One target at a time** (`launcher.md`, *Targets*) is enforced here by `MachineLocks`: every harness action, piece of
  machine work and read on a machine holds its lock. `logs` is an exception (issue): it must not take the lock.
- **`azure`'s Run Command has one fixed name per VM**, `ArmAzureCloud.RunCommandName = "cogito-setup"`, replaced by each
  call and deleted after it; deleting one still running terminates it. Managed Run Command runs several differently
  named commands in parallel (Microsoft Learn, *Run Command overview*: "Multiple in parallel or sequenced"; up to 25 a
  VM), so a read beside an install needs a second name. SSM (`aws`) and SSH (`gcp`) run commands in parallel already.
- **Channels' sizes:** Azure keeps the last 4 KB of each stream; SSM the first 24,000 characters (#87 makes every
  command keep its last 24,000 bytes, ADR-0094); SSH and `local` all of it. The protocol body is at most 256 KiB.
- **Events** are read by `WorkService.ListenAsync`: `ready`, `work`, `preflight` (the last through `PreflightSignal`);
  an unknown event is ignored, so an older supervisor ignores `logs`.
- **Reads outside work** already exist: `IMachineProvider.StatusAsync(Machine)` runs `machine-status` (under the lock).
- **Redaction**: #87's `StepOutput` (ADR-0095) redacts known values and passwords in addresses.

### Approach

Decided with the developer, 2026-12-24:

- **An optional `IMachineLogs`** (ADR-0096): each provider reads outside `MachineLocks`, on a channel of its own
  (`azure`'s second run command, `cogito-logs`); the host's `LogService` hears, takes, redacts, sends. Rejected: a
  default method on `IMachineProvider` (it hides what a fork must do), and the host running the launcher itself (it
  skips the provider's checks of its server).
- **Sized by channel** (ADR-0097): `--max-bytes` 4,000 on `azure`, 23,000 on `aws`, `gcp` and `local`; the oldest
  entries dropped until the answer fits 256 KiB. Rejected: as much as each channel allows (mostly read and thrown
  away), and 4,000 everywhere (a fraction of what three providers can give).

Following from them, with no sensible alternative: launcher contract `2.8`'s `logs` and its output (ADR-0097), and
protocol `1.15`'s event, take and answer (ADR-0098), both as cogito2 feature 0358 R5 and R7 describe them.

## Acceptance Signals

- An owner whose gateway won't start presses *Fetch the latest logs from the supervisor* and, within seconds, reads why
  (cogito2 feature 0358's first scenario), on `local`, `azure`, `aws` and `gcp`.
- A fetch while an install is stuck answers at once, and the install is untouched: it neither waits for the read nor is
  ended by it.
- With a Setup before `2.8` the page says the harness needs an update; with a supervisor before `1.15`, that the
  supervisor hasn't picked it up.
- The supervisor's log says each read's ask, scope, machine, outcome and duration, and never an entry.

## Architectural Fit

- **The protocol** (`protocol/`): `1.15`'s event, two routes, purposes and schemas (ADR-0098); launcher contract
  `2.8`'s `logs` and its output schema (ADR-0097).
- **The client** (`Cogito.Supervisor.Connection`): `ConnectionClient.TakeLogsAsync`, `SendLogsAsync`; the purposes in
  `SignedRequest`; `EventStream.Logs`.
- **The provider abstractions** (`Cogito.Supervisor.Providers`): `IMachineLogs`, `MachineLogs`;
  `SetupActions.LatestLogsAsync` and its decoding (ADR-0096).
- **The host** (`Cogito.Supervisor.Host`): `Logs/LogService`, `Logs/LogSignal`; `WorkService.ListenAsync` signals it.
- **Each provider**: implements `IMachineLogs`; `azure` gains its second run command.
- **Redaction**: #87's `StepOutput` and `StepSecrets` (ADR-0095), so this is built after #87.

## Compatibility

- **The protocol: `1.15`, additive.** A new event and two routes with their purposes. A supervisor before it ignores
  `logs` (readers ignore an unknown event); a platform before it never sends `logs`.
- **The launcher contract: `2.8`, additive** (after `2.7`, #86's sandbox `unsupported`). A new target. A Setup before it refuses it (`2`): `too_old`. It is the one
  target that may run beside another; every other target still runs one at a time.
- **Fork-facing types**: `IMachineLogs` is new and optional; nothing existing changes. `azure`'s `IAzureCloud.RunAsync`
  gains the run command's name, internal to the provider.
- **Store, command line, exit codes, provider kinds, package names: none.**

## Requirements

### Functional

- **R1 — Launcher contract `2.8`** (ADR-0097): `logs [--harness <id>] --latest --max-bytes <n>` written in
  `protocol/launcher.md`, with its output, schema `machine-logs.schema.json` and sample, the exception to one target at
  a time, and `versions.json` at `2.8`.
- **R2 — Protocol `1.15`** (ADR-0098): the event `logs`, `POST logs/take` (`cogito2-logs-take`) and `POST logs`
  (`cogito2-logs`), written in a new page `protocol/logs.md`, with `signing.md`'s purposes, `README.md`'s `1.15`, the
  schemas `logs-asks` and `logs-answer` and their samples, and `versions.json` at `1.15`.
- **R3 — Hearing and taking.** On `logs` and on `ready`, the supervisor takes; each ask taken is read once. An ask
  whose `scope` it doesn't know is answered `unknown`, with nothing read (ADR-0098).
- **R4 — Reading** (ADR-0096): the ask's machine, found among those held, is read through the provider's
  `IMachineLogs`, never under the machine's lock; asks for one machine are read one at a time, for different machines at
  once. A machine not held is `failed` (*This supervisor doesn't hold machine {id}.*); a provider without
  `IMachineLogs` is `failed`.
- **R5 — Each provider reads** with Setup's `logs`, `--harness` for a harness's scope, `--latest --max-bytes` its size
  (R1): `local` through its launcher; `azure` on the run command `cogito-logs`; `aws` by SSM; `gcp` by SSH. No server,
  or one not running, is `unreachable` before anything runs.
- **R6 — Outcomes** as ADR-0098's table: `done` with entries and `missing`; exit `2` but `local`'s launcher's own
  refusal `too_old`; channel failure or the minute passing `unreachable`; anything else `failed` with why, Setup's last
  line for exit `1`; a scope it doesn't know `unknown` (R3).
- **R7 — Redaction and size.** Each entry's `text` and `source` are redacted of the supervisor's own keys and of
  passwords in addresses, control characters but newline and tab removed (#87's `StepOutput`, ADR-0095); then the oldest entries are
  dropped until the answer is at most 256 KiB.
- **R8 — Sending** (ADR-0098): once; a transport failure or `5xx` tried twice more, two seconds apart; `413` once more
  with the oldest half of the entries left out; `404` and other refusals drop it.
- **R9 — Not work.** A read takes no `WorkService` slot, sends no report or step, and never delays or fails an
  assignment; a stop of the supervisor cancels reads under way, unanswered.

### Non-functional

- **Reliability** — Platform unreachable: a take that fails is tried at the next event; an answer that fails is
  dropped after its retries, and the ask expires on the platform. Supervisor stopped mid-read: unanswered, it expires.
  A hung channel: the launcher's minute bounds it (`unreachable`). Host reboot: nothing is kept to resume.
- **Security** — Nothing is stored: entries are in memory between the read and the send. Only cogito2 feature 0358
  R1's logs can be read: the supervisor sends Setup a scope and a harness id, never a path, unit or command, and checks
  the ids are 32 hexadecimal digits before running anything. Answers are signed with the identity key and their own
  purpose. Entries may hold traces of conversations: none is logged.
- **Observability** — Information: `Logs {Ask} of {Scope} {Subject} on machine {Machine}: {Outcome} in {Duration} ms,
  {Count} entries, {Missing} missing.` Warning: an answer dropped after its retries or refused; a take that fails.
  Debug: Setup's exit code and output length, never its output.

## Acceptance Criteria

```gherkin
Feature: A supervisor fetches a machine's latest logs when it is asked to

  # R1, R2
  Scenario: The new samples are valid and the versions moved
    Given protocol/samples/logs-asks.json, logs-answer.json and machine-logs.json
    Then each is valid against its schema
    And versions.json says protocol 1.15 and launcher 2.8, as the prose does

  # R3, R4, R5, R6
  Scenario: A harness's logs are fetched and sent
    Given a local supervisor holding machine M, with harness H's gateway stopped
    And a stand-in platform that answers a take with an ask A for harness H on machine M
    When it sends the event "logs"
    Then the supervisor runs "logs --harness H --latest --max-bytes 23000"
    And sends answer A with outcome "done", the decoded entries and "missing"

  # R4, R9
  Scenario: A read runs beside a stuck install
    Given harness work on machine M whose install is still running
    When an ask for machine M's logs arrives
    Then it is read and answered before the install ends
    And the install neither waits nor is ended

  # R5
  Scenario: Azure reads on its own run command
    Given an azure machine whose "cogito-setup" run command is running an install
    When its logs are read
    Then the read uses the run command "cogito-logs"
    And "cogito-setup" is not replaced or deleted

  # R5
  Scenario Outline: Each provider gives its channel's size
    When <provider> reads logs
    Then it passes --max-bytes <n>
    Examples:
      | provider | n     |
      | local    | 23000 |
      | azure    | 4000  |
      | aws      | 23000 |
      | gcp      | 23000 |

  # R3 edge
  Scenario: A scope the supervisor doesn't know is unknown
    Given an ask with scope "cluster"
    When the supervisor takes it
    Then the answer's outcome is "unknown", and nothing is read

  # R6
  Scenario: A Setup before 2.8 is too old
    Given Setup exits 2 for logs, saying the target is unknown
    Then the answer's outcome is "too_old" with that line as its message

  # R6 edge
  Scenario: local's launcher before any bundle is a failure, not too old
    Given cogito-launcher exits 2 with "cogito-launcher: no harness bundle has been run on this machine yet"
    Then the answer's outcome is "failed" with that line

  # R5, R6
  Scenario: A stopped server is unreachable
    Given machine M's VM is deallocated
    Then the answer is "unreachable", and nothing is run

  # R6
  Scenario: A read that runs out of its minute is unreachable
    Given the channel doesn't answer within a minute
    Then the answer is "unreachable"

  # R6
  Scenario: An undecodable last line is a failure
    Given Setup exits 0 and its last line isn't base64 Brotli JSON
    Then the answer is "failed", saying the read couldn't be decoded

  # R4
  Scenario: A machine not held
    Given an ask for a machine the supervisor doesn't hold
    Then the answer is "failed", naming the machine, and nothing is run

  # R4
  Scenario: A fork's provider without IMachineLogs
    Given a provider that doesn't implement IMachineLogs
    Then every ask is answered "failed", saying the provider can't read a machine's logs

  # R7
  Scenario: Entries are redacted before they leave
    Given an entry whose text holds the supervisor's store key and "http://u:pw@mirror.example/"
    Then the sent entry holds "[redacted]" for each, and neither the key nor "pw"

  # R7 edge
  Scenario: An answer over 256 KiB loses its oldest entries
    Given decoded entries of 400 KiB
    Then the answer sent is at most 256 KiB and keeps the newest entries

  # R8
  Scenario: An expired ask is dropped
    Given the platform answers 404 to the answer
    Then it isn't sent again, and a Warning is logged

  # R8
  Scenario: A transient failure is tried again
    Given the answer's first send fails with 503
    Then it is sent again two seconds later, at most three times in all

  # R3
  Scenario: An older supervisor ignores the event
    Given a supervisor before 1.15
    When it hears "logs"
    Then it does nothing, as for any unknown event

  # R9
  Scenario: A read is no work and no step
    When a read runs during an attempt on the same machine
    Then no step, work report or renewal is sent for it
```

## Scope Boundaries

- **Not** Setup's `logs` itself, nor `--serve` and the reader's socket: cogito2's (feature 0358 R5, R10).
- **Not** the platform's asking, holding, pages or who may ask: cogitosystems/cogito2#358.
- **Not** search, filter, a time or older entries from the supervisor; **not** logs sent when a step fails.
- **Not** the supervisor's own log (cogitosystems/cogito2#357), which will be asked for the same way later.
- **Not** a cloud VM's console, which #87's steps carry for a failed first start.
- **Not** Windows: `local` on Windows has no Setup units; its provider answers `failed` from Setup as it would.

## Design

### The protocol

- `protocol/launcher.md`: `2.8` in the history; `logs` in *Targets* (time allowed 1 minute); a section *`logs`*
  (ADR-0097); *Targets*' "one target at a time" names the exception. `schemas/machine-logs.schema.json` (the decoded
  line: `entries` of `{ time, level?, source?, log, text, cut }`, `log` one of `gateway`, `runtime`, `sandbox`, `system`,
  `updates`, `bootstrap`; `missing` of the same names), `samples/machine-logs.json`.
- `protocol/logs.md` (new): the event, `logs/take`, `logs`, outcomes and the rules (ADR-0098). `schemas/logs-asks.schema.json`,
  `schemas/logs-answer.schema.json` (`outcome` one of five, `unknown` included; `entries` as `machine-logs`'s),
  samples; `logs-asks`' `scope` an open string. `README.md`: the page, `1.15`, the bodies;
  `work.md`'s event table gains `logs`; `signing.md` gains both purposes; `versions.json` `{ "protocol": "1.15",
  "launcher": "2.8" }`.

### `Cogito.Supervisor.Connection` and `Sealing`

- `SignedRequest.LogsTake = "cogito2-logs-take"`, `SignedRequest.Logs = "cogito2-logs"`.
- `EventStream.Logs = "logs"`.
- `ConnectionClient.Logs.cs`: `record LogsAsk(string Id, string Scope, string? Harness, string Machine)`;
  `record LogEntry(DateTimeOffset Time, string? Level, string? Source, string Log, string Text, bool Cut)`;
  `record LogsAnswer(string Id, string Outcome, string? Message, IReadOnlyList<LogEntry>? Entries, IReadOnlyList<string>? Missing)`;
  `Task<IReadOnlyList<LogsAsk>?> TakeLogsAsync(string nodeId, CancellationToken)` (null for any answer but `200`);
  `Task<LogsOutcome> SendLogsAsync(string nodeId, LogsAnswer answer, CancellationToken)`,
  `enum LogsOutcome { Held, Gone, TooLarge, Refused, Unreachable }`.

### `Cogito.Supervisor.Providers`

```csharp
public interface IMachineLogs
{
    Task<MachineLogs> LatestAsync(Machine machine, string? harness, CancellationToken cancellationToken);
}

public static class LogsOutcomes { public const string Done = "done", Failed = "failed", TooOld = "too_old", Unreachable = "unreachable", Unknown = "unknown"; }

public sealed record MachineLogs(string Outcome, string? Message, IReadOnlyList<LogEntry> Entries, IReadOnlyList<string> Missing)
{
    public static MachineLogs Unreachable(string message);
    public static MachineLogs Failed(string message);
}
```

`SetupActions`:

- `public static readonly TimeSpan LogsTimeout = TimeSpan.FromMinutes(1)`, and `public async Task<MachineLogs> LatestLogsAsync(string?
  harness, int maxBytes, CancellationToken)`: runs `["logs", (--harness h), "--latest", "--max-bytes", n]` on its
  launcher **without recording a step and without the machine's lock** (the lock is the provider's, which doesn't take
  it); maps the result (R6): exit `0` → `MachineLogsLine.Decode(lastBase64Line)`; `2` with a `cogito-launcher:` line →
  `failed`; `2` otherwise → `too_old`; `RefusedBySudo` → `failed` with the provider's remedy; `TimedOut` →
  `unreachable`; else `failed` with the meaning and last line.
- `MachineLogsLine` (new, `Setup/`): `Decode(string line)` → base64 → `BrotliDecoder` (bounded to 4 MiB decoded) → JSON
  → `MachineLogs`; throws `FormatException` for anything else, which is `failed`.

### The providers

- `LocalProvider : IMachineLogs`: `MaxLogBytes = 23_000`; `setup.LatestLogsAsync`. Its one machine is its host.
- `AzureProvider : IMachineLogs`: `MaxLogBytes = 4_000`; finds the VM (none or not running → `unreachable`); a
  `RunCommandLauncher` for the logs channel: `RunCommandLauncher(cloud, vm, logger, runCommand: ArmAzureCloud.LogsRunCommandName)`;
  `IAzureCloud.RunAsync` gains `string runCommand` (`"cogito-setup"` or `"cogito-logs"`), and its deletion afterwards
  deletes that name alone.
- `AwsProvider : IMachineLogs`: `MaxLogBytes = 23_000`; finds the instance (none or not running → `unreachable`);
  its `RunCommandLauncher`.
- `GcpProvider : IMachineLogs`: `MaxLogBytes = 23_000`; finds the VM (none or not running → `unreachable`); its
  `SshLauncher`.

A channel exception (`WorkFailedException` from the cloud refusing to run) is `unreachable`, with its message.

### `Cogito.Supervisor.Host`

- `Logs/LogSignal.cs`: as `PreflightSignal`, a signal the stream raises on `logs` and `ready`.
- `Logs/LogService.cs` (`BackgroundService`): on each signal, `TakeLogsAsync`; for each ask, a task: a scope other than `harness` or `machine` → `unknown`, nothing read; validate ids (32
  hexadecimal digits; `harness` present exactly when the scope is `harness`), find the machine in `HeldMachines`, wait on that
  machine's own read semaphore (one read a machine), call `IMachineLogs` (or answer `failed`), redact with
  `StepOutput.Redact(text, secrets)` and `StepOutput.Clean(text)` (#87's `Prepare` split into its two halves, made public) and `StepSecrets`, trim to 256 KiB serialised, `SendLogsAsync` with R8's retries;
  log R9's line. Reads under way are cancelled when the host stops.
- `WorkService.ListenAsync`: `EventStream.Logs` → `logs?.Request()`; `Ready` also requests it.
- `SupervisorProgram`: `AddSingleton<LogSignal>()`, `AddHostedService<LogService>()`; `IMachineLogs` resolved from the
  provider when it implements it.

### Flow

```
platform ── event logs ──▶ WorkService.ListenAsync ── LogSignal ──▶ LogService
LogService ── POST logs/take ──▶ { asks: [A] }
LogService ── IMachineLogs.LatestAsync(M, H) ──▶ provider ── launcher (no lock; azure: cogito-logs)
           ◀── last line ── decode ── redact ── trim ── POST logs (A) ──▶ 204
```

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| Setup's `logs --latest`, launcher contract `2.8`, from this repository's `launcher.md` | cogitosystems/cogito2#358 (phase 1, step 2) | Ready |
| The event, `logs/take` and `logs`, protocol `1.15`, from a copy of `protocol/` at `1.15` | cogitosystems/cogito2#358 (phase 1, steps 3 to 5) | Ready, waiting on these pages |

No new cogito2 issue: #358's spec was written against this issue.

## Implementation Plan

Built after #87 (protocol `1.14`, `StepOutput`, `StepSecrets`).

1. **The pages.** `launcher.md` `2.8` and `machine-logs` schema and sample; `logs.md`, `logs-asks` and `logs-answer`
   schemas and samples; `README.md`, `work.md`, `signing.md`, `versions.json`. `Cogito.Supervisor.Protocol.Tests`:
   samples valid, versions agree.
2. **Client.** Purposes, `EventStream.Logs`, `ConnectionClient.Logs.cs`; tests against `FakePlatform` for each answer.
3. **Abstractions.** `IMachineLogs`, `MachineLogs`, `LogsOutcomes`; `MachineLogsLine.Decode`; `SetupActions.LatestLogsAsync`.
   Unit tests: decoding (good, not base64, not Brotli, not JSON, a decompression bomb), every exit-code mapping.
4. **Providers.** `local`, `azure` (the second run command through `IAzureCloud.RunAsync`), `aws`, `gcp` implement
   `IMachineLogs`. Tests in each provider's project: the arguments and size, `unreachable` for no server or a stopped
   one, `azure` never touching `cogito-setup`.
5. **Host.** `LogSignal`, `LogService`, `WorkService` raising it, `SupervisorProgram` wiring. `Cogito.Supervisor.Host.Tests`:
   take and answer, an unknown scope, a machine not held, a provider without logs, redaction, trimming, retries, a read beside running
   work on the same machine.
6. **End to end.** `StandIn/SupervisorRoutes.cs` gains the event, `logs/take` and `logs`; a `local` supervisor answers
   an ask; an older-Setup fake gives `too_old`.
7. **Docs.** Spec status and both indexes.

## Testing Strategy

| Requirement | Layer | How |
|---|---|---|
| R1, R2 | Unit | `SchemaTests`, `VersionsTests` |
| R3 | Unit, End to end | `LogService` with a fake client; the stand-in's event and take |
| R4 | Unit (Host) | machine not held; provider without logs; one read a machine, two machines at once; a read while `MachineLocks` is held completes |
| R5 | Unit | each provider's fake cloud or launcher: arguments, size, `unreachable` before running; `azure`'s run command name |
| R6 | Unit | `SetupActions.LatestLogsAsync` over the fake launcher; `MachineLogsLine` |
| R7 | Unit | redaction and trimming in `LogService` |
| R8 | Unit | retries, `413`, `404` with a fake client |
| R9 | Unit, End to end | no step or report while a read runs; stop cancels |
| Acceptance signals | Manual | cogito2 feature 0358's manual procedure 1, on staging, once both sides are released: count the entries `azure` and `aws` give |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Tell cogito2 that protocol `1.15` and launcher `2.8` are on `main`, for its copy | Cameron Fletcher | To do |
| cogito2 feature 0358's manual procedure 1 on staging, with these supervisors released | Cameron Fletcher | To do, with cogito2's phase 1 |

## Open Questions

- How many entries Azure's 4,000 bytes carry is measured in cogito2's phase 1 (its *Non-Development Tasks*). A different
  size is a change to the provider's constant, not to either contract.

## Definition of Ready

| Item | Status | Note |
|---|---|---|
| Narrative | Met | |
| Independent | Met | Depends on #87 (Ready, earlier) for protocol `1.14` and `StepOutput`; built after it. Nothing from cogito2: an older platform sends no `logs` |
| Single session | Met | Implementation Plan, seven steps |
| Negotiable | Met | The outcome is R1–R9; `IMachineLogs`' shape is a means |
| Testable | Met | Unit, End to end; cogito2 feature 0358's manual procedure |
| Gherkin scenarios | Met | Happy, sad and edge across R1–R9 |
| Acceptance signals | Met | |
| Test layers named | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design, schemas and types |
| Cross-repository work | Met | cogitosystems/cogito2#358, no new issue |
| Compatibility surfaces | Met | Protocol `1.15` and launcher `2.8`, additive; `IMachineLogs` new and optional |
| Nothing unpublishable | Met | |
| No private dependency | Met | Brotli is in the .NET base library |
| ADRs | Met | ADR-0096, ADR-0097, ADR-0098 |
| Secrets | Met | Nothing stored; entries redacted before sending; ids checked before anything runs |
| Access | Met | Asks come only from the platform over signed requests; who may ask is cogitosystems/cogito2#358's (its R14) |
| Observability | Met | Non-functional: one Information line a read, never an entry |
| Failure modes | Met | Reliability: platform out of reach, stop mid-read, a hung channel, an older Setup or supervisor |
| Non-development tasks | Met | Listed with owners |
| DoR walked | Met | 2026-12-24 |

## References

- Issue #88; epic #11; #87 (steps, protocol `1.14`, ADR-0095).
- ADR-0096, ADR-0097, ADR-0098; ADR-0010 (the contracts owned here), ADR-0011 (versioning), ADR-0042 (`versions.json`),
  ADR-0061 (`local`'s launcher).
- cogitosystems/cogito2#358 and its feature 0358, cogito2 ADR-0678 to ADR-0685; cogitosystems/cogito2#333, #357.
- Microsoft Learn, *Run scripts in your VM by using Run Command* (managed Run Command: several in parallel, up to 25).

## Amendments at implementation (2026-12-24)

Small choices the spec left open, decided in its spirit:

- **The purposes are `Purposes.LogsTake` and `Purposes.Logs`**, beside the others in `Cogito.Supervisor.Sealing`'s
  `Purposes`; the design's `SignedRequest.X` named the file, not the class.
- **`LogEntry` is the client's** (`Cogito.Supervisor.Connection`), so that a provider's `MachineLogs` and the answer
  carry one type; the answer's schema allows an entry's `level` and `source` to be absent, as `machine-logs` does.
- **`StepOutput.Redact` and `Clean` were already public**, so `LogService` redacts each entry's text and source with
  them and the supervisor's `StepSecrets`, and `StepOutput.Prepare` was left as it is.
- **A read is no step**: `SetupActions.LatestLogsAsync` runs the launcher directly, not through the recording path, and
  `local`'s launcher never writes a `logs` target's output to its Debug log, since it holds the entries.
- **`too_old`'s and the launcher's refusal's messages are Setup's last line, verbatim**; any other exit is `failed`,
  naming the code and its meaning. A read that times out, or a channel that fails, is `unreachable`.
- **A provider's own lookup failing** (a VM that can't be found for a reason other than its absence, a machine held at
  a location none of its environments is) is `failed`; no server, a server not running, or an agent not ready is
  `unreachable`, with nothing run.
- **The order of `LogService`'s refusals** is: the scope, the ids, the provider's `IMachineLogs`, then the machine held,
  so that a provider without logs says so whatever is held. A provider that throws is `failed` with its message; a stop
  cancels the read, which is never answered.
- **`MachineLogsLine.Encode`** (Brotli and base64 of a JSON) exists for the providers' fakes and the end-to-end variant;
  the supervisor only decodes. Decoding stops at 4 MiB of JSON.
- **End to end**, the variant's machine implements `IMachineLogs` with fixed entries, and the stand-in asks and checks
  the answer against its schema; the *older Setup* case (`too_old`) is proven at `SetupActions` and in each provider's
  tests, where a fake launcher can be older, rather than end to end, where the variant has no Setup.
