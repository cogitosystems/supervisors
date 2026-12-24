# Feature 0089: A supervisor sends its own latest log lines when it is asked to

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #89   |
| ADRs   | ADR-0099, ADR-0100; amends ADR-0037, ADR-0098 |

## Narrative

> As a member of a supervisor's account, or staff
> In order to find out why a supervisor isn't doing its work
> I want it to send its latest log lines when I ask

## Problem

cogitosystems/cogito2#357 shows a supervisor's log in the web app. On a machine a supervisor writes a file a day; in a
container it writes to its console alone (ADR-0037), so it has nothing of its own to send. This adds files wherever it
runs, and the scope `supervisor` to #88's way of asking.

### Grounding (2026-12-24, `wip` at 678cf74)

- **cogito2's spec is Ready on its `main`** (`docs/features/0357-a-supervisors-log-is-read-in-the-web-app.md`, R2 to
  R4). Its ADRs are ADR-0686 to ADR-0688, not the ADR-0672/0673 the issue cites: the spec's are cited here. It wants
  this repository's protocol page on `main` before its step 1.
- **The log today** (`SupervisorProgram`, ADR-0037): Serilog, made before the host, at Information (Microsoft and
  `System.Net.Http` at Warning). `Log=file` (default, `local`): `<data>/logs/supervisor-<date>.log`, a file a day, 14
  kept. `Log=console` (set by the image, so `azure`, `aws`, `gcp`): standard output alone, no file. Both use one
  template, `{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}`: no source, and an
  exception spans several lines. Packages: `Serilog.Extensions.Hosting`, `Serilog.Sinks.Console`, `Serilog.Sinks.File`
  (nuget.org). Serilog's core has a JSON formatter.
- **A container's data folder**: `/data`. On Cloud Run (`gcp`) its file system is memory, counted against the
  container's; on Container Apps and Fargate it is the container's disk, gone with it.
