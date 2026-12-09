# Feature 0052: Enrolment carries the host report, and a supervisor understands the plan's refusals (protocol 1.10)

| Field  | Value                                                         |
|--------|---------------------------------------------------------------|
| Status | Complete                                                      |
| Issue  | [#52](https://github.com/cogitosystems/supervisors/issues/52) |
| ADRs   | ADR-0073                                                      |

## Narrative

> As the owner of an account whose plan admits only some supervisors
> In order to know at once, and in plain words, why a supervisor I add is not let in
> I want it to say what it is when it enrols, and to tell me what the plan refused and what would change that

## Problem

cogitosystems/cogito2#305 limits a plan to Official supervisors and to the kinds it names, and checks both **at
enrolment only**. The platform labels a supervisor Official from its kind, `version` and `build` against the supervisor
index. Enrolment carries the kind and `build`, but not `version`: that goes only in the heartbeat's host report, after
enrolment. So at enrolment the platform can't judge the label. And a refusal it sends there today, an unknown `403`, is
read by the supervisor as `disabled`, in `disabled`'s words (*start it again once it is enabled*), which is wrong for
both.

### Grounding (2026-12-09)

What the code does today:

- **Enrolment** (`ConnectionClient.EnrollDetailedAsync`) sends `provider`, `machine_bound`, `build`, `key_source`,
  `key_protection`, `holds_keys` and `name` when the connector names a provider (a supervisor), and only the token and
  key otherwise (the gateway). `HostReport.Current` already holds `Os`, `Architecture` and `Version`; the heartbeat
  (`SignedBeat`) sends them.
- **Refusals** (`Refusals.FromProblemType`): an unknown `urn:cogito2:…` reason is `Refusal.Disabled`. `PlanLimit` (1.9,
  ADR-0067) is the precedent for a plan refusal: exit 3, its own reason and remedy, `--on-refusal wait` honoured. A
  `403`'s `detail` is not logged: the supervisor logs its own reason and remedy.
- **Version**: `protocol/versions.json` says `1.9`, merged in PR #49 but not yet released (the last tag, `0.2.3`,
  predates it).
- **The protocol says nothing relies on the Official label** (`enrolment-and-presence.md`, *The build*; ADR-0018).
  cogitosystems/cogito2#305 changes that on the platform's side (ADR-0073).
