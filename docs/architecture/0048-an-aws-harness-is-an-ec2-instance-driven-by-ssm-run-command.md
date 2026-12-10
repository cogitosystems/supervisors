# ADR-0048: An AWS harness is an EC2 instance of its own, and the supervisor runs its launcher through SSM Run Command

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #10        |
| Supersedes    | —          |
| Superseded by | ADR-0057 (in part); ADR-0075 (in part) |

## Context

A harness is a bundle that Setup installs and runs under systemd on a machine, and `SetupActions` decides every step of
an action from Setup's `status` over any `ILauncher`. `azure` runs the launcher on a VM per harness through managed Run
Command (ADR-0030): no network path from the supervisor, no SSH key, the connection key a protected parameter. The
private `hetzner` runs it over SSH (cogito2 ADR-0471).

AWS can run a script on an instance through its SSM Agent, over AWS's API (Systems Manager Run Command, `SendCommand`
with `AWS-RunShellScript`), with no network path from the caller. The instance needs an instance profile that allows
the agent, and outbound HTTPS. Canonical's Ubuntu AMIs ship the agent. `SendCommand` has no protected parameter: its
parameters are returned by `ListCommands`.

## Decision

- **A harness runs on an EC2 instance of its own**, Ubuntu 24.04 LTS, bootstrapped by cloud-init as `azure`'s VM is
  (Setup placed as the launcher from the assignment's bundle, its SHA-256 checked).
- **The supervisor runs the launcher through SSM Run Command**: `SendCommand` to the one instance with
  `AWS-RunShellScript` and a fixed script that runs only the launcher, then polls `GetCommandInvocation` for its exit
  code and output. `SetupActions` is unchanged; `aws` gives it a Run Command launcher and an instance-side bundle source,
  as `azure` does.
- **Every instance carries an instance profile**, so its agent can register with Systems Manager.
- **Nothing secret is sent as a command parameter.** How the connection key reaches Setup is decided separately.

## Consequences

- No SSH, no inbound rule, no SSH key or host key to hold; the supervisor runs anywhere with AWS credentials.
- `aws` follows `azure`'s code closely: the same `SetupActions`, the same bootstrap, a cloud seam tested against a fake.
- Each launcher call costs a few seconds of delivery and polling; a deploy takes minutes, as on `azure`.
- An instance whose agent hasn't registered can't be acted on: the provider waits for it, as `azure` waits for its VM
  agent.

## Alternatives Considered

- **SSH in a shared VPC** (`hetzner`'s shape) — fast calls and the key on standard input, but the supervisor must run in
  the VPC, hold an SSH key and pin host keys, and this repository would write an SSH launcher.
- **A container per harness** (ECS on Fargate) — no instance, but there is no harness image: a harness is a bundle Setup
  installs under systemd, so this would be a new way to run harnesses, not a provider.
