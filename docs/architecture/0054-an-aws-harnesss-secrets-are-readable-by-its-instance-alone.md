# ADR-0054: An AWS harness's secrets are readable by its instance alone, through one role and a policy on each secret

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #10        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A harness's instance reads two secrets: its connection key, once (ADR-0049), and under `supervisor` custody its store
key, at every gateway start (cogito2 ADR-0544, ADR-0047 for `azure`). No other instance may read either. `azure` gives
each VM a system-assigned identity and grants it the one secret. EC2 has no identity per instance: an instance's
credentials are its instance profile's role, shared by every instance with that profile. A request signed with them
carries the condition key `ec2:SourceInstanceARN`, the instance's own ARN. Secrets Manager takes a resource policy per
secret. A supervisor allowed to make IAM roles can make any permission unless a permissions boundary stops it.

## Decision

- **One instance role and profile per group**, `cogito-<group>-harness`, made by the template: the SSM agent's
  permissions (`AmazonSSMManagedInstanceCore`) and nothing on Secrets Manager. Every harness instance of the group runs
  with it.
- **Each harness secret carries a resource policy** allowing `secretsmanager:GetSecretValue` to that role only when
  `ec2:SourceInstanceARN` is the harness's instance. The supervisor sets it when it makes the secret, and sets it again
  for the new instance when a harness's instance is made again.
- **Under `supervisor` custody, a deploy**, in order and each step safe to repeat, as ADR-0047 on `azure`:
  1. **The key**: the secret `harness-<id:N>` (ADR-0053). One there is kept, never overwritten; one scheduled for
     deletion is restored; otherwise 32 random bytes, base64, tagged `cogito-harness=<id:N>` and `cogito-group`.
  2. **The instance**, made with the group's profile.
  3. **The policy**, naming that instance.
  4. **Setup's `install`** with `--key-source secretsmanager --key-source-uri https://secretsmanager.<region>.amazonaws.com/harness-<id:N>`,
     and the connection key read from `harness-<id:N>-connection` (ADR-0049).
- **A removal** terminates the instance, then deletes `harness-<id:N>` with a recovery window of 30 days and
  `harness-<id:N>-connection` with none, whatever `keep_data` says and whatever the custody; a secret already gone is
  not an error.
- **The supervisor's role** may `PutResourcePolicy` on `harness-*` secrets and `iam:PassRole` the one instance role,
  and nothing else in IAM.

## Consequences

- Nothing is made in IAM at run time; the supervisor can't grant itself or anything else a permission.
- A secret's policy names one instance; an instance made again is named in place of the old one, so nothing reads the
  secret but the harness's current instance.
- A policy is effective within seconds, but not at once: an `install` straight after may fail and be retried by the
  platform, as on `azure`.
- Every harness instance can do what the SSM agent needs, and nothing more.

## Alternatives Considered

- **A role and instance profile per harness, made by the supervisor** — `azure`'s shape, but the supervisor needs
  `iam:CreateRole` and `iam:PutRolePolicy` behind a permissions boundary, and a removal cut short leaves two more
  resources behind.
- **One role, scoped by tags on the secret** — simplest, but an instance's credentials don't carry its tags, so every
  harness instance could read every harness's secrets.
