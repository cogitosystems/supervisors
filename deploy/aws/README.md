# An aws supervisor in AWS

A worked example of standing up one supervisor of the `aws` variant (feature 0010, ADR-0052): one SSM parameter and one
`aws cloudformation deploy`. It runs `ghcr.io/cogitosystems/supervisor-aws:<version>` as one ECS task on Fargate, as a
task role that may act only on what carries its group's tag (ADR-0050), with its store and its harnesses' keys in
Secrets Manager (ADR-0053, ADR-0046) and its log in CloudWatch Logs (ADR-0037). The template is an example, not the
only way: the image runs anywhere a role reaches AWS ([the container README](../container/README.md)), given the same
policy.

| File | What |
|---|---|
| [`supervisor.yaml`](supervisor.yaml) | The roles and the policy, the group's harness role, the task's network, the log group, the cluster, the task definitions and the service. |
| [`appsettings.json`](appsettings.json) | The supervisor's settings, put in an SSM parameter and written to `/settings/appsettings.json` as the task starts. An example: edit it. |

## What it makes

In the region you deploy it to:

- a **task role**, which the supervisor reads AWS as. Its policy lets it:
  - run instances only when the request tags the instance, its volume and its interface `cogito-group=<Group>`, in a
    subnet and security group carrying that tag; tag nothing but what it is making;
  - start, stop, reboot and terminate, and run `AWS-RunShellScript` on, only instances tagged with the group;
  - make each region's network (a VPC, an internet gateway, a route table, a subnet and a security group with no
    inbound rule), tagged with the group as it is made, and put together only from the group's parts (ADR-0051);
  - copy Debian's image and register the group's NitroTPM image from it, and remove only the group's images (ADR-0058);
  - keep its store, the secrets `<StoreName>-…`, and its harnesses' keys, `harness-<id>`, in this region's Secrets
    Manager;
  - pass the group's harness role to EC2, and simulate its own policies (`aws-permissions`);
  - describe anything in EC2, read command results, agents' states, Debian's image parameter and EC2's vCPU quotas
    (`aws-quota`), which IAM can't scope by tag.
- the group's **harness role and instance profile**, `cogito-<Group>-harness`: `AmazonSSMManagedInstanceCore` alone, so
  that Systems Manager reaches each instance. It reads no secret: the supervisor reads a harness's key and seals it to
  the instance at each install (ADR-0056). IAM is the account's, not a region's, so only the group's first stack makes
  it (`MakesHarnessRole`);
- an **execution role**, with which ECS pulls the images, writes the log, and reads the settings parameter;
- a **VPC** (`10.0.0.0/24`) with one public subnet and a security group with no inbound rule, for the task alone;
- a **log group**, `/cogito/supervisor/<stack>`, kept 30 days;
- an **ECS cluster**, a **task definition** (0.25 vCPU, 0.5 GiB, Arm64) of two containers, and a **service** of exactly
  one task with a public address. The first container, `settings` (`busybox`), writes the parameter to
  `/settings/appsettings.json` and exits; `supervisor` starts once it has, with `Store=secretsmanager`, `StoreUri`
  this region's Secrets Manager, `StoreName`, and `Connection__InitialKey`.
  The connection key is a plain environment variable, which anyone who may describe the task definition can read: it
  enrols the supervisor once, and is spent once it has connected (ADR-0023). A deployment stops the old
  task before starting the new one: two would be the same supervisor twice;
- a second task definition, `cogito-<stack>-check`, which runs the supervisor's checks ([below](#its-checks)).

The supervisor makes everything else itself, as the platform tells it, each tagged `cogito-group=<Group>`: a network
per region (`cogito-<Group>-<region>`, kept); where Debian's image has no NitroTPM, the group's image per region and
architecture (`cogito-<Group>-debian-13-<arch>-<source AMI>`, kept while current or used); per machine the platform
names an instance `machine-<id>`, tagged `cogito-machine=<id>`, with its volume and interface (feature 0061, ADR-0075);
and per harness its key `harness-<id>`, tagged `cogito-harness=<id>`, if it has one. The platform runs each machine's
life: it provisions the instance before the machine's first harness is deployed, stops it (an EC2 stop) and starts it,
and deprovisions it, terminating it with its volume and interface, once its last harness is removed. Several harnesses
of one account share their machine's instance, each its own gateway and key; deploying, stopping or removing a harness
acts on its gateway alone, and never runs, stops or terminates an instance. The supervisor acts only on an instance
tagged with its group and the machine's id. An instance `harness-<id>` made before protocol `1.12` is not adopted: its
harness is deployed again, and you terminate it. Its secrets are `<StoreName>-supervisor-private-key`,
`-supervisor-platform-url`, `-supervisor-node-id` and `-supervisor-enrollment-token`.

