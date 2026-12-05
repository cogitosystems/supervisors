# Feature 0025: A supervisor on a machine without a TPM installs as a weak host

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #25   |
| ADRs   | ADR-0040 |

> **Superseded in part by Feature 0030 (ADR-0045), implemented after this one:** once a weak host's identity is
> sealed, `install` chooses `cogito2` on every machine. This spec is built as written first, so that no machine with a
> TPM is installed with a plaintext identity in between.

## Narrative

> As someone installing a supervisor on a machine without a TPM
> In order to be able to cut a stolen machine off, rather than lose its store key for good
> I want the installer to install it as a weak host, whose key Cogito² holds and releases at every start

## Problem

`supervisor.sh install` always writes `--key-source systemd` into the unit (`SystemdUnit.Render`). On a machine without
a TPM, `systemd-creds` seals the store key with a secret on the same disk, so whoever has the disk has the key for good,
and disabling the supervisor on the platform changes nothing for them.

The weak host is already built (cogito2 ADR-0266, ADR-0271, ADR-0276): the platform holds a store key for every
supervisor, and the key source `cogito2` (`ReleasedStoreKey`) asks for it at every start, so disabling or deleting the
supervisor refuses its next start. The installer can't install one: today it means running the supervisor by hand with
`--key-source cogito2`, outside the unit the installer writes.

### What the code does today

- **Install** (`Installer.Install`): takes the connection key (`--key`, or asked), makes a store key (or reads one with
  `--store-key -`), opens `secrets.dat` with it and saves the connection in it (`SaveConnection`), seals the key to
  `/etc/credstore.encrypted/cogito-<name>-store-key`, places the launcher and sudoers rule, writes the unit, runs
  `check` as the service would (`CheckAsync`, with the credential), starts the service, and words its closing message
  from `systemd-creds has-tpm2` (after ADR-0039, from the same answer it sealed with).
- **`cogito2`** (`ReleasedStoreKey`): its identity and connection live beside the store in `identity.json` (`0600`,
  `IdentityFile`), written only once the platform has released the key to that identity. A connection key is taken from
  `--key`, `Connection:InitialKey` or the console; `check` takes none. With the platform unreachable it tries for a
  minute, then exits `2`. A refusal exits `3`, `4` or `5`.
- **The unit**: `RestartPreventExitStatus=2 3 4 5`, so a weak host that couldn't reach the platform at boot would stay
  down.
- **Uninstall**: removes the unit, the credential, the sudoers rule and launcher; keeps the data folder unless
  `--delete-data`, saying it opens nothing without the store key.

## Approach

**Chosen: the machine decides; `--key-source` overrides.** Where `systemd-creds has-tpm2` fails, install as a weak
host (`cogito2`); where it succeeds, as today (`systemd`). `install --key-source systemd|cogito2` chooses either way.
The one-line installer does the right thing unasked (Principle 8: the environment makes the choice); a machine that
must start offline keeps `systemd` by saying so.

Rejected: **opt in only** (`--key-source cogito2`), which leaves the one-line installer's default as weak as the disk;
**asking** where there is no TPM, which still needs a default when run unattended.

### How a weak host gets its connection: as the gateway does

Decided: **follow the gateway** (cogito2 ADR-0271, ADR-0279). There, Setup's `install` hands the connection key on
standard input to the gateway's own `connect --data <folder> --key - --key-source systemd|cogito2`, which with
`cogito2` makes the identity, enrols, writes `<data>/identity.json` (`0600`), is released the store key once to prove
it, opens or creates the store, gives the files to the unit's user, and exits with the beat's codes (0 connected, 2
unable, 3 disabled, 4 wrong kind, 5 replaced), which Setup returns unchanged. The unit names `--key-source cogito2`,
has no `LoadCredentialEncrypted=`, and `RestartPreventExitStatus=3 4 5` (2 is restarted). A key source can't change in
place: purge, then install with the other one and a new connection key.

