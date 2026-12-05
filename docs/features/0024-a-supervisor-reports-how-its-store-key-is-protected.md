# Feature 0024: A supervisor reports how its store key is protected

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #24   |
| ADRs   | ADR-0038, ADR-0039 |

## Narrative

> As the owner of a supervisor
> In order to know whether a stolen disk would give away its store key
> I want the supervisor to report how its store key is protected

## Problem

How a supervisor's store is protected is known only on its machine, and only once. `supervisor.sh install` runs
`systemd-creds has-tpm2` after sealing the key and prints either that the key is sealed with the TPM or that "this
machine has no TPM that systemd can use: the store key is sealed with a secret on the same disk, so whoever has the disk
has the key" (`Installer.InstallAsync`, step 9). Nothing reports it to the platform, so an owner sees a supervisor on a
machine without a TPM as connected, Official and passing its preflight, with nothing saying its key is only as safe as
its disk.

What a supervisor knows today, by store and key source (`SupervisorProgram`, `StoreKeyOptions.Resolve`):

| Store | Key source | Where the key is | Does the disk alone give it away? |
|---|---|---|---|
| `file` | `systemd`, sealed `host+tpm2` | A credential sealed with the TPM and the host secret | No |
| `file` | `systemd`, sealed `host` only | A credential sealed with `/var/lib/systemd/credential.secret`, on the same disk | Yes |
| `file` | `dpapi` | `secrets.key`, DPAPI `CurrentUser` | Only with the user's credentials |
| `file` | `keyvault` | A Key Vault secret, through the workload identity | No |
| `file` | `configuration` | An environment variable or user secrets | Whoever has the configuration has it |
| `file` | `cogito2` | Released by the platform at every start (cogito2 ADR-0271, ADR-0276); the identity key beside the store in plaintext | Until the supervisor is disabled |
| `keyvault` | — (none) | No store key: each entry is a vault secret (ADR-0035) | No |
| `file` | a fork's own `IStoreKeySource` | Unknown to the platform | Unknown |

The process can't read the sealed credential to learn how it was sealed: the unit gives it the decrypted copy in
`$CREDENTIALS_DIRECTORY`, and the sealed file in `/etc/credstore.encrypted` is root's, `0600`.


## Acceptance Signals