- **No official cloud variant is labelled Official today**: the cloud variants are missing from the supervisor index
  (cogitosystems/releases#26), so on a plan that requires Official, an `aws` or `azure` supervisor would be
  refused `not-official`.

## Acceptance Signals

- In the web app, a supervisor shows its operating system, architecture and version from the moment it enrols, before
  its first beat.
- A `local` supervisor built from source, enrolled on a plan that admits only Official supervisors, exits 3 saying *the
  account's plan admits only official supervisors, and this is not an official build*, and what to do.
- An `aws` supervisor enrolled on a plan that offers only `local` exits 3 saying *the account's plan does not offer this
  supervisor's kind*, and what to do.
- Either one, started with `--on-refusal wait`, stays up and asks again every hour; once the plan is changed, it carries
  on by itself.

## Architectural Fit

- **Protocol** (`protocol/`): `1.10`, additive (ADR-0011, ADR-0073). Enrolment gains the host report's `os`,
  `architecture` and `version`; `refusals.md` gains `kind-not-offered` and `not-official`; *The build* says a plan may
  require the label, which still proves nothing.
- **Connection** (`Cogito.Supervisor.Connection`): `EnrollRequest` gains three fields; `Refusal` gains two members,
  their reason and remedy.
- Nothing in the host, the providers or the deployments changes: the refusal handling (`HeartbeatService`,
  `ReleasedStoreKey`, `SupervisorProgram`) already acts on any `Refusal` by its exit code, reason and remedy.

## Compatibility

- **The protocol**: `1.10`, additive. A platform before it ignores the three fields and never sends the two types; a
  supervisor before it sends no `version` at enrolment (so a plan requiring Official refuses it `not-official` until it
  is upgraded) and reads both types as `disabled`, exit 3, in `disabled`'s words.
- **Exit codes**: unchanged; both refusals are `3`.
- **Command line, configuration, stored data, provider kinds**: unchanged.
- **Forks**: nothing to change. A fork's variant sends its kind, version and build like any other; on a plan requiring
  Official it is refused `not-official`, as intended.

## Requirements

### Functional

1. **F1 Host report at enrolment.** A supervisor's enrolment carries `os`, `architecture` and `version` from its host
   report (`Connector.Host`), each left out when it is null, with the heartbeat's meaning. The gateway's enrolment is
   unchanged (token and key only).
2. **F2 `kind-not-offered`.** A `403` `urn:cogito2:supervisor:kind-not-offered` is `Refusal.KindNotOffered`: exit 3, or,
   with `--on-refusal wait`, wait and ask again, logging *the account's plan does not offer this supervisor's kind* and
   *change the plan to one that offers it, or run a kind it offers*.
3. **F3 `not-official`.** A `403` `urn:cogito2:supervisor:not-official` is `Refusal.NotOfficial`: exit 3, or wait,
   logging *the account's plan admits only official supervisors, and this is not an official build* and *run an
   official release of this supervisor, or change the plan*.
4. **F4 Protocol `1.10`** written down: `versions.json`, the README's history, `enrolment-and-presence.md` (the table,
   *The build*), `refusals.md` (both types, the exit-code table's row for `3`), the `enroll-request` schema and sample.

### Non-functional

- **Reliability.** Both refusals follow `--on-refusal` as `plan-limit` does: neither is final. An unknown `403` is still
  `disabled`.
- **Security.** Nothing new is sent that the heartbeat doesn't already send unsigned, and none of it is a secret. The
  label and the kind check are not authorization (ADR-0073, Principle 3): the platform authorizes by the signed
  identity.
- **Observability.** The refusal's reason and remedy, in the supervisor's words, at Error, where it exits or each time
  it waits. The values the platform judged are the supervisor's host from enrolment, shown in the web app.

## Acceptance Criteria

### F1 Host report at enrolment

```gherkin
Scenario: a supervisor says what it is when it enrols
  Given a supervisor whose host report is "Debian GNU/Linux 13 (trixie)", "x64", version "0.3.0"
  When it enrols
  Then the request carries os, architecture and version with those values, beside build

Scenario: a version it doesn't know is left out
  Given a supervisor whose program carries no informational version
  When it enrols
  Then the request carries no version, and still carries os and architecture

Scenario: the gateway's enrolment is unchanged
  Given the gateway's connector, which names no provider
  When it enrols
  Then the request carries only the token and the public key

Scenario: the enrolment sample is valid
  Given protocol/samples/enroll-request.json with os, architecture and version
  Then it is valid against enroll-request.schema.json
```

### F2, F3 The plan's refusals

```gherkin
Scenario: refused because the plan doesn't offer the kind
  Given the platform answers enrolment 403 urn:cogito2:supervisor:kind-not-offered
  When the supervisor enrols
  Then it exits 3, logging that the plan does not offer this supervisor's kind, and to change the plan or run a kind it offers

Scenario: refused because it is not an official build
  Given the platform answers enrolment 403 urn:cogito2:supervisor:not-official
  When the supervisor enrols
  Then it exits 3, logging that the plan admits only official supervisors, and to run an official release or change the plan

Scenario: waiting on the plan
  Given --on-refusal wait
  When enrolment is refused not-official
  Then it waits RefusedRetry, logging why, and enrols again

Scenario: let in once the plan changes
  Given a supervisor waiting on kind-not-offered
  When the platform accepts its next enrolment
  Then it beats and carries on

Scenario: an unknown 403 is still disabled
  Given a 403 with a problem type the supervisor does not know
  Then it is handled as disabled, as before
```

## Scope Boundaries

- **Not here:** the platform's side (keeping the host from enrolment, the plan's kinds, judging the label, sending the
  refusals): cogitosystems/cogito2#305.
- **Not here:** moving the host report off heartbeats: cogitosystems/cogito2#309.
- **Not here:** listing the cloud variants in the supervisor index, so that an official cloud supervisor is labelled
  Official: cogitosystems/releases#26.
- **Not here:** re-checking the label after enrolment (an upgrade to a custom build): the platform checks at enrolment
  only, by its choice.
- **Not here:** logging the platform's `detail`, or the supervisor's own kind, version and build, beside the refusal:
  the web app shows the host it enrolled with.

## Design

### Protocol (`protocol/`)

- `versions.json`: `{ "protocol": "1.10", "launcher": "2.5" }`. `README.md`: the title and *This document is version
  `1.10`*, adding the host report at enrolment and the two refusals (ADR-0073), with what an older side does; `1.9`'s
  sentence moves into the history.
