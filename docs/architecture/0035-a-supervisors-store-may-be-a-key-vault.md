# ADR-0035: A supervisor's store may be a Key Vault, chosen by `Store`

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-04 |
| Issue         | #9         |
| Supersedes    | —          |
| Superseded by | ADR-0046 (in part), ADR-0055 (in part) |

## Context

A supervisor's store is `<data>/secrets.dat`, encrypted under a store key from the key source `KeySource` names
(ADR-0263 in cogito2; `SecretStoreComposition`). It holds four entries: the identity key (`supervisor-private-key`) and
the saved connection (`supervisor-platform-url`, `-node-id`, `-enrollment-token`). It is the only thing in `/data` that
must survive a restart. In Azure Container Apps, keeping one file across restarts costs a storage account and an
Azure Files share; the supervisor already has a Key Vault and an identity that reads it (ADR-0033).

## Decision

- **A new setting, `Store`** (`--store`): `file`, the default and today's behaviour, or `keyvault`, with `StoreUri`
  (`--store-uri`) the vault's address (`https://<vault>.vault.azure.net/`).
- **`keyvault` keeps each entry as a secret of that vault, under the entry's own name** (`KeyVaultSecretsStore :
  ISecretsStore`, in `Cogito.Supervisor.Secrets.Azure`), read and written through the workload identity
  (`DefaultAzureCredential`). No store key: `KeySource` and `KeySourceUri` are not read, and `secrets.dat` is not made.
- **Its secrets are read once, at start**, and held in memory as the file store's are; `Set` writes through, a new
  version of the secret. `Remove` deletes the secret (nothing in the supervisor removes an entry today).
- **The vault is the supervisor's own**: one supervisor per vault. Two supervisors on one vault would share an
  identity.
- A missing `StoreUri`, one that isn't a vault's address, or a vault the identity can't read or write stops the
  supervisor at start, exit 2, as a key source that gives no key does.

## Consequences

- A supervisor in Azure holds nothing on a disk that must survive: its container can be replaced freely.
- No plaintext at rest (Principle 1): the vault encrypts, and its role assignment is the guard.
- **A new compatibility surface**: the settings `Store` and `StoreUri`, and the secret names in the vault, which are
  the store's entry names. A supervisor with `Store` unset keeps its `secrets.dat` exactly as before.
- The identity needs *Key Vault Secrets Officer* on its vault (read, list, set, delete).
- `aws` (#10), or a fork, can add a value of its own beside `keyvault` the same way.
- Moving a supervisor between stores is not supported: it is given a new connection key instead (Principle 8).

## Alternatives Considered

- **The variant decides** (`ProviderRegistration` opens the store; `azure` always its vault) — no host setting, but a
  new member on the registration seam, and an `azure` supervisor could never keep a file store.
- **`KeySource=keyvault` with `KeySourceUri` naming a vault** — no new setting, but one setting with two meanings, told
  apart by a URI's shape.
- **An Azure Files share for `/data`** — no new store, but a storage account and a mount for one small file.
