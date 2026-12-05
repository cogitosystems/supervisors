# ADR-0046: An organization's Azure supervisors share one vault, for their stores and their harnesses' keys

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #31        |
| Supersedes    | ADR-0035 (its one supervisor per vault, and its entries under their own names); ADR-0033 (its vault per deployment) |
| Superseded by | —          |

## Context

cogito2 ADR-0543 and ADR-0544 let a harness's owner choose `supervisor` custody: the harness's supervisor makes its
store key, keeps it in its vault, and gives the harness's machine access to it alone. The environment offers that
choice when its first supervisor reports `holds_keys`, and every later supervisor of the environment must report the
same.

Any supervisor of an `azure` environment may act on any of its harnesses: it finds a harness's VM by name in the
resource group (ADR-0031), so the environment's supervisors share that group. A harness's key kept in one supervisor's
own vault (ADR-0035: one supervisor per vault) couldn't be read or deleted by another: a removal by the second would
leave it behind, and the owner couldn't tell which vault holds a key.

A supervisor's store keeps each entry as a secret under the entry's own name (`supervisor-private-key`, …) and reads
every secret of the vault at start, so two supervisors on one vault would overwrite each other's identity, and a store
would read every harness key. No `azure` supervisor has been deployed, so the store's key names can change freely.

## Decision

- **One vault holds an organization's `azure` supervisors' stores and their harnesses' keys**, chosen by whoever
  installs them. The template (`deploy/azure/main.bicep`) takes an existing vault (`vault`, its resource id) or makes
  one when none is given, and grants each supervisor's identity *Key Vault Secrets Officer* on it.
- **A supervisor's entries are named apart by `StoreName`**, a new setting (`--store-name`), required with
  `Store=keyvault`: 1 to 24 lower-case letters, digits and single hyphens. Each entry is the secret
  `<StoreName>-<entry>` (`eu-1-supervisor-private-key`), and the store reads only the secrets that begin
  `<StoreName>-`. The template's `name`, now required, sets it.
- **A harness's key is the secret `harness-<id:N>`** of the same vault, which no store's entries can be named, since a
  `StoreName` is not `harness`.
- **`azure` holds keys**: its registration reports `holds_keys` (`ProviderRegistration.HoldsKeys`, false unless a
  provider says otherwise), as it reports `machine_bound` (ADR-0012), and it requires `Store=keyvault`: any other store
  is refused at start, exit 1, naming `Store` and `StoreUri`. Its harnesses' keys go in the store's vault.

## Consequences

- Every `azure` environment can offer `supervisor` custody, and every supervisor of it reads, makes and deletes its
  harnesses' keys in one place; the owner reads a key at `https://<vault>.vault.azure.net/secrets/harness-<id:N>`.
- **A compatibility surface changes before anything relies on it**: the store's secret names in a vault gain the
  prefix, and `StoreName` is new. The file store is unchanged.
- Every supervisor on the vault can read every other's identity key and every harness key. They are one
  organization's, each already *Contributor* on the group where it can run commands on every harness's VM, so the vault
  adds no reach the group doesn't give. An installer wanting them apart gives each its own vault, at the cost that its
  environment's other supervisors can't reach its harnesses' keys.
- Two supervisors given one `StoreName` on one vault are one identity twice: the installer keeps names unique, as it
  keeps their connection keys.
- An `azure` supervisor can't run with a file store; `deploy/container/compose.yaml`'s notes say so.

## Alternatives Considered

- **Each supervisor's own vault holds its harnesses' keys** (ADR-0035 as it is) — nothing new to deploy, but a second
  supervisor of the environment can't reach the first's keys.
- **A shared vault for harness keys only, beside each supervisor's own store** — no store change, but two vaults where
  one does.
- **Entries named apart by the supervisor's managed identity** (its token's `oid`) — no setting, but a developer's CLI
  sign-in is one user for every supervisor run as them; **by the supervisor's id** — it is in the store, so not known
  before reading it.
- **`holds_keys` only when the store is a vault** — a file store keeps working, but the value is fixed at enrolment, so
  a file-store supervisor enrolling first would close its environment to `supervisor` custody.
