# Feature 0030: A weak host's identity is sealed where it can be

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #30   |
| ADRs   | ADR-0045 |

## Narrative

> As the owner of a supervisor
> In order that its key is safe from a stolen disk and from a stolen machine at once
> I want a weak host's identity sealed to its machine wherever it can be, while its store key is still released at
> every start

## Problem

The two ways `local` installs each cover one theft:

| | `systemd` (sealed with the TPM) | `cogito2` (released at every start) |
|---|---|---|
| A copied disk | Opens nothing | Can ask for the key until the supervisor is disabled: the identity is in `identity.json` |
| A stolen machine | Unseals at boot; the platform can't take back a key held | Cut off once the supervisor is disabled |
| The platform unreachable | Starts | Doesn't start |

With the identity sealed by `systemd-creds` and the store key still released at every start, `cogito2` covers both
thefts on a machine with a TPM.

### What the code does today, and what is Ready

- **`ReleasedStoreKey`** (`Cogito.Supervisor.Connection`) settles a connection and identity, from `--key` (a new
  identity, written to `identity.json` once the platform has released the key to it) or from `IdentityFile.Read(data)`;
  signs the release with it; opens the store.
- **`IdentityFile`**: `<data>/identity.json`, `{ connection, private_key }`, `0600`, written atomically.
- **Feature 0025 (Ready, not built)**: `install` chooses `cogito2` where `has-tpm2` fails, connects the supervisor in
  process (`ConnectWeakHost`, through `ReleasedStoreKey`) and writes a unit with no credential (ADR-0040).
- **Feature 0024 (Ready, not built)**: `cogito2` reports `key_protection: platform` (ADR-0038); `systemd`'s sealing is
  recorded by the installer (ADR-0039).
