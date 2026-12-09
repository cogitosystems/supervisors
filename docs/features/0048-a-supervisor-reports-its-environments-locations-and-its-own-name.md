# Feature 0048: A supervisor reports its environments' locations and its own name (protocol 1.9)

| Field  | Value                                                         |
|--------|---------------------------------------------------------------|
| Status | Complete                                                      |
| Issue  | [#48](https://github.com/cogitosystems/supervisors/issues/48) |
| ADRs   | ADR-0064, ADR-0065, ADR-0066, ADR-0067                        |

## Narrative

> As the owner of an account running supervisors
> In order to have every supervisor serve the environment it is really in, and to add one the way I add a GitHub runner
> I want a supervisor to report where its environments are and what it is called, rather than being told both

## Problem

cogito2 identifies an environment by `(account, kind, key)`, and the key is a label from the supervisor's
configuration (`Catalogue:Environment`, `default` unless set; `Catalogue:Environments[].Key`). Nothing ties the label to
a place: a `local` supervisor on another machine declaring `default` takes over an environment whose harnesses run
elsewhere, redeploys them and cuts off the real gateways ("replaced"); two cloud supervisors declaring one key with
credentials for different scopes join one environment, and one is given work for machines it cannot see. cogito2 is
also moving to supervisors created when they enrol (cogitosystems/cogito2#300): nothing names one up front, and the
plan limit is checked at enrolment, so the supervisor must say what it is called and understand that refusal.

### Grounding (2026-12-09)

What the code does today, which the issue does not say:

- **On a cloud kind the key is the region.** `aws` and `azure` read the region from the catalogue key
  (`AwsProvider.RegionOf`, `AzureProvider` from `work.Assignment.Environment`), preflight each key as a region name,
  and write the region into what they make: the instance/VM tag `cogito-environment=<region>`, the network names
  `cogito-{group}-{region}` (aws) and `cogito-{region}` (azure), and their network tags.
- **The key names more than the catalogue.** A work assignment's `environment` and a machine assignment, machine report
  and machine work report's `environment` are all the catalogue key.
- **A cloud supervisor's scope is narrower than its account.** `azure` acts in one resource group (ADR-0031), `aws` only
  on what carries its group's tag (ADR-0050).
- **Identifiers known:** `azure` holds `Azure:Subscription` and `Azure:ResourceGroup`; `aws` calls `GetCallerIdentity`
  but keeps no account id; `local` reads only `/proc/sys/kernel/random/boot_id`, and nothing reads a machine id or a
  host name. `local`'s harnesses run only on Linux under systemd.
- **Refusals:** `Refusals.FromProblemType` maps an unknown `403` type to `Disabled`, so a plan-limit refusal is handled
  as *disabled* today, in *disabled*'s words.
- **Versioning:** the precedent for breaking version 1 is `1.2`, not `1.8` (which added only optional fields).
- **`local install --name`** names the systemd unit today.
- **The stand-in platform** hard-codes the environment `echo`; the e2e variant reports an environment machine though its
  kind is not machine-bound.

## Acceptance Signals

- A `local` supervisor's log says, at start, `Location 3f…c2 (this machine's id, app-specific)`, and
  `systemd-id128 machine-id --app-specific=63a1b00a387e49ad8f61bc9fe700976f` on the same machine prints the same.
- A cloud supervisor logs each environment's location beside its region (`westeurope: location 9a…01`).
- A second machine installed with the same command joins no other machine's environment: it makes its own.
- A supervisor appears in the web app under its host name, or the name its install or template gave it.
- A supervisor refused for the plan limit exits 3 saying *the account's plan allows no more supervisors*, and what to
  do.
- A configuration still carrying `Catalogue:Environment` or an environment's `Key` is refused at start, exit 2, naming
  what replaces it.

## Architectural Fit

- **Protocol** (`protocol/`): `1.9`, broken outright as `1.2` was (ADR-0066). `location` replaces `key` and
  `environment` everywhere an environment is named (ADR-0064); `name` at enrolment and `plan-limit` (ADR-0067).
- **Providers** (`Cogito.Supervisor.Providers`): `Locations`, the derivation under one published context (ADR-0065);
  `CatalogueOptions` loses keys, gains `Region` for a cloud kind; `IHarnessProvider` answers each environment's
  location and is given environments, not keys.
- **Host** (`Cogito.Supervisor.Host`): the catalogue, work and machine services name environments by location; the
  `--name` switch.
- **Connection** (`Cogito.Supervisor.Connection`): `EnrollRequest.Name`, `ConnectionOptions.Name`,
  `Refusal.PlanLimit`.
- **Each provider** derives its location: `local` from `/etc/machine-id`; `azure` from its subscription, resource group
  and region; `aws` from its account, group and region.
- **Deployments**: `SupervisorName` in the AWS and Azure templates; `--name`/`--unit` in `local`'s install.

## Compatibility

- **The protocol**: `1.9` removes `key` from the catalogue and `environment` from work and machine messages, and adds
  the required `location`, within version 1 (ADR-0066). A `1.9` supervisor needs a `1.9` platform, and the reverse.
  Allowed because nothing that depends on them is live. `name` and `plan-limit` are additive.
- **Configuration**: `Catalogue:Environment` goes; `Catalogue:Environments[].Key` becomes `.Region`. Either old setting
  is refused at start (exit 2), naming the new one. New: `Connection:Name`.
- **Command line**: the host gains `--name`. `local`'s `install`/`uninstall` `--name` now names the supervisor, and
  `--unit` the systemd unit (ADR-0067): an existing install script passes `--unit`. Exit codes unchanged (plan limit
  is 3, as `disabled`).
- **Stored data**: unchanged. No store key name holds the environment; what a cloud provider writes (tags, network
  names) keeps the region.
- **Provider kinds**: unchanged.
- **Forks**: `IHarnessProvider` gains a member and `TypesAsync` changes its parameter: a fork's provider (`hetzner`,
  `debug`) changes with it, and derives its location under `Locations` (a marker where its cloud has no scope id).
- **An existing supervisor** is reinstalled with its new configuration; its environment is re-keyed by the platform on
  first contact (cogitosystems/cogito2#299).

## Requirements

### Functional

1. **F1 Location in the catalogue.** Every environment in the catalogue carries `location`, 32 lower-case hexadecimal
   digits; `key` is gone. A supervisor declares a location at most once.
2. **F2 `local`'s location** is systemd's app-specific machine id of `/etc/machine-id` under the context
   `63a1b00a-387e-49ad-8f61-bc9fe700976f` (ADR-0065). A machine whose `/etc/machine-id` is missing, empty or not 32
   hexadecimal digits refuses to start, exit 2, saying so.
3. **F3 A cloud's location** is HMAC-SHA256 under the context over `azure/<subscription>/<resource group>/<region>` or
   `aws/<account>/<group>/<region>` (lower case), its first 16 bytes shaped as a v4 UUID. `aws` takes the account from
   `GetCallerIdentity`. Until it can be derived (the cloud unreachable), the catalogue is not sent and is tried again,
   as a failed `TypesAsync` is today.
4. **F4 Configuration.** A cloud kind lists `Catalogue:Environments[]` with `Region` (a slug, once in the list),
   `DisplayName`, `Tier`, `Sizes`; a machine-bound kind has no `Catalogue` settings. `Catalogue:Environment` or an
   environment's `Key` is refused, exit 2, naming what replaces it.
5. **F5 Work and machines by location.** A work assignment, machine assignment, machine report and machine work report
   name an environment by `location`. A provider maps a location it is given to the environment it declared; one it
   does not declare fails the work, saying the location is not one of this supervisor's.
6. **F6 Name at enrolment.** Enrolment carries `name`: `Connection:Name` (`--name`) when set, else the host name, cut
   to 64 characters, left out when empty.
7. **F7 `local install --name`/`--unit`.** `install --name <name>` writes `--name <name>` into the unit's `ExecStart`;
   `--unit <slug>` names the unit on `install` and `uninstall`, defaulting as `--name` did.
8. **F8 Templates.** `deploy/aws/supervisor.yaml` and `deploy/azure/main.bicep` take `SupervisorName`, defaulting to the
   stack's and the app's name, set as `Connection__Name`.
9. **F9 Plan limit.** A `403` `urn:cogito2:supervisor:plan-limit` at enrolment is `Refusal.PlanLimit`: the supervisor
   exits 3 or, with `--on-refusal wait`, waits and asks again, logging its own reason and remedy.
10. **F10 Protocol `1.9`** written down: pages, schemas, samples, `versions.json`, the README's history and why the
    rule was broken; the location's derivation and context in `catalogue-and-preflight.md`.

### Non-functional

- **Reliability.** A cloud unreachable at start delays the catalogue, not the supervisor: it retries with the existing
  backoff, and work for a location waits on the same derivation. A reboot derives the same location. The plan-limit
  refusal follows `--on-refusal`.
- **Security.** Neither the machine id nor an account or subscription id leaves the supervisor, only the HMAC. The
  location is a self-report that rules out mistakes, not a lie (Principle 3); the platform authorizes by identity.
- **Observability.** At start, each environment's location and what it was derived from (machine id, or the region and
  scope, never the raw ids beyond what the log already shows: the subscription and group are configuration); a work
  item for an unknown location; the plan-limit reason and remedy; a missing machine id, naming the file and the fix
  for a cloned image (`systemd-machine-id-setup` after removing `/etc/machine-id`).

## Acceptance Criteria

### F1–F3, F10 Location

```gherkin
Scenario: a local supervisor reports its machine's location
  Given a machine whose /etc/machine-id is "e4b1…"
  When the local supervisor reports its catalogue
  Then its one environment's location is systemd's app-specific id of "e4b1…" under 63a1b00a387e49ad8f61bc9fe700976f
  And it carries no key

Scenario: the same machine derives the same location after a reboot or reinstall of the supervisor
  Given a local supervisor that reported location L
  When it is uninstalled and installed again on the same OS installation
  Then it reports L

Scenario: a machine without a machine id cannot run local
  Given a machine whose /etc/machine-id is empty
  When the local supervisor starts
  Then it exits 2 saying /etc/machine-id is empty and how to make one

Scenario: an azure supervisor reports a location per region
  Given Azure:Subscription S, Azure:ResourceGroup G and environments in westeurope and northeurope
  When it reports its catalogue
  Then each environment's location is the HMAC of "azure/S/G/<region>" under the context, and they differ

Scenario: two aws groups in one account are two environments
  Given two aws supervisors in account A, of groups g1 and g2, both in eu-west-1
  When each reports its catalogue
  Then their locations differ

Scenario: two supervisors of one group share an environment
  Given two azure supervisors with the same subscription, resource group and region
  Then they report the same location

Scenario: the cloud cannot be reached at start
  Given an aws supervisor whose call to GetCallerIdentity fails
  When it would report its catalogue
  Then it reports none, logs why, and tries again after the backoff

Scenario: the samples and vectors agree with the derivation
  Given protocol/vectors/locations.json with a machine id and scopes and their locations
  Then Locations derives each, and systemd's own output is recorded for the machine id
```

### F4 Configuration

```gherkin
Scenario: an old cloud configuration is refused
  Given Catalogue:Environments:0:Key = "westeurope"
  When the supervisor starts
  Then it exits 2 saying Key is now Region

Scenario: an old machine-bound configuration is refused
  Given a local supervisor with Catalogue:Environment = "pi-2"
  When it starts
  Then it exits 2 saying the environment is its machine and is not configured

Scenario: a region listed twice is refused
  Given two environments with Region "eu-west-1"
  When the supervisor starts
  Then it exits 2 saying the region is listed twice
```

### F5 Work and machines

```gherkin
Scenario: work names its environment by location
  Given an azure supervisor declaring westeurope at location L
  When it is assigned a deploy at location L
  Then it makes the VM in westeurope, tagged cogito-environment=westeurope

Scenario: work for a location the supervisor does not declare
  When it is assigned a deploy at a location it does not declare
  Then the work fails saying the location is not one of this supervisor's

Scenario: a machine report names the environment machine by location
  Given a local supervisor at location L
  When it reports its machine
  Then the report names location L and no harness
```

### F6–F8 Name

```gherkin
Scenario: a supervisor enrols under its host name
  Given no Connection:Name and the host name "pi-kitchen"
  When it enrols
  Then the request's name is "pi-kitchen"

Scenario: --name wins
  When a supervisor started with --name "Edge 2" enrols
  Then the request's name is "Edge 2"

Scenario: a long host name is cut
  Given a host name of 80 characters
  Then the name sent is its first 64

Scenario: local's install names the supervisor and the unit apart
  When "supervisor.sh install --name 'Edge 2' --unit edge-2" runs
  Then the unit is cogito-edge-2.service and its ExecStart carries --name 'Edge 2'

Scenario: the unit's old flag
  When "supervisor.sh uninstall --name edge-2" runs
  Then it is refused, exit 2, saying the unit is named with --unit
```

### F9 Plan limit

```gherkin
Scenario: refused for the plan limit
  Given the platform answers enrolment 403 urn:cogito2:supervisor:plan-limit
  When the supervisor enrols
  Then it exits 3, logging that the plan allows no more supervisors and to remove one or change the plan, then use a new key

Scenario: waiting on the plan limit
  Given --on-refusal wait
  When enrolment is refused for the plan limit
  Then it waits RefusedRetry and enrols again

Scenario: an unknown 403 is still disabled
  Given a 403 with a problem type the supervisor does not know
  Then it is handled as disabled, as before
```

## Scope Boundaries

- **Not here:** the platform's side (matching environments by location, re-keying legacy ones, creating supervisors at
  enrolment, the plan check): cogitosystems/cogito2#299, #300. Environments outliving supervisors: cogito2#301.
- **Not here:** Windows's `MachineGuid` and macOS's `IOPlatformUUID` (ADR-0065: a fork's machine-bound kind derives
  its own); a marker in a scope without an id (no provider here needs one; Hetzner's is cogito2's).
- **Not here:** gateways reporting a machine id as a cross-check; *Reconnect*.
- **Not here:** renaming a supervisor after enrolment (the web app's); `name` is not re-sent.
- **Not here:** what a provider writes into its cloud: tags and network names keep the region.
- **Not here:** two `local` supervisors of one account on one machine: they report one location, and the platform
  decides (one environment, or `machine-taken`).

## Design

### Protocol (`protocol/`)

- `versions.json`: `{ "protocol": "1.9", "launcher": "2.5" }`. `README.md`: `1.9` in the history, stating the
  exception and why (ADR-0066).
- `catalogue-and-preflight.md`: `environments[].location` replaces `.key` (required, `^[0-9a-f]{32}$`, once in the
  catalogue; a machine-bound kind declares exactly one); a section *How a location is derived* with the context and
  both constructions (ADR-0065).
- `work.md`: an assignment's `location`. `machines.md`: exactly one of `location` and `harness`, its sample.
- `enrolment-and-presence.md`: `name` (optional, 1 to 64 characters). `refusals.md`: `plan-limit`, `403`, at enrolment,
  exit 3.
- Schemas: `catalogue`, `work-assignments` (assignment and machine), `machine-report`, `machine-work-report`,
  `enroll-request`. Samples: `catalogue.json`, `work-assignments.json`, `machine-report.json`, `enroll-request.json`.
- `vectors/locations.json`: a machine id with its app-specific id (checked against `systemd-id128` once, recorded), and
  an `aws` and an `azure` scope with theirs.

### `Cogito.Supervisor.Providers`

```csharp
public static class Locations
{
    public static readonly Guid Context = new("63a1b00a-387e-49ad-8f61-bc9fe700976f");
    public static string OfMachine(ReadOnlySpan<byte> machineId);   // systemd's sd_id128_get_machine_app_specific
    public static string OfScope(params string[] parts);            // HMAC-SHA256(Context, "a/b/c"), v4-shaped
    public static bool IsLocation(string? value);                   // ^[0-9a-f]{32}$
}

public sealed record ConfiguredEnvironment(string? Region, string? DisplayName, string? Tier, IReadOnlyList<ConfiguredSize> Sizes);
// CatalogueOptions.Read: machine-bound → one ConfiguredEnvironment(null, null, null, []); cloud → Region per environment;
// Catalogue:Environment or Environments[].Key → CatalogueException naming the replacement. DefaultKey goes.

public interface IHarnessProvider
{
    // … as today, and:
    // The location of an environment the configuration declares (ADR-0064, ADR-0065), the same every time.
    Task<string> LocationAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProviderType>> TypesAsync(ConfiguredEnvironment environment, CancellationToken cancellationToken);
}

public sealed record Machine(string? Location, string? Harness);    // OfEnvironment(location); Key "location:{…}"
```

A provider keeps its declared environments by location once derived (`EnvironmentLocations`, a small helper in
`Cogito.Supervisor.Providers`: derives all once, caches on success, `Find(location)` → `ConfiguredEnvironment?`).

### `Cogito.Supervisor.Connection`

- `EnrollRequest(…, string? Name)`; `ConnectionOptions.Name`; `ConnectionClient` sends `options.Name ??
  HostName()` cut to 64 (`ConnectionClient.NameOf`).
- `CatalogueEnvironmentBody(string Location, …)`; `WorkAssignment.Location`; `MachineAssignment(string? Location,
  string? Harness, …)`; `MachineReport`/`MachineWorkReport` the same.
- `Refusal.PlanLimit` in `Refusal.cs`, `FromProblemType("plan-limit")`, its `Reason` and `Remedy`, exit 3.

### `Cogito.Supervisor.Host`

- `SupervisorProgram`: `["--name"] = "Connection:Name"`.
- `CatalogueService`/`CatalogueSource`: for each configured environment, `LocationAsync` then `TypesAsync`; a failure of
  either is the existing retry; logs `{Region}: location {Location}` (or `machine: location {Location}`).
- `CatalogueComposer.Compose`: takes each environment's location (`DeclaredEnvironment`). `CatalogueSource` derives the
  locations once and refuses a duplicate or a malformed one (two regions cannot collide, but a provider is checked).
- `WorkService`, `MachineReportService`, `MachineReadSignal`, `MachineWorkReporter`: `Location` for `Environment`.

### Providers

- **`local`**: `LocalMachineId.Read()` reads `/etc/machine-id` (32 hex digits) → `Locations.OfMachine`;
  `LocalRegistration` drops the environment key; `LocalProvider` names its machine by location. `InstallCommand`:
  `--name` (the supervisor's, into `ExecStart`) and `--unit` (the unit's); `uninstall --unit`; `--name` on uninstall
  is refused naming `--unit`. `README.md`: the replacement-machine and second-machine passages rewritten.
- **`azure`**: `LocationAsync` = `Locations.OfScope("azure", subscription, resourceGroup, region)`, no call;
  `RegionOf(work)` finds the environment by `work.Assignment.Location`; preflight and registration read `Region`.
- **`aws`**: `IAwsCloud.AccountAsync` (`GetCallerIdentity`'s `Account`, cached); `LocationAsync` =
  `Locations.OfScope("aws", account, group, region)`; `Regions` from `Region`; `RegionOf` by location.
- `deploy/aws/appsettings.json`, `deploy/azure/appsettings.json`: `Region`. `supervisor.yaml`, `main.bicep`:
  `SupervisorName` → `Connection__Name`.

### End-to-end (`tests/Cogito.Supervisor.EndToEnd*`)

- The stand-in takes the location from the catalogue it is sent and names work and machine work by it; it can answer
  enrolment `plan-limit`; it records the enrolment's `name`.
- The echo variant derives its location as `Locations.OfScope("echo", "test")`, configured with `Region: echo`, and
  reports its environment machine by location.

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| Identify an environment by `(account, kind, location)`, re-key legacy ones on first contact, read `location` in work and machine messages | cogitosystems/cogito2#299 | Open |
| Create a supervisor at enrolment from a pending enrolment, take its `name`, refuse `plan-limit` | cogitosystems/cogito2#300 | Open |
| Update its test supervisor and `shared/tests/protocol/` to `1.9` | in #299 and #300's technical notes | Open |

Neither blocks this feature: the protocol is written here first, and tested against the stand-in. They must land
before a `1.9` supervisor meets the platform (ADR-0066).

## Implementation Plan

One session, two phases, a commit each.

**Phase 1: name and plan limit** (additive)

1. `protocol/`: `enroll-request` schema and sample `name`; `enrolment-and-presence.md`; `refusals.md` `plan-limit`.
2. `Connection`: `EnrollRequest.Name`, `ConnectionOptions.Name`, `ConnectionClient.NameOf`; `Refusal.PlanLimit`.
3. `Host`: `--name` switch. `Local`: `InstallCommand` `--name`/`--unit`, `SystemdUnit` `ExecStart`, install script
   and README; `InstallerTests` to `--unit`.
4. `deploy/`: `SupervisorName` in `supervisor.yaml`, `main.bicep`, and their READMEs.
5. Tests: `ConnectionClient` name (unit), `Refusal` (unit), `HeartbeatService` and `ReleasedStoreKey` on `plan-limit`
   (unit), `InstallCommandTests`, stand-in `plan-limit` and `name` (end to end).

**Phase 2: location** (`1.9`)

1. `Providers`: `Locations` with `vectors/locations.json`; `CatalogueOptions` (`Region`, refusals); `IHarnessProvider`
   `LocationAsync`, `TypesAsync(ConfiguredEnvironment)`; `EnvironmentLocations`; `Machine.Location`; composer.
2. `Connection` contracts and `ConnectionJsonContext`.
3. `Host`: `CatalogueService`, `WorkService`, machine services.
4. `local` (`LocalMachineId`), `azure`, `aws` (`AccountAsync`); deploy `appsettings.json`.
5. `protocol/`: the remaining schemas, samples, pages, `versions.json`, README history.
6. Stand-in and echo variant.
7. Tests: the 22 files that use keys, rewritten to regions and locations; new `LocationsTests`, `CatalogueOptions`
   refusals, provider location and unknown-location work.

## Testing Strategy

| Requirement | Layer | How |
|---|---|---|
| F1, F10 | Unit | `SchemaTests` validate every sample; `VersionsTests` check `1.9`; catalogue composition by location |
| F2 | Unit; Integration (Linux) | `LocationsTests` against `vectors/locations.json` (whose machine id's value was recorded from `systemd-id128`); `LocalMachineId` on a temporary file: valid, empty, malformed |
| F3 | Unit | `azure` and `aws` providers with fake clouds: per-region locations, two groups differ, `GetCallerIdentity` failing delays the catalogue |
| F4 | Unit | `CatalogueOptions.Read` refusals |
| F5 | Unit; End to end | providers map a location to a region, unknown location fails; e2e deploy, machine report and machine work by location against the stand-in |
| F6 | Unit; End to end | `ConnectionClient.NameOf`; stand-in records the name |
| F7 | Unit; Integration | `InstallCommandTests`; `InstallerTests` (container) with `--unit` |
| F8 | Manual | Deploy each template once with and without `SupervisorName`; the supervisor's enrolment name is as given. Procedure in each deploy README's checklist |
| F9 | Unit; End to end | `Refusals`, `HeartbeatService`, `ReleasedStoreKey`; e2e enrolment refused `plan-limit` exits 3 |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Record `systemd-id128 machine-id --app-specific=63a1b00a387e49ad8f61bc9fe700976f` for the vector's machine id on a Linux machine | Implementer | Open |
| Reinstall any test supervisor with `Region` and `--unit` (nothing live) | Owner | Open |
| Deploy the AWS and Azure templates once to check `SupervisorName` (F8) | Owner | Open |

## Open Questions

- Hetzner's scope id or marker: cogito2's, in its fork (ADR-0065).
- Whether two `local` supervisors of one account on one machine share an environment or the second is refused is the
  platform's (cogitosystems/cogito2#299).

## References

- Issue #48; epic #11.
- ADR-0064, ADR-0065, ADR-0066, ADR-0067; ADR-0011, ADR-0031, ADR-0043, ADR-0044, ADR-0050.
- cogitosystems/cogito2#299, #300, #301, #291.

## Definition of Ready

| Item | | |
|---|---|---|
| Narrative | Met | |
| Independent | Met | cogitosystems/cogito2#299 and #300 consume it and do not block it: tested against the stand-in |
| Single session | Met | Two phases, a commit each; phase 2 is wide but mechanical |
| Negotiable | Met | |
| Testable | Met | Unit, integration and end to end; F8 by a written manual check |
| Gherkin | Met | |
| Acceptance signals | Met | |
| Test layers | Met | |
| Out of scope | Met | |
| Design committed | Met | |
| Cross-repository work | Met | cogitosystems/cogito2#299, #300; no new issue |
| Compatibility | Met | Protocol `1.9` breaks version 1 outright (ADR-0066); configuration refused with its replacement; `--name`/`--unit`; stored data unchanged |
| Nothing unpublishable | Met | The context UUID is public by design |
| Private dependencies | Met | None added |
| ADRs | Met | ADR-0064 to ADR-0067 |
| Secrets | Met | Raw machine, account and subscription ids are hashed before they leave; no new secret |
| Access | Met | Unchanged: signed requests; the location informs, it does not authorize |
| Observability | Met | |
| Failure modes | Met | Cloud unreachable delays the catalogue; missing machine id exits 2; unknown location fails the work; plan limit exits 3 or waits |
| Non-development tasks | Met | Listed with owners |
