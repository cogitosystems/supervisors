# Feature 0027: Setup's status reports the harness's runtime and sandbox (launcher contract 2.1)

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #27   |
| ADRs   | ADR-0041, ADR-0042 |

## Narrative

> As someone running a supervisor whose harnesses have an agent runtime and a sandbox
> In order to tell a harness waiting for its configuration from one whose runtime or sandbox is broken
> I want Setup's `status` to say what each is, as part of the launcher contract

## Problem

Setup's `status --harness <id>` (launcher contract `2.0`, `protocol/launcher.md`) says what a harness's gateway is:
`installed`, `key_source`, `connected`, `active`. A harness version may now carry an agent runtime and a sandbox engine
of its own (cogitosystems/cogito2#246, done; cogito2 ADR-0529 to ADR-0532), which can fail while the gateway runs, or
wait indefinitely for configuration the gateway hasn't written yet. cogito2's Setup already writes two more fields,
`runtime` and `sandbox` (cogito2 ADR-0532), as its own addition ahead of the contract; `2.0`'s schema allows them and a
supervisor ignores them (`GatewayStatus.Parse`).

### What the code does today

- `GatewayStatus(Installed, KeySource, Connected, Active)` (`Cogito.Supervisor.Providers/Setup`) is read before every
  action (`SetupActions.StatusAsync`), by `local` and `azure` alike, and decides every step. Nothing reads a harness's
  status except before an action: there is no periodic per-harness read.
- A deploy, update or service action ends with a report (`WorkPhases.Started`/`Stopped`) whose message says the
  gateway's version, from the status read *before* the action.
- Preflight (`LocalProvider.PreflightAsync`) is the machine's: one check, `setup`. It names no harness.

## Approach

**Chosen: B**, the contract, and the action's report says them (ADR-0041). Rejected: A and C, below.

- **A. The contract only.** `launcher.md` `2.1`, the schema and sample, and `GatewayStatus` reads the two fields,
  which a failure's description names. Nothing acts on them yet. Small, and the reading the next step needs.
- **B. The contract, and the action's report says them.** As A; after an action that leaves a harness started,
  `status` is read again and the report's message says the runtime and sandbox (`… started at 1.4.0; its runtime is
  waiting for its configuration`, `… its runtime failed`). The phase stays `started`: the gateway runs. A person sees it
  in the web app's work history, with no protocol change. One more `status` per action.
- **C. The contract, and a preflight warning per harness.** As A; `local`'s preflight reads `status` for each harness
  it is assigned and warns of a `failed` runtime or an `unavailable` sandbox. Continuous, but the preflight becomes
  per-harness, it must learn the assignments, and `azure` would need the same over Run Command.

## Acceptance Signals

- Deploying a harness whose version carries a runtime, before its configuration is written, shows in the web app's work
  history: `The gateway is started at version 1.4.0; its runtime is waiting for its configuration.`
- A harness whose sandbox image is missing shows `…; its sandbox is unavailable.`, and the deploy is still `done`.
- A harness on a version with neither shows the message it does today.

## Architectural Fit

The launcher contract (`protocol/launcher.md`, its schema and sample) and the Setup-driven actions shared by `local`
and `azure` (`Cogito.Supervisor.Providers/Setup`: `GatewayStatus`, `SetupActions`). No provider, host or platform
protocol change (ADR-0041).

## Compatibility

- **The launcher contract: `2.1`, additive.** Two nullable fields on `status`, not required by the schema. A supervisor
  of `2.0` ignores them; a supervisor of `2.1` reads a `2.0` Setup's `status` as `null` for both.
- **The supervisor protocol**: unchanged. The report's `message` is free text for people.
- **`protocol/versions.json`**: new, and a compatibility surface of its own (ADR-0042): its two names and their
  `MAJOR.MINOR` form. cogito2's copy gains it at its next refresh.
- **The command line, exit codes, the store, provider kinds**: unchanged.

## Requirements

### Functional

- **FR1** `launcher.md` is `2.1`: `status`'s table gains `runtime` and `sandbox` with their values, the example line
  shows them, and the versioning paragraph says what `2.1` added. `protocol/README.md`'s paragraph says `2.1`.
- **FR2** `gateway-status.schema.json` gains `runtime` and `sandbox`, each `["string", "null"]` (Design), neither
  required; the sample carries both.
- **FR3** `GatewayStatus` reads `runtime` and `sandbox`, `null` when absent.
- **FR4** A deploy, update, start or restart that leaves a harness started reads `status` again and names the runtime
  and sandbox in its `started` report's message where they are not `null`; a stopped harness's report is unchanged.
- **FR5** Neither field changes a phase or an outcome. A second `status` that fails is logged as a warning, and the
  report is sent with today's message.
- **FR6** `protocol/versions.json` holds `{ "protocol": "1.3", "launcher": "2.1" }` (ADR-0042), and
  `Cogito.Supervisor.Protocol.Tests` checks that `README.md`'s and `launcher.md`'s stated versions match it.

### Non-functional

- **Reliability** — the second read uses `ReadTimeout` (a minute) and can't fail the action.
- **Security** — nothing new is run: `status` is a read-only target already allowed by the sudoers rule.
- **Observability** — the report's message carries it; the supervisor's log line for the action does too.

## Acceptance Criteria

```gherkin
Feature: A started harness's report names its runtime and sandbox

  Scenario: A runtime waiting for its configuration
    Given a harness whose version carries a runtime and no sandbox
    And Setup's status after the deploy says runtime "waiting" and sandbox null
    When the supervisor deploys it
    Then the last report is "started" with the message "The gateway is started at version 1.4.0; its runtime is waiting for its configuration."
    And the action ends done

  Scenario: A runtime running and a sandbox ready
    Given Setup's status after a restart says runtime "running" and sandbox "ready"
    When the supervisor restarts the harness
    Then the report says "…; its runtime is running, and its sandbox is ready."

  Scenario Outline: A broken part fails nothing
    Given Setup's status after a start says runtime "<runtime>" and sandbox "<sandbox>"
    When the supervisor starts the harness
    Then the last report is "started", naming "<said>"
    And the action ends done

    Examples:
      | runtime | sandbox     | said                                                    |
      | failed  | ready       | its runtime failed, and its sandbox is ready             |
      | running | unavailable | its runtime is running, and its sandbox is unavailable  |
      | stopped | null        | its runtime is stopped                                  |

  Scenario: A version with neither
    Given Setup's status after a deploy says runtime null and sandbox null
    When the supervisor deploys the harness
    Then the report's message is "The gateway is started at version 1.4.0."

  Scenario: A 2.0 Setup
    Given Setup's status writes no runtime and no sandbox
    When the supervisor reads it
    Then both are null, and the report's message is today's

  Scenario: A value the supervisor doesn't know
    Given Setup's status after a deploy says runtime "restarting"
    When the supervisor deploys the harness
    Then the report says "…; its runtime is restarting."

  Scenario: The second status fails
    Given Setup's status before the action answers, and after it exits 1
    When the supervisor starts the harness
    Then it logs a warning, and the last report is "started" with today's message
    And the action ends done

  Scenario: The stated versions agree with versions.json
    Given protocol/versions.json says protocol "1.3" and launcher "2.1"
    When the protocol tests run
    Then README.md states version "1.3" and launcher.md states version "2.1"

  Scenario: A version moved in the prose alone
    Given launcher.md states "2.2" and versions.json says "2.1"
    When the protocol tests run
    Then a test fails naming launcher.md, "2.2" and "2.1"

  Scenario: A stopped harness is not read again
    Given a harness whose target is stopped
    When the supervisor deploys it
    Then status is run once, and the report says the gateway is installed and stopped
```

## Scope Boundaries

- **Watching a harness between actions** (a preflight warning per harness, or a periodic read): its own issue, if
  wanted.
- **The platform's side**: nothing; the message is shown as any report's is.
- **Acting on them** (restarting a failed runtime): Setup's and the runtime's own units restart it; the supervisor
  doesn't.
- **cogito2's copy of the contract**: cogito2's, refreshed once this is on `main` (cogito2 ADR-0532).

## Design

### Contract

```json
{"installed":"1.4.0","key_source":"systemd","connected":true,"active":true,"runtime":"running","sandbox":"ready"}
```

Schema: `runtime` and `sandbox` are `["string", "null"]`, not `enum`s, so that a value added in a later minor version
isn't a schema violation; their descriptions list the values. Neither is in `required`.

### `GatewayStatus`

`GatewayStatus(string? Installed, string? KeySource, bool Connected, bool Active, string? Runtime = null, string?
Sandbox = null)`, and `[JsonIgnore] string? Parts`: the clause the report adds, or `null` when both are `null`:

| `runtime` | Said |
|---|---|
| `running` | its runtime is running |
| `waiting` | its runtime is waiting for its configuration |
| `failed` | its runtime failed |
| `stopped` | its runtime is stopped |
| other | its runtime is `<value>` |

| `sandbox` | Said |
|---|---|
| `ready` | its sandbox is ready |
| `unavailable` | its sandbox is unavailable |
| other | its sandbox is `<value>` |

Joined with `, and `; the message becomes `The gateway is started at version {version}; {parts}.`

### `SetupActions`

- `private async Task<string> StartedAsync(string harness, string version, CancellationToken)`: reads `status` again;
  answers `The gateway is started at version {version}.` or with `; {Parts}`; on `WorkFailedException` logs a warning
  and answers today's message.
- `LeaveAsync` (started branch), `UpdateAsync` (when it runs), `ServiceAsync` (`start`, `restart`) report
  `StartedAsync`'s message.

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| Refresh its copy to `2.1` and check the fields; read the copy's versions from `versions.json` and assert them against the versions cogito2 is written against (`LauncherContractTests`, `REFRESHING.md`) | cogitosystems/cogito2#280 | Open |

Nothing here waits for cogito2: its Setup already writes both fields.

## Implementation Plan

1. **Contract** — `protocol/launcher.md` (`status` table, example, `2.1` paragraph), `protocol/README.md` (the launcher
   contract's version, and a line on `versions.json`), `schemas/gateway-status.schema.json`,
   `samples/gateway-status.json`, `protocol/versions.json` (new).
2. **`GatewayStatus`** — the two properties, `Parts`, the doc comment's contract version.
3. **`SetupActions`** — `StartedAsync`; `LeaveAsync`, `UpdateAsync`, `ServiceAsync` use it.
4. **Tests** — `VersionsTests` (new, `Cogito.Supervisor.Protocol.Tests`: the file parses, each is `MAJOR.MINOR`, the
   prose of `README.md` and `launcher.md` matches it); `GatewayStatusTests` (the sample's fields read; a `2.0` line reads both as `null`; `Parts` for each
  value); `LocalProviderTests` and `AzureProviderTests` (the second `status`, the message, a failed second read, a
  stopped harness read once; tests that count launcher runs updated).

## Testing Strategy

| Scenario | Layer | How |
|---|---|---|
| The schema's fields read, `2.0` lines, unknown values | Unit | `GatewayStatusTests`, against the sample and schema |
| `versions.json` and the prose agree | Unit | `VersionsTests` |
| Each runtime and sandbox value in the message | Unit | `GatewayStatusTests` on `Parts` |
| Deploy, update, start, restart read again and report | Unit | `LocalProviderTests` with the fake launcher answering a second `status` |
| A failed second read; a stopped harness | Unit | `LocalProviderTests` |
| `azure` the same through Run Command | Unit | `AzureProviderTests` with `FakeVms` |
| A real harness with a runtime | Manual | On a `local` machine, deploy a version carrying a runtime before its configuration is written; the work history shows `waiting`; write it; restart; it shows `running` |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| The manual procedure, once, with a cogito2 bundle carrying a runtime | Owner | Open |

## Open Questions

None.

## Definition of Ready

| Item | | |
|---|---|---|
| Narrative | Met | |
| Independent | Met | cogito2's Setup already writes the fields (cogitosystems/cogito2#246, closed); implemented before Features 0024 and 0025, which keep `versions.json` in step |
| Single session | Met | Four steps |
| Negotiable | Met | |
| Testable | Met | Unit, and a written manual procedure |
| Gherkin | Met | Happy (waiting, running and ready), sad (broken parts, a failed second read, prose moved alone), edge (a `2.0` Setup, an unknown value, a stopped harness) |
| Acceptance signals | Met | |
| Test layers | Met | |
| Out of scope | Met | |
| Design committed | Met | |
| Cross-repository work | Met | cogitosystems/cogito2#280 (downstream; nothing here waits for it) |
| Compatibility | Met | Launcher contract `2.1`, additive; `versions.json` new |
| Nothing unpublishable | Met | |
| Private dependencies | Met | None added |
| ADRs | Met | ADR-0041, ADR-0042 |
| Secrets | Met | None involved |
| Access | Met | `status` is a read-only target the sudoers rule already allows |
| Observability | Met | The report's message; a warning when the second read fails |
| Failure modes | Met | The second read can't fail an action |
| Non-development tasks | Met | |

## References

- #27; cogitosystems/cogito2#246; cogito2 ADR-0529, ADR-0530, ADR-0531, ADR-0532
- ADR-0011 (versioned by rules), ADR-0028 (launcher contract `2.0`), ADR-0041, ADR-0042; cogitosystems/cogito2#280
