# ADR-0049: An AWS harness's connection key is a one-time secret that Setup reads as its machine

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #10        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

Setup's `install` takes a harness's connection key on standard input (`--key -`). Until the harness enrols, the key is
its whole credential: whoever enrols with it becomes the harness (cogito2 ADR-0260, ADR-0297). `azure` passes it as a
managed Run Command's protected parameter, which no read returns. `aws` runs Setup through SSM Run Command (ADR-0048),
which has no protected parameter: a `SendCommand`'s parameters are returned by `ListCommands`. Launcher contract `2.4`
(ADR-0047) already has Setup read a secret from Secrets Manager with its machine's own credentials, for a harness's
store key.

## Decision

- **The supervisor puts the connection key in Secrets Manager as `harness-<id:N>-connection`** immediately before the
  Setup call that needs it. A resource policy on the secret lets only the harness's instance read it (its role, under
  the condition `ec2:SourceInstanceARN` equals the instance's ARN). It is tagged `cogito-harness=<id:N>`.
- **Setup reads it itself, as its machine**: **launcher contract `2.5`** (cogito2) adds an option naming a Secrets
  Manager secret that holds the connection key, read with the machine's credentials in place of `--key -`. The run
  script stays the launcher alone, and no key is in any command parameter.
- **The supervisor deletes the secret after the call, with no recovery window** (`ForceDeleteWithoutRecovery`),
  whether the call succeeded or not. A secret left by a supervisor that died between the two is deleted by the next
  action on the harness, and by its removal.
- **A Setup before `2.5`** refuses the option (exit 2): the work fails, saying the release's Setup predates launcher
  `2.5`, and nothing was installed.

## Consequences

- The key is never in a command's parameters, the command history, the user data or a log; only the harness's
  instance can read it, and only for one call.
- `aws` depends on cogito2 shipping launcher `2.5` and on a harness release that carries it.
- The run script is `azure`'s with nothing added, so the two launchers stay alike.
- A secret costs Secrets Manager's per-secret price prorated over seconds, and an API call or two per install.

## Alternatives Considered

- **The run script reads the secret** (IMDSv2 credentials, `curl --aws-sigv4`) and pipes it to Setup — no cogito2
  change, but about 30 lines of signing in shell that this repository would own and test only in AWS.
- **The key as a command parameter** — simplest, but readable through `ListCommands` by anyone allowed it, for the
  command history's life.
