# ADR-0038: A supervisor reports its key source and what protects its store

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #24        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A supervisor's store is opened with a key from the source `--key-source` names (cogito2 ADR-0263), or it is a Key
Vault and has no key (ADR-0035). How well that protects the store differs widely: a key sealed with a TPM, a key
sealed with a secret on the same disk, a key Cogito² releases at every start, a key in configuration. Today only the
installer's closing message says which, once, on the machine. An owner can't see on the platform that a supervisor's
key is only as safe as its disk.

ADR-0012 set the pattern for something the platform must understand about a supervisor it can't name: the supervisor
reports what it means, not only what it is called. ADR-0018 set the pattern for a report that informs and proves
nothing: an optional host-report field.

## Decision

- **The host report gains two optional fields**, in enrolment and the heartbeat, as `build` did (protocol `1.4`,
  ADR-0011):
  - `key_source`: the key source's name as `--key-source` takes it (`systemd`, `dpapi`, `keyvault`, `configuration`,
    `cogito2`), 1 to 32 lower-case letters, digits and single hyphens. Absent with `Store=keyvault`, which has no key.
  - `key_protection`: what protects the store, one of:

    | Value | Meaning |
    |---|---|
    | `hardware` | Sealed with this machine's TPM: the disk alone doesn't give it away. |
    | `vault` | Held in a cloud vault, read through the workload identity (`keyvault`, or `Store=keyvault`). |
    | `platform` | Released by Cogito² at every start (`cogito2`); disabling the supervisor stops it. |
    | `account` | Protected by the operating-system account it runs as (`dpapi`). |
    | `disk` | Sealed with a secret on the same disk: whoever has the disk has the key. |
    | `configuration` | Given in configuration, in the clear to whoever can read it (`configuration`). |

    Absent when the supervisor doesn't know. A reader that meets a value it doesn't know treats it as absent, so a
    later minor version may add a value.
- **Each source says what protects it**: `IStoreKeySource` gains `string? Protection { get; }`, a default interface
  member answering `null`, so a source written elsewhere still compiles and reports none. `systemd` answers from how
  its key was sealed (ADR-0039); every other source answers a constant.
- **Reported, never relied on** (Principle 3): it is shown to owners and grants nothing, like `build`.

## Consequences

- An owner can see, and the platform can filter by, supervisors whose key is only as safe as their disk
  (cogitosystems/cogito2#274). A platform that doesn't know the fields ignores them.
- A new compatibility surface: the two fields and the vocabulary. Values are added only in a minor version, and never
  change meaning.
- A dishonest supervisor can report `hardware`; it misleads only its own owner about its own supervisor.

## Alternatives Considered

- **The protection only** — one field, but the owner loses the source, which is what they would change.
- **The source only**, with `systemd`'s sealing appended — the platform would judge strength from names, and could not
  read a source it doesn't know.
- **`strong` or `weak`** — simplest to show, but the supervisor would judge `platform` (its identity key is beside the
  store in plaintext) and `account`, and the reason is lost.
- **A boolean, "the disk alone gives it away"** — answers the narrative exactly, but can't say `configuration` or
  `platform`.
- **A preflight warning** — no protocol change, but nothing the platform can store, show or filter by.
- **The host maps each `StoreKeySource` to its protection** — no change to `IStoreKeySource`, but the meaning would
  live apart from the source, and `systemd`'s sealing would still have to reach the host.
