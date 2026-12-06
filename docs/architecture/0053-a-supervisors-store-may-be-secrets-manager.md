# ADR-0053: A supervisor's store may be Secrets Manager, shared as `keyvault` is

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #10        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

An `aws` supervisor runs as a Fargate task (ADR-0052), whose disk is lost with it. Its store, `supervisor-private-key`
and the saved connection, must outlive the task. `azure` keeps its store in a Key Vault (`Store=keyvault`, ADR-0035).
The vault is shared by an organization's supervisors, each one's entries named `<StoreName>-<entry>`, and harness keys
`harness-<id:N>` sit beside them (ADR-0046). ADR-0035 left room for `aws` to add a store of its own beside `keyvault`.
`aws` holds keys (feature 0010, D5).

## Decision

- **`Store` gains `secretsmanager`.** With it, `StoreUri` is the region's Secrets Manager endpoint
  (`https://secretsmanager.<region>.amazonaws.com/`) and `StoreName` is required, as with `keyvault`. `KeySource` isn't
  read: Secrets Manager encrypts each secret with KMS (the account's `aws/secretsmanager` key), and IAM guards it.
- **Each entry is the secret `<StoreName>-<entry>`**, tagged `cogito-store=<StoreName>`. The store reads, at start,
  only the secrets whose names begin `<StoreName>-`, and writes through on `Set`. `Remove` deletes with no recovery
  window, so the name can be used again at once.
- **A harness's key is the secret `harness-<id:N>`** in the same region, as ADR-0046 has it in the vault; Setup is given
  `--key-source secretsmanager --key-source-uri https://secretsmanager.<region>.amazonaws.com/harness-<id:N>` (launcher
  `2.4`).
- **`SecretsManagerSecretsStore`** is in a new project, `Cogito.Supervisor.Secrets.Aws`, beside
  `Cogito.Supervisor.Secrets.Azure`, read through the SDK's default credentials.
- **`aws` requires `Store=secretsmanager`**: any other store is refused at start, exit 1, naming `Store` and
  `StoreUri`, as `azure` requires `keyvault`.

## Consequences

- One region's Secrets Manager holds an organization's `aws` supervisors' stores and their harnesses' keys; any
  supervisor of an environment can read, make and delete any of its harnesses' keys.
- A new stored surface: the secret names, and the value `secretsmanager` of `Store`. `file` and `keyvault` are unchanged.
- About $0.40 a month per secret: four per supervisor, and one per harness held by its supervisor.
- An `aws` supervisor can't run with a file store, as an `azure` one can't.
- The template's policy scopes each supervisor's role to the secrets `<StoreName>-*` and `harness-*`, so supervisors
  sharing a region don't read each other's identities: narrower than `azure`, where each role reads the whole vault.

## Alternatives Considered

- **The file store on EFS, its key from Secrets Manager** — today's store unchanged, but an EFS file system and mount
  targets to make, and harness keys still need Secrets Manager.
- **The file store on the task's disk, its key released by the platform** — nothing to make, but the identity is lost
  with every task.