- **#88 (Ready, not built)** defines the asks (`{ id, scope, harness, machine }`), the answer (`entries` of `{ time,
  level, source, log, text, cut }`, `missing`), the 256 KiB trim and redaction (ADR-0096 to ADR-0098). It says nothing
  of a scope it doesn't know: its `LogService` validates `harness` against `scope` and would answer `failed`. Amended
  here, in place (below): a scope it doesn't know is `unknown`.

### Approach

**B, decided 2026-12-24**: a structured JSON-lines file of its own, always, beside whatever `Log` chooses (ADR-0099).
It keeps exact time, level, source and exceptions without parsing a human format, adds no package, and leaves `Log`'s
meaning alone. It amends ADR-0037: a container writes a file too.

Rejected: **A**, its text files parsed back (a parser of a human format, no `source`, multi-line messages ambiguous);
**C**, memory alone (a machine loses its lines at each restart, against cogito2 ADR-0686).

#### Decided 2026-12-24: a scope it doesn't know is answered `unknown`, not `too_old`

cogito2 feature 0357 R3, and the issue, have a supervisor that doesn't know a scope answer `too_old`. But the supervisor
can't tell an ask newer than itself from one that is simply wrong: only the platform, which knows the protocol version
the supervisor reported, can say it's too old. So #88's answer gains a fifth outcome, `unknown`, and the platform
decides what to show. `too_old` keeps its meaning: Setup refused the target. This differs from cogito2 feature 0357 R3
and feature 0358's outcome list: *Cross-Repository Work*.

**U1, decided 2026-12-24**: ADR-0098 and spec 0088 amended in place, both being Ready but unmerged and unbuilt
(ADR-0056's precedent), rather than a new ADR amending ADR-0098. Done: ADR-0098 (the rule, the table, the outcome list,
an alternative) and spec 0088 (R3, R6, a scenario, `LogsOutcomes.Unknown`, `LogService`, the schemas, the plan).

#### Decided 2026-12-24: P1, protocol `1.16`

The scope `supervisor` is a version of its own (ADR-0100), not folded into `1.15`: a supervisor at `1.15` answers it
`unknown`, and #88 can ship alone without `1.15` meaning two things.

## Acceptance Signals

- A member of a supervisor's account opens its *Logs* tab, presses *Fetch the latest logs*, and within seconds reads its
  latest lines with their time, level and source (cogito2 feature 0357), on `local`, `azure`, `aws` and `gcp`.
- An Azure, AWS or GCP supervisor, which wrote only to its console before, sends lines from since its container started.
- A supervisor at `1.15` answers `unknown`, and the tab says to upgrade it.
- Nothing in an answer is a key the supervisor holds or a password in an address.

## Architectural Fit

- **The host** (`Cogito.Supervisor.Host`): `SupervisorProgram` adds the second sink (ADR-0099); a new `Logs/RecentLog`
  reads it; #88's `Logs/LogService` answers the scope.
- **The protocol** (`protocol/`): `logs.md`, the two schemas and `versions.json` at `1.16` (ADR-0100). The launcher
  contract is untouched.
- **The client** (`Cogito.Supervisor.Connection`): `LogsAsk` and the answer's `log` values are strings: no change.
- **Providers**: untouched; a supervisor's own log involves no machine and no Setup.
- **Redaction**: #87's `StepOutput.Redact`, `StepOutput.Clean` and `StepSecrets`, as #88 uses them.

## Compatibility

- **The protocol: `1.16`, additive.** A new scope and a new `log` value. A supervisor at `1.15` answers the scope
  `unknown` (ADR-0098 as amended); one before `1.15` ignores `logs` and the ask expires. A platform before it never
  asks the scope.
- **#88's answer gains `unknown`** inside `1.15`, which is unbuilt: no released reader exists.
- **Files**: a new folder, `<data>/logs/recent/`, in every deployment; the text files a day are unchanged.
- **`Log`**: unchanged values and meaning (ADR-0037 amended: `console` writes the recent folder too).
- **Launcher contract, store, command line, exit codes, provider kinds, package names: none.**

## Requirements

### Functional

- **R1 — The recent log** (ADR-0099). Every supervisor, whatever `Log` says, writes its log at the logger's levels to
  `<data>/logs/recent/supervisor.json` with Serilog's `JsonFormatter(renderMessage: true)`, one object a line, rolled at
  1 MiB, 10 files kept. `Log=file` still writes `<data>/logs/supervisor-<date>.log`, 14 kept; `Log=console` still writes
  standard output.
- **R2 — An entry read back**: `time` the `Timestamp`; `level` `debug` (Verbose, Debug), `information`, `warning`,
  `error` or `fatal`; `source` the `SourceContext`, absent when none; `text` the `RenderedMessage`, then a newline and
  the `Exception` when there is one, at most 16 KiB (`cut` true when shortened); `log` `supervisor`.
- **R3 — Reading the latest**: newest file and newest line first, sharing the files with the sink, skipping a line that
  doesn't parse, until the next entry wouldn't fit 240 KiB; returned oldest first. No folder or no files: no entries.
- **R4 — The scope** (ADR-0100): an ask `{ id, scope: "supervisor" }` is answered `done` with R3's entries, redacted as
  #88's R7, the oldest dropped to fit 256 KiB, `missing` empty. An ask of that scope carrying `harness` or `machine` is
  `failed`. A folder that can't be read is `failed` with why.
- **R5 — Not work**, as #88's R9: no machine's lock, no slot, no step; one read of its own log at a time.
- **R6 — Unknown scopes** (ADR-0098 as amended): a scope other than `harness`, `machine` or `supervisor` is `unknown`,
  nothing read.
- **R7 — The protocol**: `logs.md` gains the scope and its answer; `logs-asks` lists `supervisor`; `logs-answer`'s
  `log` gains `supervisor`; `README.md` and `versions.json` say `1.16`, launcher `2.8`.

### Non-functional

- **Reliability** — A crash mid-write leaves a partial last line, skipped (R3). A full disk: Serilog's sink drops what
  it can't write and logs it to its self-log, and the supervisor carries on; a read sends what is there. A container
  replaced: an empty folder, `done` with what came since. Platform unreachable: as #88's R8.
- **Security** — The folder holds what the log holds, which already never holds a secret (Principle 1); answers are
  redacted again (R4). Only the supervisor's own folder is read: an ask names no path. Asks arrive over signed requests
  with their own purposes (#88).
- **Performance** — Each line written twice; at most 10 MiB more on disk, or of a Cloud Run container's 512 MiB of
  memory (`deploy/gcp/main.tf`). A read touches at most the newest files that fill 240 KiB.
- **Observability** — #88's Information line, with scope `supervisor` and no machine: `Logs {Ask} of supervisor:
  {Outcome} in {Duration} ms, {Count} entries.` An entry is never logged.

## Acceptance Criteria

```gherkin
Feature: A supervisor sends its own latest log lines when asked

  # R1
  Scenario Outline: Every supervisor writes its recent log
    Given a supervisor started with Log=<log>
    When it logs "Enrolled as node N" from Cogito.Supervisor.Host
    Then <data>/logs/recent/supervisor.json ends with a JSON line of that message, its level and its source
    And <other> as before
    Examples:
      | log     | other                                      |
      | file    | supervisor-<date>.log has the line         |
      | console | standard output has the line, and no file a day is written |

  # R1 edge
  Scenario: The recent log stays within 10 MiB
    Given 12 MiB of lines have been logged
    Then the folder holds at most 10 files of about 1 MiB

  # R2
  Scenario: An exception is part of its entry
    Given an Error with an exception of 3 lines was logged
    Then its entry's text is the message, a newline and the exception, level "error"

  # R2 edge
  Scenario: A long entry is cut
    Given a message of 40 KiB was logged
    Then its entry's text is its first 16 KiB and cut is true

  # R3, R4
  Scenario: The supervisor answers with its latest lines
    Given its recent log holds 2 MiB of lines
    When it takes an ask with scope "supervisor"
    Then it answers "done" with the latest entries, oldest first, log "supervisor", at most 256 KiB, missing empty

  # R3 edge
  Scenario: A partly written line is skipped
    Given the newest line of the recent log is cut off mid-object
    Then the answer holds the lines before it, and no failure

  # R3 edge
  Scenario: A new container has nothing yet
    Given the recent folder doesn't exist
    Then the answer is "done" with no entries

  # R4
  Scenario: Entries are redacted
    Given an entry's text holds https://user:secret@example.org
    Then the answer's text holds the address without the password

  # R4 sad
  Scenario: An ask of the scope naming a machine is a failure
    Given an ask with scope "supervisor" and machine M
    Then the answer is "failed", and nothing is read

  # R4 sad
  Scenario: An unreadable folder is a failure
    Given the recent folder can't be read
    Then the answer is "failed" with why

  # R5
  Scenario: Its own log is read beside work
    Given an install is running on machine M
    When an ask with scope "supervisor" is taken
    Then it is answered without waiting for M's lock, and no step or report is sent for it

  # R6
  Scenario: A supervisor at 1.15 doesn't know the scope
    Given a supervisor built at protocol 1.15
    When it takes an ask with scope "supervisor"
    Then it answers "unknown"

  # R7
  Scenario: The protocol's samples are valid
    Given protocol/samples/logs-asks.json and logs-answer.json with the scope supervisor
    Then they are valid against their schemas, and versions.json says 1.16 and 2.8
