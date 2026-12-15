# Feature 0061: A cloud supervisor makes one server per machine, not per harness

| Field  | Value                                  |
|--------|----------------------------------------|
| Status | Complete                               |
| Issue  | #61                                    |
| ADRs   | ADR-0075, ADR-0076, ADR-0077, ADR-0078, ADR-0079 |

## Narrative

> As the product owner
> In order to run several of an account's harnesses on one machine Cogito² pays for
> I want a cloud supervisor to make one server per machine the platform names, not one per harness

## Problem

Each cloud provider (`azure`, `aws`, `gcp`) makes one server per harness. It names the server `harness-<id>`, tags
(labels) it `cogito-harness=<id>` and locks it by the harness's id. `deploy` makes the server, `stop` stops it (ADR-0036;
`azure` deallocates it), `start` starts it and `remove` deletes it. Machine reports and work name a machine by
`location | harness`, and each provider lists its own machines.

cogitosystems/cogito2#313 makes machines aggregates of their own that several of an account's harnesses share
(cogito2 ADR-0573, ADR-0576), made and removed by the platform (cogito2 ADR-0574), and changes the protocol to name
them (cogito2 ADR-0580). A Professional account's nova and echo harnesses in Cogito²'s environment then go on its one
cogito2 machine. Today the supervisor would make a second server, which Cogito² pays for.

Grounding found four things cogito2's design leaves for here:

1. cogito2 ADR-0580 calls the change `1.10`. #52 and #59 have taken `1.10` and `1.11`, so it is **`1.12`**.
2. A `local` supervisor can't learn its machine's id: nothing the platform sends it names one before a harness.
3. A harness action on a shared server can't tell whether to make, stop or delete the server without knowing what
   else is on it. Setup has no target that lists a machine's harnesses, and a stopped server can't be asked.
4. Setup's `stop` leaves a gateway's units enabled, so starting or rebooting a shared server would start every gateway
   on it, a disabled harness's too.

## Acceptance Signals

- A Professional account's second harness in an `azure`, `aws` or `gcp` environment runs on the first one's server:
  the cloud's console shows one `machine-<id>` server, and Setup on it holds two gateways.
- Removing one of the two leaves the server; removing the second, and the platform's `deprovision`, deletes it.
- A machine the platform stops is deallocated (`azure`) or stopped (`aws`, `gcp`). A harness left stopped on it stays
  stopped when the machine starts again or reboots.