- An owner opens a supervisor on the platform (once cogitosystems/cogito2#274 shows it) and sees `systemd` with
  `disk` for one installed on a machine without a TPM, and `systemd` with `hardware` for one with a TPM.
- `supervisor.sh install` on a machine without a TPM prints, as today, that whoever has the disk has the key, and its
  unit's `ExecStart` ends `--key-source systemd --key-protection disk`.
- A supervisor's first heartbeat after start, as the stand-in platform records it, carries `key_source` and
  `key_protection`.

## Architectural Fit

- **The client library** (`Cogito.Supervisor.Connection`): the host report gains the two fields, sent with enrolment
  and the heartbeat as `build` is (ADR-0018).
- **The secret store** (`Cogito.Supervisor.Secrets`, `.Azure`): each `IStoreKeySource` says what protects it
  (ADR-0038); `systemd` reads `KeyProtection` (ADR-0039).
- **The host** (`Cogito.Supervisor.Host`): settles what is reported, from the source or from `Store=keyvault`.
- **`local`'s installer** (`Cogito.Supervisor.Providers.Local/Installation`): seals explicitly and records it in the
  unit (ADR-0039).
- **The protocol** (`protocol/`): version `1.4`.

## Compatibility

- **The protocol: `1.4`, additive.** Two optional properties on `enroll-request` and `signed-beat`. A platform that
  doesn't know them ignores them (ADR-0011); a supervisor that doesn't send them is read as not reporting.
- **The command line: a new switch, `--key-protection`** (setting `KeyProtection`), read only with `--key-source
  systemd`. Nothing existing changes meaning; no exit code is added.
- **`IStoreKeySource`** gains a member with a default, so a source implemented elsewhere still compiles.
- **An installed unit** without the switch keeps working and reports `key_source: systemd` and no `key_protection`
  until it is reinstalled (Principle 8) or the switch is added by hand.
- **The store and its key names**: unchanged. The sealed credential's file is unchanged in name and place; how it is
  sealed is now explicit rather than `auto`, which picks the same keys.

## Requirements

### Functional

- **FR1** A supervisor reports `key_source` and `key_protection` with enrolment and with the host report on the
  heartbeat, each left out when it is unknown (ADR-0038).
- **FR2** `key_source` is the name `--key-source` was given, lower-case; absent with `Store=keyvault`.
- **FR3** `key_protection` is answered by the source: `keyvault` → `vault`, `cogito2` → `platform`, `dpapi` →
  `account`, `configuration` → `configuration`, `systemd` → its `KeyProtection` setting. With `Store=keyvault` it is
  `vault`.
- **FR4** `systemd` reports `hardware` or `disk` as `KeyProtection` says, and nothing when it is unset. Any other value,
  or `KeyProtection` given with another source, logs a warning, reports nothing, and doesn't stop the start
  (ADR-0039).
- **FR5** `install` runs `systemd-creds has-tpm2` before sealing; it seals with `--with-key=host+tpm2` where that
  succeeds and `--with-key=host` where it doesn't; the unit's `ExecStart` and the installer's preflight carry
  `--key-protection hardware` or `disk` to match; the closing message is worded from the same answer.
- **FR6** `protocol/` is version `1.4`: `enrolment-and-presence.md` describes both fields and the vocabulary, the two
  schemas and samples carry them, `README.md` says what `1.4` added, and `versions.json` says `"protocol": "1.4"`
  (ADR-0042; Feature 0027 makes the file, and is implemented first).

### Non-functional

- **Reliability** — reporting never stops a supervisor: a bad `KeyProtection` is a warning. The install fails only
  where systemd says it has a TPM and then can't seal with it.
- **Security** — reported, never relied on (Principle 3). Neither field carries the key, a path to it, or anything
  derived from it. `Description` (free text with paths) is never sent.
- **Observability** — the start's log line says the source and, where known, what protects it: `The secret store's key
  comes from the key source systemd (…), protected by: disk.`

## Acceptance Criteria

```gherkin
Feature: A supervisor reports how its store key is protected

  Scenario: A supervisor installed on a machine with a TPM reports hardware
    Given a Linux machine where "systemd-creds has-tpm2" succeeds
    When the supervisor is installed with "supervisor.sh install"
    Then the store key is sealed with "--with-key=host+tpm2"
    And the unit's ExecStart carries "--key-source systemd --key-protection hardware"
    And its first heartbeat carries key_source "systemd" and key_protection "hardware"

  Scenario: A supervisor installed on a machine without a TPM reports disk
    Given a Linux machine where "systemd-creds has-tpm2" fails
    When the supervisor is installed
    Then the store key is sealed with "--with-key=host"
    And the unit's ExecStart carries "--key-protection disk"
    And the installer says whoever has the disk has the key
    And its enrolment and first heartbeat carry key_source "systemd" and key_protection "disk"

  Scenario Outline: Each source reports what protects it
    Given a supervisor started with "--key-source <source>"
    When it beats for the first time
    Then the beat carries key_source "<source>" and key_protection "<protection>"

    Examples:
      | source        | protection    |
      | cogito2       | platform      |
      | keyvault      | vault         |
      | dpapi         | account       |
      | configuration | configuration |

  Scenario: A supervisor whose store is a Key Vault reports vault and no source
    Given a supervisor started with "--store keyvault"
    When it beats for the first time
    Then the beat carries key_protection "vault" and no key_source

  Scenario: A unit installed before this reports its source alone
    Given a supervisor started with "--key-source systemd" and no "--key-protection"
    When it beats for the first time
    Then the beat carries key_source "systemd" and no key_protection

  Scenario: A protection systemd doesn't know is a warning, not a stop
    Given a supervisor started with "--key-source systemd --key-protection tpm"
    When it starts
    Then it logs a warning that "tpm" is not hardware or disk
    And it starts, and its beat carries key_source "systemd" and no key_protection

  Scenario: A protection given with another source is ignored
    Given a supervisor started with "--key-source configuration --key-protection hardware"
    When it starts
    Then it logs a warning that --key-protection is read only with the key source systemd
    And its beat carries key_protection "configuration"

  Scenario: A TPM that is found but can't seal fails the install
    Given a machine where "systemd-creds has-tpm2" succeeds
    And "systemd-creds encrypt --with-key=host+tpm2" fails
    When the supervisor is installed
    Then the install fails, saying the TPM couldn't seal the key
    And no unit is written

  Scenario: A platform that doesn't know the fields still takes the beat
    Given the stand-in platform at protocol 1.3, which ignores what it doesn't know
    When a supervisor reports key_source and key_protection
    Then its enrolment and beats are accepted as before
```

## Scope Boundaries

- **Showing it, storing it, filtering by it**: the platform's, cogitosystems/cogito2#274.
- **Installing a weak host** (`--key-source cogito2` from the installer): #25. That unit carries no `--key-protection`;
  `cogito2` answers `platform` itself.
- **Proving it**: reported, not attested. No TPM quote, no signature over the fields.
- **Migrating installed units**: no `upgrade` step rewrites an existing unit; reinstall, or add the switch by hand.
- **Gateways' host report**: Setup is cogito2's (cogito2#274 asks it as an open question).
- **A preflight check** warning of `disk`: not asked for; the platform shows it instead.

## Design

### Wire (protocol `1.4`)

`enroll-request` and `signed-beat` gain, both optional, `["string", "null"]`:

```json
{ "key_source": "systemd", "key_protection": "disk" }
```

- `key_source`: pattern `^[a-z0-9]+(-[a-z0-9]+)*$`, at most 32.
- `key_protection`: a string, not an `enum` in the schema, so that a later value isn't a schema violation; the page
  lists the six values and says a reader treats one it doesn't know as absent.

### Types

- `Cogito.Supervisor.Secrets.KeyProtection` (new, static): the six values as `const string`s (`Hardware = "hardware"`,
  `Vault`, `Platform`, `Account`, `Disk`, `Configuration`) and `bool IsKnown(string?)`.
- `IStoreKeySource`: `string? Protection => null;` (ADR-0038).
- `SystemdCredentialStoreKey(string? credentialsDirectory, string? protection = null)`: answers `protection`.
- `DpapiStoreKey.Protection => KeyProtection.Account`; `ConfiguredStoreKey` → `Configuration`; `KeyVaultStoreKey` →
  `Vault`; `ReleasedStoreKey` → `Platform`.
- `StoreKeyOptions`: `KeyProtectionKey = "KeyProtection"`, mapped from `--key-protection` in `SwitchMappings`.
  `Resolve` passes it to `systemd` when it is `hardware` or `disk`, warns otherwise, and warns when it's set with another
  source. Its log line names the protection when there is one. `public static string? NameOf(IConfiguration)`: the
  named source, trimmed and lower-case, once `Resolve` has accepted it.
- `HostReport`: gains `string? KeySource = null, string? KeyProtection = null`.
- `Connector`: gains `HostReport Host { get; init; } = HostReport.Current;`. `ConnectionClient.EnrollDetailedAsync`
  sends `connector.Host.Build`, `.KeySource`, `.KeyProtection`; `HeartbeatService.BeatAsync` takes the host from the
  connector (the `ReportedVersion` override stays).
- `EnrollRequest`, `SignedBeat`: `string? KeySource = null, string? KeyProtection = null`, written only when not null.

### The host

In `SupervisorProgram`, once the store is settled and before `ReleasedStoreKey` or `AddConnection` take the connector:

```text
Store=keyvault          → connector with Host = Current with { KeyProtection = vault }
source named <name>     → connector with Host = Current with { KeySource = <name>, KeyProtection = source.Protection }
```

`cogito2`'s source is built inside `Resolve`'s callback, so the connector it takes is made there with
`KeySource = "cogito2"`, `KeyProtection = KeyProtection.Platform`.

### The installer

```text
tpm = systemd-creds has-tpm2 succeeds                    (moved from step 9 to before step 5)
systemd-creds encrypt --with-key=(tpm ? host+tpm2 : host) --name=store-key - <credential>
protection = tpm ? hardware : disk
SystemdUnit.Render(name, binary, data, service, protection)
  ExecStart=<binary> --data <data> --key-source systemd --key-protection <protection>
CheckAsync(… , protection)                                (the preflight runs as the unit does)
closing message from tpm, worded as today
```

A failed `encrypt` with `host+tpm2` is an `InstallException` naming the TPM, before the unit is written.

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| Store `key_source` and `key_protection` with the supervisor's host, show them, update its protocol copy to `1.4` | cogitosystems/cogito2#274 | Open |

Nothing here waits for it: a platform at `1.3` ignores the fields.

## Implementation Plan

1. **Protocol** — `protocol/enrolment-and-presence.md` (both tables, a section *The store's protection*),
   `schemas/enroll-request.schema.json`, `schemas/signed-beat.schema.json` (descriptions say `1.4`),
   `samples/enroll-request.json`, `samples/signed-beat.json`, `README.md` (version `1.4` and what it added),
   `versions.json` (`1.4`).
2. **Secrets** — `KeyProtection.cs` (new); `IStoreKeySource.Protection`; `Protection` on `SystemdCredentialStoreKey`
   (constructor parameter), `DpapiStoreKey`, `ConfiguredStoreKey`; `StoreKeyOptions.KeyProtectionKey`, the switch
   mapping, the warnings and log line in `Resolve`, `NameOf`. `KeyVaultStoreKey.Protection` in `.Azure`.
3. **Connection** — `HostReport` (two properties), `Connector.Host`, `EnrollRequest` and `SignedBeat` (two
   properties), `ConnectionClient.EnrollDetailedAsync`, `HeartbeatService.BeatAsync`, `ReleasedStoreKey.Protection`.
4. **Host** — `SupervisorProgram`: settle the connector's `Host` from `Store` or the source, before it is handed on.
5. **Installer** — `Installer.Install`: `has-tpm2` before step 5, explicit `--with-key`, the failure, `protection` to
   `SystemdUnit.Render` and `CheckAsync`; `SystemdUnit.Render` gains the parameter.
6. **Docs** — `src/Cogito.Supervisor.Local/README.md` (the switch, and adding it to an older unit by hand);
   `docs/product/UbiquitousLanguage.md` (*Key protection*).

## Testing Strategy

| Scenario | Layer | How |
|---|---|---|
| TPM → `host+tpm2`, `hardware` in the unit | Unit | `InstallTests` with `FakeHost` answering `has-tpm2` 0; asserts the `encrypt` arguments and the rendered unit |
| No TPM → `host`, `disk`, closing message | Unit | `InstallTests`, `has-tpm2` non-zero |
| TPM found, sealing fails | Unit | `InstallTests`, `encrypt` non-zero; no unit written |
| `Render` with each protection | Unit | `SystemdUnitTests` (snapshot of the unit) |
| Each source's `Protection`; `KeyProtection` warnings | Unit | `StoreKeyOptionsTests` |
| `key_source`, `key_protection` on enrolment and the first beat, absent when null | Unit | `ConnectionClientTests`, `HeartbeatServiceTests` against the recorded bodies; `Cogito.Supervisor.Protocol.Tests` validates the samples against the schemas |
| `Store=keyvault` → `vault`, no source; `systemd` without the switch | Unit | `Host.Tests` (`StoreTests`, `StoreKeyTests`) through the connector's `Host` |
| End to end: the stand-in platform records both fields | End to end | `EnrolmentTests` (beside its `build` assertions): the stand-in platform records `key_source` and `key_protection` on enrolment and the beat, as the suite's key source gives them |
| A real install on a machine without a TPM | Manual | On a Raspberry Pi or a VM without a vTPM: install, `systemctl cat cogito-supervisor` shows `--key-protection disk`; the stand-in platform or `journalctl` shows the beat's fields |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Reinstall, or add `--key-protection disk` by hand to, the production supervisor without a TPM, once released | Owner | Open |

## Open Questions

None.

## Definition of Ready

| Item | | |
|---|---|---|
| Narrative | Met | |
| Independent | Met | Implemented after Feature 0027 (Ready), which makes `protocol/versions.json`; cogitosystems/cogito2#274 consumes it, and a `1.3` platform ignores the fields |
| Single session | Met | Six steps, each small |
| Negotiable | Met | The outcome is the two fields; the plan is a means |
| Testable | Met | Unit and end to end, and a written manual install |
| Gherkin | Met | FR1–FR6: happy, sad (bad `KeyProtection`, a TPM that can't seal) and edge (older unit, `Store=keyvault`, older platform) |
| Acceptance signals | Met | |
| Test layers | Met | *Testing Strategy* |
| Out of scope | Met | |
| Design committed | Met | |
| Cross-repository work | Met | cogitosystems/cogito2#274 |
| Compatibility | Met | Protocol `1.4`, `--key-protection`, `IStoreKeySource`, older units |
| Nothing unpublishable | Met | No private host is named |
| Private dependencies | Met | None added |
| ADRs | Met | ADR-0038, ADR-0039 |
| Secrets | Met | Nothing secret is reported; the store key's sources are unchanged |
| Access | Met | Reported over the signed beat and token-proved enrolment, as today; a forged value misleads only its own owner |
| Observability | Met | The start's log line names the protection; warnings for a bad `KeyProtection` |
| Failure modes | Met | Reporting never stops a start; a TPM that can't seal fails the install before the unit is written |
| Non-development tasks | Met | |

## References

- #24; #25 (a supervisor without a TPM installs as a weak host); cogitosystems/cogito2#274 (the platform stores and
  shows it)
- ADR-0011, ADR-0012, ADR-0018, ADR-0035, ADR-0038, ADR-0039, ADR-0042; cogito2 ADR-0263, ADR-0266, ADR-0271, ADR-0276
