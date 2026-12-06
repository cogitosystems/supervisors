# ADR-0056: A harness's keys are sealed to its machine by its supervisor, and Setup and the gateway know no cloud

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-06 |
| Issue         | #10        |
| Supersedes    | ADR-0049; ADR-0054; ADR-0047 in part (launcher `2.4`'s options, the VM's identity and grant, the supervisor's role-assignment right); cogito2 ADR-0544 in part, by cogitosystems/cogito2#285 |
| Superseded by | ADR-0059 (in part) |

## Context

The owner's rule: **the platform, cogito2, knows nothing of the infrastructure**, and that includes what it ships to a
harness's machine, Setup and the gateway. ADR-0055 applied the same rule to the supervisor's own executables.

Launcher contract `2.4` (ADR-0047, cogito2 ADR-0544) broke it. Under `supervisor` custody, Setup and the gateway read
the harness's store key from Azure Key Vault or AWS Secrets Manager, as the machine's own identity, at every gateway
start. Launcher `2.5` (ADR-0049) would have gone further: Setup would also have read the connection key from Secrets
Manager, because SSM Run Command has no protected parameter. Each new cloud would have meant a cogito2 release with that
cloud's SDK.

Launcher `2.4` has been released by neither side. #31 delivered it here after this repository's last tag (`0.1.1`), and
cogitosystems/cogito2#281 is merged unreleased.

A gateway needs its store key at every start: after a reboot, a crash or a machine started again. The supervisor isn't
on that path. It runs elsewhere, has no network path to the machine, and the machine has none to it. So either
something on the machine reads a vault at every start, or the machine is given the key once and keeps it. Setup
already has a source that keeps it: `systemd` (cogito2 ADR-0263) seals a key with `systemd-creds`, by the TPM where
there is one.

A `supervisor`-custody key still needs a copy off the machine: its owner restores the harness's backups with the key
read from the supervisor's vault (cogito2 ADR-0543).

## Decision

- **The supervisor seals each key to the machine, once per install.** Nothing on a harness's machine reads a cloud.
  Setup and the gateway carry no cloud's code.
- **Launcher contract `2.4` is rewritten in place** (it was never released):
  - **`install-key --harness <id>`**, a new target. Setup makes a P-256 key pair for the harness's next `install`,
    replacing any it made before. It keeps the private half sealed with `systemd-creds` (the TPM where there is one),
    readable by root alone. Its last line is `{"public_key":"<base64url>"}`, the uncompressed point.
  - **`install --key-sealed <base64url>`** carries the connection key, in place of `--key -` and exclusive with it.
    **`install --store-key-sealed <base64url>`** carries the store key: Setup seals it as its `systemd` source does,
    and the gateway reads it from there, unchanged. Without `--store-key-sealed`, Setup chooses the source as before
    (cogito2 ADR-0541).
  - **The sealing is HPKE** (RFC 9180), base mode: DHKEM(P-256, HKDF-SHA256), HKDF-SHA256, AES-256-GCM, the suite the
    platform already seals with (`protocol/sealing.md`). `info` is
    `cogito-gateway:<connection|store>:<id:N>`, with no AAD. Each value is `enc` followed by the ciphertext, in base64url
    without padding.
  - `install` deletes the private half when it ends, whatever its outcome. A sealed value that doesn't open (another
    machine's, a pair already used, none made) is exit `2`, naming the option, before anything changes. A Setup without
    `install-key` refuses it as an unknown target (exit `2`): the work fails, saying the release's Setup predates
    launcher `2.4`.
  - `--key-source keyvault|secretsmanager`, `--key-source-uri` and `--key-source-identity` are gone. `status`'s
    `key_source` is `systemd`, `cogito2` or `null`, as before `2.4`.
- **What each provider seals:**
  - The **store key** under `supervisor` custody, on every provider that holds keys. It is made in the vault as
    ADR-0047 step 1 says (kept, never overwritten), read back by the supervisor at install, and sealed.
  - The **connection key** where the launcher can't carry it secretly: `aws`. `azure` keeps a protected parameter on
    standard input (`--key -`), and `local` its own standard input.
  - `upgrade` carries neither: Setup keeps what it holds.
- **A machine without a TPM installs as a weak host.** `systemd-creds` seals with a host key on its own disk, where a
  copied disk opens the store. The provider asks for a TPM wherever its cloud offers one (ADR-0058). The gateway reports
  its protection to the platform as it already does (cogito2 ADR-0540), and the platform tells the owner, when a harness
  is created with `supervisor` custody, that a machine without a TPM is a weak host.
- **No machine reads a vault.** `azure`'s VMs are made with no managed identity and are granted nothing.
  The supervisor's identity loses *Role Based Access Control Administrator*, and `azure-vault` checks
  *Key Vault Secrets Officer* alone. `aws`'s instance role (`cogito-<group>-harness`) holds the SSM Agent's
  permissions and nothing on Secrets Manager. No secret carries a resource policy, the supervisor needs no
  `secretsmanager:PutResourcePolicy`, and there is no `harness-<id:N>-connection`.
- **A removal** deletes `harness-<id:N>` from the vault as before (ADR-0047, ADR-0053), whatever `keep_data` says.

## Consequences

- cogito2 releases nothing for a new cloud. A fork's provider for a cloud of its own needs no cogito2 change.
- `SetupActions` seals, for every provider. It reuses `Cogito.Supervisor.Sealing`'s `Hpke`, the suite both sides
  already implement for the platform's releases, tested against RFC 9180's published vectors (Appendix A.3, which pins
  the KEM and key schedule) and `protocol/vectors/sealing.json` (AES-256-GCM).
- An install is one call longer (`install-key`). A ciphertext left in a command's history opens nothing once its
  install has run.
- Deleting a harness's vault secret no longer stops its machine, which keeps its sealed key until it is removed. The
  vault's copy is for restoring backups, as cogito2 ADR-0543 has it.
- With a TPM, a copied disk opens nothing. Without one, a copied disk opens the store, and the harness is reported as a
  weak host.
- #31's VM identity, grants, conditioned role assignment and `KeySource` (`keyvault`, `secretsmanager`) are removed
  from `azure`. No VM was made by a released supervisor, so none needs undoing.
- cogitosystems/cogito2#285 is rewritten: Setup gains `install-key` and the sealed options, and Setup and the gateway
  lose `keyvault`, `secretsmanager`, `Cogito2.Gateway.Secrets.Aws` and the hand-run `keyvault` source (cogito2
  ADR-0265). No harness release may carry cogitosystems/cogito2#281's `2.4` before it.

## Alternatives Considered

- **Setup and the gateway read each cloud's vault** (launcher `2.4` as delivered, and ADR-0049's `2.5`): nothing of
  ours on the machine, but cogito2 carries every cloud.
- **A key agent per cloud, from this repository, on the machine**, serving the key to systemd through
  `LoadCredential=` on a socket at every start: the vault guards a copied disk even without a TPM, and deleting the
  secret stops the next start. But it is a binary of ours to build, sign, deliver and update on every machine.
- **The run script and a unit drop-in read with each cloud's CLI**: no binary of ours, but the key sits in plain text on
  `tmpfs` before each start, and the images carry neither CLI.
- **One key pair per machine, its public half in `machine-status`**: one call fewer, but a ciphertext in the command
  history opens again for as long as the machine lives.
- **A scheme of our own** (ECDH, HKDF, AES-GCM) in place of HPKE: the same primitives, but no standard or test vectors
  for cogito2 to implement against.
- **The machine makes the store key and sends it back sealed to the supervisor**: Run Command's output is kept in its
  history as its parameters are, so this is the same sealing in the other direction, with nothing gained.
