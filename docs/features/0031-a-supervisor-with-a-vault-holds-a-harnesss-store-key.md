# Feature 0031: A supervisor with a vault holds a harness's store key when its owner chooses

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #31   |
| ADRs   | ADR-0046, ADR-0047 |

## Narrative

> As the owner of a harness in an Azure environment
> In order that my harness's store key can be held by my supervisor's vault rather than by Cogito², when I choose that
> I want a supervisor with a vault to make the key, give the harness's machine access to it alone, and install the
> gateway with it

## Problem

cogitosystems/cogito2#281 (its feature 0281, cogito2 ADR-0543, ADR-0544, Ready, not built) lets an owner choose a
harness's key custody at its creation: `cogito2` (the default: the platform holds the key) or `supervisor` (the
supervisor's vault holds it, and the platform never does), offered only where the environment holds keys. The
platform's side and the gateway's (Setup's `install --key-source keyvault|secretsmanager --key-source-uri …`, the
gateway reading as the machine's identity alone, never creating the key) are specified there. The supervisor's side is
here: report whether it holds keys, take the assignment's `custody`, make the key and the machine's identity, name them
to Setup, and delete the key with the harness.

### What the code does today

- **Enrolment** (`EnrollRequest`, `ConnectionClient`) reports `provider`, `machine_bound` (from
  `ProviderRegistration.MachineBound`), `build`, `key_source`, `key_protection`. Protocol `1.6`, launcher `2.3`
  (`protocol/versions.json`).
- **`WorkAssignment`** carries `harness`, `epoch`, `action`, `keep_data`, `version`, `target`, `runtime`, `bundles`,
  `environment`, `size`. No custody.
- **`SetupActions.DeployAsync`** runs `install --harness <id> --bundle <path> --key -` (or without `--key` when the
  data folder holds a connection), and never names a key source: Setup's default (cogito2 ADR-0541).
- **The `azure` provider** (feature 0009) makes a VM per harness in the one resource group it is given (ADR-0031),
  through ARM (`ArmAzureCloud.CreateAsync`), **with no managed identity**; drives Setup through managed Run Command
  (`RunCommandLauncher`, whose arguments match `^[A-Za-z0-9._/:=@+-]+$`, which a vault secret's URI does). Remove deletes
  the VM whatever `keep_data` says. Any supervisor of the environment may act on any of its harnesses: a VM is found by
  name in the group, so the environment's supervisors share the group.
- **An Azure supervisor's store** may be a Key Vault (`Store=keyvault`, ADR-0035), its own: one per supervisor. The
  template (`deploy/azure/main.bicep`, ADR-0033) makes it, with *Key Vault Secrets Officer* for the supervisor's
  identity. `KeyVaultSecretsStore` reads **every** secret in the vault at start. The identity is *Contributor* on the
  harnesses' group (`harness-group.bicep`), which cannot assign roles.
- **No `aws` provider yet** (#10, open).

## How refinement got here

The issue had the key in "the supervisor's own vault". Any supervisor of an `azure` environment may act on any of its
harnesses, so a key in one supervisor's vault couldn't be reached by another. The developer set one vault per
organization, chosen by its installer, for every supervisor's store and every harness's key; no `azure` supervisor has
been deployed, so the store's key names can change.

## Decisions

- **D1** One vault, chosen by whoever installs an organization's `azure` supervisors, holds their stores and their
  harnesses' keys; `azure` reports `holds_keys` from its variant (ADR-0046). *Weighed:* each supervisor's own vault;
  a harness-key vault beside each store; `holds_keys` from the configuration.
- **D2** Each supervisor's entries are `<StoreName>-<entry>`, `StoreName` a required setting with `Store=keyvault`
  that the template's `name` sets; a store reads only its own (ADR-0046). *Weighed:* the identity's `oid`; the
  supervisor's id.
- **D3** The harness VM reads its key as its **system-assigned identity**, granted *Key Vault Secrets User* on its
  secret alone (ADR-0047). *Weighed:* a user-assigned identity per harness.
- **D4** `azure` requires `Store=keyvault`; any other store is refused at start, exit 1 (ADR-0046). *Weighed:*
  `holds_keys` only with a vault store.
- **D5** A removal deletes the secret and its grants with the VM, **whatever `keep_data` says**; soft delete keeps it
  90 days (ADR-0047). *Weighed:* deleting only without `keep_data`, as the issue said.
- **D6** The provider finds the vault's resource id **by name in `Azure:Subscription`**, the template granting *Reader*
  on it; a vault elsewhere is refused at preflight. *Weighed:* a setting `Azure:Vault`.

## Acceptance Signals

- An owner deploys two `azure` supervisors with the template, the second given the first's vault: both run, the vault
  lists `eu-1-supervisor-private-key` and `eu-2-supervisor-private-key`, and each supervisor's preflight passes
  `azure-vault`.
- In the web app the environment offers "Its supervisor's vault" when adding a harness. A harness added with it starts;
  the vault holds `harness-<id>`, whose *Access control* lists only the harness's VM as *Key Vault Secrets User*; Setup's
  `status` on the VM says `"key_source":"keyvault"`; the platform shows no key for it.
- The second supervisor removes that harness: the VM, the grant and the secret are gone; the secret is listed among the
  vault's deleted secrets.
- A harness added with Cogito² custody in the same environment installs as before, naming no key source.

## Architectural Fit

- **The host** (`Cogito.Supervisor.Host`): `WorkService` refuses a `custody` the provider can't meet before acting;
  enrolment reports `holds_keys` from the registration, through `Connector`.
- **The provider abstractions** (`Cogito.Supervisor.Providers`): `ProviderRegistration.HoldsKeys`; `SetupActions`
  takes a key source for `install`.
- **The client library** (`Cogito.Supervisor.Connection`): `EnrollRequest.HoldsKeys`, `WorkAssignment.Custody`.
- **The store** (`Cogito.Supervisor.Secrets`, `.Secrets.Azure`): `StoreOptions.StoreName`, `KeyVaultSecretsStore`'s
  prefix.
- **The `azure` provider**: the key, the VM's identity, the grant, the removal, the `azure-vault` check; the template.
- **The protocol**: `1.7`, launcher `2.4` (ADR-0047, ADR-0042).
- ADR-0046, ADR-0047; ADR-0012 (`machine_bound`, which `holds_keys` follows), ADR-0031, ADR-0033, ADR-0035.

## Compatibility

- **The protocol, `1.6` to `1.7`** (additive): enrolment's `holds_keys`, the assignment's `custody`. A platform before
  cogito2 feature 0281 ignores `holds_keys` and sends no `custody`, read as `cogito2`: every harness is as today.
- **The launcher contract, `2.3` to `2.4`** (additive): `install`'s `--key-source`, `--key-source-uri`,
  `--key-source-identity`; `status`'s `key_source` gains `keyvault`, `secretsmanager`. Only a `supervisor` harness
  passes them; a Setup before `2.4` refuses them (exit 2) and the work fails saying so.
- **The store's key names in a vault change** (ADR-0046): `<StoreName>-<entry>`. No `azure` supervisor has been
  deployed; the file store is unchanged.
- **Settings**: `StoreName` (`--store-name`) new, required with `Store=keyvault`; an `azure` supervisor with another
  store now exits 1 at start.
- **The template**: `name` required; `vault` new (optional).
- **Kinds**: `azure` reports `holds_keys`; `local` doesn't.

## Requirements

### Functional

- **R1 — `holds_keys`.** `ProviderRegistration.HoldsKeys` (virtual, `false`); `AzureRegistration` overrides it `true`.
  `Connector.HoldsKeys` carries it; `EnrollRequest.HoldsKeys` (`holds_keys`, left out when not `true`).
- **R2 — `custody`.** `WorkAssignment.Custody` (`custody`; `cogito2`, `supervisor`, absent read as `cogito2`).
  `WorkService` fails a harness's work before acting, with `failed` and the message, when `custody` is `supervisor` and
  the registration doesn't hold keys ("This supervisor's provider, local, holds no keys: it can't hold harness <id>'s."),
  or `custody` is another value ("This supervisor does not know the custody '<value>'.").
- **R3 — `StoreName`.** `StoreOptions` reads `StoreName` (`--store-name`) with `Store=keyvault`: required, 1 to 24
  lower-case letters, digits and single hyphens, not `harness`; otherwise `StoreKeyException` naming it (exit 2, as a
  bad `StoreUri`). `KeyVaultSecretsStore` opens with it: lists and reads only secrets named `<StoreName>-…`, holds them
  under the entry's name, and writes and deletes `<StoreName>-<entry>`.
- **R4 — `azure` needs a vault store.** `AzureRegistration.Validate` refuses a `Store` that isn't `keyvault`
  (`ProviderOptionsException`, exit 1): "The azure supervisor keeps its store and its harnesses' keys in a Key Vault: set
  Store=keyvault, StoreUri and StoreName (ADR-0046)."
- **R5 — The vault.** `AzureRegistration.Create` gives the provider the store's vault (`StoreOptions.Resolve`).
  `IAzureCloud.FindVaultAsync(name)` finds the `Microsoft.KeyVault/vaults` resource of that name in
  `Azure:Subscription`; its id scopes every grant. Found once and held.
- **R6 — The key.** On a deploy with `custody: supervisor`, before the VM: `IKeyVault.EnsureHarnessKeyAsync(harness)`.
  An enabled secret `harness-<id:N>` is kept as it is; a soft-deleted one is recovered; otherwise 32 bytes from
  `RandomNumberGenerator`, base64, are set, tagged `cogito-harness=<id:N>`, with content type `application/octet-stream;base64`.
  The value is never logged, reported or held after the set. The provider reports `provisioning` "Keeping harness <id>'s
  store key in <vault>."
- **R7 — The VM's identity.** `VmRequest` gains `SystemAssignedIdentity` (true); `CreateAsync` makes the VM with
  `identity: SystemAssigned`. `HarnessVm` gains `PrincipalId`. A VM found without one is given one
  (`IAzureCloud.EnsureIdentityAsync`) before the grant.
- **R8 — The grant.** `IAzureCloud.GrantSecretAsync(vault, secret, principal)`: a role assignment of *Key Vault Secrets
  User* (`4633458b-17de-408a-b874-0445c86b69e6`) at the secret's scope, named `guid(scope, principal, role)`, so making
  it again is a no-op; then every assignment of that role at that scope to another principal is deleted.
- **R9 — The install.** `SetupActions.DeployAsync` takes a `KeySource?` (`keyvault`, its URI); every `install` it runs
  (not `upgrade`) adds `--key-source keyvault --key-source-uri https://<vault>.vault.azure.net/secrets/harness-<id:N>`.
  Custody `cogito2` passes none, exactly as today. An `install` exit 2 whose output says the options are unknown fails
  the work: "Setup <version> predates launcher 2.4, which a supervisor-held key needs: make a newer release current."
- **R10 — The removal.** After the VM is deleted (or when there is none): every assignment at the secret's scope is
  deleted, then the secret; each already gone is not an error. Whatever `keep_data`, whatever `custody`. The `gone`
  report adds ", and its store key" when a secret was deleted.
- **R11 — Preflight `azure-vault`.** Passes when the vault is found in the subscription and the identity's permissions
  on it include the data actions `Microsoft.KeyVault/vaults/secrets/getSecret/action`, `…/setSecret/action`,
  `…/delete` and `…/recover/action`, and the actions `Microsoft.Authorization/roleAssignments/write` and `/delete`; otherwise fails naming what is missing and the template
  that grants it.
- **R12 — The template.** `main.bicep`: `name` required (the `StoreName`, and the prefix of the supervisor's
  resources); `vault` optional, an existing vault's resource id in the subscription, made as today when empty;
  `StoreName` set on the app. A module scoped to the vault's group grants the identity *Key Vault Secrets Officer*,
  *Reader*, and *Role Based Access Control Administrator* with the condition that it assigns and deletes only *Key Vault
  Secrets User*. `deploy/azure/README.md` says how a second supervisor shares the first's vault.
- **R13 — The protocol documents.** `protocol/versions.json` `{ "protocol": "1.7", "launcher": "2.4" }`;
  `enrolment-and-presence.md` (`holds_keys`), `work.md` (`custody`), `catalogue-and-preflight.md` (the kind refusal
  naming `holds_keys`), `launcher.md` (`2.4`); schemas `enroll-request`, `work-assignments`, `gateway-status`; samples.

### Non-functional

- **Reliability** — Every step of a deploy is safe to repeat, by this supervisor or another of the environment: the key
  is never overwritten, the grant is named deterministically. A grant not yet effective fails the `install` (exit 2);
  the work fails with Setup's message and the platform's next attempt installs. A removal cut short is finished by the
  next. The vault unreachable fails the work, naming it.
- **Security** — No harness key on the platform, the supervisor's disk or the VM's disk; it is made in memory and set
  once. The VM's identity reads its own secret alone; the supervisor may grant only *Key Vault Secrets User*. Supervisors
  sharing a vault can read each other's entries (ADR-0046: no reach the group doesn't give).
- **Observability** — Logged at Information: the key kept or made (secret name, never value), the grant made or
  removed (principal), the secret deleted. Work reports say each step. Preflight says what the identity lacks.

## Acceptance Criteria

```gherkin
Feature: A supervisor with a vault holds a harness's store key when its owner chooses

  # R1
  Scenario: An azure supervisor reports that it holds keys
    When an azure supervisor enrols
    Then its enrolment carries holds_keys true

  Scenario: A local supervisor doesn't
    When a local supervisor enrols
    Then its enrolment carries no holds_keys

  # R2
  Scenario: A supervisor that holds no keys refuses supervisor custody
    Given a local supervisor
    When it is assigned deploy of harness H with custody "supervisor"
    Then it reports failed "This supervisor's provider, local, holds no keys: it can't hold harness H's."
    And nothing is run on its machine

  Scenario: An unknown custody is refused
    When an azure supervisor is assigned deploy with custody "owner"
    Then it reports failed naming the custody, and nothing is made

  Scenario: No custody is Cogito²'s
    When an azure supervisor is assigned deploy with no custody
    Then its VM is made, no secret is made, and Setup's install names no key source

  # R3
  Scenario: Two supervisors share a vault
    Given a vault holding eu-1-supervisor-private-key and harness-H
    When a supervisor with StoreName eu-2 opens its store there
    Then it reads no entry, and writes eu-2-supervisor-private-key

  Scenario: A vault store needs a StoreName
    When a supervisor starts with Store=keyvault and no StoreName
    Then it exits 2 naming StoreName

  Scenario: harness is not a StoreName
    When a supervisor starts with StoreName "harness"
    Then it exits 2 naming StoreName

  # R4
  Scenario: An azure supervisor with a file store doesn't start
    When an azure supervisor starts with Store unset
    Then it exits 1 saying it keeps its store and its harnesses' keys in a Key Vault

  # R6–R9
  Scenario: A supervisor-held harness is deployed
    Given no secret harness-H and no VM for H
    When an azure supervisor is assigned deploy of H with custody "supervisor"
    Then the secret harness-H holds the base64 of 32 bytes
    And the VM harness-H is made with a system-assigned identity
    And that identity alone is Key Vault Secrets User on harness-H
    And Setup's install runs with "--key-source keyvault --key-source-uri https://<vault>.vault.azure.net/secrets/harness-H"
    And no log line or report holds the key

  Scenario: A key already there is kept
    Given the secret harness-H
    When an azure supervisor is assigned deploy of H with custody "supervisor"
    Then harness-H has no new version

  Scenario: A soft-deleted key is recovered
    Given the secret harness-H deleted and recoverable
    When an azure supervisor is assigned deploy of H with custody "supervisor"
    Then harness-H is recovered, and no new value is set

  Scenario: A VM made again is granted, and its predecessor is not
    Given harness-H granted to principal P1
    And H's VM was deleted after a failed bootstrap
    When the deploy makes the VM again, with principal P2
    Then harness-H is granted to P2 and not to P1

  Scenario: A grant not yet effective
    Given Setup's install exits 2 saying the secret can't be read
    When the deploy runs
    Then it reports failed with Setup's message
    And the next attempt keeps the key and grant, and installs

  Scenario: An upgrade names no source
    Given H installed with key source keyvault
    When an azure supervisor is assigned update of H to a new version
    Then Setup's upgrade runs without --key-source

  Scenario: A Setup before launcher 2.4
    Given the current release's Setup doesn't know --key-source keyvault
    When an azure supervisor is assigned deploy of H with custody "supervisor"
    Then it reports failed saying Setup predates launcher 2.4

  # R10
  Scenario: A removal deletes the key, whatever keep_data says
    Given H's VM, the secret harness-H and its grant
    When an azure supervisor is assigned remove of H with keep_data true
    Then the VM, the grant and the secret are deleted
    And it reports gone, "and its store key"

  Scenario: A removal with no key
    Given H's VM and no secret harness-H
    When an azure supervisor is assigned remove of H
    Then the VM is deleted and it reports gone

  # R11
  Scenario: Preflight says what the identity lacks on the vault
    Given the identity is Key Vault Secrets Officer on the vault and may not assign roles
    When the supervisor runs its preflight
    Then azure-vault fails naming Microsoft.Authorization/roleAssignments/write

  Scenario: A vault in another subscription
    Given StoreUri names a vault not in Azure:Subscription
    When the supervisor runs its preflight
    Then azure-vault fails saying the vault isn't in the subscription
```

## Scope Boundaries

- **Out: the `aws` provider's part** (Secrets Manager, an instance profile, `--key-source secretsmanager`). #10 builds it
  through the same seam; the protocol and launcher fields here already allow it.
- **Out: the platform's and Setup's side** (cogitosystems/cogito2#281): the custody choice, adoption of `holds_keys`,
  the key routes' `409`, Setup's options, the gateway reading as its machine.
- **Out: changing a harness's custody**, moving a supervisor between vaults, or between `StoreName`s (a new connection
  key, ADR-0035).
- **Out: waiting for a grant to take effect**: the platform's retry covers it (ADR-0047).
- **Out: an `azure` supervisor with a file store**, which is no longer supported.
- **Not changed: `local`**, which holds no keys, and the `cogito2` custody path.

## Design

```csharp
// Cogito.Supervisor.Providers
public abstract class ProviderRegistration
{
    public virtual bool HoldsKeys => false;
    public Connector Connector => Connector.Supervisor with { Provider = this.Kind, MachineBound = this.MachineBound, HoldsKeys = this.HoldsKeys };
}

// Setup's install key source: keyvault or secretsmanager, and the secret's address (launcher 2.4)
public sealed record KeySource(string Kind, Uri Secret)
{
    public IReadOnlyList<string> Arguments => ["--key-source", this.Kind, "--key-source-uri", this.Secret.AbsoluteUri];
}

// SetupActions
public Task DeployAsync(IWorkReporter work, GatewayStatus status, CancellationToken ct, KeySource? keySource = null);

// Cogito.Supervisor.Connection
public sealed record EnrollRequest(..., [JsonIgnore(WhenWritingNull)] bool? HoldsKeys = null);
public sealed record WorkAssignment(..., string? Custody = null)
{
    public const string Cogito2Custody = "cogito2";
    public const string SupervisorCustody = "supervisor";
}

// Cogito.Supervisor.Secrets
public static class StoreOptions
{
    public const string StoreNameKey = "StoreName";                 // --store-name
    public static VaultStore? Resolve(IConfiguration configuration);   // was Uri?
}
public sealed record VaultStore(Uri Vault, string Name);

// Cogito.Supervisor.Secrets.Azure
public sealed class KeyVaultSecretsStore : ISecretsStore
{
    public static KeyVaultSecretsStore Open(VaultStore store);        // lists "<Name>-" only
}

// Cogito.Supervisor.Providers.Azure
internal interface IAzureCloud
{
    Task<string?> FindVaultAsync(string name, CancellationToken ct);  // resource id, or none in the subscription
    Task EnsureIdentityAsync(string vm, CancellationToken ct);        // a system-assigned identity
    Task GrantSecretAsync(string vault, string secret, Guid principal, CancellationToken ct);
    Task RevokeSecretAsync(string vault, string secret, CancellationToken ct); // every assignment at its scope
    // CreateAsync's VM has identity: SystemAssigned; HarnessVm gains Guid? PrincipalId
}

// the harnesses' keys in the store's vault, as the workload identity
internal interface IHarnessKeys
{
    Uri UriOf(string harness);                                        // https://<vault>.vault.azure.net/secrets/harness-<id:N>
    Task EnsureAsync(string harness, CancellationToken ct);           // kept, recovered, or made
    Task<bool> DeleteAsync(string harness, CancellationToken ct);     // false: none was there
}
internal sealed class KeyVaultHarnessKeys(Uri vault, TokenCredential credential) : IHarnessKeys;
```

Deploy under `supervisor` custody, in `AzureProvider.DeployOnVmAsync` (each step repeatable):

```
keys.EnsureAsync(H)                     -> harness-H kept | recovered | made
FindAsync(H) ?? MakeAsync(H)            -> VM with identity: SystemAssigned
cloud.EnsureIdentityAsync(vm)           (a VM found without one)
cloud.GrantSecretAsync(vault, harness-H, vm.PrincipalId)   -> and others' grants removed
ReadyAsync; actions.DeployAsync(work, status, ct, new KeySource("keyvault", keys.UriOf(H)))
```

Removal: `DeleteAsync(vm)`; `cloud.RevokeSecretAsync(vault, harness-H)`; `keys.DeleteAsync(H)`.

## Cross-Repository Work

| What cogito2 (or another repository) must do | Issue | Status |
|---|---|---|
| The platform: custody at creation, `holds_keys` adopted, `custody` on the assignment, the key routes' `409` (phase 1) | cogitosystems/cogito2#281 | Ready, not built |
| Setup's `install --key-source keyvault … --key-source-uri …`, the gateway reading through `ManagedIdentityCredential`, never creating (phase 2) | cogitosystems/cogito2#281 | Ready, not built |
| cogito2's copy of the protocol refreshed to `1.7` and launcher `2.4` | cogitosystems/cogito2#281 (its step 5 notes) | Ready, not built |

No new cogito2 issue: #281 already names this one as its supervisors' side. A comment there records D1 (one shared
vault; the key's address `https://<vault>.vault.azure.net/secrets/harness-<id:N>`) and D5 (deleted with the VM, whatever
`keep_data`), which its spec phrased as "the supervisor's own vault" and "without `keep_data`".

## Implementation Plan

One session, three steps in order; each builds and passes alone.

1. **The store and the template (R3, R4, R12).** `StoreOptions` (`StoreNameKey`, `VaultStore`, `Resolve`),
   `KeyVaultSecretsStore` (prefix in `Open`, the list, `Set`, `Remove`), `SupervisorProgram`'s composition and
   `--store-name`; `AzureRegistration.Validate`; `deploy/azure/main.bicep`, a new `deploy/azure/vault.bicep` module
   (the three roles, the condition), `appsettings.json`, `README.md`; `deploy/container/compose.yaml`'s notes. Tests:
   `Cogito.Supervisor.Secrets.Tests` (`KeyVaultSecretsStoreTests` over a fake `SecretClient`, `StoreOptionsTests`),
   `AzureRegistrationTests`.
2. **The protocol (R1, R2, R9's seam, R13).** `EnrollRequest.HoldsKeys`, `Connector.HoldsKeys`,
   `ProviderRegistration.HoldsKeys`, `WorkAssignment.Custody`; `WorkService`'s refusal; `KeySource` and
   `SetupActions.DeployAsync`'s key source and the `2.4` refusal message; `protocol/` documents, schemas, samples,
   `versions.json`; the stand-in platform sends `custody` and records `holds_keys`. Tests: `Cogito.Supervisor.Protocol.Tests`
   (samples against schemas, versions), `Cogito.Supervisor.Host.Tests` (the refusal), `SetupActionsTests`,
   `Cogito.Supervisor.EndToEnd` (`EnrolmentTests`: `local` reports no `holds_keys`; `WorkTests`: `local` refuses
   `supervisor` custody).
3. **The `azure` provider (R5–R11).** `IAzureCloud` (`FindVaultAsync`, `EnsureIdentityAsync`, `GrantSecretAsync`,
   `RevokeSecretAsync`; `CreateAsync`'s identity; `HarnessVm.PrincipalId`) in `ArmAzureCloud`; `IHarnessKeys`,
   `KeyVaultHarnessKeys`; `AzureProvider.DeployOnVmAsync` and `RemoveOnVmAsync`; `AzurePreflight`'s `azure-vault`;
   `AzureRegistration.HoldsKeys`, `Create`. Tests: `AzureProviderTests` over `FakeAzureCloud` and a `FakeHarnessKeys`,
   `AzurePreflightTests`, `ArmAzureCloudTests` (the role assignment's scope, name and role id). Docs: feature 0009's
   removal note, `deploy/azure/README.md`.

## Testing Strategy

| Requirement | Layer | Automated |
|---|---|---|
| R1, R2 | Unit (`Connector`, `WorkService`); End to end (`EnrolmentTests`, `WorkTests` against the stand-in platform, `local`) | Yes |
| R3 | Unit (`StoreOptions`, `KeyVaultSecretsStore` over a fake `SecretClient`) | Yes |
| R4 | Unit (`AzureRegistrationTests`) | Yes |
| R5–R10 | Unit (`AzureProviderTests`, `FakeAzureCloud`, `FakeHarnessKeys`; `KeyVaultHarnessKeysTests` over a fake `SecretClient`; `ArmAzureCloudTests` for the grant's scope and name). `ArmAzureCloud`'s requests themselves: Procedure A | Partly |
| R9 | Unit (`AzureProviderTests` through `SetupActions`: the arguments, `upgrade` without them, the `2.4` message; `KeySourceTests`) | Yes |
| R11 | Unit (`AzurePreflightTests`) | Yes |
| R12 | `az bicep build`, run by hand: the build doesn't build the templates; manual (Procedure A) | No |
| R13 | Unit (`Cogito.Supervisor.Protocol.Tests`) | Yes |
| The whole, in Azure | Manual (Procedure A) | No |

**Procedure A** (after cogitosystems/cogito2#281 is deployed to a platform):

1. Deploy a supervisor with `name=eu-1`; deploy a second with `name=eu-2` and `vault=<the first's vault id>`, both for
   environment `uksouth`. Both preflights pass `azure-vault`; the vault lists both prefixes.
2. Add a harness with *Its supervisor's vault*: it starts; `harness-<id>` exists, its access control lists only the
   VM's identity; Run Command `status` says `keyvault`.
3. Restart the VM: the gateway starts. Remove the VM's grant by hand and restart: the gateway exits 2 naming the secret.
   Deploy again: the grant is made, it starts.
4. Add a harness with Cogito² custody: no secret is made; `status` says `cogito2`.
5. Remove both harnesses, one through each supervisor: VMs, grants and secrets gone; the secret is in the vault's deleted
   secrets.

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Comment D1 and D5 on cogitosystems/cogito2#281 | Refinement | Done |
| Procedure A in an Azure subscription | Developer | After cogito2#281 phase 1 and 2 are deployed |
| Note on #10 (the `aws` provider) that it reports `holds_keys` and makes keys through this seam | Refinement | Done |

## Open Questions

None.

## Definition of Ready

| Item | | |
|---|---|---|
| Narrative | Met | |
| Independent | Met | Nothing here it waits on. cogitosystems/cogito2#281 (Ready, not built) isn't needed to build or test: the fields are optional, a platform before it sends no `custody`, and the stand-in platform and fakes stand in. A real harness under `supervisor` custody waits for it (Procedure A, a non-development task) |
| Single session | Met | Three steps |
| Negotiable | Met | |
| Testable | Met | Unit and end to end; Procedure A for Azure |
| Gherkin | Met | Happy (deploy, two supervisors on a vault, removal), sad (no keys, unknown custody, file store, no `StoreName`, Setup before `2.4`, preflight), edge (a key kept, a key recovered, a VM made again, a grant not yet effective, removal with no key) |
| Acceptance signals | Met | |
| Test layers | Met | *Testing Strategy* |
| Out of scope | Met | `aws` (#10), cogito2's side, custody changes, waiting for a grant |
| Design committed | Met | *Design*, R1–R13 |
| Cross-repository work | Met | cogitosystems/cogito2#281; a comment records D1 and D5 |
| Compatibility | Met | Protocol `1.7`, launcher `2.4`, both additive; the vault store's key names (nothing deployed); `StoreName`; `azure` needs a vault store; the template's `name` and `vault` |
| Nothing unpublishable | Met | |
| Private dependencies | Met | None added |
| ADRs | Met | ADR-0046, ADR-0047 |
| Secrets | Met | A harness key is made in memory and set once in the vault, never logged or on a disk; the VM reads it as its own identity; the supervisor's store stays the vault |
| Access | Met | The VM's identity reads its own secret alone; the supervisor may grant only *Key Vault Secrets User*; a supervisor without keys refuses `supervisor` custody |
| Observability | Met | The key kept or made, the grant made or removed, the secret deleted; preflight names what is missing |
| Failure modes | Met | Vault unreachable, grant not yet effective, Setup before `2.4`, a removal cut short, a VM made again: each fails with why and the next attempt finishes it |
| Non-development tasks | Met | *Non-Development Tasks* |

## References

- Issue #31; epic #11; #10 (the `aws` provider).
- ADR-0046, ADR-0047; ADR-0012, ADR-0031, ADR-0033, ADR-0035, ADR-0042; feature 0009.
- cogitosystems/cogito2#281 (feature 0281, cogito2 ADR-0543, ADR-0544), cogito2 ADR-0541, ADR-0486, ADR-0489.