The supervisor's `install` already runs in the supervisor's own program, as root, so it is both Setup and `connect`:

| The gateway | The supervisor's `install`, with `cogito2` |
|---|---|
| `connect` makes the identity, enrols, is released the key once, writes `identity.json` | The same, in process: `ReleasedStoreKey.Read` with the given key, the key zeroed at once |
| `connect` opens or creates `secrets.dat` | The same: `SecretStoreComposition.Open` with the released key, then closed |
| Files given to the unit's user | The data folder `chown -R`'d to `cogito-<name>`, as today |
| Exit codes 2–5 passed through by Setup | `install` exits 2, 3, 4 or 5 as the release did, before the unit is written |
| No sealed credential; `RestartPreventExitStatus=3 4 5` | The same |
| A key source can't change in place | `install` already refuses over an installed unit; `uninstall` then `install` |
| Connection key on standard input (`--key -`) | `install --key <key>` or asked, as today (not changed here) |

Rejected: writing `identity.json` unconnected (a wrong key found only in the journal, and `IdentityFile`'s rule
broken); a one-shot credential carrying the key to the first start (a token on disk until then).

### Where the defaults differ

Decided: **the machine decides, and the difference is recorded** (ADR-0040). Setup's `install` defaults to `cogito2`
on every machine (cogito2 ADR-0279); a supervisor seals where it can (cogito2 ADR-0276), so a machine with a TPM keeps
its identity sealed.

### Moving an installed supervisor across

Decided: **reinstall** (A below), written in the `local` README.

A supervisor installed with `systemd` on a machine without a TPM (one runs in production today) has a `secrets.dat`
encrypted under a key it made; the platform's key for it doesn't open it. The store holds only the identity and the
saved connection, both of which a weak host keeps in `identity.json` instead, and a weak host's identity is made new
when a connection key is accepted (cogito2 ADR-0260). The rest of the data folder is logs and a bundle cache. Gateways
on the machine are Setup's, and `uninstall` keeps them.

- **A. Reinstall.** `sudo ./supervisor.sh uninstall --delete-data`, reissue its connection key in the web app, then
  `install --key <new key>`, which now chooses `cogito2`. Written in the `local` README; nothing built (Principle 8).
  Its harnesses are untouched; it is the same supervisor on the platform.
- **B. Reinstall over the kept folder.** `uninstall` (folder kept), then `install` with a reissued key: with
  `cogito2`, a `secrets.dat` the platform's key doesn't open is moved aside (`secrets.dat.old`) rather than refused.
  Keeps logs; a second rule for when a store may be set aside.
- **C. A `rekey` verb** that moves an installed supervisor between key sources in place. No reissue for a sealing
  target, but a new command for a one-off move, and the identity must be made new anyway for `cogito2`.

The trade-off is stated at install: a weak host's identity key is in plaintext beside the store (`identity.json`,
`0600`, the recorded exception to Principle 1), so a fresh disk thief can still ask for the key until the supervisor is
disabled, and it can't start while the platform is unreachable.

## Acceptance Signals

- `curl … | sudo sh -s -- --key <key>` on a Raspberry Pi without a TPM ends saying the supervisor is a weak host: its
  key is released by Cogito² at every start, and disabling it in the web app stops it.
- `systemctl cat cogito-supervisor` shows `--key-source cogito2`, no `LoadCredentialEncrypted=`, and
  `RestartPreventExitStatus=3 4 5`.
- Disabling the supervisor in the web app, then `systemctl restart cogito-supervisor`, leaves it stopped with exit 3.
- Rebooting the machine with its network down: the service fails, restarts every 10 seconds, and connects once the
  network is back.
- Once #24 is in, the platform shows it as `cogito2`, `platform`.

## Architectural Fit