An instance whose type has NitroTPM 2.0 seals each of its harnesses' store keys to its TPM; one without is a weak host,
said so in the log and `aws-sizes`. The instance's role reads no secret: the supervisor reads a harness's key and seals
it to the instance at each install of that harness (ADR-0056). Each gateway on an instance runs as its own user, so no
harness reads another's key (launcher contract `2.0`).

What it costs, roughly: the task (about $9 a month) and its public address ($3.65), the log, and Secrets Manager at
$0.40 a month a secret: four for the supervisor, one per harness that keeps its key there. Each machine is its instance,
a 64 GiB gp3 volume and a public IPv4; while the platform has it stopped, only the volume. Each of the group's images is
a snapshot, under $0.50 a month. There is no NAT gateway, load balancer or EFS.

## Before

1. **The AWS CLI**, signed in to the account as someone who may make IAM roles.

2. **A group**: a name for the harnesses of one environment, 1 to 32 lower-case letters, digits and hyphens. Every
   supervisor of the environment is given the same one; it plays the part of `azure`'s resource group (ADR-0050).

3. **Each region you'll list, enabled in the account.** A region AWS launched since 2019, such as `eu-central-2`
   (Zürich), is off until it is enabled, once per account (a member account of an organization enables its own):

   ```bash
   aws account enable-region --region-name eu-central-2
   aws account get-region-opt-status --region-name eu-central-2   # ENABLING, then ENABLED
   ```

4. **vCPU quota for the instances you'll run.** A region's on-demand instances of the standard families (A, C, D, H,
   I, M, R, T, Z) share one quota of vCPUs, `Running On-Demand Standard (A, C, D, H, I, M, R, T, Z) instances`
   (`L-1216C47A`). A new account's is often 5: two 2-vCPU machines. Ask for more per region, usually granted at once:

   ```bash
   aws service-quotas request-service-quota-increase --service-code ec2 --quota-code L-1216C47A --desired-value 16 --region <region>
   ```

   Other families have quotas of their own, each 0 in a new account: G and VT (`L-DB2E81BA`), P (`L-417A185B`), X
   (`L-7295265B`), F (`L-74FC7D96`), Inf (`L-1945791B`), DL (`L-6E869C2A`), Trn (`L-2C3B7624`), HPC (`L-F7808C92`) and
   High Memory (`L-43DA4232`). Preflight fails `aws-quota` while a listed type has no room left under its family's
   quota, counting the region's running instances, so you see it at start rather than when a harness can't be made.

5. **A supervisor in the web app**. Copy the connection key it shows. Its environments are the regions its settings
   list (cogito2 feature 0244): you don't choose one when adding it.

6. **The settings**: edit `appsettings.json` beside the template.

   | Setting | What |
   |---|---|
   | `Aws:Group` | The group: the same as `Group` below. |
   | `Catalogue:Environments` | Each a region (`Region`, as `eu-west-1`) and the instance types it offers, each by your name (`Key`) and AWS's (`Type`, as `t4g.medium`); one is the `Default`. Every environment lists at least one size (ADR-0034). AWS says what each type is: its vCPUs, memory and architecture, x64 or Arm64. A machine's region needn't be the supervisor's. |

   Then put them in a parameter, in the region you'll deploy to (a String, up to 4 KB). `AWS_CLI_FILE_ENCODING` makes
   the CLI read the file as UTF-8: without it, on Windows, a name such as `Zürich` arrives as `ZÃ¼rich` (in
   PowerShell, `$env:AWS_CLI_FILE_ENCODING = 'UTF-8'` first):

   ```bash
   AWS_CLI_FILE_ENCODING=UTF-8 aws ssm put-parameter --name /harnesses/settings --type String --value file://deploy/aws/appsettings.json
   ```

## Deploying it

```bash
aws cloudformation deploy --stack-name eu-1 --template-file deploy/aws/supervisor.yaml \
  --capabilities CAPABILITY_NAMED_IAM \
  --parameter-overrides Group=harnesses Version=<version> ConnectionKey=<connection key> \
    SettingsParameter=/harnesses/settings
```

The stack's name is the supervisor's: its resources', and what its secrets begin with (`StoreName`, unless you give
one). It is then a store name too: 1 to 24 lower-case letters, digits and single hyphens, and not `harness`. It is
also what the web app calls the supervisor, unless `SupervisorName` gives another (up to 64 characters, sent once when
it enrols, ADR-0067; rename it in the web app afterwards). Within a
few minutes the web app shows the supervisor present, and its catalogue the regions and sizes the settings list.

