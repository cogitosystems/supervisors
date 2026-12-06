# ADR-0063: A provider's machine scripts run through its own channel, with the rights they need

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-06 |
| Issue         | #41        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

`IMachineScripts` says a provider runs a fixed script on a harness's machine "as root, through the cloud's own command
channel" (azure's Run Command, ADR-0030; aws's SSM Run Command, ADR-0048). Its only user, `VmBundles`, needs neither:
its script downloads a bundle with `curl`, checks it with `sha256sum`, and keeps it in `/var/lib/cogito/bundles`, which
any runner that owns that folder can do. The bundle reaches root only through the launcher, which verifies its
signature first (cogito2 ADR-0282). A fork whose provider reaches its machines another way (over SSH as an
unprivileged user whose one sudo rule is the launcher, for example) can use `VmBundles` as it is, but the interface
says it breaks the contract.

## Decision

**`IMachineScripts` is any provider's way of running a fixed script on a harness's machine, through whatever channel it
has, with the rights its scripts need. `VmBundles` states what it needs, and its script refuses by name a folder its
runner can't write.**

- **The contract**: a fixed script, its variables never secrets (a channel may keep them in its history, as both
  clouds' do), its exit code and output returned, its time bounded. Who runs it and how is the provider's.
- **`VmBundles` needs**: `/var/lib/cogito/bundles` writable by whoever runs its script (made theirs when the provider
  sets the machine up, unless they are root), and `curl` and `sha256sum` on the machine.
- **The fetch refuses** (exit `2`) before downloading when the folder can't be made or written, its last line naming
  the folder and the user: `/var/lib/cogito/bundles is not writable by deploy: the provider makes it its runner's when
  it sets the machine up.` `VmBundles` reports it as it reports any failed fetch.
- `azure` and `aws` run as root and are unchanged; ADR-0030 and ADR-0048 describe their channels and stay as written.

## Consequences

- A fork's provider can fetch bundles with `VmBundles` over any channel, with no change upstream.
- A fork that forgets to give its runner the folder is told so on its first deploy.
- The fixed script gains one line; as root it always passes.

## Alternatives Considered

- **Comments only**: no script change, but a runner without the folder sees `mkdir` or `chmod`'s own error, or a failed
  download, not why.
- **`VmBundles` takes its folder**: a fork could use its runner's home, but it is an option nothing upstream needs
  (Principle 8), and the folder is already the fork's to make.
