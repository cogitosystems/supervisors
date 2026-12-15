# Feature 0079: A supervisor reports where it is deployed

| Field  | Value     |
|--------|-----------|
| Status | Complete  |
| Issue  | #79       |
| ADRs   | ADR-0090  |

## Narrative

> As an account owner with a cloud or `local` supervisor
> In order to upgrade or remove it from Cogito²'s wizard without typing where it is deployed
> I want the supervisor to report where it is deployed

## Problem

cogito2's supervisor wizard (cogito2 feature 0324) asks for a supervisor's coordinates each time it upgrades or removes
one, prefilled from guesses, because the platform never learns them. An owner who deployed with other values has to
remember them, and a wrong guess gives a command that fails or, for a removal, names the wrong thing. cogito2 feature
0326 (cogitosystems/cogito2#326, Ready) has the platform accept, keep and answer a `deployment` in the host report,
without reading it (cogito2 ADR-0609), and the wizard prefill from it. The supervisors don't send one, and their
containers know only part of it.

What each container knows today (2026-12-15):

| Kind | Key | Known to the container today? |
|---|---|---|
| `gcp` | `project` | As `Gcp__Project` (`deploy/gcp/main.tf`) |
| `gcp` | `region` | No: `var.region` places the worker pool, and isn't passed |
| `azure` | `resource_group` | No: `resourceGroup().name` isn't passed |
| `azure` | `name` | Only as `StoreName` (`deploy/azure/main.bicep`) |
| `azure` | `harness_group` | As `Azure:ResourceGroup` in the owner's settings; the template has it as `harnessGroup` |
| `aws` | `stack` | Only as `StoreName`'s default (`deploy/aws/supervisor.yaml`) |
| `aws` | `region` | As `AWS_REGION` |
| `aws` | `store_name` | As `StoreName` |
| `aws` | `settings_parameter` | No: only the settings container reads it |
| `local` | `unit` | No: `--unit` names the installation, and the unit's `ExecStart` doesn't carry it (`SystemdUnit.Render`) |

## Acceptance Signals

- An owner who deploys or upgrades a cloud supervisor with a release carrying this change opens cogito2's wizard and
  finds *Details* filled in with where it really is, each value marked "Reported by the supervisor".
- An owner who installs (or reinstalls) a `local` supervisor with `--unit edge-2` finds *Unit* filled with `edge-2`.
- A supervisor whose `Deployment` breaks a rule starts and runs as before; its log says at start which key it left out
  and why.

## Architectural Fit

The host report (`HostReport`, `Cogito.Supervisor.Connection`) gains the deployment, which the host settles once at
start beside the store key's source and protection (`SupervisorProgram`), and which enrolment and the heartbeat's host
report carry. ADR-0090: the host reports the configuration section `Deployment` as it is, keys that break the
protocol's rules left out; no provider takes part. The deployment sets it: each cloud template in the container's
environment, `local`'s installer in the unit it writes. The platform keeps it unread (cogito2 ADR-0609) and the web app
reads the keys of the kinds it knows.

## Compatibility

- **Protocol: `1.13`**, a minor, additive version. The host report (enrolment and heartbeat) gains the optional
  `deployment`. A platform before it ignores it, as readers ignore what they don't know; a supervisor before it sends
  none, and the wizard keeps feature 0324's guesses. The keys each kind reports are written into the protocol
  (`enrolment-and-presence.md`), so a key renamed later is a protocol change.
- **Configuration**: a new section `Deployment`. No setting is renamed or removed.
- **Command line, exit codes**: unchanged. A `Deployment` that breaks a rule never changes the exit code.
- **The store and its key names; provider kinds; package names**: unchanged.
- **Templates**: each cloud template adds environment variables to the supervisor's container: an in-place update
  (ADR-0086), a new revision or task definition as any change of its settings makes. A deployment made before this
  reports nothing until it is deployed again (the wizard's upgrade does).
- **`local`'s unit** gains an `Environment=` line. An installation made before this reports no `unit` until it is
  installed again (the wizard's upgrade installs again).

## Requirements

### Functional

- **R1 — The setting.** The host reads the configuration section `Deployment` once at start: each child key as written,
  its value trimmed. A key with an empty value is left out silently (the deployment didn't know it). A key that isn't
  `^[a-z0-9]+(_[a-z0-9]+)*$` of at most 32 characters, a value over 256 characters, or a child that is a section rather
  than a value is left out, with a Warning naming the key and the rule broken, never the value. With more than 16 keys
  left, none is reported, with a Warning. With none left, `deployment` is absent. It never stops the supervisor
  (ADR-0090).
- **R2 — Reported.** The deployment rides the host report: `deployment` at enrolment and in each heartbeat that
  carries the host report, a JSON object of strings, its keys as written (no naming policy applies). It is absent when
  empty. It is not signed, as the rest of the host report isn't.
- **R3 — `gcp`.** `deploy/gcp/main.tf` sets `Deployment__project` (`var.project`) and `Deployment__region`
  (`var.region`) on the worker pool's container.
- **R4 — `azure`.** `deploy/azure/main.bicep` sets `Deployment__resource_group` (`resourceGroup().name`),
  `Deployment__name` (`name`) and `Deployment__harness_group` (`harnessGroup`) on the container app's container.
- **R5 — `aws`.** `deploy/aws/supervisor.yaml` sets `Deployment__stack` (`AWS::StackName`), `Deployment__region`
  (`AWS::Region`), `Deployment__store_name` (the store name it already resolves: `StoreName`, else the stack) and
  `Deployment__settings_parameter` (`SettingsParameter`, as given) on the `supervisor` container. The `check` task is
  unchanged: it sends no host report.
- **R6 — `local`.** `SystemdUnit.Render` writes `Environment=Deployment__unit=<name>`, where `<name>` is the
  installation's name as `--unit` takes it (`supervisor` by default, `edge-2`), not the service's (`cogito-edge-2`):
  the wizard's teardown passes it back to `--unit`.
- **R7 — The protocol.** `protocol/` becomes `1.13`: `enrolment-and-presence.md` gains `deployment` in both tables and a
  section, *Where it is deployed: `deployment`*, with its rules and each kind's keys (the table below);
  `enroll-request` and `signed-beat` schemas gain `deployment`; their samples carry one; `versions.json`'s `protocol` is
  `1.13`; `README.md` says what `1.13` added.

  | Kind | Key | What it names |
  |---|---|---|
  | `gcp` | `project` | The group's project (ADR-0069) |
  | `gcp` | `region` | The region the supervisor's worker pool runs in |
  | `azure` | `resource_group` | The resource group the supervisor is deployed in |
  | `azure` | `name` | The deployment's `name`: its container app and store name |
  | `azure` | `harness_group` | The resource group of its harnesses (ADR-0031) |
  | `aws` | `stack` | The CloudFormation stack |
  | `aws` | `region` | The stack's region |
  | `aws` | `store_name` | The prefix of its secrets (ADR-0053) |
  | `aws` | `settings_parameter` | The SSM parameter holding its settings, as given |
  | `local` | `unit` | The installation's name, as `--unit` takes it |

  A fork's kind reports keys of its own; a reader ignores a key it doesn't know.

### Non-functional

- **Reliability** — the deployment is read once from configuration at start, with no call to anything; it can't fail a
  start, an enrolment or a beat. Platform unreachable, host reboot, a download cut short and a refusal are as today:
  the host report goes with the next enrolment or first beat.
- **Security** — the values are names (groups, stacks, regions, a parameter's name, a unit), never credentials; the
  settings parameter's name is sent, never its contents. Nothing at rest changes. Who can read it is the platform's
  (cogito2 feature 0326 R3: owners and members, as the host). Anything holding the identity key can send any
  `deployment`; nothing relies on it (Principle 3).
- **Observability** — at start, a Warning per key left out: "The setting Deployment:{Key} is not reported: {Rule}."
  ("its name must be 1 to 32 lower-case letters, digits and single underscores", "its value is over 256 characters",
  "it is a section, not a value"), or "The setting Deployment has {Count} keys, over 16, so no deployment is reported."
  Nothing when it is fine or absent.

## Acceptance Criteria

**R1–R2 — the host**

> Given a supervisor started with `Deployment__stack=prod-supervisor` and `Deployment__region=eu-central-1`
> When it enrols, and when it next sends its host report
> Then the enrolment and the heartbeat each carry `deployment` `{ "stack": "prod-supervisor", "region": "eu-central-1" }`

> Given a supervisor with no `Deployment` setting
> When it enrols and beats
> Then neither carries `deployment`

> Given `Deployment:settings_parameter` of 300 characters and `Deployment:stack` `prod-supervisor`
> When the supervisor starts
> Then it logs a Warning naming `settings_parameter` and not its value, and reports `deployment` `{ "stack": "prod-supervisor" }`

> Given `Deployment:Stack`, `Deployment:store-name` or `Deployment:region:primary` set
> When the supervisor starts
> Then each is left out with a Warning naming it, and the supervisor runs

> Given 17 valid keys under `Deployment`
> When the supervisor starts
> Then it logs a Warning and reports no `deployment`

> Given `Deployment__region` set to `"  europe-west6 "` and `Deployment__project` set to `""`
> When the supervisor reports
> Then `deployment` is `{ "region": "europe-west6" }`, with no Warning

**R3–R5 — the templates**

> Given `deploy/gcp/main.tf`, `deploy/azure/main.bicep` and `deploy/aws/supervisor.yaml`
> When each is read
> Then the supervisor's container sets `Deployment__<key>` for each key of its kind, from the template's own value

**R6 — `local`**

> Given `sudo ./supervisor.sh install --unit edge-2 …`
> When the unit is written
> Then it has `Environment=Deployment__unit=edge-2`, and the supervisor it starts reports `deployment` `{ "unit": "edge-2" }`

**R7 — the protocol**

> Given the samples `enroll-request.json` and `signed-beat.json`, each with a `deployment`
> When each is validated against its schema
> Then it is valid; and one with a key `Stack`, 17 keys, or a value of 257 characters is not

## Scope Boundaries

- **Out:** the platform accepting, keeping and answering `deployment`, and the wizard prefilling from it
  (cogitosystems/cogito2#326, cogito2 feature 0326).
- **Out:** refreshing cogito2's protocol copy to `1.13` (cogito2 feature 0326's non-development tasks).
- **Out:** checking a value against its kind (ADR-0090), and discovering any value from a cloud.
- **Out:** `Deployment` in the AWS `check` task, and in `deploy/container`'s compose file: a person running a container
  by hand sets it as any setting (its README says so).
- **Out:** rewriting the unit of a `local` installation made before this, or redeploying existing cloud supervisors.
- **Out:** harnesses reporting where they are deployed.

## Design

- **`Cogito.Supervisor.Connection/HostReport.cs`** — `HostReport` gains `IReadOnlyDictionary<string, string>?
  Deployment = null` (last parameter). `Current` has none.
- **`Cogito.Supervisor.Connection/ConnectionContracts.cs`** — `EnrollRequest` and `SignedBeat` gain
  `[JsonIgnore(WhenWritingNull)] IReadOnlyDictionary<string, string>? Deployment = null` (last). The context's
  `SnakeCaseLower` naming policy names the property `deployment` and leaves dictionary keys as they are (no
  `DictionaryKeyPolicy`).
- **`ConnectionClient.EnrollDetailedAsync`** passes `host.Deployment`; **`HeartbeatService.BeatAsync`** sets
  `Deployment = host.Deployment` with the rest of the host.
- **`Cogito.Supervisor.Host/DeploymentSetting.cs`** (new, `internal static`) —
  `IReadOnlyDictionary<string, string>? Read(IConfiguration configuration, ILogger logger)`: R1's rules, the limits as
  constants (`MaxKeys = 16`, `MaxKeyLength = 32`, `MaxValueLength = 256`), a source-generated `Regex` for the key.
  Answers null when nothing is left.
- **`SupervisorProgram.Run`** reads it once after the logger exists, and every `HostReport` it makes carries it:
  `Reported(configuration, source, deployment)` and the `cogito2` branch's `HostReport.Current with { … }`.
- **`Cogito.Supervisor.Providers.Local/Installation/SystemdUnit.cs`** — `Render` writes
  `Environment=Deployment__unit={name}` in `[Service]` (`name` is already `IsName`-checked: `a-z`, `0-9`, `-`, so it
  needs no quoting).
- **Templates** — R3–R5's environment variables, each beside `Connection__Name`, with a comment citing ADR-0090.
- **Docs** — `deploy/{gcp,azure,aws}/README.md` (what the supervisor reports), `deploy/container/README.md`
  (`Deployment` may be set by hand), `src/Cogito.Supervisor.Local/README.md` (the unit reports `unit`).
- **Protocol** — R7. The schemas' `deployment`:

  ```json
  "deployment": {
    "description": "Where the supervisor is deployed: names, never credentials (feature 0079, ADR-0090). Keys per kind in enrolment-and-presence.md; a reader ignores a key it doesn't know. Shown, never relied on. Added in 1.13.",
    "type": ["object", "null"],
    "maxProperties": 16,
    "propertyNames": { "pattern": "^[a-z0-9]+(_[a-z0-9]+)*$", "maxLength": 32 },
    "additionalProperties": { "type": "string", "minLength": 1, "maxLength": 256 }
  }
  ```

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| Accept, keep and answer `deployment`; the wizard prefills from R7's keys | cogitosystems/cogito2#326 | Ready (cogito2 feature 0326); not needed here: an older platform ignores `deployment` |
| Refresh its protocol copy to `1.13` once published | cogitosystems/cogito2#326 (its non-development tasks) | Pending |

No new cogito2 issue.

## Implementation Plan

1. **The wire.** `HostReport.Deployment`; `EnrollRequest.Deployment`, `SignedBeat.Deployment`; `ConnectionClient`
   and `HeartbeatService` pass it. Tests in `Cogito.Supervisor.Connection.Tests`: `WireCasingTests` (the keys as
   written, absent when null), `ConnectionClientTests` and `HeartbeatServiceTests` (carried on enrolment and on the
   beat with the host report, not on a beat without it).
2. **The setting.** `DeploymentSetting.Read`; `SupervisorProgram` threads it into each `HostReport`. Tests in
   `Cogito.Supervisor.Host.Tests/DeploymentSettingTests.cs`: each R1 rule, trimming, an empty value silent, 17 keys,
   a section, the Warning naming the key and never the value.
3. **The protocol.** The two schemas, their samples, `enrolment-and-presence.md`, `README.md` (`1.13`),
   `versions.json`. `Cogito.Supervisor.Protocol.Tests`: the samples validate; R7's invalid shapes don't; the
   supervisor's captured enrolment and beat (`Capturing.cs`) validate with a `deployment`.
4. **`local`.** `SystemdUnit.Render`'s `Environment=` line; `SystemdUnitTests` and the `InstallTests` that compare a
   rendered unit.
5. **The templates.** R3–R5. `Cogito.Supervisor.Build.Tests/DeploymentTemplateTests.cs`: each template sets each key
   of its kind on the supervisor's container. The build's `templates` target (ADR-0086) passes: no resource is
   replaced.
6. **End to end.** `Cogito.Supervisor.EndToEnd/EnrolmentTests.cs`: a supervisor started with `Deployment__*` reports
   it to the stand-in platform at enrolment and in its heartbeat.
7. **Docs.** The READMEs in *Design*.

Seven small steps, each building and passing before the next. One session.

## Testing Strategy

| Requirement | Layer |
|-------------|-------|
| R1 | Unit (`DeploymentSettingTests`) |
| R2 | Unit (`WireCasingTests`, `ConnectionClientTests`, `HeartbeatServiceTests`); End to end (`EnrolmentTests`) |
| R3–R5 | Unit (`DeploymentTemplateTests`, reading the templates); the build's template checks |
| R6 | Unit (`SystemdUnitTests`, `InstallTests`) |
| R7 | Unit (`SchemaTests`, captured requests) |
| The whole | Manual, once cogito2 feature 0326 is live: cogito2 feature 0326's procedure (upgrade an `aws` supervisor through the wizard, then open *Remove* and see *Details* filled) |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Release a version carrying `1.13`, so that cogito2 can refresh its copy | Cameron | Pending |
| Redeploy the supervisors Cogito runs, so they report | Cameron | Pending |
| Run cogito2 feature 0326's manual procedure | Cameron | Pending |

## Open Questions

None.

## Refinement decisions

1. **Where the deployment comes from.** Options: a `Deployment` setting the host reports whole; each provider answering
   its own from typed settings; discovered from the cloud at start. **Chosen (developer): the setting** → ADR-0090.
   Asked why not the settings file: the values are the deployment's own, `aws` copies the owner's parameter as it is,
   `local`'s file is the release's, and Azure keeps its settings as the owner's (ADR-0090, *Consequences*).
2. **A `Deployment` that breaks a rule.** Options: exit `2` at start; leave out the keys that break it; report none.
   **Chosen (developer): leave out the keys that break it**, with a Warning each (R1, ADR-0090 decision 4).

Settled without a prompt: `local` reports `--unit`'s value, not the service's name; AWS's settings parameter as given;
an empty value left out silently; no `Deployment` in the AWS `check` task or `deploy/container`; no new cogito2 issue.

## Definition of Ready

| Item | Status | Note |
|---|---|---|
| Narrative | Met | |
| Independent | Met | cogitosystems/cogito2#326 is not needed: a platform before it ignores `deployment` |
| Single session | Met | Implementation Plan, seven steps |
| Negotiable | Met | The outcome is R1–R7; the setting's shape is a means |
| Testable | Met | Unit, End to end; cogito2 feature 0326's manual procedure |
| Gherkin scenarios | Met | Happy, sad and edge for R1–R2; R3–R7 |
| Acceptance signals | Met | |
| Test layers named | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design, with the schema |
| Cross-repository work | Met | cogitosystems/cogito2#326, no new issue |
| Compatibility surfaces | Met | Protocol `1.13`, additive; a new configuration section; templates and `local`'s unit updated in place |
| Nothing unpublishable | Met | |
| No private dependency | Met | |
| ADRs | Met | ADR-0090 |
| Secrets | Met | Names only, never credentials; nothing at rest changes |
| Access | Met | Read by the platform's owners and members (cogito2 feature 0326 R3); relied on by nothing |
| Observability | Met | R1's Warnings, Non-functional |
| Failure modes | Met | Reliability: read from configuration, it can't fail a start, enrolment or beat |
| Non-development tasks | Met | Listed with owners |
| DoR walked | Met | 2026-12-15 |

## References

- Issue #79; epic #11.
- ADR-0090; ADR-0031, ADR-0053, ADR-0069 (what the keys name); ADR-0085, ADR-0086 (templates); ADR-0038, ADR-0067
  (host report and name at enrolment, the patterns followed).
- cogito2 ADR-0609; cogito2 features 0324, 0326; cogitosystems/cogito2#326.
