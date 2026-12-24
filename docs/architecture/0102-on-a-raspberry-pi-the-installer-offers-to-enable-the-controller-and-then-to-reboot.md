# ADR-0102: On a Raspberry Pi the installer offers to enable the controller at the terminal, then to reboot

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-24 |
| Issue         | #86        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

ADR-0101 refuses a machine missing a sandbox controller unless the fix is made now. On a Raspberry Pi the fix is known:
`cgroup_enable=<c>` at the end of the one line in `/boot/firmware/cmdline.txt`, then a reboot (cogito2 feature 0343
R5). cogito2 ADR-0696 leaves any offer to make it to this installer, asked first, while the person is there. The
documented install is `curl … | sudo sh -s -- --key <key>`, whose standard input is the pipe, so the installer asks
nothing at its console today.

## Decision

**When it is offered**: every missing controller is disabled by `cgroup_disable=<c>` in `/proc/cmdline`, the model
starts `Raspberry Pi`, and `/boot/firmware/cmdline.txt` exists and holds one line that isn't empty. Otherwise ADR-0101's
refusal stands, no offer.

**Already edited**: when that line already holds `cgroup_enable=<c>` for every missing controller, the machine is
waiting for its reboot: refused (exit 2), */boot/firmware/cmdline.txt already enables the <c> controller: reboot, then
install again.* No offer.

**Asked at the terminal**: on `/dev/tty` when the installer has one, whatever its standard input is; the diagnosis,
then *Add cgroup_enable=<c> to /boot/firmware/cmdline.txt now? The machine must reboot before a harness is deployed.
[y/N]* Only `y` or `yes` (any case) accepts. No terminal, or anything else answered: ADR-0101's refusal, with *Run the
install at a terminal to have the installer make this change.* when there was no terminal.

**The edit**, made at once, before the connection key, as root:

- the file copied once to `/boot/firmware/cmdline.txt.before-cogito` (never overwritten);
- ` cgroup_enable=<c>` appended to the end of its one line for each missing controller, its other words and its line
  ending kept; written to `cmdline.txt.new`, flushed, and renamed over `cmdline.txt`;
- said: *Added cgroup_enable=<c> to /boot/firmware/cmdline.txt (it was copied to cmdline.txt.before-cogito).*

The edit stays if the install fails after it: it is what the machine needs whatever happens next, and the refusal says
so.

**Then the install goes on** as usual. After its closing summary, on the terminal: *Reboot now, so that a harness can be
deployed? [y/N]* `y` or `yes`: *Rebooting.*, then `systemctl reboot`; the service is enabled and starts with the machine.
Anything else: *Reboot this machine before a harness is deployed: until then Setup refuses it.* Exit 0 either way.

**Only these**: no other file under `/boot`, no GRUB, no other machine's recipe; the installer reboots only when asked
and only after an edit it made in the same run.

## Consequences

- A person at a terminal on a Pi installs in one run and is asked twice: to edit, and to reboot.
- `IHostCommands` gains the terminal (a question asked and answered, or none), faked in the tests as the console is.
- Unattended installs on a Pi (no terminal) are refused with the fix to make by hand.
- The installer carries the Pi recipe a second time beside Setup's words (cogito2 ADR-0696's consequence).

## Alternatives Considered

- **The console only**: no new way to ask; but the documented `curl | sh` path never sees the offer.
- **A flag giving consent up front**: works unattended, but consent to edit boot configuration comes before the reason.
- **Edit, then stop for a reboot and a second install**: the machine is right before the supervisor exists; two runs.
- **Edit and install, never offer a reboot**: the installer never reboots; one more step to remember.
