# Feature 0073: A cloud supervisor reports each stage of a deploy

| Field  | Value    |
|--------|----------|
| Status | Complete |
| Issue  | #73      |
| ADRs   | ADR-0087 |

## Narrative

> As an owner deploying a harness to a cloud supervisor
> In order to see where a deploy is, and where it stopped when it fails
> I want each stage of the deploy reported as it is reached, not *pending* then *failed*

## Problem

Each failure in #44 took a cloud deployment and a manual read of the machine to find, partly because the platform shows
little between a deploy starting and failing. Since feature 0061 a deploy to a cloud supervisor is two pieces of work:
the machine's `provision` (`machine-work-report`) up to the bootstrap, then the harness's `deploy` (`work-report`) from
Setup on. Some stages are reported already; the longest waits report nothing.

### Grounding (2026-12-14, `wip` at 0b5cad8)

**The protocol already carries what is needed.** Both reports have an optional free-text `message` beside the phase,
"what is happening, for people" (`protocol/work.md`, `protocol/machines.md`; both schemas are `"type": "string"`). Every
accepted report renews the work's `expires_at`. A report that isn't accepted, other than `409`/`404`, is not fatal
(`WorkReporter.ReportAsync`, `MachineWorkReporter.ReportAsync`), and only the ending report is retried.

**What each provider reports today on `provision`, and where it is silent:**

| Stage | `aws` | `azure` | `gcp` |
|---|---|---|---|
| Making the server | *Making {name}, {type} in {region}.* | *Making {name}, {size} in {region}, with a vTPM.* | *Making {name}, {type} in {region}.* |
| Image ready (the group's copy, up to 20 min) | **silent** (`AwsImages.ForAsync`) | — (marketplace image) | — |
| A zone refused for capacity | — | — | **silent** (logged, `GcpZones.CreateAsync`) |
| Server made | *{name} ({id}) is made, with NitroTPM; waiting for its agent and bootstrap.* | *{name} is made; waiting for its agent and bootstrap.* | *{name} is made in {zone}; waiting for its login and bootstrap.* |
| Agent/login online (up to 10 min) | **silent** | **silent** | **silent** |
| Bootstrap done (its status file, ADR-0089; cloud-init's until 2026-12-15; up to 15 min) | **silent** | **silent** | **silent** |
| Done | *… is made and bootstrapped: …* | *… is made and bootstrapped: …* | *… is made and bootstrapped: …* |

`start` and `reboot` report *Starting …* / *Rebooting …* and then wait, silent, for the agent or login.

**On `deploy`** (`SetupActions.DeployAsync`, shared by every provider, `local` included): *Keeping harness {h}'s store
key …* (provider), *Downloading {v}.*, *Installing {v}.* (or *Upgrading to {v}.*), then *The gateway is started at
version {v}; {runtime}; {sandbox}.* Setup's `install` is one launcher run of up to `ChangeTimeout` (15 minutes); the
install key and the connection key's release before it take seconds.

**What the supervisor can see, and when.** Every launcher and machine-script run returns its output at the end
(`ILauncher.RunAsync`, `IMachineScripts.RunAsync`): SSM and Azure Run Command return output only once a command ends,
and `gcp`'s SSH is used the same way. So the bootstrap's own stages and Setup's are not visible while they run; the
supervisor sees the boundaries between its own calls.

### Approach

**Messages at the boundaries the supervisor sees** (developer, 2026-12-14; ADR-0087). Before each long wait, the
report's message says what is waited for and for how long at most; when it ends, the next report says so and begins
the next wait. One report per wait, no repeats during it. No protocol change. Rejected: polling the machine during a
wait, stages as structured data, and repeating a wait's report on a timer (ADR-0087, *Alternatives*).

## Acceptance Signals

- An owner deploying to an `aws`, `azure` or `gcp` supervisor watches the machine's work in cogito2 move through
  *Making …*, *… is made …; waiting up to 10 minutes for its agent.*, *… agent is online; waiting up to 15 minutes for
  its bootstrap.*, *… is made and bootstrapped …*, then the harness's *Downloading …*, *Installing 1.4.0; waiting up to
  15 minutes for Setup.*, *The gateway is started …*.
- A deploy that fails shows, as its last message before *failed*, the wait it failed in, and the failure itself names
  the same limit.
- The supervisor's log shows the same stages, as it does today, plus each report that was refused.

## Architectural Fit

Providers (`Cogito.Supervisor.Providers.Aws`, `.Azure`, `.Gcp`) and the shared `SetupActions` in
`Cogito.Supervisor.Providers`. The host's reporters (`WorkReporter`, `MachineWorkReporter`) are unchanged. ADR-0087.

## Compatibility

None. The protocol is unchanged: messages are free text for people, no one parses them, and their wording is not a
compatibility surface (ADR-0087). No stored data, command line, exit code or provider kind is touched.

## Requirements

### Functional

- **R1. The agent or login wait.** Before waiting for a server's agent (`aws`: SSM Agent, `azure`: VM agent) or login
  (`gcp`) on `provision`, `start` and `reboot`, the machine work's report says *waiting up to {AgentTimeout or
  LoginTimeout} minutes for its agent* (`gcp`: *for its login*). On `provision` it is folded into the report that the
  server is made, or there already: *{name} ({id}) is made, with NitroTPM; waiting up to 10 minutes for its agent.*;
  *{name} is there already; waiting up to 10 minutes for its agent, then checking its bootstrap.* On `start` and
  `reboot`, into *Starting …* and *Rebooting …*.
- **R2. The bootstrap wait.** On `provision`, once the agent or login is there, a report: *{name}'s agent is online;
  waiting up to 15 minutes for its bootstrap.* (`azure`: *{name}'s agent is ready; …*, as Azure says of its VM agent;
  `gcp`: *{name} can be logged in to; waiting up to 15 minutes for its bootstrap.*). Its end is the report already made: *… is made and bootstrapped: …*.
- **R3. `aws`'s image.** When the image is the group's copy and it is not yet available (made now, or being made by
  another deploy), a report before waiting: *Waiting up to 20 minutes for group {group}'s image {image name} in
  {region}, copied from Debian 13's {source}, with NitroTPM.* An image available at once, or Debian's own, reports
  nothing more. Its end is the report that the instance is made.
- **R4. `gcp`'s zones.** A zone that refuses for capacity, with another left to try, reports *{zone} has no capacity
  for {type}; trying {next zone}.* The last zone's refusal fails the work as today.
- **R5. Setup's install or upgrade.** `SetupActions` reports *Installing {v}; waiting up to 15 minutes for Setup.* (and
  *Upgrading to {v}; waiting up to 15 minutes for Setup.*) in place of *Installing {v}.* / *Upgrading to {v}.*, on
  `deploy` and `update`, for every provider. Its end is the report already made (*The gateway is started …* or
  *… stopped*).
