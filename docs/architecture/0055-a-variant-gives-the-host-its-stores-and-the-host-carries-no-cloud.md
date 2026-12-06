# ADR-0055: A variant gives the host the stores it opens, and the host carries no cloud's code

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #10        |
| Supersedes    | ADR-0035 in part (`keyvault` opened by the host; "`aws` adds its value the same way") |
| Superseded by | ADR-0060 (in part): a variant carries the clouds its project declares, not its name's |

## Context

Each provider is a variant with its own executable (ADR-0009, ADR-0024): a `Program.cs` that runs the shared
`Cogito.Supervisor.Host` with its registration. The host opens the store by `Store` (ADR-0035), and opens the file
store's key by `KeySource`. `keyvault` is both: a store (`KeyVaultSecretsStore`, `azure`'s) and a key source
(`KeyVaultStoreKey`, documented for `local` in an Azure container or VM). So the host references
`Cogito.Supervisor.Secrets.Azure`, and every variant, `local` included, carries the Azure Key Vault SDK. `aws` adds a
store of its own, `secretsmanager` (ADR-0053), which would put the AWS SDK in every variant too. The owner's rule: each
variant carries only its own cloud's code.

## Decision

- **A registration names the stores its variant opens**: `ProviderRegistration.Stores`, a list of `SecretsStoreKind`
  (`Name`, `Validate(Uri)`, `Open(Uri, storeName)`), empty unless a provider says otherwise. `azure`'s is `keyvault`;
  `aws`'s is `secretsmanager`. A fork's provider names its own.
- **The host opens `Store`** as `file` (its own, as today) or as the registration's store of that name; any other value
  is refused at start, exit 2, naming the stores this supervisor has. `StoreUri` and `StoreName` are read as before.
- **The host references no cloud SDK.** `Cogito.Supervisor.Secrets.Azure` is referenced by
  `Cogito.Supervisor.Providers.Azure` alone, and `Cogito.Supervisor.Secrets.Aws` by `Cogito.Supervisor.Providers.Aws`.
- **The key source `keyvault` is removed** (`StoreKeySource.KeyVault`, `KeyVaultStoreKey`). The file store's key
  sources are `systemd`, `dpapi`, `configuration` and `cogito2`. **This is a breaking change** (Principle 2), stated in
  the release notes: a supervisor started with `KeySource=keyvault` stops, exit 2, saying the key source is no longer
  supported and to reinstall with another (`cogito2` or `systemd`) and a new connection key.

## Consequences

- `local`'s executable no longer carries the Azure SDK; `azure`'s carries Azure's alone; `aws`'s carries AWS's alone.
- `SupervisorProgram.Run`'s signature is unchanged; a fork's registration gains a member it may ignore.
- A `local` supervisor in Azure that kept its store key in Key Vault is reinstalled. Whether any exists is unknown;
  none is known.
- `local`'s README loses its Azure section, and Principle 1's list of key sources loses `keyvault`.
- A fork wanting a cloud key source for the file store adds it the way stores are added, by a decision of its own.

## Alternatives Considered

- **The host references every cloud's store** (ADR-0035 as it stood) — no seam change, but every variant carries every
  cloud's SDK.
- **`local` keeps `keyvault` as a key source the variant offers** — nothing breaks, but `local` keeps the Azure SDK for
  a source no one is known to use.
- **`SupervisorProgram.Run` takes the stores as an argument** — the same split, but a second thing a variant hands the
  host beside its registration, for stores its provider already requires (ADR-0046, ADR-0053).
