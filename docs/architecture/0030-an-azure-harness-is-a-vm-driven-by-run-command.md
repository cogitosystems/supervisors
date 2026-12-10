# ADR-0030: An Azure harness is a VM of its own, and the supervisor runs its launcher through Run Command

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-04 |
| Issue         | #9         |
| Supersedes    | —          |
| Superseded by | ADR-0075 (in part) |

## Context

A harness is a bundle that Setup installs and runs under systemd on a machine (cogito2 ADR-0282, ADR-0028), and
`SetupActions` decides every step of an action from Setup's `status` over any `ILauncher`. `local` runs the launcher
with `sudo -n` on its own machine; the private `hetzner` runs it over SSH on a VM per harness (cogito2 ADR-0471), which
needs a network path from the supervisor to each VM, a shared SSH key and a pinned host key per VM (cogito2 ADR-0450).

Azure can run a script on a VM through its VM agent, over the management API (managed Run Command,
`Microsoft.Compute/virtualMachines/runCommands`), with no network path from the caller, and with protected parameters
for secrets. A run costs about 20 seconds at least.

## Decision

- **A harness in Azure is a Linux VM of its own**, made by the supervisor, bootstrapped by cloud-init as `hetzner`'s
  is: the assignment's bundle fetched by the VM, its SHA-256 checked, and its Setup placed as the launcher
  (`/usr/local/sbin/cogito-gateway-setup`).
- **The supervisor runs the launcher through managed Run Command** (`RunCommandLauncher : ILauncher`): a fixed script
  that runs only the launcher with the target and options it is given, the connection key, when there is one, passed
  as a protected parameter and piped to the launcher's standard input. `SetupActions` is used unchanged.
- **The supervisor never reaches a VM over the network**: it opens no port to it and holds no SSH key or host key.

## Consequences

- No SSH client, key, host-key derivation or shared network in this repository; the supervisor needs only the
  management API, so it can run anywhere its identity can reach Azure.
- Each launcher call takes tens of seconds; a deploy (status, install, start) takes minutes. Actions for different
  harnesses run at once, so it is latency, not throughput.
- The connection key passes through Azure's control plane to the VM agent, encrypted, as a protected parameter; it is
  never returned by a read of the run command. Azure, which runs the VM, is trusted already.
- Whoever holds the supervisor's Azure role can run anything as root on its VMs; that is true of any role that can
  make and delete them. The supervisor itself only ever sends the launcher.
- A VM needs outbound HTTPS: for its bundle, for its gateway's connection to the platform, and for the VM agent to
  return a run's result.

## Alternatives Considered

- **SSH over a shared virtual network** (`hetzner`'s shape) — fast calls, but the supervisor joins the VMs' network,
  holds an SSH key and pins derived host keys, and this repository writes an SSH launcher of its own, since
  `hetzner`'s is private.
- **A container per harness** (Container Apps, ACI) — no VM to manage, but there is no harness image: a harness is a
  bundle Setup installs under systemd. It would be a new way to run harnesses, not a provider.
- **Action Run Command** (the older POST) — simpler, but one run at a time per VM, 4 KiB of output, and no protected
  parameters.
