# ADR-0033: An Azure supervisor is deployed to Container Apps by a template, its store in a Key Vault of its own

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-04 |
| Issue         | #9         |
| Supersedes    | —          |
| Superseded by | ADR-0046 (in part) |

## Context

The `azure` variant is a container variant (ADR-0009, ADR-0024): its image runs unattended with `Connection:InitialKey`
(ADR-0023) and `--on-refusal wait`, and needs its store kept across restarts and its settings file given to it. The
image bakes the variant's own `appsettings.json` into `/app`, and Container Apps mounts only folders. The provider reads Azure as the workload
identity (`DefaultAzureCredential`), and acts in one resource group (ADR-0031). The image's default key source is
`cogito2` (feature 0008 D5), which keeps the supervisor's identity in plaintext beside its store; `keyvault` keeps the
store key in a Key Vault the identity reads (`KeyVaultStoreKey`). #9 delivers a way to stand a supervisor up
(feature 0009 D4).

## Decision

- **`deploy/azure/main.bicep` deploys one supervisor**: a user-assigned managed identity; *Contributor* for it on the
  resource group the provider acts in (ADR-0031); a Container Apps environment (Consumption) and an app of exactly one
  replica running `ghcr.io/cogitosystems/supervisor-azure:<version>`, as that identity; and a Key Vault of its own.
- **The store is the vault** (ADR-0035): the vault uses Azure RBAC, the identity holds *Key Vault Secrets Officer* on
  it alone, and the app sets `Store=keyvault` and `StoreUri`. Nothing the supervisor must keep is on a disk; `/data` is
  the container's own, and its log goes to the console (ADR-0037), which Container Apps collects.
- **The settings are a file beside the template** (`deploy/azure/appsettings.json`), put into a Container Apps secret
  and mounted at `/settings`; the image reads `/settings/appsettings.json` when it is there. A change is a redeploy.
- **The connection key is a Container Apps secret**, given to the app as `Connection__InitialKey`; it is read only
  while the vault holds no connection (ADR-0023).
- One replica, never more: a second would be the same supervisor twice. A second supervisor of the environment is a
  second deployment, with its own identity and vault.

## Consequences

- One `az deployment group create` stands a supervisor up; a new version is a redeploy with a new image tag.
- Its fixed cost is small: an idle one-replica app and a vault; no storage account.
- The vault survives the app: a replaced container is the same supervisor. Deleting the vault loses the supervisor,
  which is then deleted in the web app and deployed again with a new key.
- An account without Container Apps, or with its own conventions, deploys the image as it likes; the template is a
  worked example, not the only way.

## Alternatives Considered

- **Container Instances** — fewer resources, but its whole allocation billed all the time, and an image update is a
  redeploy of the group.
- **A VM running `deploy/container/compose.yaml`** — the shared example as is, at a VM's price and patching.
- **An Azure Files share for `/data`, the store key from the vault (`keyvault`)** — no new store, but a storage account
  and a mount for one small file (ADR-0035).
- **`cogito2` as the key source, on a share** — no vault, but `identity.json` in plaintext on the share, and every
  start needs the platform.
- **The settings file on a share, uploaded after deploying** — no host change, but two steps, and no share once the
  store is the vault.
- **An image per deployment with the settings copied in** — no host change, but every account builds and hosts an
  image.
