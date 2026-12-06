# Feature 0036: A supervisor keeps a harness's key while its archives need it, and deploys a restore reading it

| Field  | Value |
|--------|-------|
| Status | Ready |
| Issue  | #36   |
| ADRs   | ADR-0059 |

## Narrative

> As an owner whose harness's key is held by its supervisor's vault
> In order to restore that harness from an archive after it is removed
> I want the supervisor to keep its secret while an archive needs it, and to deploy a restored harness reading it

## Problem

cogitosystems/cogito2#174 (cogito2 ADR-0549) archives a harness under a key derived from its store key. Under
`supervisor` custody (protocol `1.7`, ADR-0047) a `remove` deletes the secret `harness-<id:N>` whatever `keep_data`
says (`AzureProvider.RemoveOnVmAsync` → `ForgetKeyAsync`; `AwsProvider.RemoveOnInstanceAsync` → `ForgetKeyAsync`), so
an archive of that harness can never be opened again. And a restored harness's `deploy` makes a fresh key
(`EnsureAsync`), which can't open the archive it restores.

## Grounding (2026-12-06)

What the code is today, against the issue:

- **The machine no longer reads a vault** (ADR-0056). The supervisor makes `harness-<id:N>` (`EnsureAsync`), reads it
  at each install (`ReadAsync`) and seals it to the machine (`install --store-key-sealed`). The issue's "a machine that
  cannot read it exits 2 naming the secret" (from cogito2 ADR-0549, which predates ADR-0056 here) becomes: **the
  supervisor** can't find `harness-<key_of:N>` and fails the work, naming it. No launcher change. Noted on
  cogitosystems/cogito2#174.
- **Both providers that hold keys** (`azure`, `aws`) name the secret by the harness in three places: ensure on deploy,
  read on install, delete on remove. `local` holds no keys (`ProviderRegistration.HoldsKeys` is false). The host
  refuses `supervisor` custody to it before the provider sees it (`WorkService.ActAsync`).
- **The assignment** is `WorkAssignment` (`Cogito.Supervisor.Connection/ConnectionContracts.cs`, snake_case on the
  wire). `custody` is on every assignment, not only `deploy`. Protocol `1.7`, launcher `2.4` (`protocol/versions.json`).
- **`aws`'s IAM** allows `secret:harness-*` in the account and region, whatever its tags, so a key its owner copies in
  by hand is readable. `azure`'s identity is *Key Vault Secrets Officer* on the whole vault (ADR-0046).

## Decisions

Recorded in ADR-0059, made 2026-12-06:

- **`key_of` is on every assignment of the harness**, as `custody` is. A harness's *key name* is `key_of ?? harness`
  for every action. Rejected: `key_of` on `deploy` only (a restored harness's removal would leave its key for good);
  the supervisor recording `key_of` in its store (a new stored key, holding state the platform already has).
- **A restore's key is checked before the machine is made.** If it's present, it is used as it is. If it's deleted
  but recoverable, the work fails (a deletion is deliberate). If it's absent, the work fails, saying to copy it in.
  Rejected: recovering it; checking only at `install`.
- **`key_of` without `supervisor` custody fails the work**, as does a malformed one. A removal would otherwise delete
  another harness's secret. Rejected: ignoring it.

## Acceptance Signals

- An owner removes an archived `azure` or `aws` harness. Its work report says its store key, `harness-<id:N>`, is
  kept, and the secret is still in the vault, enabled.
- An owner restores that archive as a new harness. Its deploy report names no new key ("Using harness H's store key,
  `harness-<H:N>`"), and its gateway opens the archive.
- A restore whose key is missing or deleted fails at once, with no VM or instance made, and the report says which
  secret, which vault, and what to do.

## Architectural Fit

- **The protocol** (`protocol/`): `1.8`, two properties on the work assignment.
- **The client library** (`Cogito.Supervisor.Connection`): `WorkAssignment` gains `KeepKey` and `KeyOf`.
- **The host** (`Cogito.Supervisor.Host`, `WorkService.ActAsync`): checks `key_of` beside `custody`, before any
  provider.
- **The provider abstractions** (`Cogito.Supervisor.Providers`): `SetupActions.KeyNameOf(work)`, the key name, for
  every provider that holds keys, a fork's included.
- **The providers that hold keys** (`azure`, `aws`): their key stores name the secret by key name, gain a check that
  never makes or recovers, and their removals honour `keep_key`.
- ADR-0059. Nothing in `local`, Setup, the launcher, the installer or the build.

## Compatibility

- **The protocol**: `1.7` → `1.8`, additive. A platform before `1.8` sends neither property: a supervisor reads
  `keep_key` as false and the key name as the harness, which is `1.7`'s behaviour. A supervisor before `1.8` ignores
  both: it would delete a kept key and make a new one for a restore. cogito2 ADR-0549 accepts that, because no
  `supervisor` harness is live and the key-holding supervisors (Cogito's) move to `1.8` together. `holds_keys` is
  unchanged: from `1.8` it means both are honoured. The launcher contract stays `2.4`.
- **The store and its key names**: unchanged. The vault's secrets are still `harness-<32 hex>`. A restored harness
  reads another's name, so two harnesses may share one secret.
- **The command line and exit codes**: unchanged.
- **Provider kinds**: unchanged.
- **A fork's provider that holds keys** must name its key by `SetupActions.KeyNameOf(work)` and honour
  `Assignment.KeepKey`. The host's checks apply to it unchanged. Its `HoldsKeys` claim now means both are honoured.
  This is said in `protocol/work.md` and in `ProviderRegistration.HoldsKeys`'s comment.

## Requirements

### Functional

- **R1. The assignment.** `WorkAssignment` gains `bool KeepKey = false` (`keep_key`) and `string? KeyOf = null`
  (`key_of`), after `Custody`. Absent reads as `false` and `null`.
- **R2. The host's check** (`WorkService.ActAsync`, after `custody`'s, before the provider is called):
  - `key_of` that isn't a GUID (32 hexadecimal digits, as `HarnessOf` reads one): the work fails, "The key_of '<value>'
    is not a harness id; nothing was done."
  - `key_of` that is a GUID, under a custody other than `supervisor`: the work fails, "Harness H's key_of names a key
    its supervisor holds, but its custody is cogito2; nothing was done."
  - Otherwise the work goes to the provider. `keep_key` is never checked.
- **R3. The key name.** `SetupActions.KeyNameOf(IWorkReporter work)` returns `KeyOf` as 32 lower-case hexadecimal
  digits, or `HarnessOf(work)` when `KeyOf` is absent or names the harness itself.
- **R4. A deploy under `supervisor` custody, its own key** (key name equals harness): unchanged. The key is kept,
  recovered or made (ADR-0047 step 1), then the machine.
- **R5. A deploy under `supervisor` custody, another's key** (key name differs), before the machine is found or made:
  - The secret `harness-<key name>` present (a version, enabled or not): reported in the `provisioning` phase, "Using
    harness H's store key, harness-K, in <vault>; none is made." Then on as R4 from the machine.
  - Deleted, still recoverable: the work fails, "Harness H's store key, harness-K, is deleted from <vault>: recover it
    to restore from it, and the platform's next attempt deploys." Nothing is recovered.
  - Absent: the work fails, "Harness H's store key, harness-K, is not in <vault>: copy it there under that name, and
    the platform's next attempt deploys."
  - `<vault>` is the Key Vault's address on `azure` (`keys.Vault`), and "Secrets Manager in <region>" on `aws`.
- **R6. The install.** `ReadAsync` reads `harness-<key name>`. It is sealed as before (ADR-0056). A secret gone between
  R5 and the read fails as it does today, naming it, but the message no longer promises "the next deploy makes it
  again" when the key name isn't the harness's own; it says "copy it there under that name".
- **R7. A removal**, after the machine is deleted or terminated, or found absent:
  - Without `keep_key`: `harness-<key name>` is deleted as today (Key Vault soft delete; Secrets Manager with 30 days'
    recovery), whatever `keep_data` and the custody.
  - With `keep_key`: nothing is deleted. The `gone` report ends ", and its store key, harness-K, is kept", and the log
    says so at `Information`.
  - On `azure`, `RevokeSecretAsync` runs on `harness-<key name>` either way.
- **R8. The protocol**, at `1.8`: `protocol/versions.json`; `protocol/README.md`'s version line and a `1.8` paragraph;
  `protocol/work.md`'s table (`keep_key`, `key_of`) and its custody section; `protocol/enrolment-and-presence.md`'s
  `holds_keys` (from `1.8` honours both); `protocol/schemas/work-assignments.schema.json` (`keep_key`: boolean;
  `key_of`: string or null, pattern `^[0-9a-fA-F]{32}$`); `protocol/samples/work-assignments.json` gains a second
  assignment, a `remove` with `keep_key: true` and `key_of`.

### Non-functional

- **Reliability**: every step is safe to repeat. A restore failed for its key is retried by the platform, as any failed
  work, and succeeds once the owner has put the secret back. A removal with `keep_key` repeated deletes nothing.
- **Security**: the key's value is still read only for an install, sealed, and never logged or reported. A
  malformed or misplaced `key_of` fails before anything is touched, so no assignment can make a supervisor delete a
  secret outside `harness-<32 hex>`, or one held for a `supervisor` harness, by way of a `cogito2` harness. Nothing is
  recovered that the owner deleted.
- **Observability**: deploy and removal reports name the secret (never its value): used, missing, deleted, kept or
  deleted. The log says the same at `Information`, with harness, key name and vault.

## Acceptance Criteria

```gherkin
Feature: A supervisor keeps a harness's key while its archives need it, and deploys a restore reading it

  Background:
    Given a supervisor whose provider holds keys (azure or aws), its vault V

  Scenario: A removal told to keep the key keeps it
    Given harness H, held by its supervisor, whose key harness-H is in V
    When the supervisor is assigned remove for H with keep_key
    Then H's machine is deleted
    And harness-H is still in V
    And the work report says harness-H is kept

  Scenario: A removal not told to keep the key deletes it
    Given harness H, held by its supervisor, whose key harness-H is in V
    When the supervisor is assigned remove for H without keep_key
    Then harness-H is deleted from V, recoverable for the vault's retention

  Scenario: A removal keeping its key and its data
    Given harness H, held by its supervisor
    When the supervisor is assigned remove for H with keep_key and keep_data
    Then harness-H is still in V

  Scenario: A restore reads the key it names and makes none
    Given harness-H is in V, and H has no machine
    When the supervisor is assigned deploy for H2 with custody supervisor and key_of H
    Then no secret harness-H2 is made
    And H2's machine is installed with harness-H's value, sealed to it
    And the work report says it uses harness-H

  Scenario: A restore whose key is absent fails before a machine is made
    Given V has no secret harness-H
    When the supervisor is assigned deploy for H2 with custody supervisor and key_of H
    Then the work fails, naming harness-H and V, and saying to copy it there
    And no machine is made for H2

  Scenario: A restore whose key was deleted is not recovered
    Given harness-H was deleted from V and is still recoverable
    When the supervisor is assigned deploy for H2 with custody supervisor and key_of H
    Then the work fails, naming harness-H and V, and saying to recover it
    And harness-H is still deleted
    And no machine is made for H2

  Scenario: A harness's own deleted key is still recovered
    Given harness-H was deleted from V and is still recoverable
    When the supervisor is assigned deploy for H with custody supervisor and no key_of
    Then harness-H is recovered and H's machine is installed with it

  Scenario: Removing a restored harness deletes the key it read
    Given H2 was deployed with key_of H
    When the supervisor is assigned remove for H2 with key_of H and without keep_key
    Then harness-H is deleted from V
    And no secret harness-H2 is looked for

  Scenario: Removing a restored harness whose key is still needed
    Given H2 was deployed with key_of H
    When the supervisor is assigned remove for H2 with key_of H and keep_key
    Then harness-H is still in V

  Scenario: key_of naming the harness itself is its own key
    When the supervisor is assigned deploy for H with custody supervisor and key_of H
    Then harness-H is kept, recovered or made as without key_of

  Scenario: key_of under cogito2 custody is refused
    When the supervisor is assigned remove for H with custody cogito2 and key_of H1
    Then the work fails, saying key_of names a supervisor-held key and H's custody is cogito2
    And nothing is deleted, and the provider is not called

  Scenario: A malformed key_of is refused
    When the supervisor is assigned deploy for H with custody supervisor and key_of "harness-x"
    Then the work fails, saying key_of is not a harness id
    And the provider is not called

  Scenario: A platform before 1.8 is served as before
    Given an assignment with neither keep_key nor key_of
    When the supervisor carries out a remove of a supervisor-held harness H
    Then harness-H is deleted, as in 1.7

  Scenario: A provider that holds no keys
    Given a local supervisor
    When it is assigned remove for H with keep_key under custody cogito2
    Then H is removed as before, keep_key changing nothing
```

## Scope Boundaries

- **No deletion of a kept key, ever, by the supervisor on its own.** No `forget_key` work. The owner deletes it
  (cogito2 ADR-0549).
- **No copying of a key between vaults**, and no reading a key in another vault, region or account. The owner copies
  it by hand, under the same name.
- **No change to `local`, Setup, the launcher contract, the installer, the templates or IAM.** `aws` already reads
  `harness-*`; `azure` already reads the whole vault.
- **No check that the restored key opens the archive.** The gateway finds out (cogitosystems/cogito2#174).
- **Not cogito2's side**: when to set `keep_key`, the archives' key names, or the owner's messages
  (cogitosystems/cogito2#174).

## Design

### Components

| Where | What |
|---|---|
| `src/Cogito.Supervisor.Connection/ConnectionContracts.cs` | `WorkAssignment` gains `KeepKey`, `KeyOf` (R1); its comment names protocol `1.8`, ADR-0059 |
| `src/Cogito.Supervisor.Host/Work/WorkService.cs` | `ActAsync`: the `key_of` check after the custody switch (R2) |
| `src/Cogito.Supervisor.Providers/Setup/SetupActions.cs` | `KeyNameOf(IWorkReporter)` (R3) |
| `src/Cogito.Supervisor.Providers/ProviderRegistration.cs` | `HoldsKeys`'s comment: honours `KeepKey` and `KeyNameOf` (Compatibility) |
| `src/Cogito.Supervisor.Providers.Azure/HarnessKeys.cs` | `IHarnessKeys` takes a key name (`key`, 32 hex) where it took a harness; gains `RequireAsync(string harness, string key, ct)` (R5): present returns, deleted or absent throws `WorkFailedException`; `ReadAsync`'s missing message by whether key is harness (R6) |
| `src/Cogito.Supervisor.Providers.Azure/AzureProvider.cs` | `DeployOnVmAsync`: `KeepKeyAsync` or `UseKeyAsync` by key name, before the VM (R4, R5); `RemoveOnVmAsync`/`ForgetKeyAsync`: by key name, skipped with `KeepKey`, revoke either way (R7) |
| `src/Cogito.Supervisor.Providers.Aws/SecretsManagerHarnessKeys.cs` | the same: key name, `RequireAsync` over `SecretState` (`Present`, `ScheduledForDeletion`, absent), `ReadAsync`'s message |
| `src/Cogito.Supervisor.Providers.Aws/AwsProvider.cs` | `DeployOnInstanceAsync`, `RemoveOnInstanceAsync`, `ForgetKeyAsync` as `azure`'s |
| `protocol/` | R8 |

### Flow

```
deploy H2 (custody supervisor, key_of H):
  host: custody ok, key_of a GUID under supervisor → provider
  provider: key = KeyNameOf = H ≠ H2 → RequireAsync(H2, H): present → "Using harness H2's store key, harness-H"
            → find/make machine → ready → status → installs? → ReadAsync(H) → seal → install
remove H2 (key_of H, keep_key):
  provider: delete machine → (azure) revoke on harness-H → keep_key → "…, and its store key, harness-H, is kept"
```

## Cross-Repository Work

| What cogito2 (or another repository) must do | Issue | Status |
|---|---|---|
| Send `keep_key` on `remove` and `key_of` on **every** assignment of a harness with a `KeyOf`, not only on `deploy`; correct "a machine that cannot read it exits 2" to the supervisor failing the work; move `shared/tests/protocol/` to `1.8` and make the test supervisor read both | cogitosystems/cogito2#174 (already its scope; commented 2026-12-06) | Ready there; spec 0174's R10 and components table to be reworded by #174 |

No new cogito2 issue: #174 already carries the platform's side, and the comment records the two changes.

## Implementation Plan

One session, in this order, each step building and its tests passing:

1. **The protocol** (R8): `versions.json` to `1.8`; `README.md`, `work.md`, `enrolment-and-presence.md`; the schema;
   the sample. `VersionsTests` and `SchemaTests` pass on the new sample.
2. **The assignment** (R1): `WorkAssignment.KeepKey`, `KeyOf`. `WireCasingTests`/`WorkClientTests` read `keep_key` and
   `key_of`, and their absence.
3. **The key name** (R3): `SetupActions.KeyNameOf`, with `SetupActionsTests`.
4. **The host's check** (R2): `WorkService.ActAsync`, with `WorkServiceTests` (malformed, under `cogito2`, absent
   custody, under `supervisor` passes, provider not called on failure).
5. **`azure`** (R4–R7): `IHarnessKeys` by key name and `RequireAsync`; `KeyVaultHarnessKeys`; `AzureProvider`'s deploy
   and removal; `FakeHarnessKeys` gains deleted and absent states; `AzureProviderTests`, `KeyVaultHarnessKeysTests`.
6. **`aws`** (R4–R7): `SecretsManagerHarnessKeys` and `AwsProvider` likewise; `FakeAwsCloud`'s secrets; `AwsProviderTests`.
7. **End to end**: the stand-in platform (`StandIn/SupervisorRoutes.cs`) passes `keep_key` and `key_of` through; one
   `WorkTests` scenario, `key_of` under `cogito2` custody failing the work.
8. **The comments**: `ProviderRegistration.HoldsKeys`; the R-numbers cited in the providers' comments name feature 0036.

## Testing Strategy

| Scenario | Layer | How |
|---|---|---|
| Removal keeps or deletes; with `keep_data`; restored harness removed with and without `keep_key` | Unit | `AzureProviderTests`, `AwsProviderTests`, over `FakeHarnessKeys` / `FakeAwsCloud`, asserting the secrets left and the `gone` report |
| Restore reads its key, makes none; absent; deleted not recovered; no machine made on failure | Unit | the same, asserting no `MakeAsync`/`RunInstances` call and the failure's message |
| Own deleted key recovered; `key_of` equal to the harness | Unit | the same |
| `RequireAsync` over Key Vault's present, soft-deleted and absent | Unit | `KeyVaultHarnessKeysTests`, over the SDK's mocked transport (`Sdk.cs`) |
| `key_of` under `cogito2`; malformed; platform before `1.8`; provider holding no keys | Unit | `WorkServiceTests`, with a recording provider |
| `key_of` under `cogito2` fails the work | End to end | `WorkTests` against the stand-in platform, the echo variant |
| Wire shape | Unit | `WorkClientTests`; `SchemaTests` and `VersionsTests` on the protocol |
| A real vault | Manual, optional | not needed: the SDK calls are the ones #31 and #10 already use (`GetPropertiesOfSecretVersions`, `GetDeletedSecret`, `DescribeSecret`). Covered by cogitosystems/cogito2#174's end to end once both sides are at `1.8` |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Tag a supervisors release at protocol `1.8` before cogitosystems/cogito2#174's phase 1, step 5 | Maintainer | Not started |

## Open Questions

None.

## Definition of Ready

| Item | | |
|---|---|---|
| Narrative | Met | |
| Independent | Met | Written against feature 0010 (Ready, earlier; its `aws` provider and ADR-0056's sealing are on `wip`), implemented after it. Nothing in cogito2 is needed to build or test it: both properties are optional, and the stand-in platform and fakes send them. cogitosystems/cogito2#174 depends on this, not the other way |
| Single session | Met | Eight steps, *Implementation Plan* |
| Negotiable | Met | |
| Testable | Met | Unit and end to end, *Testing Strategy* |
| Gherkin | Met | Happy (key kept, restore reads its key, restored harness removed), sad (key absent, key deleted, `key_of` under `cogito2`, malformed `key_of`), edge (`keep_data` with `keep_key`, own deleted key recovered, `key_of` naming itself, a platform before `1.8`, a provider holding no keys) |
| Acceptance signals | Met | |
| Test layers | Met | *Testing Strategy* |
| Out of scope | Met | Deleting kept keys, copying between vaults, `local`, Setup and the launcher, the templates and IAM, cogito2's side |
| Design committed | Met | *Design*, R1–R8 |
| Cross-repository work | Met | cogitosystems/cogito2#174, commented 2026-12-06 |
| Compatibility | Met | Protocol `1.8`, additive; key names unchanged, shared by a restore; a fork's key-holding provider |
| Nothing unpublishable | Met | |
| Private dependencies | Met | None added |
| ADRs | Met | ADR-0059 |
| Secrets | Met | The key's value is read only to seal at install (ADR-0056), never logged or reported; nothing new at rest |
| Access | Met | The platform's signed assignments alone; a malformed or misplaced `key_of` fails before anything is touched; no deleted key is recovered for a restore |
| Observability | Met | Reports and log name the secret used, missing, deleted, kept or deleted, never its value |
| Failure modes | Met | Vault unreachable (fails as today), key missing or deleted (fails before a machine, retried by the platform), key gone before install (fails naming it), a removal repeated (deletes nothing more) |
| Non-development tasks | Met | *Non-Development Tasks* |

## References

- #36; ADR-0046, ADR-0047, ADR-0053, ADR-0056, ADR-0059; feature 0031, feature 0010.
- cogitosystems/cogito2#174, cogito2 ADR-0549, cogito2 spec 0174; cogitosystems/cogito2#281 (cogito2 ADR-0543,
  ADR-0544).
