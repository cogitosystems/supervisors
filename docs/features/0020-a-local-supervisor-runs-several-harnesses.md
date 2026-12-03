# Feature 0020: A local supervisor runs several harnesses on its machine

| Field  | Value |
|--------|-------|
| Status | In Progress |
| Issue  | #20   |
| ADRs   | ADR-0028, ADR-0029 |

## Narrative

> As someone running harnesses on a machine of my own with the `local` supervisor
> In order to use one machine's capacity for several harnesses, without a machine or a supervisor for each
> I want one `local` supervisor to deploy and run several harnesses on its machine

## Problem

`local` holds one harness: the machine's. That is decided in three places.

- **The platform** (cogito2) reads `local` as a kind that holds one harness, by its name (cogito2 ADR-0339): it
  refuses to place a second harness in a `local` environment, and refuses a `local` supervisor to an environment
  holding more (`409 urn:cogito2:supervisor:too-many-harnesses`). ADR-0012 has the supervisor report the behaviour
  (`holds_one_harness`), which the platform doesn't read yet.
- **Setup** (cogito2) names everything once per machine, because "a machine holds one harness" (cogito2 ADR-0281,
  which considered named instances and rejected them): one user and unit, one data folder, one sealed credential, one
  machine state (`/etc/cogito/gateway/setup.json`), and the gateway's fixed loopback ports. `status` describes the one
  gateway (`protocol/launcher.md` `1.0`). A second gateway would collide on all of it.
