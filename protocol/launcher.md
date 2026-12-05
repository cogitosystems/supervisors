# The launcher contract

A provider that runs harnesses on Linux machines it reaches (as `local` does on its own machine) doesn't install the
gateway itself: it runs **Setup**, the program released with every harness version that sets up a harness's machine
(cogito2 ADR-0277), through the one path a sudoers rule lets it run as root (cogito2 ADR-0278). This page is what a
supervisor expects of Setup. It is owned here, on the same terms as the platform protocol
([ADR-0010](../docs/architecture/0010-the-protocol-is-written-down-here.md)): Setup, which is cogito2's, checks itself
against a copy. It is version `2.2`, and changes by the [same rules](README.md#versioning): `status` only gains fields,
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

## The launcher

- **Path:** `/usr/local/sbin/cogito-gateway-setup`, owned by root, `0755`. It is a Setup: the supervisor's install
  places the one its archive carries when there is none, and Setup keeps it current as versions are installed, never
  replacing it with an older version's. Whichever Setup the launcher is, it runs the target with the Setup of the version
  installed for the harness named, or of the bundle given.
- **The sudoers rule:** one file, `/etc/sudoers.d/cogito-{name}`, `0440`, owned by root, holding one rule: the
  supervisor's own user may run the launcher as root, and nothing else.

  ```
  cogito-{name} ALL=(root) NOPASSWD: /usr/local/sbin/cogito-gateway-setup
  ```

  `{name}` is the supervisor's installed name (`cogito-{name}` is also its user and its service).
- **How it is run:** `sudo -n /usr/local/sbin/cogito-gateway-setup {target} [options]`, never prompting for a password.
  Standard output and standard error are read together.

## Gateways

A machine holds a **gateway per harness**, each acted on alone. Each has its own:

- service, `cogito-gateway-<id>`, started at boot;
- user, which alone reads its data;
- data folder, `/var/lib/cogito/gateway/<id>`: its connection (an identity, and on a sealing host a credential sealed
  to the machine) and its data;
- sealed credential, on a host that seals one;
- loopback ports, which Setup chooses, free on the machine, and keeps with the gateway. A supervisor never sees a port.

The versions under `/opt/cogito/gateway/<version>/` are shared: each gateway runs the version installed for it, and a
version stays while any gateway runs it. While a gateway is installed, Setup's state for it is at
`/etc/cogito/gateway/<id>/setup.json`; a supervisor reads nothing in it, but its uninstall keeps the launcher while any
such file exists.

`<id>` is the harness's id as the platform gives it, 32 hexadecimal digits.

## Targets

The targets a supervisor runs. Every one but `status` and `machine-status` changes the machine, and converges it to the
end state, so each is safe to repeat. Each but `machine-status` acts on the gateway of the harness `--harness` names, and
on nothing of another harness's; `machine-status` reads the machine, and names no harness.

| Target | Options | What it does | Time allowed |
|---|---|---|---|
| `status` | `--harness <id>` | Prints what the harness's gateway is (below). Changes nothing; stages nothing. | 1 minute |
| `install` | `--harness <id>` `--bundle <path>` `[--key -]` | Installs the bundle's version for the harness. With `--key -`, connects its gateway as the harness with the key on standard input; without, keeps the connection its data folder holds. Starts the gateway. | 15 minutes |
| `upgrade` | `--harness <id>` `--bundle <path>` | Moves the harness's installed gateway to the bundle's version, keeping its connection and data. | 15 minutes |
| `start`, `stop`, `restart` | `--harness <id>` | The harness's gateway's service. | 1 minute |
| `uninstall` | `--harness <id>` | Removes the harness's gateway, keeping its data folder and connection. | 15 minutes |
| `purge` | `--harness <id>` | Removes the harness's gateway, its data folder and its connection. | 15 minutes |
| `machine-status` | | Prints what the machine is (below). Changes nothing. Since `2.2`. | 1 minute |

Setup has other targets (`check`, which reads the machine and takes no `--harness`; `reconnect`; `windows-dev`) and
options (`--key-source`, `--folder`) that a supervisor doesn't use; the key source is Setup's default.

Setup may assume that one target runs at a time on a machine: a supervisor runs one, whichever harness it names, and
waits for it to end before the next.

### Options

- **`--harness <id>`**: the harness whose gateway the target acts on, 32 hexadecimal digits. Every target but `check`
  and `machine-status` takes it. Setup refuses (`2`) a target without it, or with any other form, before changing anything; and an install
  whose key on standard input names another harness.
- **`--bundle <path>`**: a harness bundle (`.tar.gz`) on the machine, downloaded by the supervisor and checked against
  the assignment's `sha256` ([work.md](work.md)). Setup verifies the bundle's signature, stages it, and runs that
  version's Setup with the target.
- **`--key -`**: a connection key is on standard input, and nothing else is: the key alone, which the supervisor fetched
  for this install ([work.md](work.md#post-supervisorsidworkharnesskey)). `--key` takes nothing but `-`: a key is never
  an argument, a file or a log line. Setup refuses (`2`) anything else.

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
| `key_source` | The key source it was installed with, `systemd` or `cogito2`, or `null`. |
| `connected` | Whether the harness's data folder holds a connection: an identity, and its data. True for a gateway uninstalled with its data kept. |
| `active` | Whether the harness's gateway's service is active. |
| `runtime` | The agent runtime of the version installed for the harness: `running` (its service is active), `waiting` (its path unit is active and its service not: the gateway hasn't written its configuration yet), `failed` (its service failed), `stopped` (neither is active), or `null` (the version has no runtime, or none is installed). Since `2.1`. |
| `sandbox` | The sandbox engine of the version installed for the harness: `ready` (the harness's Podman socket answers and its image is there), `unavailable` (the version has a sandbox that isn't ready), or `null` (the version has none, or none is installed). Since `2.1`. |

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
- any line of the output starts with `sudo:` (or `sudo-rs:`), which Setup never writes.

A supervisor reports a refusal by `sudo` with its provider's remedy (for `local`: install the supervisor again, which
writes the rule), not as Setup's failure.