- `enrolment-and-presence.md`: the enrolment table gains `os`, `architecture`, `version` (*the host report, as the
  heartbeat's; optional; added in `1.10`*); the answers table gains the two `403`s; *The build*: the platform labels a
  supervisor Official at enrolment and on each host report, a plan may admit only Official supervisors, and the label
  still proves nothing (ADR-0073).
- `refusals.md`: two rows in the `403` table, exit `3`; the exit-code row for `3` names *a kind the plan doesn't offer,
  not an official build*.
- `schemas/enroll-request.schema.json`: `os`, `architecture`, `version` as in `signed-beat.schema.json`
  (`["string", "null"]`); the description names `1.10`. `samples/enroll-request.json`: all three.

### `Cogito.Supervisor.Connection`

```csharp
public sealed record EnrollRequest(
    string EnrollmentToken, string PublicKey,
    string? Provider = null, bool? MachineBound = null, string? Build = null,
    string? KeySource = null, string? KeyProtection = null, bool? HoldsKeys = null, string? Name = null,
    string? Os = null, string? Architecture = null, string? Version = null);   // each JsonIgnore WhenWritingNull

public enum Refusal { …, PlanLimit, KindNotOffered, NotOfficial }
// Refusals.FromProblemType: "kind-not-offered" → KindNotOffered, "not-official" → NotOfficial.
// Reason: "the account's plan does not offer this supervisor's kind";
//         "the account's plan admits only official supervisors, and this is not an official build".
// Remedy: "change the plan to one that offers it, or run a kind it offers";
//         "run an official release of this supervisor, or change the plan".
// IsFinal: unchanged (neither is final), so ExitCode is 3.
```

`ConnectionClient.EnrollDetailedAsync` passes `host.Os`, `host.Architecture`, `host.Version` in the provider branch.

### End-to-end (`tests/Cogito.Supervisor.EndToEnd`)

The stand-in's `RefuseEnrolment` already answers any problem type; no change to it.

## Cross-Repository Work

| What cogito2 (or another repository) must do | Issue | Status |
|---|---|---|
| Keep the host from enrolment, check a plan's kinds and the Official label there, answer `kind-not-offered` and `not-official`; refresh `shared/tests/protocol/` and its test supervisor to `1.10` | cogitosystems/cogito2#305 | Open |
| List the cloud variants in the supervisor index, so official cloud supervisors are labelled Official | cogitosystems/releases#26 | Open |

Neither blocks this feature: it is additive, written here first and tested against the stand-in.

## Implementation Plan

One session, one commit.

1. `protocol/`: `versions.json` `1.10`; `README.md` history; `enrolment-and-presence.md`; `refusals.md`;
   `enroll-request` schema and sample.
2. `Connection`: `EnrollRequest` `Os`, `Architecture`, `Version`; `ConnectionClient.EnrollDetailedAsync`;
   `Refusal.KindNotOffered`, `Refusal.NotOfficial` with `FromProblemType`, `Reason`, `Remedy`; the doc comments naming
   `1.10` and ADR-0073.
3. Tests:
   - `ConnectionClientTests`: enrolment carries `os`, `architecture`, `version` from `Connector.Host`; a null version is
     left out; the gateway's carries none.
   - `RefusalsTests`: both types map, exit 3, not final, their reason and remedy.
   - `HeartbeatServiceTests`: `NotOfficial` with `OnRefusal.Wait` waits and asks again.
   - `WireCasingTests`: the three fields in `snake_case`.
   - `Protocol.Tests`: `VersionsTests` at `1.10`; `SchemaTests` validate the sample.
   - End to end: `EnrolmentTests.ItEnrolsAndIsPresent` asserts `os`, `architecture`, `version` at enrolment;
     `RefusalTests` gains `kind-not-offered` and `not-official`, each exiting 3 with its words.

## Testing Strategy

| Requirement | Layer | How |
|---|---|---|
| F1 | Unit; End to end | `ConnectionClientTests`, `WireCasingTests`; the stand-in's enrolment body (validated against its schema) carries the three |
| F2, F3 | Unit; End to end | `RefusalsTests`, `HeartbeatServiceTests` (wait); `RefusalTests` against the stand-in, exit 3 and the words |
| F4 | Unit | `VersionsTests`, `SchemaTests` |

All automated.

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| None | | |

## Open Questions

None.

## References

- Issue #52; epic #11. Feature 0048 (protocol 1.9). ADR-0073; ADR-0011, ADR-0018, ADR-0067.
- cogitosystems/cogito2#305, #309.

## Definition of Ready

| Item | | |
|---|---|---|
| Narrative | Met | |
| Independent | Met | cogitosystems/cogito2#305 consumes it and doesn't block it: additive, tested against the stand-in |
| Single session | Met | One commit |
| Negotiable | Met | |
| Testable | Met | Unit and end to end, all automated |
| Gherkin | Met | |
| Acceptance signals | Met | |
| Test layers | Met | |
| Out of scope | Met | |
| Design committed | Met | |
| Cross-repository work | Met | cogitosystems/cogito2#305, cogitosystems/releases#26; no new issue |
| Compatibility | Met | Protocol `1.10`, additive; exit codes, command line, configuration and stored data unchanged |
| Nothing unpublishable | Met | |
| Private dependencies | Met | None added |
| ADRs | Met | ADR-0073 |
| Secrets | Met | Nothing new is sent that the heartbeat doesn't already send; no secret |
| Access | Met | Unchanged: the label and kind check are not authorization (ADR-0073) |
| Observability | Met | |
| Failure modes | Met | Both refusals exit 3 or wait; an unknown `403` is still `disabled` |
| Non-development tasks | Met | None |
