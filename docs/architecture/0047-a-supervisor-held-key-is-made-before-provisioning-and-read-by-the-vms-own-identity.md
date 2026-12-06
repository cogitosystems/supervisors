# ADR-0047: A supervisor-held key is made before provisioning, read by the VM's own identity alone, and deleted with the VM

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #31        |
| Supersedes    | —          |
| Superseded by | ADR-0056 (in part); ADR-0059 (in part) |

## Context

Under `supervisor` custody (cogito2 ADR-0543) the platform holds no key for a harness: its supervisor makes it, keeps it
in its vault (ADR-0046), gives the harness's machine an identity that reads that secret alone, and names it to Setup
(cogito2 ADR-0544). Setup's `install` gains `--key-source keyvault|secretsmanager --key-source-uri <secret>`
`[--key-source-identity <client id>]`, and the gateway reads the key through the machine's managed identity alone
(`ManagedIdentityCredential`) and never creates it: a missing or unreadable secret is exit 2 naming it.

An `azure` harness's VM is made by `ArmAzureCloud.CreateAsync` with no identity today. The supervisor's identity is
*Contributor* on the harnesses' group (ADR-0031), which can't assign roles; and *Key Vault Secrets Officer* on its
vault (ADR-0033), which can't either. A removal deletes the VM and its disk whatever `keep_data` says (feature 0009,
cogito2 ADR-0489), and the platform's archive, not the machine, is how a harness's data outlives it (cogito2 ADR-0486).

## Decision

- **Protocol `1.7`** (additive): enrolment's `holds_keys` (optional; sent `true` by a supervisor whose registration
  holds keys, left out otherwise), and the work assignment's `custody` (`cogito2` or `supervisor`; absent is `cogito2`).
  A catalogue refused `urn:cogito2:supervisor:kind` may now name `holds_keys` in its `detail`.
- **Launcher contract `2.4`** (additive): `install` takes `--key-source keyvault|secretsmanager` with
  `--key-source-uri <secret>` and optional `--key-source-identity <client id>`; `status`'s `key_source` may be
  `keyvault` or `secretsmanager`. A Setup before `2.4` refuses the options (exit 2): the work fails saying the release's
  Setup predates launcher `2.4`, and nothing was installed.
- **A supervisor that holds no keys, given `supervisor`**, fails the work before acting ("this supervisor holds no
  keys"), as does a `custody` it doesn't know. The host checks it, so no provider sees it.
- **An `azure` deploy under `supervisor` custody**, in order, each step safe to repeat:
  1. **The key**: the secret `harness-<id:N>` in the store's vault. One there is kept, never overwritten; one
     soft-deleted is recovered; otherwise 32 random bytes (`RandomNumberGenerator`), base64, are set, tagged
     `cogito-harness=<id:N>`. The key is in memory only between being made and set, and never logged or sent elsewhere.
  2. **The VM**, made with a **system-assigned identity**; a VM found without one is given one.
  3. **The grant**: *Key Vault Secrets User* for the VM's principal, scoped to that secret alone; a grant of that role
     on that secret to any other principal (a VM made before) is removed.
  4. **Setup's `install`** with `--key-source keyvault --key-source-uri https://<vault>.vault.azure.net/secrets/harness-<id:N>`
     and the connection key on standard input as before. `upgrade` names no source (Setup keeps the one installed).
     No `--key-source-identity`: the VM has one identity.
- **An `azure` removal** deletes the VM, then the grants on the secret, then the secret, **whatever `keep_data` says**
  and whatever the custody: a secret or grant already gone is not an error. The vault's soft delete keeps a deleted
  secret recoverable for its retention (90 days in the template).
- **The supervisor's identity** holds, on the vault, *Key Vault Secrets Officer* (ADR-0046) and *Role Based Access
  Control Administrator* **conditioned to assign and delete *Key Vault Secrets User* alone**; the template grants both.
  A new preflight check, `azure-vault`, says whether it may.

## Consequences

- No harness key is on the platform, the supervisor's disk, or the VM's disk; a VM reads its own key and no other's.
- A grant can take minutes to reach Key Vault: an `install` straight after it may find the secret unreadable (exit 2),
  and the work fails; the platform's next attempt finds the key and grant made and installs. The work report says so.
- A VM made again gets a new principal and a new grant; the old principal's is removed, so nothing reads the secret but
  the harness's current VM.
- The `aws` provider (#10) does the same with Secrets Manager and an instance profile, through the same seam
  (`holds_keys`, `custody`, `install`'s options).
- A Setup before `2.4` can't install a `supervisor` harness; its owner makes a newer release current.

## Alternatives Considered

- **A user-assigned identity per harness** — survives a VM made again with its grant, but one more resource made,
  deleted, and left behind by a removal cut short.
- **Delete the secret only without `keep_data`** (the issue) — a key kept forever for a disk already deleted.
- **The gateway creates its own key** (cogito2 ADR-0265) — no supervisor step, but the VM's identity would need write
  access to the vault (cogito2 ADR-0544 rejects it).
- **The supervisor's identity *User Access Administrator* on the vault, unconditioned** — simpler to grant, but it could
  give any principal any role on every secret, store entries included.