`local`'s installer (`Cogito.Supervisor.Providers.Local/Installation`) only. It uses the key source `cogito2` as it is
(`ReleasedStoreKey`, `Cogito.Supervisor.Connection`) and the store as it is (`SecretStoreComposition`). Nothing in the
host, the protocol or the platform changes (ADR-0040). Written against Feature 0024 (Ready, implemented first): the
installer's `has-tpm2` before sealing and `SystemdUnit.Render`'s `protection` are 0024's.

## Compatibility

- **The command line: `install --key-source systemd|cogito2`**, new and optional. Without it, a machine with a TPM
  installs as today; a machine without one now installs as a weak host. `--store-key -` with `cogito2` is refused
  (exit 2). `install`'s exit codes gain 3, 4 and 5, the release's, only with `cogito2`.
- **The unit**: unchanged for `systemd`. A unit installed before keeps working; nothing rewrites it.
- **The store and its key names**: unchanged. A weak host's `identity.json` is the existing `cogito2` layout
  (`IdentityFile`).
- **The protocol, provider kinds, the supervisor's own command line**: unchanged.

## Requirements

### Functional

- **FR1** `install` chooses `cogito2` where `systemd-creds has-tpm2` fails and `systemd` where it succeeds, unless
  `--key-source systemd|cogito2` names one; any other value is refused before anything is made (exit 2).
- **FR2** With `cogito2`, after the connection key is taken and before the user, unit or rule is made, `install`
  connects the supervisor: `ReleasedStoreKey.Read(data)` with the given key (a new identity, enrolment, the store key
  released, `identity.json` written), the store opened or created with the key, then closed, and the key zeroed.
- **FR3** A refusal or an unreachable platform at FR2 ends `install` with the release's exit code (2, 3, 4, 5) and its
  message; no user, unit, rule or launcher is made.
- **FR4** A `secrets.dat` in the data folder that the released key doesn't open ends `install` (exit 2), saying the
  folder was made for another key: uninstall with `--delete-data`, or install into an empty folder.
- **FR5** With `cogito2` nothing is sealed: no `systemd-creds encrypt`, no file in `/etc/credstore.encrypted`.
- **FR6** The unit with `cogito2`: `ExecStart=<binary> --data <data> --key-source cogito2`, no
  `LoadCredentialEncrypted=`, `RestartPreventExitStatus=3 4 5`, the rest as today.
- **FR7** The installer's preflight with `cogito2` runs `check --data <data> --key-source cogito2` as the service's
  user, with no credential property.
- **FR8** The closing message with `cogito2` says: the key is released by Cogito² at every start, and disabling the
  supervisor in the web app stops it; its identity key is in `<data>/identity.json`, protected only by its permissions;
  it can't start while the platform is unreachable, and is started again until it can; to seal it to this machine
  instead, install with `--key-source systemd`. Where `has-tpm2` failed and `systemd` was named, the message about the
  disk (Feature 0024) stands.
- **FR9** `--store-key -` with `cogito2`, named or chosen, is refused before anything is made (exit 2), saying the
  platform's key is the store's; where it was chosen, it says to pass `--key-source systemd` to give one's own key.
- **FR10** `uninstall` of a weak host removes what it removes today (there is no credential); with the data folder kept
  it says the folder opens again only with a connection key for the same supervisor.
- **FR11** The `local` README: install on a machine without a TPM, `--key-source`, and moving an installed supervisor
  across (uninstall with `--delete-data`, reissue its connection key, install).

### Non-functional

- **Reliability** — at install, an unreachable platform is tried for a minute (`ReleasedStoreKey.DefaultRetry`), then
  `install` stops with exit 2 having made nothing but the data folder and `secrets.dat`/`identity.json` it wrote; a
  rerun into the same folder works. At boot, exit 2 is restarted every `RestartSec=10`. A refusal (3, 4, 5) is not.
- **Security** — the store key exists only in the installer's memory, and is zeroed. `identity.json` is `0600`, given
  to the service's user with the folder. The connection key is in the process's arguments as `--key` already is (not
  changed here).