```

## Scope Boundaries

- **In**: the recent log wherever it runs; the scope `supervisor`; `unknown` in #88's answer; protocol `1.16`.
- **Out**: reading a cloud's log service; storage that outlasts a container (cogito2 ADR-0686); a level or filter in the
  ask; changing the text template; the *Logs* tab and who may ask (cogito2 feature 0357, cogito2 ADR-0688).

## Design

### `Cogito.Supervisor.Host`

- `SupervisorProgram`: after the `Log` branch, always
  `configuration.WriteTo.File(new JsonFormatter(renderMessage: true, formatProvider: CultureInfo.InvariantCulture),
  RecentLog.PathIn(logs), fileSizeLimitBytes: RecentLog.FileBytes, rollOnFileSizeLimit: true,
  retainedFileCountLimit: RecentLog.Files)`. The comment on ADR-0037 names ADR-0099.
- `Logs/RecentLog.cs` (new):

  ```csharp
  internal sealed class RecentLog(string logsDirectory)
  {
      public const long FileBytes = 1024 * 1024;
      public const int Files = 10;
      public const int MaxTextBytes = 16 * 1024;
      public const int ReadBytes = 240 * 1024;
      public static string PathIn(string logsDirectory); // <logs>/recent/supervisor.json
      public IReadOnlyList<LogEntry> Latest(int maxBytes); // R3; throws IOException, UnauthorizedAccessException
      internal static LogEntry? Parse(string line);        // R2; null for a line that doesn't parse
  }
  ```

  Files are `supervisor*.json` in `recent/`, ordered by last write, then name; each is opened with
  `FileShare.ReadWrite | FileShare.Delete` and read backwards by lines. An entry's size is its serialised length.
- `Logs/LogService.cs` (#88): the scope check first: `harness`, `machine` as #88; `supervisor` (with no `harness` and
  no `machine`, else `failed`) → `RecentLog.Latest(RecentLog.ReadBytes)` under its own semaphore, an `IOException` or
  `UnauthorizedAccessException` → `failed` with its message, then #88's redaction, trim and send; anything else →
  `unknown`. `LogScopes { Harness = "harness", Machine = "machine", Supervisor = "supervisor" }`.
- `SupervisorProgram`: `AddSingleton(new RecentLog(logs))`.

### `Cogito.Supervisor.Connection`

- Unchanged: #88's `LogsAsk.Scope` and `LogEntry.Log` are strings. `RecentLog` sets `Log = "supervisor"`.

### The protocol

- `protocol/logs.md`: *Scopes* gains `supervisor` (ADR-0100), and the rule for a scope not known (ADR-0098).
- `schemas/logs-asks.schema.json`: `scope` an open string, described as `harness`, `machine` or `supervisor`;
  `schemas/logs-answer.schema.json`: entries' `log` gains `supervisor`; `outcome` already lists `unknown` (#88 as
  amended). Samples: an ask and an answer of the scope.
- `README.md`: `1.16` in the history. `versions.json` `{ "protocol": "1.16", "launcher": "2.8" }`.

### ADR-0037

- Its header says *Amended by ADR-0099* (done at refinement); its body is left as decided.

### Flow

`logs` event → `LogService` takes → ask `supervisor` → `RecentLog.Latest(240 KiB)` → redact, `Clean` → trim to
256 KiB → `SendLogsAsync` → `204`.

## Cross-Repository Work

cogitosystems/cogito2#357 (Ready) covers the platform's side. Its spec, and cogitosystems/cogito2#358's, disagree with
this one in two places. **X2, decided 2026-12-24**: no new issue; a comment on each of cogitosystems/cogito2#357 and
cogitosystems/cogito2#358, linking this spec, posted when it is pushed:

- cogito2 feature 0357 R3: a supervisor that doesn't know the scope answers `unknown`, not `too_old`; the platform shows
  R5's *too old* for `unknown` from a supervisor that reported a protocol before `1.16`.
- cogito2 feature 0358 (its answer's outcome list, R6 to R8): `unknown` as a fifth outcome, held and shown as the
  platform decides.

## Implementation Plan

Built after #88 (protocol `1.15`, `LogService`), itself after #87.

1. **The protocol.** `logs.md`, both schemas and samples, `README.md`, `versions.json` at `1.16`.
   `Cogito.Supervisor.Protocol.Tests`: samples valid, versions agree.
2. **The recent log.** `RecentLog` (`PathIn`, `Parse`, `Latest`) and the sink in `SupervisorProgram`.
   `Cogito.Supervisor.Host.Tests`: parsing (levels, source absent, an exception, 40 KiB cut, a broken line), reading
   (newest first across rolled files, the budget, no folder, a file being written), and that both `Log` values write it.
3. **The scope.** `LogService`'s scope check, `LogScopes`, the `supervisor` branch. `Cogito.Supervisor.Host.Tests`:
   done, a machine named, unreadable, redaction, trim, unknown, beside work on a machine.
4. **End to end.** `StandIn/SupervisorRoutes.cs` asks the scope; a `local` supervisor answers with its own lines.
5. **Docs.** The spec's status and both indexes.

## Testing Strategy

| Requirement | Layer | How |
|---|---|---|
| R1 | Unit | `SupervisorProgram` with each `Log` writes the folder; size limits by `RecentLog`'s constants |
| R2, R3 | Unit | `RecentLogTests` over files written by a real Serilog logger in a temporary folder |
| R4, R5, R6 | Unit | `LogServiceTests` with a fake client and a `RecentLog` over a temporary folder |
| R7 | Unit | `SchemaTests`, `VersionsTests` |
| R1–R4 | End to end | The stand-in asks a `local` supervisor for its own log |
| All | Manual | cogito2 feature 0357's manual procedure, with these supervisors released |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Tell cogito2 that protocol `1.16` is on `main`, for its copy (cogito2 feature 0357 wants it before its step 1) | Cameron Fletcher | To do |
| cogito2 feature 0357's manual procedure on staging, with these supervisors released | Cameron Fletcher | To do, with cogito2's phase |

## Open Questions

None.

## Definition of Ready

| Item | Status | Note |
|---|---|---|
| Narrative | Met | |
| Independent | Met | Depends on #88 (Ready) for `1.15`, `LogService` and redaction; built after it. Nothing from cogito2: a platform before it never asks the scope |
| Single session | Met | Implementation Plan, five steps |
| Negotiable | Met | The outcome is R1–R7; `RecentLog`'s shape is a means |
| Testable | Met | Unit, End to end; cogito2 feature 0357's manual procedure |
| Gherkin scenarios | Met | Happy, sad and edge across R1–R7 |
| Acceptance signals | Met | |
| Test layers named | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design |
| Cross-repository work | Met | cogitosystems/cogito2#357 and cogitosystems/cogito2#358, commented on; no new issue |
| Compatibility surfaces | Met | Protocol `1.16`, additive; `unknown` inside unbuilt `1.15`; a new folder; `Log` unchanged |
| Nothing unpublishable | Met | |
| No private dependency | Met | Serilog's own `JsonFormatter`; no new package |
| ADRs | Met | ADR-0099, ADR-0100; ADR-0037 and ADR-0098 amended |
| Secrets | Met | The log holds none; answers redacted again |
| Access | Met | Asks only over signed requests; who may ask is cogito2's (cogito2 ADR-0688) |
| Observability | Met | Non-functional |
| Failure modes | Met | Reliability: partial lines, a full disk, a replaced container, the platform unreachable |
| Non-development tasks | Met | Listed with owners |
| DoR walked | Met | 2026-12-24 |

## References

- Issue #89; epic #11; #88 (ADR-0096 to ADR-0098); #87 (ADR-0095).
- ADR-0099, ADR-0100; ADR-0011 (versioning), ADR-0037 (`Log`), ADR-0056 (amending an unbuilt decision in place).
- cogitosystems/cogito2#357 and its feature 0357, cogito2 ADR-0686 to ADR-0688; cogitosystems/cogito2#358.
- Serilog's file sink (`fileSizeLimitBytes`, `rollOnFileSizeLimit`, `retainedFileCountLimit`) and `JsonFormatter`
  (`renderMessage`), from Serilog's repository.

## Amendments at implementation (2026-12-24)

Small choices the spec left open, decided in its spirit:

- **`unknown` was already built by #88**: `LogService` answered a scope it doesn't know `unknown` with nothing read, and
  `LogsOutcomes.Unknown` and the answer's schema had it, so R6 needed only the new scope ahead of that rule.
- **`RecentLog` is public**, not internal, because `LogService` (public, and built by tests and forks) takes it as an
  optional last argument, `RecentLog? recent = null`, as it takes `StepSecrets`; without one the scope is `failed`, "This
  supervisor keeps no recent log." The host always registers one.
- **The scope's constant is `LogService.SupervisorScope`**, beside #88's `HarnessScope` and `MachineScope`, rather than
  a new `LogScopes` class.
- **The sink is `RecentLog.Writing(configuration, logs)`**, which `SupervisorProgram` and the tests both call, so the
  tests write through the same file sink, formatter, limits and path.
- **A file is read whole and its lines walked newest first** (at most 1 MiB and one line a file), rather than read
  backwards from its end; the files are ordered by last write, then name, and reading stops at the budget.
- **An entry's size** is its share of an answer's body, `ConnectionClient.LogEntrySize` and its comma, as #88's trim
  measures it.
- **A message's string values are quoted**, as Serilog's `JsonFormatter(renderMessage: true)` renders them (the text
  files' `{Message:lj}` writes them bare); the spec named that formatter and its `RenderedMessage`, so it is kept.
- **A file is at most 1 MiB and the line that reached it**: the sink rolls once a file has reached its limit.
- **Samples**: one sample a schema, so `logs-asks.json` gains an ask of the scope, and a `supervisor` answer is checked
  by `SchemaTests.TheScopeSupervisorIsAskedAndAnswered`, built from `logs-answer.json`, rather than a second sample.
- **The unreadable folder** is proven with the newest file held open exclusively, which fails the read on Windows and
  Linux alike.
