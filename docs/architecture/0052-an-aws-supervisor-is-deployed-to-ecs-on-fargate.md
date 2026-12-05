# ADR-0052: An AWS supervisor is deployed to ECS on Fargate, one task at a time

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #10        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

`aws`'s template (feature 0010, D5) stands a supervisor up in an account. The provider reads AWS through the SDK's
default credentials, so it runs anywhere a role reaches AWS. It needs one long-running container with a role, its log
collected, and never two copies at once: two would be one supervisor twice. It serves no HTTP and admits nothing.

Machine work (ADR-0043, ADR-0044) keeps a harness's machine and a machine-bound kind's one machine up to date. An
`aws` supervisor is not machine-bound, so the host it runs on is neither, and the platform would never update it.
`azure` chose Container Apps over a VM for the same reason (ADR-0033).

## Decision

- **The template runs the supervisor on ECS with Fargate**: a cluster, a task definition (0.25 vCPU, 0.5 GiB,
  `linux/arm64`, the `aws` image), a task role (the supervisor's identity: ADR-0050's policy), an execution role, and a
  service of one task.
- **Never two at once**: the service's deployments stop the old task before starting the new one
  (`minimumHealthyPercent` 0, `maximumPercent` 100). A replacement is the same supervisor, from its store.
- **Its network**: a subnet with outbound to the internet; the template makes a small VPC with a public subnet and gives
  the task a public address, or takes an operator's subnet.
- **The template is CloudFormation**, one file, `deploy/aws/supervisor.yaml`, deployed with
  `aws cloudformation deploy`; deleting the stack deletes everything it made, except the secrets the supervisor made.
- **Its settings file** is an SSM parameter (String, up to 4 KB) the operator writes from `appsettings.json` and names
  to the template. The task's first container, `public.ecr.aws/docker/library/busybox`, is given the parameter as an
  environment variable, writes it to `/settings/appsettings.json` on a volume shared with the supervisor's container,
  and exits; the supervisor's container depends on it succeeding and reads the file as ADR-0033's `SettingsFile`. A
  change is a `put-parameter` and a new deployment of the service.
- **Its log**: the console (ADR-0037's `Log=console`, the image's default), collected by `awslogs` into a CloudWatch
  Logs group the template makes, kept 30 days.

## Consequences

- Nothing to patch: AWS keeps Fargate's hosts, and an image update is a new task definition revision.
- About $9 a month for the task and $3.65 for its address; about $6 more than a `t4g.nano` instance.
- A deployment has a gap of a minute or so with no supervisor, while the old task stops and the new one starts; the
  environment's other supervisors, if any, carry on.
- The supervisor's own host never appears as a machine on the platform, and doesn't need to.

## Alternatives Considered

- **Terraform or OpenTofu** for the template — reads better, but a tool to install and a state file to keep. **AWS
  CDK** — code, but Node.js and a bootstrap per account and region, for one stack.
- **The settings document in one environment variable** read by the host — one container fewer, but a host change and
  settings travelling as an environment variable; **`SettingsFile` naming an SSM parameter** — no init container, but
  the host learns AWS.
- **An EC2 instance running `deploy/container/compose.yaml`** — cheaper, but its operating system is patched only by
  unattended-upgrades, nothing reboots it for a kernel, the platform never sees it, and the template must replace the
  image and the instance itself.
- **App Runner** — the simplest to run, but it requires a service listening on a port with a health check.
