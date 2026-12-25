# The launcher contract

A provider that runs harnesses on Linux machines it reaches (as `local` does on its own machine) doesn't install the
gateway itself: it runs **Setup**, the program released with every harness version that sets up a harness's machine
(cogito2 ADR-0277), through the one path a sudoers rule lets it run as root (cogito2 ADR-0278). This page is what a
supervisor expects of Setup. It is owned here, on the same terms as the platform protocol
([ADR-0010](../docs/architecture/0010-the-protocol-is-written-down-here.md)): Setup, which is cogito2's, checks itself
against a copy. It is version `2.8`, and changes by the [same rules](README.md#versioning): `status` only gains fields,
and no target or option is removed or changes meaning within a major version. Its version, and the supervisor
protocol's, are also in [`versions.json`](versions.json)
([ADR-0042](../docs/architecture/0042-the-contracts-versions-are-in-protocol-versions-json.md)).

`2.0` ([ADR-0028](../docs/architecture/0028-setup-holds-a-gateway-per-harness.md)) gives a machine a gateway per
harness: every target but `check` names its harness with `--harness`, and `status` answers for that harness's gateway,
without `harness`. It breaks `1.0`, which held one gateway per machine; no `local` machine was in use, and a machine
set up by a `1.0` Setup is reinstalled. A supervisor of this version needs a Setup that speaks `2.0`.

`2.1` ([ADR-0041](../docs/architecture/0041-launcher-contract-2-1-adds-the-runtime-and-the-sandbox.md)) adds
`runtime` and `sandbox` to `status`: what the agent runtime and the sandbox a harness version may carry beside its
gateway are. It is additive: a `2.0` Setup writes neither, which a supervisor reads as `null`, and a `2.0` supervisor
ignores them.

`2.2` ([ADR-0043](../docs/architecture/0043-a-provider-that-has-machines-reports-them-daily.md)) adds the target
`machine-status`, which takes no `--harness` and says what the machine is, for the supervisor to report
([machines.md](machines.md)). It is additive: a Setup before `2.2` refuses it as an unknown target (exit `2`), and a
supervisor then skips the read, saying Setup is too old to report the machine.

`2.3` ([ADR-0044](../docs/architecture/0044-machine-work-is-carried-out-through-the-machine-provider.md)) adds the
targets `machine-configure`, `machine-update` and `machine-reboot`, which take no `--harness` and carry out the
platform's machine work ([machines.md](machines.md#machine-work)). It is additive: a Setup before `2.3` refuses each as
an unknown target (exit `2`), and the supervisor fails the work, saying Setup is too old for it.

`2.4` ([ADR-0056](../docs/architecture/0056-a-harnesss-keys-are-sealed-to-its-machine-by-its-supervisor-and-setup-knows-no-cloud.md)) lets a supervisor hand Setup keys sealed to the machine: the target `install-key`, and
`install`'s `--key-sealed` and `--store-key-sealed`, for a harness whose store key its supervisor holds, or whose
launcher can't carry standard input secretly. It is additive: only such an `install` uses them, and a Setup before
`2.4` refuses `install-key` as an unknown target (exit `2`), which fails the work saying Setup is too old for it. It
was first written ([ADR-0047](../docs/architecture/0047-a-supervisor-held-key-is-made-before-provisioning-and-read-by-the-vms-own-identity.md))
as `install`'s `--key-source keyvault|secretsmanager`, which neither side released; ADR-0056 rewrote it in place, and
Setup and the gateway read no cloud.

`2.5` ([ADR-0062](../docs/architecture/0062-a-bundle-states-the-launcher-contracts-its-setup-speaks.md)) adds
`launcher` to a bundle's `manifest.json`: the contracts its Setup speaks ([below](#the-bundles-manifest)). A supervisor
refuses a bundle stating none of its major before it runs the launcher. It is additive: a bundle without the field is
driven as before, and a Setup ignores what it doesn't write. With it, `local`'s launcher is the supervisor's own
`cogito-launcher` ([ADR-0061](../docs/architecture/0061-local-runs-bundles-through-a-launcher-of-its-own.md)), which runs
a verified bundle's Setup; Setup's targets, options, output and exit codes are unchanged.

`2.6` ([ADR-0078](../docs/architecture/0078-launcher-contract-2-6-a-stopped-gateway-stays-stopped-across-boots.md))
keeps a stopped gateway stopped across its machine's boots: `stop` disables the harness's gateway's units as well as
stopping them, `start` and `restart` enable them, and `install` and `upgrade` leave the gateway enabled when they start
it and disabled when they leave it stopped. A machine shared by several harnesses is started and rebooted by machine
work (protocol `1.12`, [ADR-0075](../docs/architecture/0075-the-platform-runs-each-machines-lifecycle-and-harness-work-acts-on-gateways-alone.md)),
which then brings back only the gateways meant to run. It is additive: `status`'s `active` is unchanged, and a Setup
before `2.6` stops as before, its stopped gateways starting again at the next boot until a newer version is installed
on the machine.

`2.7` (cogito2 ADR-0698, [ADR-0101](../docs/architecture/0101-the-local-installer-refuses-a-machine-without-the-sandboxs-controllers.md))
adds `"unsupported"` to `status`'s `sandbox`: the version installed has a sandbox, and the machine lacks a cgroup
controller it needs to limit each agent. It also states that [machine requirement](#the-sandboxs-controllers), which
Setup holds (cogito2 ADR-0695). It is additive: `sandbox` was never an enum, a supervisor shows a value it doesn't know
as it is, and a Setup before `2.7` reads such a machine `ready` or `unavailable`.

`2.8` ([ADR-0097](../docs/architecture/0097-launcher-contract-2-8-adds-logs-read-only-and-beside-another-target.md))
adds the target [`logs`](#logs): a harness's or the machine's latest log entries, which a supervisor reads when a
person asks (protocol `1.15`, [logs.md](logs.md)). It changes nothing, and is the one target that may run while another
runs. It is additive: a Setup before `2.8` refuses it as an unknown target (exit `2`), which a supervisor answers
`too_old`.

## The launcher

The launcher is the one program a supervisor runs as root on a harness's machine. Whichever it is, it runs each target
with a Setup: the bundle's, given `--bundle`, or one that answers for the gateways already installed.

- **`local`'s launcher** ([ADR-0061](../docs/architecture/0061-local-runs-bundles-through-a-launcher-of-its-own.md)):
  `/usr/local/sbin/cogito-launcher`, owned by root, `0755`, the supervisor's own program, which every `local` archive
  carries and its install places, replacing one placed before. It isn't a Setup:
  - given `--bundle <path>`, it extracts the bundle into `/var/lib/cogito/launcher/staging/<guid>/`, verifies its
    signature against the supervisor's bundle keys, and refuses (`2`) a bundle that doesn't verify, isn't built for the
    machine's runtime identifier, or states no launcher contract of its major ([below](#the-bundles-manifest)); then runs
    the bundle's own Setup with the target and every other option, standard input passed through, which stages the
    bundle as it does from any extracted bundle. It keeps that Setup as its **resident**,
    `/var/lib/cogito/launcher/setup/Cogito2.Gateway.Setup`, when it is newer in SemVer order than the one it holds, and
    deletes what it extracted.
  - without `--bundle`, it runs the resident Setup with the target, which answers as Setup's launcher does. On a machine
    where no bundle has been run through it, it answers `status` itself, nothing installed
    ([below](#status)), and refuses (`2`) every other target, its last line saying no harness bundle has been run on
    this machine yet.
  - it refuses (`2`) to run unless it is root, and its own file, the resident and every folder above them are root's and
    writable by no one else.
  - Setup's output and exit code are its own; its own lines start `cogito-launcher:`, and never `sudo:`.
- **`azure`'s, `aws`'s and `gcp`'s launcher**: `/usr/local/sbin/cogito-gateway-setup`, owned by root, `0755`. It is a Setup,
  placed on the machine's server by its bootstrap, from the bundle its `provision` carries
  ([ADR-0077](../docs/architecture/0077-a-provision-carries-the-versions-bundles-which-bootstrap-the-server.md)), and Setup keeps it current as versions are installed, never
  replacing it with an older version's. It runs the target with the Setup of the version installed for the harness
  named, or of the bundle given.
- **The sudoers rule** (`local`): one file, `/etc/sudoers.d/cogito-{name}`, `0440`, owned by root, holding one rule:
  the supervisor's own user may run the launcher as root, and nothing else.

  ```
  cogito-{name} ALL=(root) NOPASSWD: /usr/local/sbin/cogito-launcher
  ```

  `{name}` is the supervisor's installed name (`cogito-{name}` is also its user and its service).
- **How it is run** (`local`): `sudo -n /usr/local/sbin/cogito-launcher {target} [options]`, never prompting for a
  password. Standard output and standard error are read together.

## The bundle's manifest

A harness bundle's `manifest.json` names its `version` and `rid`, and since `2.5` the launcher contracts its Setup
speaks, one `MAJOR.MINOR` per major:

```json
{ "version": "1.4.0", "rid": "linux-x64", "launcher": ["2.6"] }
```

A supervisor that holds the bundle (`local`, which downloads it) reads `launcher` before it runs the launcher, and fails
the action when no entry shares its own major, naming the release and both contracts: `Harness release echo 1.4.0's
Setup speaks launcher contract 3.0, and this supervisor speaks 2.6: a supervisor release that speaks 3 installs it.`
The bundle is deleted, and the harness keeps the version it has. A bundle without `launcher`, or one that isn't a list
of `MAJOR.MINOR`, is driven as before. A lower or higher minor of the same major is driven: each target added in a minor
fails by name on a Setup before it. `local`'s launcher checks the same, refusing (`2`) in the same words. `azure` and
`aws` don't hold the bundle, and don't read it.

## Gateways

A machine holds a **gateway per harness**, each acted on alone. Each has its own:

- service, `cogito-gateway-<id>`, started at boot unless the harness was left stopped (since `2.6`);
- user, which alone reads its data;
- data folder, `/var/lib/cogito/gateway/<id>`: its connection (an identity, and on a sealing host a credential sealed
  to the machine) and its data;
- sealed credential, on a host that seals one;
- loopback ports, which Setup chooses, free on the machine, and keeps with the gateway. A supervisor never sees a port.

The versions under `/opt/cogito/gateway/<version>/` are shared: each gateway runs the version installed for it, and a
version stays while any gateway runs it. While a gateway is installed, Setup's state for it is at
`/etc/cogito/gateway/<id>/setup.json`; a supervisor reads nothing in it, but its uninstall keeps the launcher (and
`local`'s, what it keeps) while any such file exists.

`<id>` is the harness's id as the platform gives it, 32 hexadecimal digits.

### The sandbox's controllers

Since `2.7`, a machine running a version with a sandbox has the cgroup v2 controllers `cpu`, `memory` and `pids`: in
`/sys/fs/cgroup/cgroup.controllers`, and delegated to the manager of each harness's sandbox user, which Setup arranges
(cogito2 ADR-0695, ADR-0697). There is no mode without them. Setup refuses such a version on a machine without them,
saying what is missing and the fix; it never edits the machine's boot configuration or reboots it (cogito2 ADR-0696).
`status` says a machine that has lost one since `unsupported`. `local`'s installer checks its own copy of the rule
before it installs a supervisor, and offers a Raspberry Pi the fix
([ADR-0101](../docs/architecture/0101-the-local-installer-refuses-a-machine-without-the-sandboxs-controllers.md),
[ADR-0102](../docs/architecture/0102-on-a-raspberry-pi-the-installer-offers-to-enable-the-controller-and-then-to-reboot.md)).

## Targets

The targets a supervisor runs. Every one but `status`, `machine-status` and `logs` changes the machine, and converges it to the
end state, so each is safe to repeat. Each but the machine's acts on the gateway of the harness `--harness` names, and on
nothing of another harness's; the machine's (`machine-status`, `machine-configure`, `machine-update`, `machine-reboot`)
act on the machine, under every harness on it, and name no harness.

| Target | Options | What it does | Time allowed |
|---|---|---|---|
| `status` | `--harness <id>` | Prints what the harness's gateway is (below). Changes nothing; stages nothing. | 1 minute |
| `install-key` | `--harness <id>` | Makes a key pair for the harness's next `install`, keeps its private half sealed on the machine, and prints its public half (below). Since `2.4`. | 1 minute |
| `install` | `--harness <id>` `--bundle <path>` `[--key -\|--key-sealed <value>]` `[--store-key-sealed <value>]` | Installs the bundle's version for the harness. With `--key -` or `--key-sealed`, connects its gateway as the harness with that connection key; without either, keeps the connection its data folder holds. With `--store-key-sealed`, its gateway's store key is the one given, kept sealed on the machine (since `2.4`). Starts the gateway. Since `2.6`, leaves its units enabled. | 15 minutes |
| `upgrade` | `--harness <id>` `--bundle <path>` | Moves the harness's installed gateway to the bundle's version, keeping its connection and data. Since `2.6`, leaves its units enabled when it starts the gateway, and disabled when it leaves it stopped. | 15 minutes |
| `start`, `stop`, `restart` | `--harness <id>` | The harness's gateway's service. Since `2.6`, `stop` also disables its units, so that it stays stopped when the machine boots, and `start` and `restart` enable them. | 1 minute |
| `uninstall` | `--harness <id>` | Removes the harness's gateway, keeping its data folder and connection. | 15 minutes |
| `purge` | `--harness <id>` | Removes the harness's gateway, its data folder and its connection. | 15 minutes |
| `machine-status` | | Prints what the machine is (below). Changes nothing. Since `2.2`. | 1 minute |
| `machine-configure` | `--maintenance off\|security\|managed` | Converges the machine's own updates to the level, with files of Setup's own, and records it for `machine-status`'s `maintenance` (below). Since `2.3`. | 15 minutes |
| `machine-update` | | Installs the machine's pending updates, leaving every harness running, then prints `machine-status`'s line (below). Since `2.3`. | 60 minutes |
| `machine-reboot` | | Prints `machine-status`'s line, then reboots the machine, exiting `0` before the reboot takes it (below). Since `2.3`. | 1 minute |
| `logs` | `[--harness <id>]` `--latest` `--max-bytes <n>` | Prints the latest entries of the harness's logs, or without `--harness` the machine's, as one encoded line (below). Changes nothing, and may run beside another target. Since `2.8`. | 1 minute |

Setup has other targets (`check`, which reads the machine and takes no `--harness`; `reconnect`; `windows-dev`) and
options (`--key-source`, `--folder`) that a supervisor doesn't use. The key source is Setup's default, unless the
supervisor gives the store key (`--store-key-sealed`, since `2.4`): then it is `systemd`.

Setup may assume that one target runs at a time on a machine: a supervisor runs one, whichever harness it names, and
waits for it to end before the next. The one exception is `logs` (since `2.8`), which a supervisor may run while any
other target runs, whichever harness either names: it takes no lock Setup's other targets take, and writes nothing.

### Options

- **`--harness <id>`**: the harness whose gateway the target acts on, 32 hexadecimal digits. Every target but `check`
  and the machine's takes it; `logs` takes it for a harness's logs, and not for the machine's. Setup refuses (`2`) a
  target without it, or with any other form, before changing anything; and an install whose key on standard input names
  another harness.
- **`--bundle <path>`**: a harness bundle (`.tar.gz`) on the machine, downloaded by the supervisor and checked against
  the assignment's `sha256` ([work.md](work.md)). Setup verifies the bundle's signature, stages it, and runs that
  version's Setup with the target. `local`'s launcher verifies it first, and runs the bundle's own Setup without the
  option ([above](#the-launcher)).
- **`--key -`**: a connection key is on standard input, and nothing else is: the key alone, which the supervisor fetched
  for this install ([work.md](work.md#post-supervisorsidworkharnesskey)). `--key` takes nothing but `-`: a key is never
  an argument, a file or a log line. Setup refuses (`2`) anything else.
- **`--key-sealed <value>`** (since `2.4`): the connection key, sealed to the harness's install key ([below](#install-key)),
  in place of `--key -` and exclusive with it. The value opens to what `--key -` would carry.
- **`--store-key-sealed <value>`** (since `2.4`): the harness's store key, the base64 of 32 bytes that its supervisor
  made and keeps, sealed to the same install key. Setup keeps it sealed with `systemd-creds` (by the TPM where there is
  one), as its `systemd` key source does, and the gateway reads it from there: the source is `systemd`, whether or not
  the machine has a TPM, and never `cogito2`, whose key the platform would hold. A supervisor gives it only to
  `install`; `upgrade` keeps the key installed.
- A sealed value that doesn't open (sealed to another machine's key, or to one already used or never made) is refused
  (`2`), naming the option, before anything changes. `install` deletes the install key's private half when it ends,
  whatever its outcome; the next `install` that needs one runs `install-key` again.

## `install-key`

`install-key --harness <id>` makes a P-256 key pair for the harness's next `install`, replacing any it made before for
that harness. It keeps the private half sealed with `systemd-creds` (by the TPM where there is one), readable by root
alone, and never writes it in the clear. It prints log lines, then one line that is a JSON object
([`install-key`](schemas/install-key.schema.json)), compact:

```json
{"public_key":"BHq1yAIKVuPCKxOM7St9wjlMlEVJRsQ7CJ3m_PTU23b7pBNYafxJG1MGUJGAiCUAT0soMI20sVEmLxcpnUePgmo"}
```

`public_key` is the uncompressed point (65 bytes, `0x04`, then X and Y) in base64url without padding.

A supervisor seals each key it gives `install` to it with **HPKE** (RFC 9180) in base mode, the suite of
[sealing.md](sealing.md) (its vector: [`vectors/sealing.json`](vectors/sealing.json)):

| | |
|---|---|
| KEM | DHKEM(P-256, HKDF-SHA256), `0x0010` |
| KDF | HKDF-SHA256, `0x0001` |
| AEAD | AES-256-GCM, `0x0002` |
| `info` | `cogito-gateway:connection:<id>` for `--key-sealed`, `cogito-gateway:store:<id>` for `--store-key-sealed`, `<id>` the 32 hexadecimal digits `--harness` names |
| AAD | empty |
| Plaintext | the key, as `--key -` would carry it, in UTF-8 |
| Value | `enc` (65 bytes) followed by the ciphertext, in base64url without padding |

A value sealed for one harness or one option doesn't open for another. Only the install key's private half opens it,
and only until the `install` that uses it ends, so a value kept in a command's history opens nothing after. A
supervisor reads the last line of the output that starts with `{`. One without `public_key`, or whose `public_key`
isn't a P-256 point, fails the action, naming the release.

## `status`

`status --harness <id>` prints log lines, then one line that is a JSON object
([`gateway-status`](schemas/gateway-status.schema.json)) describing that harness's gateway, compact, every field
written, nulls too:

```json
{"installed":"1.4.0","key_source":"systemd","connected":true,"active":true,"runtime":"running","sandbox":"ready"}
```

| Field | |
|---|---|
| `installed` | The gateway version installed for the harness, or `null`. |
| `key_source` | The key source it was installed with, `systemd` or `cogito2`, or `null`. A store key given sealed is `systemd`. |
| `connected` | Whether the harness's data folder holds a connection: an identity, and its data. True for a gateway uninstalled with its data kept. |
| `active` | Whether the harness's gateway's service is active. |
| `runtime` | The agent runtime of the version installed for the harness: `running` (its service is active), `waiting` (its path unit is active and its service not: the gateway hasn't written its configuration yet), `failed` (its service failed), `stopped` (neither is active), or `null` (the version has no runtime, or none is installed). Since `2.1`. |
| `sandbox` | The sandbox engine of the version installed for the harness: `ready` (the harness's Podman socket answers and its image is there), `unavailable` (the version has a sandbox that isn't ready), `unsupported` (the version has a sandbox, and `cpu`, `memory` or `pids` is missing from the machine's controllers or from its sandbox user's manager's: [the sandbox's controllers](#the-sandboxs-controllers); decided before the engine is asked, with a line before the JSON saying what is missing and the fix; since `2.7`), or `null` (the version has none, or none is installed). Since `2.1`. |

A harness Setup holds nothing of is
`{"installed":null,"key_source":null,"connected":false,"active":false,"runtime":null,"sandbox":null}`. `1.0`'s
`harness` is gone: the caller named it.

A supervisor reads an absent `runtime` or `sandbox` (a `2.0` Setup's) as `null`, and shows a value it doesn't know as
it is. Neither fails an action: after one that leaves a harness started, a supervisor reads `status` again and its
`started` report names them where they are not `null` (`The gateway is started at version 1.4.0; its runtime is
waiting for its configuration.`).

A supervisor reads the **last line of the output that starts with `{`**, and ignores a field it doesn't know. Output
with no such line, or one that isn't JSON, is a failure of the action.

## `machine-status`

`machine-status` takes no `--harness`. It prints log lines, then one line that is a JSON object
([`machine-status`](schemas/machine-status.schema.json)) describing the machine, compact, every field written, nulls too:

```json
{"os":"ubuntu 24.04","updates_pending":12,"security_updates_pending":3,"reboot_required":false,"last_updated_at":"2026-12-01T03:12:00Z","booted_at":"2026-11-30T08:00:00Z","maintenance":"security"}
```

| Field | |
|---|---|
| `os` | The operating system: `/etc/os-release`'s `ID` and `VERSION_ID`, `ubuntu 24.04`; `null` when it can't be read. |
| `updates_pending` | How many packages have an update the package manager would install (`apt list --upgradable`, `dnf check-update`). |
| `security_updates_pending` | How many of them are security updates, or `null` where the package manager can't say. |
| `reboot_required` | Whether the machine needs a reboot to finish an update (`/var/run/reboot-required`, `needs-restarting -r`). |
| `last_updated_at` | When packages were last upgraded, or `null`. |
| `booted_at` | When the machine last booted. |
| `maintenance` | The level Setup last configured the machine's updates to, `off`, `security` or `managed`, or `null` when it has configured none. |

It refuses (`2`) a machine with neither `apt` nor `dnf`, before reading anything. It changes nothing, and so may be run
at any time but beside another target: a supervisor runs it only once any target on the machine has ended, whichever
harness that named.

A supervisor reads it as it reads `status`: the **last line of the output that starts with `{`**, ignoring a field it
doesn't know; output with no such line, or one that isn't JSON, is a failed read. Exit `2` is a Setup before `2.2`, which
doesn't know the target, or a machine with neither `apt` nor `dnf`: the line says which, and the read is skipped.

## The machine's work

Since `2.3`, three targets carry out the platform's machine work ([machines.md](machines.md#machine-work)). Like
`machine-status`, each takes no `--harness`, refuses (`2`) a machine with neither `apt` nor `dnf` before changing
anything, and runs only once any other target on the machine has ended.

- **`machine-configure --maintenance <level>`**: converges the machine to the level, `off`, `security` or `managed`
  (cogito2 ADR-0536): at `security`, the distribution's own automatic security updates, never rebooting; at `managed`,
  nothing changes outside the platform's window; at `off`, only what Setup wrote is removed. It records the level, which
  `machine-status` then reports as `maintenance`. A level it doesn't know is refused (`2`). Repeating it changes nothing.
- **`machine-update`**: refreshes the package lists and runs the distribution's full upgrade with every harness left
  running (cogito2 ADR-0537); then checks every installed version's dependencies again, refusing (`2`) when the upgrade
  left one below its minimum, its last line naming the package, what it is, and what the version needs; then prints
  `machine-status`'s line.
- **`machine-reboot`**: prints `machine-status`'s line, then asks the machine to reboot and exits `0` before the reboot
  takes it. Each harness's gateway comes back by its own service. A supervisor running on the machine goes down with it.

A supervisor treats exit `2` of one of these as a Setup before `2.3`, which doesn't know the target, or the refusal the
target names: the line says which, and the work fails with it.

## `logs`

Since `2.8` ([ADR-0097](../docs/architecture/0097-launcher-contract-2-8-adds-logs-read-only-and-beside-another-target.md)):
`logs [--harness <id>] --latest --max-bytes <n>`.

- **With `--harness`**, that harness's `gateway`, `runtime` and `sandbox` logs; **without**, the machine's `system`,
  `updates` and `bootstrap` (cogito2 feature 0358 R1, R2). No other log, path, unit or command is ever read, and a
  supervisor gives Setup nothing but these options.
- **`--latest`** is required: the latest entries, each log of the scope given an equal share of `n`, and what one doesn't
  use given to the others. It is the only mode a supervisor uses (Setup's own `--serve` is the gateway's, not a
  supervisor's).
- **`--max-bytes <n>`**, from 1,000 to 262,144: the last line's length, at most.
- **It changes nothing**, and so **may run while another target runs**, whichever harness that names: it takes no lock
  Setup's other targets take, and its own log lines go to its output alone.

It prints log lines, then one last line, at most `n` bytes: the UTF-8 JSON below
([`machine-logs`](schemas/machine-logs.schema.json)), compressed with Brotli, in standard base64 with padding.

```json
{"entries":[{"time":"2026-12-23T14:02:11.204Z","level":"error","source":"Cogito2.Gateway.Host","log":"gateway","text":"…","cut":false}],"missing":["sandbox"]}
```

| Field | |
|---|---|
| `entries` | In time order, oldest first, the logs interleaved. |
| `entries[].time` | When the entry was written, RFC 3339; a `bootstrap` line takes its file's time. |
| `entries[].level` | `fatal`, `error`, `warning`, `information` or `debug`; absent for `updates` and `bootstrap`. |
| `entries[].source` | What wrote it, where the log says. Optional. |
| `entries[].log` | `gateway`, `runtime`, `sandbox`, `system`, `updates` or `bootstrap`. |
| `entries[].text` | What it says. |
| `entries[].cut` | Whether Setup shortened it. |
| `missing` | The logs of the scope that aren't on the machine. |

**Exit codes**: `0` read, even with every log missing; `2` refused: the usage, a harness id of another form, and a Setup
before `2.8`, which doesn't know the target; `1` any other failure, its last line saying what.

**What a supervisor gives `n`**: what its channel carries, less room for the line's newline and the lines before it:
`azure` 4,000 (Run Command keeps the last 4 KB of a stream); `aws`, `gcp` and `local` 23,000. It decodes the **last line
of the output that is base64**, decompresses it, and reads it as above, ignoring a field it doesn't know; a line that
doesn't decode is a failed read. Exit `2` with a last line starting `cogito-launcher:` is `local`'s launcher refusing
(no bundle has been run through it yet), a failed read; any other exit `2` is a Setup too old for the target.

## Exit codes

| Code | Meaning |
|---|---|
| `0` | Done. |
| `1` | An unexpected failure; the last line says what. |
| `2` | Refused: a precondition or the usage, or a refusal by the gateway's `connect` that isn't one of the platform's. The last line says why. |
| `3` | Passed through from the gateway's `connect`: the platform refuses the harness until it is let back in (disabled, tenant not enabled, account removed). |
| `4` | Passed through from `connect`: the platform refused it. |
| `5` | Passed through from `connect`: the platform refuses the harness for good (deleted, or given a new key since). |

A supervisor treats any code but `0` as the action failing, and reports it `failed` with the code, its meaning and
Setup's last line.

### Telling a `sudo` refusal apart

`sudo -n` refuses without running Setup when the launcher isn't there, the user has no rule naming it, or the rule asks
for a password. It then exits `1`, the same as a Setup failure, so the code alone can't tell them apart. A run is a
**refusal by `sudo`** when:

- the exit code is `127`: `sudo` itself couldn't be run; or
- any line of the output starts with `sudo:` (or `sudo-rs:`), which neither Setup nor `local`'s launcher writes.

A supervisor reports a refusal by `sudo` with its provider's remedy (for `local`: install the supervisor again, which
writes the rule), not as Setup's failure. A refusal by `local`'s launcher itself is exit `2`, its last line starting
`cogito-launcher:`, and is reported with that line.