- **Observability** — `install` prints the source it chose and why (`This machine has no TPM that systemd can use: the
  supervisor is installed as a weak host …`); the journal shows the `cogito2` source's warning about `identity.json` at
  every start, as today.

## Acceptance Criteria

```gherkin
Feature: A supervisor on a machine without a TPM installs as a weak host

  Scenario: No TPM, no key source named: a weak host
    Given a Linux machine where "systemd-creds has-tpm2" fails
    And a platform that enrols the connection key and releases the store key
    When "supervisor.sh install --data /var/lib/cogito/supervisor --key <key>" runs
    Then "<data>/identity.json" is written, mode 0600, owned by cogito-supervisor
    And "<data>/secrets.dat" opens with the platform's key
    And nothing is written to /etc/credstore.encrypted
    And the unit's ExecStart ends "--key-source cogito2", with no LoadCredentialEncrypted
    And its RestartPreventExitStatus is "3 4 5"
    And the installer says the key is released by Cogito² at every start

  Scenario: A TPM, no key source named: sealed as today
    Given a machine where "systemd-creds has-tpm2" succeeds
    When the supervisor is installed
    Then its store key is sealed with systemd-creds, and its unit names "--key-source systemd"

  Scenario: No TPM, systemd named: sealed with the host secret
    Given a machine where "systemd-creds has-tpm2" fails
    When the supervisor is installed with "--key-source systemd"
    Then its store key is sealed with "--with-key=host"
    And the installer says whoever has the disk has the key

  Scenario: A TPM, cogito2 named: a weak host
    Given a machine where "systemd-creds has-tpm2" succeeds
    When the supervisor is installed with "--key-source cogito2"
    Then it is installed as a weak host, and nothing is sealed

  Scenario Outline: The platform refuses at install
    Given a machine without a TPM
    And a platform that answers the release with <answer>
    When the supervisor is installed
    Then install exits <code> with the platform's detail
    And no user, unit, sudoers rule or launcher was made

    Examples:
      | answer                                      | code |
      | 403 urn:cogito2:supervisor:disabled         | 3    |
      | 409 urn:cogito2:supervisor:kind             | 4    |
      | 403 urn:cogito2:supervisor:deleted          | 5    |

  Scenario: The platform can't be reached at install
    Given a machine without a TPM and no route to the platform
    When the supervisor is installed
    Then install tries for a minute and exits 2, saying the platform couldn't be reached
    And no unit was written

  Scenario: Its own store key with a weak host is refused
    Given a machine without a TPM
    When the supervisor is installed with "--store-key -"
    Then install exits 2 before anything is made, saying the platform's key is the store's and to pass --key-source systemd to give its own

  Scenario: A data folder made under another key
    Given a data folder whose secrets.dat was made under a key the supervisor sealed
    When the supervisor is installed into it as a weak host with a reissued connection key
    Then install exits 2, saying the folder was made for another key: uninstall with --delete-data, or use an empty folder
    And no unit was written

  Scenario: A key source the installer doesn't know
    When the supervisor is installed with "--key-source dpapi"
    Then install exits 2 before anything is made, saying --key-source is systemd or cogito2

  Scenario: A weak host's preflight at install
    Given a supervisor being installed as a weak host
    When its preflight runs
    Then it runs "check --key-source cogito2" as cogito-supervisor, with no credential property

  Scenario: A weak host is restarted while the platform is unreachable
    Given an installed weak host whose platform is unreachable at boot
    When it exits 2 after a minute
    Then systemd starts it again after 10 seconds

  Scenario: Uninstalling a weak host and keeping its data
    Given an installed weak host
    When "supervisor.sh uninstall" runs
    Then its unit, sudoers rule and launcher are removed
    And it says its data folder opens again only with a connection key for the same supervisor
```

## Scope Boundaries

