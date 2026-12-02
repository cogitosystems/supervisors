# The launcher contract

A provider that runs harnesses on Linux machines it reaches (as `local` does on its own machine) doesn't install the
gateway itself: it runs **Setup**, the program released with every harness version that sets up a harness's machine
(cogito2 ADR-0277), through the one path a sudoers rule lets it run as root (cogito2 ADR-0278). This page is what a
supervisor expects of Setup. It is owned here, on the same terms as the platform protocol
([ADR-0010](../docs/architecture/0010-the-protocol-is-written-down-here.md)): Setup, which is cogito2's, checks itself
against a copy. It is version `1.0`, and changes by the [same rules](README.md#versioning): `status` only gains fields,
and no target or option is removed or changes meaning within a major version.

## The launcher

- **Path:** `/usr/local/sbin/cogito-gateway-setup`, owned by root, `0755`. It is a Setup: the supervisor's install
  places the one its archive carries when there is none, and Setup keeps it current as versions are installed. Whichever
  Setup the launcher is, it runs the target with the Setup of the version installed, or of the bundle given.
- **The sudoers rule:** one file, `/etc/sudoers.d/cogito-{name}`, `0440`, owned by root, holding one rule: the
  supervisor's own user may run the launcher as root, and nothing else.

  ```
  cogito-{name} ALL=(root) NOPASSWD: /usr/local/sbin/cogito-gateway-setup
  ```

  `{name}` is the supervisor's installed name (`cogito-{name}` is also its user and its service).
- **How it is run:** `sudo -n /usr/local/sbin/cogito-gateway-setup {target} [options]`, never prompting for a password.
  Standard output and standard error are read together.

## Targets

The targets a supervisor runs. Every one but `status` changes the machine, and converges it to the end state, so each is
safe to repeat.

| Target | Options | What it does | Time allowed |
|---|---|---|---|
| `status` | | Prints what the machine holds (below). Changes nothing; stages nothing. | 1 minute |
| `install` | `--bundle <path>` `[--key -]` | Installs the bundle's version. With `--key -`, connects the gateway as a harness with the key on standard input; without, keeps the connection the machine holds. Starts the gateway. | 15 minutes |
| `upgrade` | `--bundle <path>` | Moves the installed gateway to the bundle's version, keeping its connection and data. | 15 minutes |
| `start`, `stop`, `restart` | | The gateway's service. | 1 minute |
| `uninstall` | | Removes the gateway, keeping its connection and data. | 15 minutes |
| `purge` | | Removes the gateway, its connection and its data. | 15 minutes |

Setup has other targets (`check`, `reconnect`, `windows-dev`) and options (`--key-source`, `--folder`) that a supervisor
doesn't use; the key source is Setup's default.

### Options

- **`--bundle <path>`**: a harness bundle (`.tar.gz`) on the machine, downloaded by the supervisor and checked against
  the assignment's `sha256` ([work.md](work.md)). Setup verifies the bundle's signature, stages it, and runs that
  version's Setup with the target.
- **`--key -`**: a connection key is on standard input, and nothing else is: the key alone, which the supervisor fetched
  for this install ([work.md](work.md#post-supervisorsidworkharnesskey)). `--key` takes nothing but `-`: a key is never
  an argument, a file or a log line. Setup refuses (`2`) anything else.

## `status`

Setup prints log lines, then one line that is a JSON object ([`machine-status`](schemas/machine-status.schema.json)),
compact, every field written, nulls too:

```json
{"installed":"1.4.0","key_source":"systemd","connected":true,"harness":"a1b2c3d4e5f64a5b9c8d7e6f5a4b3c2d","active":true}
```

| Field | |
|---|---|
| `installed` | The gateway version installed, or `null`. |
| `key_source` | The key source it was installed with, `systemd` or `cogito2`, or `null`. |
| `connected` | Whether the machine holds a gateway connection: an identity, and its data. |
| `harness` | The harness the machine was last connected as, 32 hexadecimal digits; `null` when it can't say (connected before Setup recorded it). |
| `active` | Whether the gateway's service is active. |

A supervisor reads the **last line of the output that starts with `{`**, and ignores a field it doesn't know. Output
with no such line, or one that isn't JSON, is a failure of the action.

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