- **The gateway** (cogitosystems/cogito2#279): the same change on cogito2's side, not yet refined.

## Approach

**Chosen: lead.** The shape is settled here, and cogitosystems/cogito2#279 adopts it for the gateway's `connect` and
Setup's unit (a comment there points at this spec). Rejected: following cogito2#279, which isn't refined, and designing
both in one sitting.

### The shape

`install`, as root, connects the supervisor as `ConnectWeakHost` does (Feature 0025), but `ReleasedStoreKey` hands it
the accepted connection and identity instead of writing `identity.json`, so the identity is never on the disk in the
clear (a deleted file's blocks can be read back). The installer seals their content to
`/etc/credstore.encrypted/cogito-<name>-identity` (`systemd-creds encrypt --name=identity`, the content on standard
input). The unit loads it with `LoadCredentialEncrypted=identity:<file>`; `IdentityFile`
reads `$CREDENTIALS_DIRECTORY/identity` (the same JSON) before `identity.json`. The store key is still released at every
start and never sealed.

### The default key source

Decided: **`cogito2` on every machine** (A below; ADR-0045, superseding ADR-0040's choice by the machine). Feature 0025 is
built first as written, so that no TPM machine is installed with a plaintext identity in between.

ADR-0040 has `install` choose by the machine: `systemd` with a TPM, `cogito2` without, because a TPM machine would
otherwise keep its identity in plaintext. With the identity sealed, that reason is gone.

- **A. `cogito2` on every machine**, `--key-source systemd` for a machine that must start while the platform is
  unreachable. Covers both thefts by default, and is Setup's rule for gateways (cogito2 ADR-0279): one rule for both
  installers. Supersedes ADR-0040's choice by machine. A new install on a TPM machine then can't start offline unless
  it says so.
- **B. Keep the choice by machine.** Nothing changes for a TPM machine, which keeps starting offline; but it isn't cut
  off when stolen whole, and the installers keep differing.

### Without a TPM

Decided: **seal always** (A below).

Sealed with the host secret alone (`--with-key=host`), the identity is no safer from a copied disk: the secret
(`/var/lib/systemd/credential.secret`) is on it.

- **A. Seal always**: `host+tpm2` with a TPM, `host` without. One weak host, one unit, one read path; without a TPM it
  gains nothing against a copied disk, and costs nothing.
- **B. Seal only with a TPM**; without one, `identity.json` as today. Honest about what host-only sealing buys, but two
  shapes of weak host, two units, two read paths, and the installer chooses between them.

## Acceptance Signals

- `curl … | sudo sh -s -- --key <key>` on a machine with a TPM installs a weak host: no `identity.json` in its data
  folder, `/etc/credstore.encrypted/cogito-supervisor-identity` sealed with the TPM, and the closing message says both
  the key and the identity are protected, and how.
- Copying that disk to another machine and starting the supervisor there: it can't read its identity and stops.
- Disabling it in the web app and restarting the service: stopped with exit 3, as any weak host.

## Architectural Fit

`local`'s installer and unit (`Cogito.Supervisor.Providers.Local/Installation`), and the `cogito2` key source's
identity (`Cogito.Supervisor.Connection`: `IdentityFile`, `ReleasedStoreKey`). Nothing on the platform or in the
protocol changes (ADR-0045).

## Compatibility

- **`install`'s default changes**: `cogito2` on every machine (was: by the machine, ADR-0040). A machine that must
  start offline installs with `--key-source systemd`, as before.
- **The unit of a weak host** gains `LoadCredentialEncrypted=identity:…`. An installed weak host keeps its unit and
  `identity.json` until reinstalled; `IdentityFile` still reads `identity.json` when there is no credential.
- **The command line**: `--key` at start is refused (exit 2) for a supervisor whose identity is sealed. Exit code 2
  already means "no store key".
- **The store, the protocol, provider kinds, what is reported**: unchanged.

## Requirements

### Functional

- **FR1** `install` chooses `cogito2` unless `--key-source systemd` is given.
- **FR2** With `cogito2`, `install` connects the supervisor with `ReleasedStoreKey` given a `save` that seals instead
  of writing: `systemd-creds encrypt --with-key=host+tpm2|host --name=identity - /etc/credstore.encrypted/cogito-<name>-identity`,
  the content on standard input, then `chown root:root` and `chmod 600`. `identity.json` is never written. A seal that
  fails fails the install before the unit is written.
- **FR3** The weak host's unit: `LoadCredentialEncrypted=identity:/etc/credstore.encrypted/cogito-<name>-identity`,
  `--key-source cogito2`, `RestartPreventExitStatus=3 4 5`. The installer's preflight passes the same credential.
- **FR4** `IdentityFile.Read(data, credentialsDirectory)` reads `<credentialsDirectory>/identity` when there is one,
  else `<data>/identity.json`; a credential that isn't an identity is refused as a damaged `identity.json` is (exit 2).
- **FR5** `ReleasedStoreKey` refuses a connection key given at start (`--key`) that isn't the sealed identity's
  connection, before the platform is called (exit 2): `This supervisor's identity is sealed to this machine, and a new
  connection key can't be taken at start: reinstall it with the new key ('sudo ./supervisor.sh uninstall', then
  install).`
- **FR6** `install`'s closing message for a weak host says the key is released by Cogito² at every start and disabling
  the supervisor stops it, and that its identity is sealed with this machine's TPM, or, without one, with a secret on
  the same disk, so that whoever has the disk can ask for the key until the supervisor is disabled.
- **FR7** `uninstall` removes `/etc/credstore.encrypted/cogito-<name>-identity` with the unit.
- **FR8** The `local` README: the default, `--key-source systemd` for offline starts, the sealed identity, rekeying by
  reinstalling.

### Non-functional

- **Security** — the identity exists in the clear only in the installer's memory and in the unit's
  `$CREDENTIALS_DIRECTORY` (a non-swappable, service-private tmpfs); never in a file on disk.
- **Reliability** — a weak host restarts on exit 2 while the platform is unreachable, as Feature 0025.
- **Observability** — the start logs which identity it read: the sealed credential, or `identity.json` (with the
  existing warning about its plaintext).

## Acceptance Criteria

```gherkin
Feature: A weak host's identity is sealed where it can be

  Scenario: A machine with a TPM, no key source named
    Given a machine where "systemd-creds has-tpm2" succeeds
    When the supervisor is installed with "--key <key>"
    Then it is installed with "--key-source cogito2"
    And its identity is sealed with "--with-key=host+tpm2" to /etc/credstore.encrypted/cogito-supervisor-identity
    And no identity.json was ever written to its data folder
    And the unit loads the credential "identity"

  Scenario: A machine without a TPM
    Given a machine where "systemd-creds has-tpm2" fails
    When the supervisor is installed
    Then its identity is sealed with "--with-key=host"
    And the installer says whoever has the disk can ask for the key until the supervisor is disabled

  Scenario: systemd named
    When the supervisor is installed with "--key-source systemd"
    Then its store key is sealed as Feature 0024 has it, and no identity credential is made

  Scenario: The service reads its sealed identity
    Given an installed weak host
    When it starts under its unit
    Then it reads its identity from $CREDENTIALS_DIRECTORY/identity, is released its key, and opens its store

  Scenario: A new connection key at start is refused
    Given a supervisor whose identity is sealed
    When it is started with "--key <another key>"
    Then it stops with exit 2, saying to reinstall it with the new key
    And the platform is not called

  Scenario: The same connection key at start
    Given a supervisor whose identity is sealed
    When it is started with "--key" naming the sealed connection
    Then it starts as without it

  Scenario: Sealing fails
    Given "systemd-creds encrypt" fails while sealing the identity
    When the supervisor is installed
    Then the install fails, naming the step, and no unit is written

  Scenario: An installed weak host from before
    Given a weak host installed with identity.json and no identity credential
    When it starts
    Then it reads identity.json and logs the warning about its plaintext, as before

  Scenario: Uninstall
    Given an installed weak host
    When "supervisor.sh uninstall" runs
    Then its unit and its identity credential are removed

  Scenario: Run by hand, with no credential
    Given "cogito-supervisor --data <folder> --key-source cogito2 --key <key>" run by hand
    When it starts
    Then it writes identity.json, as before
```

## Scope Boundaries

- **The gateway**: cogitosystems/cogito2#279, which adopts this shape.
- **Sealing an installed weak host in place**: a reinstall (Principle 8).
- **What is reported**: unchanged (`cogito2`, `platform`).
- **A rekey verb**: not added; reinstalling takes a new key.
- **Windows and containers**: `install` is Linux with systemd; a container's or Azure's weak host isn't installed this
  way.

## Design

### `Cogito.Supervisor.Connection`

- `IdentityFile`: `byte[] Serialize(ConnectionKey, IdentityKey)` (what `Write` writes, now shared);
  `Read(string dataDirectory, string? credentialsDirectory = null)` answers the credential's identity first, with
  `IdentitySource` (`Credential` or `File`) beside it.
- `ReleasedStoreKey`: constructor gains `string? credentialsDirectory = null` and `Action<ConnectionKey, IdentityKey>?
  save = null` (default: `IdentityFile.Write(data, …)`); `Settle` refuses a different given key when the held identity
  came from the credential (FR5). The host passes `$CREDENTIALS_DIRECTORY`.

### `local`'s installer

```text
source = options.KeySource ?? Cogito2                                    (FR1)
tpm    = has-tpm2 succeeds
if Cogito2:
   ConnectWeakHost(data, connection, save: (c, i) => sealed = IdentityFile.Serialize(c, i))
   systemd-creds encrypt --with-key=(tpm ? host+tpm2 : host) --name=identity - <identity credential>   (stdin: sealed)
   zero sealed; chown root:root; chmod 600
SystemdUnit.Render(…, Cogito2): + LoadCredentialEncrypted=identity:<identity credential>
CheckAsync: --property=LoadCredentialEncrypted=identity:<identity credential>
closing message (FR6); uninstall deletes the identity credential (FR7)
```

`SystemdUnit.IdentityCredentialPath(name)` = `/etc/credstore.encrypted/cogito-<name>-identity`.

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| The gateway adopts this shape (its `connect`, Setup's unit) | cogitosystems/cogito2#279 | Open; a comment points at this spec |

Nothing here waits for it.

## Implementation Plan

One session, after Feature 0025.

1. **Identity** — `IdentityFile.Serialize`, `Read` with the credential; `ReleasedStoreKey`'s `credentialsDirectory`,
   `save`, and the refusal; `SupervisorProgram` passes `$CREDENTIALS_DIRECTORY`.
2. **Installer** — the default; `ConnectWeakHost` with the sealing `save`; the seal; `SystemdUnit.Render` and
   `IdentityCredentialPath`; `CheckAsync`; the closing message; `Uninstall`.
3. **Docs** — the `local` README.
4. **Tests** — below.

## Testing Strategy

| Scenario | Layer | How |
|---|---|---|
| Credential read first; `identity.json` otherwise; damaged credential | Unit | `Connection.Tests` (`IdentityFileTests`) over a temporary credentials folder |
| A different `--key` refused before the platform is called; the same one accepted | Unit | `ReleasedStoreKeyTests` with the fake platform recording no request |
| Default `cogito2`; seal arguments with and without a TPM; no `identity.json` written; a failed seal | Unit | `InstallTests` (`FakeHost.HasTpm`, the fake platform) |
| The unit; the preflight's property; uninstall | Unit | `SystemdUnitTests`, `InstallTests` |
| A real install with a TPM; the disk copied elsewhere | Manual | On a machine with a TPM (or a VM with a vTPM): install with the one-line installer; check no `identity.json`; `systemctl cat` shows the credential; disable and restart (exit 3); copy the disk image to another VM and start: the credential can't be decrypted, and it stops |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| The manual procedure, once, before release | Owner | Open |
| Comment on cogitosystems/cogito2#279 pointing at this spec | Claude, with the commit | Open |

## Open Questions

None.

## Definition of Ready

| Item | | |
|---|---|---|
| Narrative | Met | |
| Independent | Met | Implemented after Feature 0025 (Ready), which it changes; nothing in cogito2 needed |
| Single session | Met | Four steps |
| Negotiable | Met | |
| Testable | Met | Unit, and a written manual procedure |
| Gherkin | Met | Happy (TPM, no TPM, the service reads it), sad (a new key at start, a failed seal), edge (an older weak host, run by hand, the same key) |
| Acceptance signals | Met | |
| Test layers | Met | |
| Out of scope | Met | |
| Design committed | Met | |
| Cross-repository work | Met | cogitosystems/cogito2#279 |
| Compatibility | Met | The default; the unit; `--key` at start |
| Nothing unpublishable | Met | |
| Private dependencies | Met | None added |
| ADRs | Met | ADR-0045 |
| Secrets | Met | The identity never on disk in the clear; sealed with the TPM where there is one |
| Access | Met | `install` as root; the credential root's, `0600`, given to the service alone |
| Observability | Met | Which identity was read |
| Failure modes | Met | A failed seal fails the install; the platform unreachable as Feature 0025 |
| Non-development tasks | Met | |

## References

- #30; #24, #25 (ADR-0038, ADR-0039, ADR-0040); cogitosystems/cogito2#279
- cogito2 ADR-0260, ADR-0266, ADR-0271, ADR-0276, ADR-0279