- **R6. The limit is the constant.** Every limit in a message is formatted from the constant the wait uses
  (`AgentTimeout`, `LoginTimeout`, `BootstrapTimeout`, `AwsImages.Timeout`, `SetupActions.ChangeTimeout`), as the
  failures already are.
- **R7. Reports don't change the work.** A report that isn't accepted is logged and the work carries on; one answered
  `409` or `404` stops it, as for every report today. No wait is shortened, lengthened or retried because of this
  feature.

### Non-functional

- **Reliability** — at most one more report per wait (four on a `provision` that makes an `aws` image), each a signed
  request that already renews the work. A platform out of reach costs nothing more than today's reports do.
- **Security** — the messages name what the reports name today (server names, ids, types, regions, zones, image names
  and versions); no secret, key or address is added.
- **Observability** — each stage is logged at Information beside its report, as the providers already log making a
  server; a refused report is logged as today.

## Acceptance Criteria

```gherkin
Feature: A cloud supervisor reports each stage of a deploy

  Scenario: An aws provision reports each wait it begins (R1, R2)
    Given an aws supervisor given a provision for a machine with no instance
    When it makes the instance, its agent comes online, and its bootstrap succeeds
    Then the machine work's messages are, in order,
      | Making machine-…, t3.small in eu-west-2.                                                  |
      | machine-… (i-…) is made, with NitroTPM; waiting up to 10 minutes for its agent.           |
      | machine-…'s agent is online; waiting up to 15 minutes for its bootstrap.                  |
      | machine-… (i-…) is made and bootstrapped: t3.small in eu-west-2.                          |

  Scenario: An azure provision and a gcp provision report the same waits (R1, R2)
    Given an azure supervisor, and a gcp supervisor, each given a provision for a machine with no server
    When each makes its server and the server's agent or login and bootstrap succeed
    Then azure's messages say "waiting up to 10 minutes for its agent" then "agent is ready; waiting up to 15 minutes for its bootstrap"
    And gcp's say "waiting up to 10 minutes for its login" then "can be logged in to; waiting up to 15 minutes for its bootstrap"

  Scenario: The agent never comes online (R1, sad)
    Given an aws provision whose new instance's agent is never online
    When the agent wait ends at its limit
    Then the last message before the failure says "waiting up to 10 minutes for its agent"
    And the work fails with the instance's console output, as today, and the instance is terminated

  Scenario: The bootstrap fails (R2, sad)
    Given an azure provision whose VM's agent is ready but whose bootstrap fails
    Then the last message before the failure says "waiting up to 15 minutes for its bootstrap"
    And the work fails ending with the bootstrap's log, as today

  Scenario: A server there already (R1, edge)
    Given a gcp provision for a machine whose VM is there already
    Then its first message is "machine-… is there already, in europe-west6-a; waiting up to 10 minutes for its login, then checking its bootstrap."

  Scenario: aws waits for the group's image (R3)
    Given an aws provision of a NitroTPM type whose group image is not yet available
    When the image becomes available
    Then a message "Waiting up to 20 minutes for group … image cogito-…-debian-13-amd64-ami-… in eu-west-2, …" comes before "… is made, with NitroTPM; …"

  Scenario: aws uses an image available at once (R3, edge)
    Given an aws provision whose group image is available, or whose type has no NitroTPM
    Then no message mentions an image

  Scenario: A gcp zone refuses for capacity (R4)
    Given a gcp provision whose first zone refuses for capacity and whose second accepts
    Then a message "europe-west6-a has no capacity for e2-small; trying europe-west6-b." comes before the VM is made in europe-west6-b

  Scenario: Every zone refuses (R4, sad)
    Given a gcp provision whose every zone refuses for capacity
    Then each zone but the last reports trying the next
    And the work fails naming every zone, as today

  Scenario: A deploy reports Setup's install with its limit (R5)
    Given any supervisor deploying version 1.2.0 to a machine with no gateway for the harness
    Then its messages are "Downloading 1.2.0.", "Installing 1.2.0; waiting up to 15 minutes for Setup.", then "The gateway is started at version 1.2.0…"

  Scenario: An upgrade reports Setup's upgrade with its limit (R5)
    Given a supervisor updating a harness from 1.1.0 to 1.2.0
    Then one message is "Upgrading to 1.2.0; waiting up to 15 minutes for Setup."

  Scenario: A start and a reboot report the agent wait (R1)
    Given an azure supervisor given a start for a deallocated VM, and a reboot for a running one
    Then the start's message is "Starting machine-…; waiting up to 10 minutes for its agent."
    And the reboot's is "Restarting machine-… through Azure; waiting up to 10 minutes for its agent."

  Scenario: A stage report the platform refuses (R7, sad)
    Given a provision whose report of the agent online is answered 500
    Then the supervisor logs it, and the work goes on to its bootstrap and ends done

  Scenario: A stage report finds the work lost (R7, sad)
    Given a provision whose report of the agent online is answered 409 assignment-lost
    Then the work stops there, as for any report
```