- **The provider** (here): `SetupActions.DeployAsync` purges a machine connected as another harness to deploy
  (decision 6, cogitosystems/cogito2#174), and every target acts on the machine's one gateway.

The host is ready: `WorkService` already carries out different harnesses' work concurrently. Installing a second
supervisor under another `--name` doesn't help: both drive the one launcher, so the second one's deploy purges the
first one's harness.

**Precedent.** cogito2's removed `process` provider (cogito2 ADR-0305) ran several gateways on one machine without
Setup: a folder per harness, and the gateway's listeners on free loopback ports. It is to return, privately, as `debug`
(cogitosystems/cogito2#259).

## Acceptance Signals

- On one machine, a person installs one `local` supervisor, creates two harnesses in its environment, and sees both
  reach `running`, each with its own `cogito-gateway-<harness>` service in `systemctl`.
- Stopping, updating or removing one leaves the other running, at its version.
- Removing a harness and keeping its data, then deploying it again, brings it back with its data, and asks the
  platform for no new key.
- Removing a harness without keeping its data leaves no folder of it on the machine.
- Setting the environment's `Capacity` to 2 makes the platform refuse a third harness; the supervisor is never asked.

## Architectural Fit

- **The protocol** (`protocol/`): the launcher contract `2.0` (ADR-0028) and enrolment without `holds_one_harness`
  (ADR-0029). Both are owned here (ADR-0010); cogito2's Setup and platform implement them.
- **The provider abstractions** (`Cogito.Supervisor.Providers`): `ProviderRegistration` loses `HoldsOneHarness`;
  `SetupActions` and `MachineStatus` (renamed `GatewayStatus`) act on one harness's gateway. `SetupActions` is shared
  with Setup-driven providers in forks (cogito2 ADR-0471), which name their harness the same way.
- **The client** (`Cogito.Supervisor.Connection`): `EnrollRequest`, `Connector` and the refusals lose the concept.
- **The provider `local`** (`Cogito.Supervisor.Providers.Local`): its registration, and its installer's test for a
  gateway still installed (ADR-0340).

## Decisions

| Decision | Choice | Record |
|---|---|---|
| How several gateways share one machine | Setup holds a gateway instance per harness, driven by the launcher | ADR-0028 |
| Existing `local` machines and environments | None exist (owner, 2026-12-03): a clean break, launcher `2.0`; a `1.0` machine is reinstalled | ADR-0028 |
| Ports | Setup chooses each instance's, free loopback ports; the supervisor never sees one | ADR-0028 |
| `holds_one_harness` | Removed from the protocol, the client, the registration and the platform | ADR-0029 |
| How many harnesses fit | The environment's `Capacity`, owner-set (cogito2 ADR-0316); a `local` environment is one machine | ADR-0029 |
| Kept data | A folder per harness; a removal honours `KeepData` for that harness alone; no deploy purges another | ADR-0028 |
| Actions on several harnesses | One action on the machine at a time, as now | ADR-0028 |
| Split | One spec, Blocked on cogito2 (owner, 2026-12-03), over promoting the contracts alone | — |

Weighed and rejected: `local` running gateways itself as `process` did (loses systemd, the per-gateway user and the
sealed credential, and makes `local` the private `debug`); a new kind beside `local`; a harness limit in the catalogue;
the supervisor refusing when the machine is short; per-harness or partially concurrent actions; `local` never deleting
data. See the ADRs.

## Compatibility

There is no `local` machine or environment in use (owner, 2026-12-03), so each break is taken outright (Principle 8),
and stated:

- **The launcher contract** goes `1.0` → `2.0`: every target but `check` takes `--harness <id>`, `status` answers for
  one harness's gateway (`gateway-status`, without `harness`), and the one-gateway layout is gone. A supervisor of this
  version needs a Setup of `2.0`; a machine set up by a `1.0` Setup is reinstalled.
- **The protocol**: enrolment loses `holds_one_harness`; `urn:cogito2:supervisor:too-many-harnesses` leaves
  `refusals.md`, `catalogue-and-preflight.md` and `enrolment-and-presence.md`. A platform that still sends it gets the
  answer to any unknown `409` problem type.
- **The provider registration** (ADR-0008): `ProviderRegistration.HoldsOneHarness` is removed. A fork that overrode it
  deletes the override.
- **The store and its key names, the command line and exit codes, provider kinds, package names**: unchanged.

## Requirements

### Functional

- **R1. Launcher contract `2.0`.** `protocol/launcher.md` and `protocol/schemas/gateway-status.schema.json` (replacing
  `machine-status`), with its sample, say:
  - every target but `check` takes `--harness <id>`, 32 hexadecimal digits, and acts on that harness's gateway alone;
    Setup refuses (`2`) a target without it, or with another form;
  - `status --harness <id>` prints `{"installed","key_source","connected","active"}` for that harness's gateway;
    `connected` is whether its data folder holds a connection;
  - each gateway has its own service (`cogito-gateway-<id>`), user, data folder (`/var/lib/cogito/gateway/<id>`),
    sealed credential and loopback ports, chosen by Setup and kept with the instance; versions under
    `/opt/cogito/gateway/<version>/` are shared;
  - `uninstall` removes the gateway and keeps its folder; `purge` removes both; neither touches another harness's;
  - while any gateway is installed, Setup's state is at `/etc/cogito/gateway/<id>/setup.json` for each;
  - Setup may assume one target runs at a time on a machine.
- **R2. `holds_one_harness` goes** (ADR-0029): from `enroll-request.schema.json`, its sample, `EnrollRequest`,
  `Connector`, `ProviderRegistration`, `LocalRegistration`, `enrolment-and-presence.md`; and
  `too-many-harnesses` from `refusals.md`, `catalogue-and-preflight.md`, `problem.schema.json`, `ConnectionClient` and
  the catalogue's outcome.
- **R3. `local` acts on the assignment's harness's gateway.** Every launcher run from `SetupActions` but `check` names
  the assignment's harness (`--harness <id:N>`), and every decision reads that harness's `status`.
- **R4. A deploy never touches another harness.** `SetupActions.DeployAsync` drops decision 6: a harness's gateway is
  installed with a new key when its own folder holds no connection, and upgraded (no key) when it does.
- **R5. A removal honours `KeepData`, for its harness alone.** Kept: `uninstall --harness`; its report says the data is
  kept until the harness is deployed again or removed without keeping it. Not kept: `purge --harness`.
- **R6. One action on the machine at a time.** `LocalProvider`'s one semaphore stays; bundles staged by
  `AssignmentBundles` are emptied after each install, as now.
- **R7. The installer keeps the launcher while any gateway is installed**: `Installer`'s test reads
  `/etc/cogito/gateway/*/setup.json` in place of `/etc/cogito/gateway/setup.json` (ADR-0340).

### Non-functional

- **Reliability** — every target stays convergent and safe to repeat, per harness. A host reboot restarts each
  gateway's own service. A download cut short fails that harness's deploy alone. A platform refusal of one harness's
  `connect` (exit `3`–`5`) fails that harness's work alone. Platform unreachable: as today.
- **Security** — no plaintext secret at rest: each gateway's store key is sealed in its own credential, under its own
  user. The supervisor still reaches root only through the launcher's one sudoers rule; `--harness` is validated as 32
  hexadecimal digits before it reaches Setup, and by Setup again. A connection key still goes to standard input alone.
  A harness's gateway can't read another's data (separate users). Data kept for a removed harness stays on the
  machine until its owner removes it again without keeping it.
- **Observability** — every log line about a launcher run names the harness; a failure names the harness, the target,
  the exit code and Setup's last line. A removal says whether the data was kept.

## Acceptance Criteria

R1 is checked by the protocol tests (schemas and samples); R3–R7 below.

**R3, R4 — deploy**

> Given a machine whose Setup holds harness A's gateway, running at 1.2.0
> When harness B is assigned to deploy at 1.2.0
> Then the launcher runs `status --harness B`, then `install --bundle … --key - --harness B` with B's new key
> And nothing is run with `--harness A`, and A is still running

> Given harness A's folder holds a connection from an earlier deploy, kept on removal
> When A is assigned to deploy at 1.3.0
> Then the launcher runs `install --bundle … --harness A` without `--key`, and no key is asked of the platform

> Given harness A's gateway runs at 1.2.0
> When A is assigned to deploy at 1.2.0 again
> Then only `status --harness A` runs, and A is reported running

> Given Setup refuses `install --harness B` with exit code 2
> When B's deploy runs
> Then B's work is reported failed with the code, its meaning and Setup's last line, naming harness B
> And A is not acted on

**R5 — removal**

> Given harnesses A and B are installed
> When A is assigned removal with `KeepData`
> Then the launcher runs `uninstall --harness A`, and the report says A's data is kept
> And B is not acted on

> Given harnesses A and B are installed
> When A is assigned removal without `KeepData`
> Then the launcher runs `purge --harness A`, and B is not acted on

> Given Setup's status says harness A's gateway holds nothing
> When A is assigned removal
> Then nothing but `status --harness A` runs, and A is reported gone

**R3 — service targets**

> Given harnesses A and B run
> When A is assigned to stop
> Then the launcher runs `stop --harness A`, and B is not acted on

> Given Setup's status says harness A's gateway is not installed
> When A is assigned to restart
> Then the work fails, saying the machine holds no gateway for harness A

**R6 — one at a time**

> Given A's install is under way
> When B is assigned to stop
> Then B's `stop` starts only once A's install has ended

**R2 — enrolment**

> Given a `local` supervisor
> When it enrolls
> Then its request carries `machine_bound: true`, no `holds_one_harness`, and validates against `enroll-request`

> Given the platform answers the catalogue with `409` and a problem type the supervisor doesn't know
> When the catalogue is sent
> Then it is handled as any other refusal of that status (not as `machine-taken`)

**R7 — the installer**

> Given `/etc/cogito/gateway/<id>/setup.json` exists for one harness
> When the supervisor is uninstalled
> Then the launcher is kept

> Given no `/etc/cogito/gateway/*/setup.json` exists
> When the supervisor is uninstalled
> Then the launcher is removed, as today

**Edge**

> Given an assignment whose harness is not a GUID
> When any action runs
> Then it fails before the launcher is run, naming the harness

## Scope Boundaries

Not in scope:

- **Setup's instances** (P2) and **the platform dropping one-harness** (P3): cogito2's, below.
- Per-harness or partially concurrent actions (ADR-0028: can follow additively).
- Reclaiming a removed harness's kept data other than by removing it again; listing a machine's gateways.
- A harness limit declared by the supervisor; the supervisor checking free memory or disk.
- The `debug` kind (private) and cloud providers, which already make a machine per harness. A fork's Setup-driven
  provider (cogito2 ADR-0471) gets `--harness` through `SetupActions`, unchanged otherwise.
- Migrating a `1.0` machine: it is reinstalled.

## Design

### Launcher `2.0` (`protocol/launcher.md`)

| Target | Options | |
|---|---|---|
| `status` | `--harness <id>` | That harness's gateway: `{"installed","key_source","connected","active"}` |
| `install` | `--harness <id>` `--bundle <path>` `[--key -]` | Installs its gateway; with `--key -`, connects it |
| `upgrade` | `--harness <id>` `--bundle <path>` | |
| `start`, `stop`, `restart` | `--harness <id>` | `cogito-gateway-<id>` |
| `uninstall` | `--harness <id>` | Keeps `/var/lib/cogito/gateway/<id>` |
| `purge` | `--harness <id>` | Removes it too |
| `check` | | The machine: unchanged |

`gateway-status.schema.json`: `installed` (string|null), `key_source` (string|null), `connected` (bool), `active`
(bool), all required. The contract's version line says `2.0`, and its README's table.

### Types

```csharp
// Cogito.Supervisor.Providers/Setup/GatewayStatus.cs (was MachineStatus.cs)
public sealed record GatewayStatus(string? Installed, string? KeySource, bool Connected, bool Active)
{
    public static GatewayStatus Nothing { get; }
    public string Description { get; }            // "no gateway", "a gateway at 1.2.0 not connected", "kept data, nothing installed", "1.2.0"
    public static GatewayStatus? Parse(IEnumerable<string> lines);
}

// SetupActions
public async Task<GatewayStatus> StatusAsync(string harness, CancellationToken ct);   // status --harness
public Task DeployAsync(IWorkReporter work, GatewayStatus status, CancellationToken ct);
// RunAsync(harness, target, options, stdin, timeout, ct) appends --harness <harness> to every target
```

`ProviderRegistration`: `HoldsOneHarness` removed; `Connector` record loses `HoldsOneHarness`; `EnrollRequest` loses
`HoldsOneHarness`. `ConnectionClient.TooManyHarnessesProblemType` removed; `CatalogueOutcome.MachineTaken` is
`machine-taken` alone.

### Deploy (R4)

```
status --harness H
  installed == version && connected      → leave as the target says (start/stop)
  connected                              → install|upgrade --bundle B --harness H        (no key)
  not connected                          → key = release(H); install --bundle B --key - --harness H
```

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| **P2.** Setup holds a gateway instance per harness, to launcher `2.0` (R1): its own service, user, data folder, sealed credential and ports; a cogito2 ADR superseding cogito2 ADR-0281; released in a gateway version | cogitosystems/cogito2#269 | Implemented (cogito2 ADR-0519 to ADR-0522), not yet released |
| **P3.** The platform drops one-harness: `ProviderKind.HoldsOneHarness`, its placement and adoption refusals, `urn:cogito2:supervisor:too-many-harnesses`; `Capacity` the only limit on a machine-bound environment; superseding the one-harness parts of cogito2 ADR-0339, ADR-0513 and ADR-0514 | cogitosystems/cogito2#270 | Implemented (cogito2 ADR-0523) |

The official `local` archive carries a Setup from a pinned gateway version (ADR-0020): `cogitosystems/releases` pins
one that speaks `2.0` once P2 is released.

## Implementation Plan

1. **Protocol (R1, R2).** `protocol/launcher.md` to `2.0`; `schemas/gateway-status.schema.json` and
   `samples/gateway-status.json` replacing `machine-status`; `README.md`'s tables;
   `enroll-request.schema.json`/sample, `problem.schema.json`, `refusals.md`, `catalogue-and-preflight.md`,
   `enrolment-and-presence.md` without `holds_one_harness`/`too-many-harnesses`. `Protocol.Tests`: `SchemaTests`,
   `MachineStatusTests` → `GatewayStatusTests`.
2. **Client (R2).** `ConnectionContracts.EnrollRequest`, `Connector`, `ConnectionClient` (constant and the two
   `409` matches), `ConnectionClient.Catalogue`; `ConnectionClientTests` (rows for `holds_one_harness` and
   `too-many-harnesses` go; a test that the field is absent).
3. **Registration (R2).** `ProviderRegistration.HoldsOneHarness` and `Connector` wiring; `LocalRegistration`;
   `LocalCheckTests`; `EndToEnd/EnrolmentTests` (asserts the field absent).
4. **Setup actions (R3–R5).** `MachineStatus` → `GatewayStatus`; `SetupActions`: `StatusAsync(harness)`, `RunAsync`
   appending `--harness`, `DeployAsync` without decision 6, `RemoveAsync` honouring `KeepData` per harness with the new
   report text, `RequireInstalled`'s message; `LocalProvider.ActAsync` passes `HarnessOf(work)` to the status, and
   validates it as a GUID first.
5. **Installer (R7).** `Installer.GatewayInstalled` → a test over `/etc/cogito/gateway/*/setup.json`;
   `IHostCommands` gains the enumeration it needs; `InstallerTests`.
6. **Tests (R3–R6).** `LocalProviderTests`: its fake launcher keyed by harness, holding several gateways; the
   scenarios above.
7. **Docs.** `src/Cogito.Supervisor.Local/README.md` (several harnesses; `Capacity`; kept data; reinstall from `1.0`);
   ADR-0012's *Superseded by*; the ADR index.

## Testing Strategy

| Scenario | Layer | |
|---|---|---|
| Launcher `2.0` schema and samples; enrolment without the field | Unit | `Protocol.Tests` |
| Enrolment body; unknown `409` handling | Unit | `Connection.Tests` |
| Deploy, removal, service targets, one at a time, invalid harness | Unit | `Providers.Local.Tests`, a fake launcher holding gateways by harness |
| The installer keeps or removes the launcher | Integration | `Providers.Local.Tests/Installation`, over a fake host |
| Enrolment as `local`, the field absent | End to end | `EndToEnd/EnrolmentTests`, against the stand-in platform |
| Two harnesses on one machine, each surviving the other's stop, update and removal | Manual | Below, once P2 and P3 are released |

**Manual procedure** (a Linux VM, systemd, a `local` archive carrying a `2.0` Setup, a platform with P3):

1. `sudo ./supervisor.sh install …`; wait for the environment to show the supervisor.
2. Create harnesses A and B in its environment. Both reach `running`; `systemctl list-units 'cogito-gateway-*'` shows
   two services; `/var/lib/cogito/gateway/` holds two folders.
3. Stop A: B stays active. Update A to another version: B's version is unchanged.
4. Remove A keeping its data: its folder stays, its service goes. Deploy A again: it comes back with its data, and the
   platform's log shows no key released for it.
5. Remove A without keeping its data: its folder goes; B still runs.
6. Set the environment's `Capacity` to 1 with B in it: creating another harness is refused by the platform.

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Open P2 and P3 in cogito2 | Owner | Done: cogitosystems/cogito2#269, cogitosystems/cogito2#270 |
| Pin a gateway version whose Setup speaks launcher `2.0` in `cogitosystems/releases` for the `local` archive | Owner | After P2 |
| Run the manual procedure | Owner | After implementation |

## Definition of Ready

| Item | | |
|---|---|---|
| Narrative | Met | |
| Independent | Met | cogitosystems/cogito2#269 and cogitosystems/cogito2#270 implemented; cogitosystems/cogito2#269's release is a non-development task |
| Single session | Met | Seven steps, mostly removals and one action class |
| Negotiable | Met | |
| Testable | Met | Automated, and a written manual procedure |
| Gherkin | Met | |
| Acceptance signals | Met | |
| Test layers | Met | |
| Out of scope | Met | |
| Design committed | Met | |
| Cross-repository work | Met | cogitosystems/cogito2#269, cogitosystems/cogito2#270 |
| Compatibility | Met | Breaks stated; none in use |
| Nothing unpublishable | Met | cogito2 cited by ADR and issue only |
| Private dependencies | Met | None added |
| ADRs | Met | ADR-0028, ADR-0029 |
| Secrets, access, observability, failure modes | Met | *Non-functional* |
| Non-development tasks | Met | |

## Open Questions

- None.

## Implementation Notes

- **The protocol (R1, R2).** The launcher contract `2.0` landed first, on its own (`protocol/launcher.md`,
  `gateway-status`), and cogito2's Setup checks itself against a copy of it. Enrolment's `holds_one_harness` and
  `too-many-harnesses` are gone from the pages, schemas and sample.
  - **Not in the spec: the protocol is `1.2`.** The versioning rules say nothing is removed within a major version.
    `README.md` records the removal as `1.2`, a stated exception taken outright (ADR-0029), rather than as a new major
    version under a new route prefix. It is harmless on the wire: a platform ignores the absent field, and the client
    treats the problem type as any unknown `409`.
- **`GatewayStatus`** replaces `MachineStatus`, without `Harness` and `Holds`. `Exists` (installed, or data kept) and
  `Description` are `[JsonIgnore]`, so they are never mistaken for wire fields.
- **`SetupActions`:**
  - `HarnessOf` now throws `WorkFailedException` for an id that isn't a GUID, naming it. It used to pass the id through.
    `LocalProvider.ActAsync` calls it before taking the semaphore, so nothing waits or runs for such an id. A GUID in
    any form reaches Setup as 32 hexadecimal digits.
  - `RunAsync(harness, target, options, stdin, timeout, ct)` appends `--harness <id>` last, as the acceptance criteria
    write it (`install --bundle … --key - --harness B`). Its failure reads "Setup's `<target>` for harness `<id>`
    exited with code …".
  - `RequireInstalled` asks for a gateway both installed and connected. Its failure reads "This machine holds no
    gateway for harness `<id>`: it holds `<description>` of it."
  - `RemoveAsync` acts on anything Setup holds of the harness (`Exists`), so kept data alone is purged by a removal
    that doesn't keep it. Kept or not, it logs the removal at Information, naming the harness.
- **`Launcher`** logs the harness that each run names (`none` for `check`), and so does a timeout's failure.
- **The installer (R7).** `IHostCommands.DirectoriesIn` lists the folders in `/etc/cogito/gateway`. The launcher is kept
  while any of them holds a `setup.json`. A `1.0` `setup.json` directly in `/etc/cogito/gateway`, or Setup's own
  `launcher.json` there, keeps nothing.
- **Tests.** `LocalProviderTests`' fake launcher holds `GatewayStatus` by harness, and refuses (`2`) a target without
  a valid `--harness`, as Setup does. Every acceptance criterion has a test, plus a test that a hyphenated GUID is named
  as 32 digits. `ConnectionClientTests` checks that a catalogue `409` of `too-many-harnesses` is now `Unreachable`, the
  answer to any `409` without a known type.

## References

- #20; ADR-0008, ADR-0010, ADR-0011, ADR-0012, ADR-0020, ADR-0028, ADR-0029
- cogito2 ADR-0254, ADR-0278, ADR-0281, ADR-0305, ADR-0316, ADR-0339, ADR-0340, ADR-0343, ADR-0471, ADR-0513,
  ADR-0514; cogitosystems/cogito2#174, cogitosystems/cogito2#259, cogitosystems/cogito2#269, cogitosystems/cogito2#270