- **Moving an installed supervisor across**: a reinstall, written in the README (decided above); no verb.
- **The connection key on standard input** (`--key -`, as Setup's): not changed here; `install --key <key>` stays.
- **`check` accepting a connection key**: not needed; the installer connects before it.
- **Reporting the protection**: Feature 0024 (`cogito2` reports `platform`).
- **Containers and other hosts**: the image and the `azure` deployment name their source already.
- **The platform**: nothing; it holds every supervisor's key already (cogito2 ADR-0276). Linking a weak host to these
  instructions is an open question on cogitosystems/cogito2#274.

## Design

### `InstallOptions` and parsing

`InstallOptions` gains `StoreKeySource? KeySource` (only `Systemd` or `Cogito2`). `InstallCommand` reads
`--key-source <name>`; any other value is refused with the usage line. The usage line gains
`[--key-source systemd|cogito2]`.

### `Installer`

The constructor gains `Func<HttpMessageHandler>? platform = null` (the transport the release is sent with; tests give
the fake platform's), passed to `ReleasedStoreKey`.

```text
Install(options)
  … checks as today (Linux, root, name, data, systemd-creds, version, home, local's needs, not installed)
  tpm = has-tpm2 succeeds                                          (Feature 0024 moved it here)
  source = options.KeySource ?? (tpm ? Systemd : Cogito2)
  source == Cogito2 && options.StoreKeyFromStandardInput → Refuse  (FR9)
  1. connection = AcceptConnectionKey(options)
  if source == Cogito2:
     2c. ConnectWeakHost(data, connection)                         (FR2–FR4)
  else:
     3–5. store key, SaveConnection, seal (Feature 0024: explicit --with-key)
  2. the service's user                                           (after the connection, so a refusal makes no user)
  6. launcher, sudoers rule
  7. SystemdUnit.Render(name, binary, data, service, source, protection), chown -R, chmod 700, daemon-reload
  8. CheckAsync(binary, data, service, source, credentialPath?)
  enable --now
  9. closing message by source (FR8)
```

`ConnectWeakHost(string data, ConnectionKey connection)`:

```text
Directory.CreateDirectory(data)
using released = new ReleasedStoreKey(Connector.Supervisor with { Provider = "local", MachineBound = true },
                                      given: connection, ask: () => null, logger, platform)
try   SecretStoreComposition.Open(data, released).Dispose()     // releases, writes identity.json, opens or makes the store, zeroes the key
catch RefusedStoreKeyException ex → InstallException(ex.ExitCode, ex.Message)
catch StoreKeyException ex        → Refuse(ex.Message + store-made-for-another-key hint when secrets.dat existed)
```

The connector is `LocalRegistration`'s (`ProviderRegistration.Connector`), so enrolment reports kind `local` and
`machine_bound`, as the service would.

### `SystemdUnit.Render`

Gains `StoreKeySource source`. `Cogito2`: `--key-source cogito2`, no `LoadCredentialEncrypted=` line, no
`--key-protection`, `RestartPreventExitStatus=3 4 5`. `Systemd`: as Feature 0024 leaves it.

### `Uninstall`

With no credential, nothing changes in what is removed. The kept-folder message is chosen by whether the folder holds
`identity.json` (a weak host) or not.

## Cross-Repository Work

None. The platform holds and releases every supervisor's store key already (cogito2 ADR-0276,
`protocol/store-key.md`). Whether the platform links a weak host to these instructions is an open question on
cogitosystems/cogito2#274.

## Implementation Plan

1. **Options** — `InstallCommand.cs`: `InstallOptions.KeySource`, parsing `--key-source`, the usage line.
2. **Unit** — `SystemdUnit.Render(…, StoreKeySource source, …)`: the `cogito2` unit.
3. **Installer** — `Installer`: the `platform` transport; the source chosen after `has-tpm2`; the `--store-key -`
   refusal; `ConnectWeakHost`; the user made after the connection; `CheckAsync` by source; the closing message;
   `Uninstall`'s kept-folder message. `InstallCommand` passes none (the system handler).
4. **Tests** — `FakeHost.HasTpm` already exists; a fake platform handler for the release (the `Connection.Tests`
   `FakePlatform` shape, or a small one in `Providers.Local.Tests`); `InstallTests`, `SystemdUnitTests`,
   `LocalInstallTests`.
5. **Docs** — `src/Cogito.Supervisor.Local/README.md`: *Installing on Linux* (the choice, `--key-source`), *A weak
   host*, moving across, `install`'s exit codes.
   `protocol/refusals.md`: `local`'s unit doesn't restart on `2` to `5`, except a weak host's, which restarts on `2`
   (a wording fix, no protocol change).

## Testing Strategy

| Scenario | Layer | How |
|---|---|---|
| Source chosen by `has-tpm2`, and by `--key-source` | Unit | `InstallTests`, `FakeHost.HasTpm`, a fake platform releasing a key |
| `identity.json` and `secrets.dat` written, nothing sealed | Unit | `InstallTests` over the real data folder `FakeHost` uses; `IdentityFile` reads it back, the store opens with the released key |
| Refusals 3, 4, 5 and unreachable 2; nothing made | Unit | `InstallTests` with the fake platform answering each, and a short `retry`; asserts no `useradd`, unit or rule |
| `--store-key -` refused; unknown `--key-source` refused | Unit | `InstallTests`; `InstallCommand` parsing tests |
| A folder made under another key | Unit | `InstallTests`: a `secrets.dat` made with another key first |
| The `cogito2` unit | Unit | `SystemdUnitTests` |
| Preflight by source | Unit | `InstallTests` asserts the `systemd-run` arguments |
| Uninstall's message | Unit | `InstallTests` |
| A real install on a machine without a TPM; disable; reboot offline | Manual | On a Raspberry Pi or a VM without a vTPM: install with the one-line installer; check the unit; disable in the web app and restart (stays down, exit 3); enable; reboot with the network unplugged, plug it in, see it connect |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Move the production supervisor without a TPM across (uninstall `--delete-data`, reissue, install), once released | Owner | Open |
| The manual procedure above, once, before release | Owner | Open |

## Open Questions

None.

## Definition of Ready

| Item | | |
|---|---|---|
| Narrative | Met | |
| Independent | Met | Written against Feature 0024 (Ready, before it in the order of work), implemented after it; nothing in cogito2 needed |
| Single session | Met | Five steps, in `local`'s installer |
| Negotiable | Met | |
| Testable | Met | Unit through `FakeHost` and a fake platform; a written manual procedure |
| Gherkin | Met | Happy (no TPM, TPM, named), sad (refusals, unreachable, `--store-key -`, unknown source, a folder of another key), edge (restart while unreachable, uninstall) |
| Acceptance signals | Met | |
| Test layers | Met | |
| Out of scope | Met | |
| Design committed | Met | |
| Cross-repository work | Met | None; cogitosystems/cogito2#274 holds the open question on linking |
| Compatibility | Met | `install --key-source`, a new default without a TPM, `install`'s exit codes 3–5 |
| Nothing unpublishable | Met | No private host is named |
| Private dependencies | Met | None added |
| ADRs | Met | ADR-0040 |
| Secrets | Met | The store key only in memory, zeroed; `identity.json` the recorded exception (cogito2 ADR-0266) |
| Access | Met | `install` needs root, as today; the platform's refusals end it |
| Observability | Met | The chosen source and why; the closing message; the journal's warning |
| Failure modes | Met | Unreachable at install (exit 2, nothing made) and at boot (restarted); refusals (not restarted) |
| Non-development tasks | Met | |

## References

- #25; #24 (a supervisor reports how its store key is protected, Ready); cogitosystems/cogito2#274
- ADR-0023, ADR-0038, ADR-0039; cogito2 ADR-0264, ADR-0266, ADR-0271, ADR-0276
