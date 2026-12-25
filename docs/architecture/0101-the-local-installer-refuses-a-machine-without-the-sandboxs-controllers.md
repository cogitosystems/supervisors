# ADR-0101: The `local` installer refuses a machine without the sandbox's controllers, by its own copy of the rule

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-24 |
| Issue         | #86        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

cogito2 ADR-0695 makes `cpu`, `memory` and `pids` in `/sys/fs/cgroup/cgroup.controllers` a hard requirement of a
machine that runs a harness with a sandbox; Setup refuses one without them, with the fix (cogito2 ADR-0696, cogito2
feature 0343 R5). Setup isn't on a `local` machine until the first deployment, after the person has left the
installer, and `local`'s launcher answers only `status` until then. The installer already refuses, having made
nothing, a machine without what the supervisor needs (systemd 250, sudo, the launcher beside it).

## Decision

**The installer checks the controllers before anything is made**, after its other machine requirements and before it
takes the connection key: `install` only, never `uninstall`.

- **No `/sys/fs/cgroup/cgroup.controllers`**: refused (exit 2): *This machine has no cgroups v2
  (/sys/fs/cgroup/cgroup.controllers), which the sandbox needs to limit each agent.*
- **`cpu`, `memory` or `pids` missing**: refused (exit 2) with the diagnosis, unless the fix is made now (ADR-0102).
- **The diagnosis** is `SandboxControllers.Diagnose(missing, cmdline, model)`, a pure function over the missing
  controllers, `/proc/cmdline` and `/proc/device-tree/model` (its trailing NUL removed), written here to cogito2 feature
  0343 R5's words, not copied from cogito2's code:
  - a `cgroup_disable=<c>` for a missing controller, on a model starting `Raspberry Pi`: *This machine's <c> controller
    is disabled by its kernel command line (cgroup_disable=<c>). Add cgroup_enable=<c> to the end of the one line in
    /boot/firmware/cmdline.txt, then reboot.*;
  - a `cgroup_disable=<c>` on any other machine: *This machine's kernel command line disables the <c> controller
    (cgroup_disable=<c>). Remove it, or add cgroup_enable=<c>, where this machine's boot loader keeps its command line,
    then reboot.*;
  - otherwise: *This machine's kernel does not offer the <c> controller, which the sandbox needs to limit each agent.*

  Several missing controllers are all named. It never names GRUB or a path it hasn't recognised.
- **What it doesn't check** is Setup's: delegation to the sandbox user's manager (cogito2 ADR-0697), the engine, and
  whether a harness's version has a sandbox, which isn't known at install. Every install is checked.
- **Kept in step by hand**: a test pins each sentence. When cogito2 changes its words or the rule, this copy follows in
  an issue here; Setup's refusal stays the rule (cogito2 ADR-0695).

## Consequences

- A Raspberry Pi with the firmware's default, or a kernel without a controller, is told before a supervisor exists,
  with the fix, while the person is there.
- A supervisor can't be installed on such a machine to be fixed later: the person fixes it and installs again.
- A machine that loses a controller after install is caught by Setup's `upgrade` and `status` and the gateway's report
  (cogito2 features 0343, 0344), not by the supervisor.
- Two copies of the words, in two repositories; a drift misleads only until Setup's refusal at the first deployment.

## Alternatives Considered

- **A `local` preflight check as well**: catches a machine changed later, but duplicates the gateway's report, and a
  failed preflight stops all the supervisor's work, removals included.
- **No copy, Setup's refusal alone**: nothing to keep in step, but the person has gone, and nothing can offer the fix.
- **Warn and install**: the supervisor is in place; but a warning is how the problem was missed.
- **A flag to go on regardless**: serves no one who has asked.
