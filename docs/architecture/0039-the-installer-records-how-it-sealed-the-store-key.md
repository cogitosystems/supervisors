# ADR-0039: The installer chooses how the store key is sealed, and records it in the unit

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #24        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

ADR-0038 has each key source say what protects the store. The source `systemd` can't tell by itself. The installer
seals the key with `systemd-creds encrypt --with-key=auto`, which uses the TPM and the host secret where systemd finds
a TPM and the host secret alone where it doesn't, and only afterwards asks `systemd-creds has-tpm2` to word its closing
message. The running supervisor sees only the decrypted copy in `$CREDENTIALS_DIRECTORY`. The sealed file is root's,
`0600`, and its header (which names the sealing key) is systemd's internal format.

## Decision

- **The installer decides before sealing.** It runs `systemd-creds has-tpm2` first, then seals explicitly:
  `--with-key=host+tpm2` where it succeeds, `--with-key=host` where it doesn't. The closing message says the same,
  from the same answer.
- **It records the result in the unit**: `ExecStart=… --key-source systemd --key-protection hardware` or
  `… --key-protection disk` (`SystemdUnit.Render` takes it). The installer's own preflight runs with the same switch.
- **A new setting, `KeyProtection`** (`--key-protection`, in `StoreKeyOptions.SwitchMappings`), read only by the
  source `systemd`, which answers it as its `Protection`. It takes `hardware` or `disk`. Any other value, or the
  setting with another source, is logged as a warning and not reported; it never stops a start, since it informs and
  protects nothing.
- **Without it**, `systemd` reports no protection (`key_protection` absent, `key_source: systemd`). A unit installed
  before this change does that until it is reinstalled, or until someone adds the switch to its `ExecStart` by hand.

## Consequences

- What is reported is what the installer did, not what the machine has now: a TPM added or cleared since install
  doesn't change it, which is right, since the credential is still sealed as it was.
- A new compatibility surface: the setting `KeyProtection` and its two values.
- An installer on a machine where `has-tpm2` succeeds but sealing with the TPM fails now fails the install, where
  `auto` would have fallen back to the host secret. That is a broken TPM, and the installer says so.
- Someone who writes their own unit, or edits it, can claim either value. It misleads only their own owner (ADR-0038).

## Alternatives Considered

- **The supervisor asks `systemd-creds has-tpm2` at every start** — no setting, but it reports the machine, not the
  seal, and the service's user may not reach `/dev/tpmrm0`.
- **The supervisor reads the sealed credential's header** — exact, but it parses systemd's internal format, and the
  unit would have to make a root-only file readable to the service's user.
- **A file in the data folder beside `secrets.dat`** — no new switch, but a second place an installation is described,
  writable by the service's own user.