**Another supervisor of the group**, in this account (of this region or another), gives `MakesHarnessRole=false`: the
first stack's role and profile serve the group. Delete it before the first.

```bash
aws cloudformation deploy --stack-name eu-2 --template-file deploy/aws/supervisor.yaml \
  --capabilities CAPABILITY_NAMED_IAM \
  --parameter-overrides Group=harnesses Version=<version> ConnectionKey=<its connection key> \
    SettingsParameter=/harnesses/settings MakesHarnessRole=false
```

The supervisors of a region's Secrets Manager can read every harness's key there: they are one organization's, each
already able to run commands on its group's instances. Another group in the account gets its own stacks, and IAM keeps
each group's instances apart.

A new version is the same command with another `Version` (`ConnectionKey` is then not read: the store holds the
connection). **Changed settings** are a `put-parameter --overwrite`, then a new deployment:

```bash
AWS_CLI_FILE_ENCODING=UTF-8 aws ssm put-parameter --name /harnesses/settings --type String --overwrite --value file://deploy/aws/appsettings.json
aws ecs update-service --cluster <Cluster> --service <Service> --force-new-deployment
```

Either way the old task stops before the new one starts, and the new one is the same supervisor, from its store.

## Its log

```bash
aws logs tail /cogito/supervisor/eu-1 --follow
```

## Its checks

The image has no shell, so the checks run as a task of their own, as the same role, beside the supervisor (they change
nothing). With the stack's outputs:

```bash
aws ecs run-task --cluster <Cluster> --task-definition <CheckTask> --launch-type FARGATE \
  --network-configuration '<Network>'
aws logs tail /cogito/supervisor/eu-1 --log-stream-name-prefix check --since 10m
```

`aws-permissions` simulates the task role over every action the provider needs, in the group's context: a policy
changed by hand that no longer allows one is named there.

## Giving it a new key

`Connection__InitialKey` is read only while the store holds no connection (ADR-0023). To give it a new identity and
connection, delete its four secrets now, then deploy again with the new key, and start a new task:

```bash
for secret in supervisor-private-key supervisor-platform-url supervisor-node-id supervisor-enrollment-token; do
  aws secretsmanager delete-secret --secret-id eu-1-$secret --force-delete-without-recovery
done
aws cloudformation deploy --stack-name eu-1 --template-file deploy/aws/supervisor.yaml \
  --capabilities CAPABILITY_NAMED_IAM --parameter-overrides ConnectionKey=<new connection key> \
  Group=harnesses Version=<version> SettingsParameter=/harnesses/settings
aws ecs update-service --cluster <Cluster> --service <Service> --force-new-deployment
```

## Where it is deployed

The template tells the supervisor where it is deployed, `Deployment__stack`, `Deployment__region`,
`Deployment__store_name` and `Deployment__settings_parameter` (the parameter's name, never what it holds), and the
supervisor reports them to the web app (protocol `1.13`,
[ADR-0090](../../docs/architecture/0090-a-supervisor-reports-its-deployment-setting-whole.md)), so that upgrading or
removing it there needn't ask. A parameter name over 256 characters is left out, with a warning in its log. A
supervisor deployed before `1.13` reports them once it is deployed again at a version that does.

## Upgrading

An upgrade applies the new tag's template over what the last one made. A change to this template keeps every
resource's logical id and `Type` (ADR-0086), so nothing the supervisor keeps is made again. A change that can't is
listed here, under `### <version>`, naming the resource in backticks as the build's `templates` check prints it
(`<logical id> <Type>`), with the step you take before or after upgrading to that version. The check fails a change
that loses a resource not named here.

There are none yet.

## When it's refused

As any container variant ([the container README](../container/README.md#when-its-refused)): refused, it stays up and
asks again every hour, and its log says why. It exits, and ECS starts it again, only with `1`, a setting it doesn't
take; `2`, a store it can't open (no role yet, or Secrets Manager refusing it), or a platform it couldn't reach for a
minute as it started; or `4`, an environment of another kind than its own.

## Removing it

1. Remove its harnesses in the web app (each removal schedules its key's deletion, and the platform deprovisions each
   machine once its last harness is gone, terminating its instance), then delete the supervisor there.
2. Delete the stack:

   ```bash
   aws cloudformation delete-stack --stack-name eu-1
   ```

   Then its four secrets (`eu-1-…`, as above) and the parameter, which the supervisor and you made, not the stack. A
   stack that made the group's harness role takes it with it: delete it last of the group's.
3. Once no supervisor of the group is left: in each region it used, the network `cogito-<Group>-<region>` (its subnet,
   security group, route table, internet gateway and VPC), and the group's images and their snapshots.
