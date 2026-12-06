# ADR-0057: A harness's machine made by `aws` or `azure` runs Debian 13

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-06 |
| Issue         | #10        |
| Supersedes    | ADR-0048 in part (Ubuntu 24.04 LTS); feature 0009's image (Canonical's Ubuntu 24.04 for `azure`'s VMs) |
| Superseded by | —          |

## Context

`azure` makes its VMs from Canonical's Ubuntu 24.04 (feature 0009), and #10 planned the same for `aws`. No harness
machine needs a desktop. A harness's machine needs:

- systemd 250 or later, with `systemd-creds` (cogito2 ADR-0263, and ADR-0056's sealing);
- a package manager that Setup's machine targets know, `apt` or `dnf` (cogito2 feature 0267);
- Podman, for a version with a sandbox;
- the agent that the cloud's Run Command needs: the SSM Agent, or Azure's VM agent.

Debian 13 has systemd 257 and Podman 5.4, and no `snapd`. Its security origin is `<suite>-security`, as Setup already
reads for Ubuntu. Debian's cloud team publishes images for both clouds:

- **AWS:** amd64 and arm64 AMIs from account `136693071363`, named in the public SSM parameters
  `/aws/service/debian/release/13/latest/<amd64|arm64>`. They don't carry the SSM Agent. AWS publishes it per region as
  a `.deb`, signed, with a `.deb.sig` beside it.
- **Azure:** Gen2 images (`Debian:debian-13`) that carry Azure's VM agent.

cogito2 has proven its `local` supervisor on Debian 13 (cogito2 features 0166, 0171), and its runtime on Ubuntu 24.04
(cogito2 feature 0246).

## Decision

- **Every harness machine that `aws` or `azure` makes runs Debian 13**, for the type's architecture. No setting chooses
  it.
- **`aws`** reads the AMI from Debian's public SSM parameter. Its user data installs the SSM Agent before anything
  else: the regional package (`https://s3.<region>.amazonaws.com/amazon-ssm-<region>/latest/debian_<arch>/amazon-ssm-agent.deb`),
  with its `.deb.sig` checked against AWS's signing key, which `CloudInit` carries. A package that fails the check is
  not installed, and the bootstrap fails, as a failed bundle check does. Then the agent is enabled and started.
- **`azure`** makes its VMs from Debian's latest `debian-13` Gen2 image for the architecture. VMs already made keep
  Ubuntu: Setup treats them alike, and nothing moves them.
- **Setup's targets** (install, machine status, updates, reboot) are unchanged: Debian is `apt`, as Ubuntu is.

## Consequences

- No `snapd` on any harness machine; newer systemd and Podman.
- `aws`'s bootstrap gains the SSM Agent's install. Until it has run, Run Command can't reach the instance, so a failure
  there is seen as the agent never coming online (feature 0010 R9), and the instance is made again.
- `CloudInit` carries AWS's signing key for the SSM Agent. When AWS rotates it, a release of this repository follows.
- Both providers are proven on Debian 13 by their manual procedures, `azure`'s again. A harness version's sandbox on
  Debian 13 is cogito2's to prove: until it is, a fault there is a cogito2 issue, not a reason to change the
  distribution.
- Security support runs to about 2028, and Debian LTS to about 2030. Debian 14 is a decision of its own.
- A fork that wants another distribution changes its provider's image lookup and bootstrap (ADR-0024's seam).

## Alternatives Considered

- **Ubuntu 24.04 on both** (as `azure` was): both clouds' agents are in the image, and it is what `azure` and cogito2's
  runtime were proven on. But `snapd` runs on every machine.
- **Amazon Linux 2023 on `aws`, Ubuntu on `azure`**: AWS's own, with the agent built in. But its repositories have no
  Podman, and there would be two distributions to keep working.
