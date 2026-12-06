# ADR-0059: A harness's key is kept while the platform says, and a restore reads the key it names (protocol 1.8)

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-06 |
| Issue         | #36        |
| Supersedes    | ADR-0047 in part (a removal deletes the key whatever `keep_data` says), ADR-0056 in part (its last bullet) |
| Superseded by | —          |

## Context

cogitosystems/cogito2#174 archives a harness under a key derived from its store key (cogito2 ADR-0549). Under
`supervisor` custody that key is the secret `harness-<id:N>` in the supervisor's vault (ADR-0046, ADR-0053). The
supervisor makes it, reads it at each install, and seals it to the machine (ADR-0056). A `remove` deletes it whatever
`keep_data` says (ADR-0047), so an archive of a removed harness can never be opened. A restored harness's `deploy`
would make a new key, which can't open the archive it restores.

The platform knows when a key is still needed: while an archive of it is kept, or another live harness reads it.
A supervisor doesn't know about archives, and it holds nothing about a harness between assignments.

## Decision

- **Protocol `1.8`** (additive), two properties on the work assignment:
  - **`keep_key`** (boolean, absent is `false`), meaningful on `remove`. With it, the supervisor leaves the harness's
    key in its vault whatever `keep_data` says.
  - **`key_of`** (32 hexadecimal digits, absent is the harness itself), sent on **every** assignment of the harness, as
    `custody` is. A harness's **key name** is `key_of ?? harness`, and its key is the secret `harness-<key name:N>` for
    every action.
- **Honouring both is part of `holds_keys`.** There is no new enrolment flag (cogito2 ADR-0549 accepts that a
  supervisor before `1.8` would ignore them, because no `supervisor` harness is live).
- **The host checks `key_of`** beside `custody`, before any provider sees the work. A `key_of` that isn't 32
  hexadecimal digits fails the work, as does a `key_of` without `supervisor` custody. A removal would otherwise delete
  another harness's live secret. A `key_of` equal to the harness is read as absent. `keep_key` is honoured under any
  custody.
- **A `deploy` with `key_of`** makes no key. Before the machine is made, it finds `harness-<key_of:N>`:
  - present: it is used as it is, never overwritten;
  - deleted, still recoverable (Key Vault's soft delete, Secrets Manager's recovery window): the work fails, naming
    the secret. A deletion is taken as deliberate: the owner recovers it to restore;
  - absent: the work fails, naming the secret and the vault, and saying to copy it there under that name.

  Without `key_of`, ADR-0047 step 1 is unchanged: the harness's own key is kept, recovered or made.
- **A `remove`** deletes `harness-<key name:N>` only without `keep_key`, still whatever `keep_data` says. On `azure`
  the grants on the secret (#31's) are removed either way: no machine reads a vault (ADR-0056).
- **Nothing tells a supervisor to delete a kept key.** It stays in the owner's vault until the owner deletes it.

## Consequences

- An archive of a `supervisor` harness opens for as long as the platform keeps it, and a restore reads the archived
  harness's own key, from a shared vault or one the owner copied it into.
- A restored harness shares its key with the harness it came from. Its removal deletes that key only when the
  platform says no archive or live harness needs it.
- A kept key outlives its archives in the vault until the owner deletes it. The platform tells the owner its name
  (cogito2 ADR-0549).
- A missing or deleted key fails a restore before any machine is made. The work report says what to do, and the
  platform's next attempt deploys.
- `protocol/` moves to `1.8`; cogito2's copy and its test supervisor follow (cogitosystems/cogito2#174).

## Alternatives Considered

- **`key_of` on `deploy` only** (the issue, cogito2 spec 0174 before 2026-12-06): a removal of a restored harness
  would delete `harness-<id:N>`, which was never made, and leave the key it read in the vault for good.
- **The supervisor records `key_of` in its store at `deploy`**: no platform change, but a new stored key, lost with
  the store, holding state the platform already has.
- **A deleted `key_of` secret recovered**, as a harness's own is: a restore would succeed after a hand-made deletion,
  but undo an owner's deliberate act.
- **The secret checked only at `install`**: one call fewer, but a missing key would cost a VM, left until a retry.
- **`key_of` ignored outside `supervisor` custody**: no failure, but a platform bug would go unnoticed, and a removal
  could delete the wrong secret if a later change read the key name there.
- **A `keeps_keys` enrolment flag**, or **a `forget_key` work** when the last archive goes: weighed and rejected by
  cogito2 ADR-0549.
