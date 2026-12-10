# ADR-0068: A GCP harness is a Compute Engine VM of its own, which the supervisor reaches over SSH from inside its VPC, as its own service account through OS Login

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-09 |
| Issue         | #51        |
| Supersedes    | —          |
| Superseded by | ADR-0075 (in part) |

## Context

`azure` and `aws` run a harness on a VM of its own and reach it through their cloud's run-command API (ADR-0030,
ADR-0048), with no network path from the supervisor to the machine. Compute Engine has no such API. Its ways onto a VM
are SSH (through OS Login or metadata keys, optionally tunnelled by Identity-Aware Proxy), startup scripts in instance
metadata (readable by anyone allowed `compute.instances.get`, and run at boot), and VM Manager (declarative OS policies
and patch jobs), none of them a command run on demand. `ILauncher` already allows a launcher to carry the connection key
on standard input (`CarriesSecretInput`, `azure`'s and `local`'s path), and `IMachineScripts` is any channel with the
rights its scripts need (ADR-0063).

## Decision

- **A harness runs on a Compute Engine VM of its own**, named `harness-<id:N>`.
- **The supervisor runs inside the harnesses' VPC and reaches a VM's internal address over SSH**, port 22. A firewall
  rule admits port 22 only from the supervisor (by its network tag, ADR-0071); nothing else is admitted.
- **It logs in as its own service account through OS Login.** At start it makes an Ed25519 key pair in memory and
  registers the public half to its service account with OS Login (`users.importSshPublicKey`), with a lifetime; it
  registers a new one before that runs out. No SSH key is stored anywhere. Its root comes from OS Login's admin role,
  through `sudo`. Every VM is made with `enable-oslogin=TRUE`.
- **A VM's host key is pinned from its guest attributes** (`hostkeys/`, published by Google's guest agent and read
  through the Compute API). A connection whose host key isn't the one published is refused, and nothing is sent.
- **`SshLauncher : ILauncher`** runs `sudo /usr/local/sbin/cogito-gateway-setup <arguments>`, one SSH session per call,
  with `CarriesSecretInput => true`: the connection key travels on SSH's standard input (`--key -`), as on `azure`.
  The store key under `supervisor` custody is sealed as ADR-0056 says for every provider.
- **`GcpScripts : IMachineScripts`** runs a fixed script through the same channel, as root, for `VmBundles`.
- SSH is SSH.NET (MIT), a package of the `gcp` variant alone.

## Consequences

- Calls take an SSH handshake, not a run-command's seconds of polling.
- The supervisor must be deployed in the VPC its harnesses are in: the template decides how.
- No SSH key exists at rest; a stolen supervisor credential can still log in to the group's VMs while it lasts, as it
  could run commands on `aws`.
- This repository carries an SSH launcher of its own (`hetzner`'s is private), which a fork may reuse.
- The guest agent must be running for the host key to be pinned and for OS Login to work: Google's Debian images carry
  it.

## Alternatives Considered

- **SSH through IAP's TCP forwarding**, so the supervisor could run anywhere: IAP's tunnel is a WebSocket protocol only
  `gcloud` implements, which this repository would write and keep.
- **An agent of ours on the VM, taking calls from instance metadata** and answering in guest attributes: no network
  path either way, but a run-command service to write, version and update on every machine (feature 0010 withdrew such
  an agent, D14 and D16), with metadata's size limits and its polling.
- **VM Manager's patch jobs, with the call as a pre-step script**: runs only around a patch, from a file in Cloud
  Storage.
- **A stored SSH key** (metadata keys): simpler than OS Login, but a long-lived secret in the supervisor's store, and
  keys written into every VM's metadata.