## Scope Boundaries

- **Not in scope:** the machine's own stages inside a wait (bundle fetched, checksum checked, Setup placed; Setup's
  check, connect, configure, runtime up). They need polling or a launcher contract change (ADR-0087, *Alternatives*).
- **No protocol change**, no structured stage, no change to cogito2's display.
- **No repeated reports** during a wait, and no change to any wait's limit.
- **Agent waits in harness work** (`RunningInstanceAsync`, `RunningVmAsync`, `gcp`'s `BootAsync`) are not reported:
  the server is running already and the wait is normally immediate; a failure names it as today.
- **`local`'s machine work** has no waits of these kinds; it gains only R5, through `SetupActions`.
- **Short steps** (a network, an install key, the connection key's release, a status read) are not reported.

## Design

No new types. Every change is to a message, or a report added before a wait the code already makes.

| File | Change |
|---|---|
| `src/Cogito.Supervisor.Providers.Aws/AwsProvider.cs` | `ProvisionAsync`: the *there already* message names the agent wait. `MakeAsync`: passes `work` to `images.ForAsync`; the *is made* message ends *waiting up to {AgentTimeout} minutes for its agent.* `ReadyAsync(IMachineWorkReporter work, …)`: after `AgentAsync`, reports *{name}'s agent is online; waiting up to {BootstrapTimeout} minutes for its bootstrap.* `StartAsync`, reboot: messages name the agent wait. |
| `src/Cogito.Supervisor.Providers.Aws/AwsImages.cs` | `ForAsync(IMachineWorkReporter work, …)`: in `FindOrMakeAsync`, before waiting for an image not yet `available`, reports R3's message. |
| `src/Cogito.Supervisor.Providers.Azure/AzureProvider.cs` | As `aws`: *there already*, `MakeAsync`'s *is made*, `ReadyAsync(work, …)`, `StartAsync`, reboot. |
| `src/Cogito.Supervisor.Providers.Gcp/GcpProvider.cs` | As `aws`, with *login*; `MakeAsync` passes `work` to `zones.CreateAsync`. |
| `src/Cogito.Supervisor.Providers.Gcp/GcpZones.cs` | `CreateAsync(IMachineWorkReporter work, …)`: on a capacity refusal with a zone left, reports R4's message. |
| `src/Cogito.Supervisor.Providers/Setup/SetupActions.cs` | `DeployAsync`, `UpdateAsync`: *Installing {v}; waiting up to {ChangeTimeout} minutes for Setup.* / *Upgrading to {v}; …*. |

A wait's limit is formatted as the failures format it: `{Timeout.TotalMinutes:0} minutes`.

## Cross-Repository Work

None. cogito2 already shows each report's message.

## Implementation Plan

One session, in this order; each step's tests change with it.

1. **`SetupActions`** (R5): the two messages; `LocalProviderTests`' *Installing 1.2.0.* and any `SetupActions` tests
   that pin them.
2. **`aws`** (R1–R3): `ReadyAsync` takes `work`; the messages in `ProvisionAsync`, `MakeAsync`, `StartAsync` and the
   reboot; `AwsImages.ForAsync` takes `work` and reports before a wait. Tests in `AwsProviderTests` and
   `AwsImagesTests` for each scenario above.
3. **`azure`** (R1, R2): as `aws`. `AzureProviderTests`.
4. **`gcp`** (R1, R2, R4): as `aws`; `GcpZones.CreateAsync` takes `work`. `GcpProviderTests` (zones are tested through it; a `GcpZonesTests` is added if the zone cases read better alone).
5. **Docs**: `protocol/machines.md`'s and `work.md`'s example messages, if they quote one changed; feature 0061's
   messages, if quoted; the features index.
6. **Build**: `./build.sh` (or the build program's `default`) green, no warnings.

## Testing Strategy

| Scenario | Layer | How |
|---|---|---|
| Each provider's provision, start and reboot messages (R1, R2) | Unit | Provider tests over their fake clouds and a recording `IMachineWorkReporter`, asserting the messages in order. |
| Agent never online, bootstrap failed (sad) | Unit | Existing failure tests, extended to assert the last message before the failure. |
| `aws` image wait (R3) | Unit | `AwsImagesTests` with an image `pending`, then `available`; and one `available` at once. |
| `gcp` zones (R4) | Unit | `GcpProviderTests` over `FakeGcpCloud` with a first zone refusing for capacity; every zone refusing. |
| Setup's install and upgrade (R5) | Unit | `SetupActionsTests` and `LocalProviderTests` over the fake launcher. |
| A refused or lost stage report (R7) | Unit | A recording reporter that throws `AssignmentLostException` on the new report; `WorkReporter`'s handling of a `500` is unchanged and tested already. |
| A real deploy shows each stage | Manual | Deploy a harness to an `aws` supervisor (and `azure`, `gcp` when to hand): in cogito2, the machine's work and the harness's deploy show each message of *Acceptance Signals* in turn. |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Manual check: a deploy to a cloud supervisor shows each stage in cogito2 | Developer | To do, after implementation |

## Open Questions

None.

## Definition of Ready

| Item | |
|---|---|
| Narrative | Met |
| Independent | Met: needs nothing of cogito2, which already shows each report's message; builds on feature 0061 (Complete) and #44 (on `wip`) |
| Single session | Met: six steps (*Implementation Plan*), the developer agreed its shape |
| Negotiable | Met: the outcome is in the requirements; each message's wording is a means |
| Testable | Met: unit tests per provider and `SetupActions`, and a manual deploy |
| Gherkin scenarios | Met: happy, sad and edge for R1–R5 and R7; R6 is checked by every scenario's limit |
| Acceptance signals | Met |
| Test layers named | Met: *Testing Strategy* |
| Out of scope listed | Met: the machine's own stages, structured stages, repeats during a wait, harness-work agent waits, short steps |
| Design committed | Met: the files and methods in *Design*; no new types |
| Cross-repository work named | Met: none |
| Compatibility surfaces | Met: none touched; messages are free text, not a compatibility surface (ADR-0087) |
| Nothing unpublishable | Met: no secret, private host or customer named |
| No private dependency | Met: no package added |
| ADRs | Met: ADR-0087 |
| Secrets | Met: the messages carry no secret, key or address beyond today's |
| Access | Met: unchanged; reports are signed as today |
| Observability | Met: each stage logged beside its report; a refused report logged as today |
| Failure modes | Met: a refused report is logged and the work goes on; a lost one stops it (R7) |
| Non-development tasks | Met: the manual deploy check, owned by the developer |
| Open questions | Met: none |

## References

- #73; #44 (the failures, and the machine's output on failure); #11 (the epic).
- ADR-0087 (this feature's decision); ADR-0058 (TPMs, the `aws` image); ADR-0072 (`gcp`'s zones).
- Feature 0061 (one server per machine; `provision` then `deploy`); feature 0029 (machine work).
- `protocol/work.md`, `protocol/machines.md` (the reports' `message`).
