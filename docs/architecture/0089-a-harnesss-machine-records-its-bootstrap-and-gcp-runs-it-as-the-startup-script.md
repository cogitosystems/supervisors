# ADR-0089: A harness's machine records its own bootstrap, and `gcp` runs it as the startup script

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-15 |
| Issue         | #80        |
| Supersedes    | Feature 0051 step 9 (cloud-init user data in `user-data`); the ready checks of features 0009, 0010 and 0051 (`cloud-init status --wait`) |
| Superseded by | —          |

## Context

Every cloud provider bootstraps its machine with the one script `CloudInit.Render` writes: the provider's own steps,
then the assignment's bundle fetched, checked and its Setup placed (ADR-0030, ADR-0057). `aws` and `azure` hand it to
cloud-init as user data, wait with `cloud-init status --wait --long` (0 done, 2 done with warnings), and on failure
read `/var/log/cloud-init-output.log`.

Google's Debian 13 images carry no cloud-init. Their guest agent runs the metadata key `startup-script` as root, after
the network is up, at **every** boot, and ignores `user-data`. `gcp` was built as `aws` and failed every bootstrap the
first time it ran (#80): `cloud-init: command not found`.

A boot after the first, a reboot (feature 0051 R16) or a `start` after a `stop`, must not place Setup again over a
machine that holds harnesses. cloud-init guarantees that for user data; a startup script needs a guard of its own.

## Decision

- **The bootstrap records how it ended, on every cloud.** The shared script, renamed `MachineBootstrap.Render`, runs
  the steps it ran before inside a subshell under `set -eu`, its output to `/var/log/cogito/bootstrap.log` (0644). It
  then writes `/var/lib/cogito/bootstrap` (0644): `done`, or `failed: <exit code>: <the log's last line>`. It writes the
  file in a single rename, so a reader never sees half of it, echoes the same line to its own output, and exits with
  the steps' code.
- **It runs once to `done`.** It starts by exiting 0 when `/var/lib/cogito/bootstrap` holds `done`. A missing file
  (never run, or cut off by a stop or a reboot) or `failed` runs it again from the start. Every step is safe to repeat:
  a fresh work folder, the launcher placed again by `install`, and `aws`'s agent package installed again.
- **Each cloud runs it its own way.** `aws` and `azure` keep handing it to cloud-init as user data, which runs it once.
  `gcp` puts it in the metadata key `startup-script`; `user-data` is no longer set.
- **Every ready check reads the file.** `MachineBootstrap.ReadyScript` waits for the file, every 5 seconds, prints it,
  and exits 0 for `done` and 1 for anything else. Each provider runs it through its own channel within its
  `BootstrapTimeout`, as it ran `cloud-init status --wait`. cloud-init's status is no longer read anywhere, and
  "done with warnings" (exit 2) no longer exists.
- **The log on failure is the bootstrap's own.** `MachineBootstrap.LogScript`, `tail -n 200
  /var/log/cogito/bootstrap.log`, replaces `MachineOutput.BootstrapLogScript` for all three. A machine that can't be
  reached still has its console or serial port read (#44).

## Consequences

- One readiness path and one log for all three clouds, which says nothing about the cloud's boot system. A fourth
  cloud's provider delivers the script however its images run it, and reads the same file.
- `aws` and `azure` change too: their user data, ready check and failure log. Their manual procedures are run again.
- A machine made before this change has no status file. A `provision` repeated over it waits out `BootstrapTimeout`
  and fails, the machine kept, as for any bootstrap that failed on a machine found there already; the platform
  deprovisions it and provisions it again. Nothing reads cloud-init's status as a fallback (Principle 8): ADR-0079
  already had cloud harnesses deployed again, and no `gcp` machine was ever bootstrapped.
- The status file and the log hold no secret, as the script holds none: they are readable by any user, so `gcp`'s ready
  check and log read run over SSH without `sudo`.
- A bootstrap that failed on a machine kept runs again at its next boot.

## Alternatives Considered

- **Only `gcp` changes** (a wrapper of its own around the shared script, `aws` and `azure` keeping cloud-init's status):
  the least change, but two readiness paths and two logs, and the boot-once guard in one provider alone.
- **Install cloud-init from a small startup script**, then let it run `user-data`: the ready check kept, but a package
  fetched at every first boot, two boot systems on one VM, and Google's image changed from what it is built to be.
- **`systemctl is-active google-startup-scripts`** as `gcp`'s ready check: the unit is a oneshot whose state says little
  about the script's own exit.
- **The guest agent's journal** (`journalctl -u google-startup-scripts.service`) as `gcp`'s log: a unit name that is
  Google's to change, read only as root, and a third log beside cloud-init's.
