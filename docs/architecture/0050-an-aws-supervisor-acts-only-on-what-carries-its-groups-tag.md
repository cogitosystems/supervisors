# ADR-0050: An AWS supervisor acts only on what carries its group's tag, and IAM enforces it

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #10        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A provider acts only on what it made and can prove it made (Principle 6). `azure` is given one resource group and is
*Contributor* there alone; every VM is named and tagged by its harness, and nothing untagged is acted on (ADR-0031).
AWS has no resource group. IAM scopes a permission by account, region, resource ARN and condition, and EC2's conditions
include the tags a request sets (`aws:RequestTag`) and the tags a resource has (`ec2:ResourceTag`,
`ssm:resourceTag`). An environment's supervisors share its harnesses: any one of them may act on any harness's instance.

## Decision

- **A supervisor is given a group**: `Aws:Group`, a name (1 to 32 lower-case letters, digits and hyphens), required.
  Everything it makes is tagged `cogito-group=<group>`; the supervisors of an environment share it. It plays the part
  of `azure`'s resource group.
- **IAM enforces the group**, through the policy the template gives the supervisor's role:
  - `ec2:RunInstances` and `ec2:CreateTags` only when the request tags the instance, its volume and its network
    interface `cogito-group=<group>`, and tags are created only by `RunInstances` (`ec2:CreateAction`);
  - starting, stopping, terminating and changing instances, and `ssm:SendCommand`, only on instances whose
    `cogito-group` is the group, with the document `AWS-RunShellScript` alone;
  - the region's network resources (ADR-0051) made and tagged the same way;
  - `iam:PassRole` for the harnesses' instance role alone;
  - `Describe*` and `ssm:GetCommandInvocation`, which IAM can't scope by tag, read-only.
- **In code, as on `azure`**: a harness's instance is found by its tags `cogito-group=<group>` and
  `cogito-harness=<id:N>`, and is named `harness-<id:N>` (its `Name` tag). An instance found by name without both tags
  is never acted on.
- **The account is the one its credentials are in** (no setting, Principle 8); the regions are the catalogue's
  environments.

## Consequences

- A compromised supervisor can stop, change or terminate only its group's instances, and run commands only there. It
  can still read every instance's description in the account.
- An operator can run several groups, for several environments, in one account, each kept apart by IAM.
- The policy is longer than `azure`'s one role assignment; the template writes it, and preflight checks the role can
  do what the provider needs.
- A new action that the provider needs is a change to the template's policy, which existing deployments must take up.

## Alternatives Considered

- **An account per environment, with broad EC2 rights in it** — the strongest boundary, but an AWS Organizations
  account to make for each environment.
- **EC2 rights over the whole account, tags enforced only in code** — the simplest policy, but a compromised supervisor
  reaches every instance in the account.