- A `local` supervisor reports its machine by id from its first poll, before it has a harness.
- The supervisor's log names the machine in every line about a server: `Made machine-3f8e… for machine 3f8e…:
  Standard_B2s in westeurope, with a vTPM.`

## Architectural Fit

- **The protocol** (`protocol/`): `1.12`, taken outright (ADR-0079). Machine work gains the server's lifecycle and
  harness assignments name their machine (ADR-0075); `GET work` lists the machines a supervisor holds (ADR-0076); a
  `provision` carries the version's bundles (ADR-0077). The launcher contract moves to `2.6` (ADR-0078).
- **The client library** (`Cogito.Supervisor.Connection`): the contracts.
- **The provider abstractions** (`Cogito.Supervisor.Providers`): `IHarnessProvider` acts on gateways alone;
  `IMachineProvider` gains the lifecycle and loses `MachinesAsync`; `Machine` is an id and a location.
- **The host** (`Cogito.Supervisor.Host`): its work loop takes the new machine actions, resolves each piece of work's
  environment from `held`, and reads the machines `held` lists.
- **The providers**: `local` names its machine by id; `azure`, `aws`, `gcp` make a server per machine.

## Compatibility

- **The protocol**: `1.12` breaks version 1 at today's routes, outright (ADR-0079), as `1.9` did (ADR-0066). A `1.12`
  supervisor needs a `1.12` platform and the reverse; supervisors and the platform are released together, and every
  supervisor is installed again. `versions.json` becomes `{ "protocol": "1.12", "launcher": "2.6" }`.
- **The launcher contract**: `2.6` is additive (ADR-0078). A `2.5` Setup still works; its stopped gateways restart at
  boot until a newer version is installed on the machine.
- **Cloud resources**: a `1.12` server is `machine-<id>`, tagged (labelled) `cogito-machine=<id>`. A server made
  before, `harness-<id>`, is not adopted: its harness is deployed again or restored from its archive, and an operator
  deletes it (*Non-Development Tasks*). A harness's key keeps its name, `harness-<id>`, and its tag.
- **Deployment templates**: `deploy/gcp/main.tf`'s SSH firewall rule targets the network tag `cogito-machine` in place
  of `cogito-harness`; a `gcp` supervisor is deployed again with it. `deploy/azure` and `deploy/aws` are unchanged;
  their READMEs name the server `machine-<id>`.
- **Provider abstractions** (a fork's provider implements them, ADR-0006): `IHarnessProvider` and `IMachineProvider`
  change, and a fork's provider moves with them. No fork provider exists.
- **The store, the command line, exit codes, provider kinds**: unchanged.

## Requirements

### Functional

Phase 1: the protocol, the host, `local`, `azure`

- R1. **Protocol `1.12`** (ADR-0075, ADR-0076, ADR-0077, ADR-0079), in `protocol/` and its schemas and samples:
  - `work-assignments`: each `assignments[]` item gains required `machine` (32 hex) and loses `location` and `size`;
    each `machines[]` item names `machine` in place of `location` / `harness`, its `action` one of `provision`,
    `start`, `stop`, `update`, `reboot`, `maintain`, `deprovision`; a `provision` carries `size`, `version` and
    `bundles`; a `maintain` carries `maintenance`. The answer gains required `held`:
    `[{ "machine": "<32 hex>", "location": "<32 hex>" }]`.
  - `machine-report` and `machine-work-report` name `machine` alone, required.
  - `machine-work-report`'s `phase` gains `provisioning`, `starting`, `stopping` and `removing`.
  - The README's version history says `1.12` and why it was taken outright.
- R2. **Launcher contract `2.6`** (ADR-0078), in `protocol/launcher.md`: `stop` disables the gateway's units, `start`
  and `restart` enable them, `install` and `upgrade` leave them enabled when they start the gateway and disabled when
  they leave it stopped.
- R3. **Held machines.** The supervisor keeps the `held` of its latest `GET work`. It reads and reports exactly those
  machines, at start (once its work has been read), daily, and after work on one ends; never a machine not held.
- R4. **A piece of work's environment** is its machine's location in `held`, resolved to the environment the
  supervisor declares there. A harness assignment or machine work naming a machine not held, or held at a location
  not declared, fails before the provider sees it (`Machine 3f8e… is not one this supervisor holds.`).
- R5. **Harness actions act on gateways alone**: `deploy`, `update`, `start`, `stop`, `restart`, `remove` find the
  machine's server and act on the harness's gateway through Setup. None makes, starts, stops or deletes a server.
  `deploy` no longer purges a machine connected as another harness.
  - No server: each fails (`There is no server for machine 3f8e…: the platform provisions it first.`), except `remove`,
    which deletes or keeps the harness's key as today and ends `gone`.
  - A server not running: each fails, `remove` included (`machine-3f8e… is stopped: the platform starts it first.`).
- R6. **Machine work** (`IMachineProvider`), each under the machine's lock, each safe to repeat:
  - `provision`: a server there and tagged as the machine's is bootstrapped-checked and done; otherwise made at the
    `provision`'s size in its environment, bootstrapped with its bundle (ADR-0077), its agent and the bootstrap's
    status file waited for (cloud-init's status until ADR-0089, 2026-12-15); a bootstrap that fails deletes it and
    fails, as today. A server found there whose bootstrap check fails is kept, since it may hold harnesses: the work
    fails, saying the platform deprovisions the machine and provisions it again. Reports `provisioning`.
  - `start`: the server started (done when running); its agent waited for. Reports `starting`.
  - `stop`: the server stopped (`azure`: deallocated; done when already). Reports `stopping`.
  - `deprovision`: the server deleted with its disk, interface and address, whatever it holds; done when there is none.
    Reports `removing`.
  - `update`, `reboot`, `maintain`: as `update`, `reboot`, `configure` today, on the machine's server.
  - After each, the machine is read and reported (R3), unless it is gone or stopped.
- R7. **A machine-bound provider** (`local`) fails `provision`, `start`, `stop` and `deprovision`
  (`local's machine is the supervisor's own host: it is never provisioned.`), and names its machine by the id `held`
  gives at its location.
- R8. **One lock per machine**: every harness action and machine work on one machine, and every read of it, runs one
  at a time (launcher contract `2.2`); actions on different machines run at once.
- R9. **`azure`** (ADR-0075 superseding ADR-0036): a server `machine-<id>`, tagged `cogito-machine=<id>` and
  `cogito-environment` as today, acted on only when so tagged; `MakeAsync`'s steps move to `provision`.
- R10. **The stand-in platform** of the end-to-end suite speaks `1.12`: `held`, machine lifecycle work, harness
  assignments naming a machine, reports by `machine`; the echo variant's machine is named by id.

Phase 2: `aws`, `gcp`

- R11. **`aws`**: as R9, an instance `machine-<id>` tagged `cogito-group` and `cogito-machine=<id>`; `stop` stops it.
- R12. **`gcp`**: as R9, a VM `machine-<id>` labelled `cogito-machine=<id>`, network tag `cogito-machine`, made in its
  region's zones in turn (ADR-0072) at `provision`; `stop` stops it. `deploy/gcp/main.tf`'s firewall rule follows.
- R13. The provider READMEs in `deploy/` describe a server per machine.

### Non-functional

- **Reliability**: work interrupted halfway is safe to repeat (each step reads the server's state first). A `provision`
  whose server Azure began and failed deletes what was begun, as today. The platform unreachable: no work is taken, and
  reads report nothing until `GET work` answers; reports retry as today.
- **Security**: no new secret or permission. A provider acts only on a server tagged as the machine's (Principle 6).
  Keys stay per harness, sealed to the machine at each install (ADR-0056): two harnesses on one server each have their
  own key, and neither reads the other's (each gateway's own user, launcher contract `2.0`).
- **Observability**: every log line about a server names the machine and the server; every harness action names the
  harness and its machine (`Carrying out deploy of harness 0f8e… on machine 3f8e… at epoch 2.`).

## Acceptance Criteria

Phase 1:

> Given a supervisor of `azure` holding no machine
> When it is given `provision` of machine M at size `b2s` with version 1.4.0's bundles
> Then it makes `machine-<M>`, tagged `cogito-machine=<M>`, of `b2s`'s type, bootstrapped with the x64 bundle
> And reports `provisioning` then `done`, and reports machine M once `held` lists it

> Given machine M's server, running
> When harness A and then harness B are deployed on M
> Then both gateways are installed on `machine-<M>`, and no second server is made
> And B's deploy purges nothing of A's

> Given no server for machine M
> When harness A's `deploy` names M
> Then it fails "There is no server for machine M: the platform provisions it first." and nothing is made

> Given machine M holding harnesses A and B
> When A is removed
> Then A's gateway is purged and its key deleted, and `machine-<M>` stays

> Given machine M deprovisioned, its server gone
> When harness B's `remove` arrives
> Then B's key is deleted and the remove ends `gone`

> Given machine M's server, with harness A stopped and harness B running
> When M is stopped and then started
> Then the server is deallocated, then running, and only B's gateway runs (launcher contract 2.6)

> Given machine M's server, deallocated
> When harness B's `start` arrives
> Then it fails "machine-M is stopped: the platform starts it first."

> Given a `provision` of machine M whose server is already there and bootstrapped
> When it is carried out again
> Then nothing is made, and it ends `done`

> Given a server `machine-<M>` tagged `cogito-machine` with another id
> When machine M's work arrives
> Then nothing is done and it fails, naming the tag

> Given a harness assignment naming machine X, which `held` doesn't list
> When the supervisor takes it
> Then it fails "Machine X is not one this supervisor holds." and the provider is not called

> Given a `local` supervisor whose `held` lists machine L at its location
> When it starts
> Then it reports machine L by id before it has any harness

> Given a `local` supervisor
> When it is given `provision` of its machine
> Then it fails, saying its machine is never provisioned

> Given a platform answering `GET work` without `held` (before `1.12`)
> When the supervisor reads its work
> Then it reports no machine, and logs that the platform holds it no machine

> Given two harnesses on one machine and machine work on it
> When all three are given at once
> Then they run one at a time on that machine (unit, a recording cloud)

Phase 2:

> Given a supervisor of `aws` (`gcp`)
> When it provisions machine M, deploys harnesses A and B on it, stops and starts M, removes both and deprovisions M
> Then one instance (VM) `machine-<M>` exists throughout, stopped and started once, then terminated (deleted)

> Given a `gcp` `provision` whose first zone has no capacity
> When it is carried out
> Then the VM is made in the region's next zone, never outside it (ADR-0072)

## Scope Boundaries

- Adopting servers made before `1.12` (ADR-0079): their harnesses are deployed again.
- Deciding when a machine is made, stopped, started or removed: the platform's (cogito2 ADR-0574, ADR-0075).
- Moving a harness between machines; resizing a machine (cogito2 #313's scope).
- Renaming Setup or its launcher path.
- Setup's `2.6` itself: cogito2's.
- A server per harness kept as an option: there is one model.

## Design

### Protocol (`protocol/`)

`work-assignments.schema.json`:

```json
{
  "held": [ { "machine": "3f8e7d6c5b4a49388271605f4e3d2c1b", "location": "9a1b…" } ],
  "assignments": [ { "harness": "0f8e…", "machine": "3f8e…", "epoch": 3, "expires_at": "…", "action": "deploy",
                     "keep_data": false, "version": "1.4.0", "target": { "generation": 2, "run": "running" },
                     "runtime": "…", "bundles": [ … ], "custody": "cogito2" } ],
  "machines": [ { "machine": "3f8e…", "epoch": 1, "expires_at": "…", "action": "provision", "size": "b2s",
                  "version": "1.4.0", "bundles": [ … ] } ]
}
```

`machine-report.schema.json` and `machine-work-report.schema.json`: `machine` required, `location` / `harness` gone.
`machines.md`, `work.md`, `launcher.md`, `README.md` (version and history), `samples/` and `versions.json` follow.

### Contracts (`Cogito.Supervisor.Connection/ConnectionContracts.cs`)

- `WorkAssignment`: `string Machine` added; `Location`, `Size` removed.
- `MachineAssignment(string Machine, int Epoch, DateTimeOffset ExpiresAt, string Action, string? Maintenance,
  string? Size, string? Version, IReadOnlyList<WorkBundle>? Bundles)`; constants `Provision`, `Start`, `Stop`,
  `Update`, `Reboot`, `Maintain`, `Deprovision`; `Named` is `machine <id>`.
- `HeldMachine(string Machine, string Location)`; `WorkAssignments(…, IReadOnlyList<HeldMachine>? Held)`.
- `MachineReport` and `MachineWorkReport`: `Machine` in place of `Location` / `Harness`.
- The JSON context gains `HeldMachine`.

### Provider abstractions (`Cogito.Supervisor.Providers`)

- `Machine(string Id, string Location)`; `Key` is the id; `Of(MachineAssignment)` and `Of(WorkAssignment)` go
  (the host builds it from `held`).
- `IMachineProvider`: `MachinesAsync` removed; `StatusAsync(Machine, …)` kept; `ProvisionAsync`, `StartAsync`,
  `StopAsync`, `DeprovisionAsync` added; `ConfigureAsync` renamed `MaintainAsync`.
- `IMachineWorkReporter` gains `Machine Machine` and `ConfiguredEnvironment Environment`; `IWorkReporter` gains
  `Machine Machine` (its `Environment` resolved from it).
- `MachinePhases` gains `Provisioning`, `Starting`, `Stopping`, `Removing`.
- `MachineLocks` (new, shared): a `SemaphoreSlim` per machine id, `HoldingAsync(string machine, …)`, taken by every
  provider's actions, work and reads (R8), replacing each provider's per-harness `locks`.
- `Setup/CloudInit` unchanged; `VmBundles.Choose` takes `(string version, IReadOnlyList<WorkBundle>? bundles, string
  rid)` so that a `provision` and a `deploy` both use it.
- `Setup/SetupActions.DeployAsync`: the purge of another harness's connection goes (it is already per harness);
  `LauncherContract` is `2.6`.

### Host (`Cogito.Supervisor.Host`)

- `Machines/HeldMachines.cs` (new): the latest `held`, set by `WorkService.TakeAsync`; `WaitAsync` for the first;
  `Find(string machine)`.
- `Work/WorkService.cs`: `TakeAsync` sets `HeldMachines` first; `KeyOf` is `machine:<id>` for machine work;
  `CarryOutAsync` (both) resolves the machine and its environment through `HeldMachines` and the catalogue (R4),
  failing before the provider; `ActAsync` (machine) dispatches the seven actions; a machine-bound provider's lifecycle
  is refused here (R7).
- `Machines/MachineReportService.cs`: reads the machines `HeldMachines` lists, waiting for it at start.
- `Work/WorkReporter.cs`, `MachineWorkReporter.cs`: carry the `Machine` and environment.

### Providers

- `LocalProvider`: `StatusAsync` and the work take the `Machine` given; its lock is its one semaphore, as today.
- `AzureProvider` (phase 1): `NameOf(machine) = $"machine-{machine}"`, `MachineTag = "cogito-machine"`;
  `FindAsync(Machine)` by name, refused unless tagged so. `ProvisionAsync` = today's `MakeAsync` + `ReadyAsync`;
  `StartAsync` = `RunningAsync` + agent; `StopAsync` = `DeallocateAsync`; `DeprovisionAsync` = `DeleteAsync`.
  `DeployOnVmAsync` and `ReachAsync` find the server and fail when it is missing or not running; `StopOnVmAsync` and
  `LeaveAsync` no longer deallocate; `RemoveOnVmAsync` purges on a running server, and only forgets the key when there
  is none. `IAzureCloud.VmRequest` and `HarnessVm` carry `Machine` in place of `Harness`; `ArmAzureCloud` tags
  `cogito-machine`.
- `AwsProvider`, `SdkAwsCloud`, `IAwsCloud` (phase 2): as `azure`, `HarnessInstance` → `MachineInstance`, filters by
  `cogito-machine`; `StopAsync` is EC2's stop.
- `GcpProvider`, `GoogleGcpCloud`, `IGcpCloud`, `GcpZones` (phase 2): as `azure`, labels and network tag
  `cogito-machine`; `ProvisionAsync` keeps ADR-0072's zones in turn.
- `deploy/gcp/main.tf` (phase 2): `target_tags = ["cogito-machine"]`.

### End-to-end (`tests/Cogito.Supervisor.EndToEnd`)

- `StandIn/SupervisorRoutes.cs`, `HarnessRoutes.cs`, `StandInPlatform.cs`: `held`, machine lifecycle work, reports by
  machine; `SchemaCheck` checks against the `1.12` schemas.
- `Cogito.Supervisor.EndToEnd.Variant/EchoMachine.cs`: its machine is the id `held` gives at its location.

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| Correct spec 0313 and ADR-0580 to protocol `1.12` as ADR-0075, ADR-0076, ADR-0077 and ADR-0079 have it: machine lifecycle work (`provision`, `start`, `stop`, `deprovision`, `maintain`) ordered against harness work; `held` in `GET work`; harness assignments naming `machine` without `location` and `size`; a `provision` carrying the size and the current version's bundles; stopping a machine whose harnesses are all stopped, or that is disabled | cogitosystems/cogito2#313 ([comment](https://github.com/cogitosystems/cogito2/issues/313#issuecomment-7590872170)) | Done: closed 2026-12-14 |
| Setup speaks launcher contract `2.6`: `stop` disables a gateway's units, `start` and `restart` enable them (ADR-0078) | cogitosystems/cogito2#314 | Open: not needed for the release |
| Implement protocol `1.10` and `1.11` (cogitosystems/cogito2#306, #312) before `1.12` | cogitosystems/cogito2#306, #312 | Done |

## Implementation Plan

Each phase one session, green at its end; released after phase 2, with cogito2's `1.12`.

### Phase 1: the protocol, the host, `local`, `azure`

1. `protocol/`: schemas, samples, `work.md`, `machines.md`, `launcher.md` (`2.6`), `README.md`, `versions.json`;
   `Cogito.Supervisor.Protocol.Tests` (`SchemaTests`, `VersionsTests`) green.
2. `ConnectionContracts.cs` and its JSON context; `Cogito.Supervisor.Connection.Tests`.
3. `Cogito.Supervisor.Providers`: `Machine`, `IMachineProvider`, reporters, `MachinePhases`, `MachineLocks`,
   `VmBundles.Choose`, `SetupActions`; `aws` and `gcp` compile against them, failing the lifecycle with
   `WorkFailedException("…not yet: feature 0061 phase 2")`.
4. Host: `HeldMachines`, `WorkService`, `MachineReportService`, reporters; `Cogito.Supervisor.Host.Tests`.
5. `LocalProvider` and its tests.
6. `AzureProvider`, `IAzureCloud`, `ArmAzureCloud`, and `AzureProviderTests` rewritten to the scenarios above.
7. The stand-in platform and echo variant; `Cogito.Supervisor.EndToEnd` green.

### Phase 2: `aws`, `gcp`

1. `AwsProvider`, `IAwsCloud`, `SdkAwsCloud`, `AwsProviderTests`.
2. `GcpProvider`, `IGcpCloud`, `GoogleGcpCloud`, `GcpZones`, `GcpProviderTests`; `deploy/gcp/main.tf`.
3. `deploy/*/README.md`; this spec's index row to Complete.

## Testing Strategy

| Requirement | Layer | How |
|---|---|---|
| R1, R2 | Unit | `Cogito.Supervisor.Protocol.Tests`: samples against schemas, `versions.json` |
| R3, R4, R7, R8 | Unit | `Cogito.Supervisor.Host.Tests` (`WorkServiceTests`, `MachineReportServiceTests`, `HeldMachinesTests`) |
| R5, R6, R9 | Unit | `AzureProviderTests` over a recording `IAzureCloud` and launcher |
| R10, R3 end to end | End to end | `Cogito.Supervisor.EndToEnd` (`MachineTests`, `WorkTests`) against the stand-in platform |
| R11, R12 | Unit | `AwsProviderTests`, `GcpProviderTests` |
| Acceptance signals in a real cloud | Manual | After release: in each of `azure`, `aws`, `gcp`, deploy a supervisor; through the platform, add two harnesses of one account in its environment; check one `machine-<id>` server holding two gateways; stop one harness, then disable the machine and enable it; check the stopped harness stays stopped; remove both; check the server is deleted |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Release `1.12` with cogito2's phase 1 of spec 0313, together | Cameron | Done: from 0.2.7 |
| Before the release: archive each cloud harness that holds data to keep; after it, reinstall every supervisor, redeploy or restore each cloud harness, and delete each `harness-<id>` server | Cameron | Done |
| Redeploy each `gcp` supervisor's template (the firewall's network tag) | Cameron | Done |
| The manual check above, per cloud | Cameron | Done |

## Open Questions

None.

## Definition of Ready

| Item | |
|---|---|
| Narrative | Met |
| Independent | Deferred: both phases are built and tested against the stand-in platform alone, needing nothing of cogito2. The release waits for cogito2#313's phase 1 (as corrected) and #306, #312; cogito2#314 is not needed to release, only for a stopped gateway to stay stopped across boots (*Compatibility*) |
| Single session | Met: two phases, one session each (*Implementation Plan*) |
| Negotiable | Met: the outcome is in the requirements; the plan is a means |
| Testable | Met: *Testing Strategy*, with a manual procedure per cloud |
| Gherkin scenarios | Met: happy, sad and edge, per phase |
| Acceptance signals | Met |
| Test layers named | Met |
| Out of scope listed | Met |
| Design committed | Met: types, files, message shapes |
| Cross-repository work named | Met: cogito2#313 (comment), cogito2#314 |
| Compatibility surfaces | Met: the protocol (outright, ADR-0079), the launcher contract (additive), cloud resource names, the `gcp` template, the provider abstractions |
| Nothing unpublishable | Met: no secret, private host or customer named |
| Private dependencies named | Met: none added |
| ADRs | Met: ADR-0075 to ADR-0079 |
| Secrets | Met: none new; harness keys per harness, sealed per install (ADR-0056) |
| Access | Met: unchanged; a provider acts only on a server tagged as the machine's |
| Observability | Met: *Non-functional* |
| Failure modes | Met: *Non-functional*; each action safe to repeat |
| Non-development tasks | Met: with owners |
