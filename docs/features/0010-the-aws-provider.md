# Feature 0010: The aws provider

| Field  | Value |
|--------|-------|
| Status | Ready |
| Issue  | [#10](https://github.com/cogitosystems/supervisors/issues/10) |
| ADRs   | ADR-0048 to ADR-0055; ADR-0009, ADR-0021, ADR-0024, ADR-0027, ADR-0034, ADR-0036, ADR-0043 to ADR-0047 |

## Narrative

> As an account that runs its harnesses in its own AWS, and as Cogito serving an AWS environment to its tenants
> In order to have harnesses deployed, updated and removed in AWS without a person
> I want an `aws` provider

## Problem

Planned since cogitosystems/cogito2#164: supervisors serve environments of a provider kind, and `aws` is one of them.
It's wanted both for bring-your-own-cloud and as a Cogito-served target. Nothing exists yet.

## Grounding (2026-12-05, `refine-10` at `1585acd`)

- **`azure` is the worked example now**, not `hetzner` (feature 0009, ADR-0030 to ADR-0037; ADR-0043, ADR-0044 for
  machines; ADR-0046, ADR-0047 for keys). Its shape: a VM per harness named `harness-<id:N>` and tagged
  `cogito-harness`, never acted on without the tag; bootstrapped by cloud-init (`CloudInit.Render`: fetch the
  assignment's bundle, check its SHA-256, place Setup as `/usr/local/sbin/cogito-gateway-setup`); `SetupActions` over a
  `RunCommandLauncher : ILauncher` and a `VmBundles : IBundleSource`; deallocated when stopped; deleted on removal; all
  of Azure behind `IAzureCloud`, so the provider is tested against `FakeAzureCloud` and `ArmAzureCloud` is proven by a
  manual procedure. `src/Cogito.Supervisor.Providers.Azure` is about 1,500 lines.
- **What a provider is given** (`src/Cogito.Supervisor.Providers`): `ProviderRegistration` (`Kind`, `Switches`,
  `MachineBound`, `Validate`, `Create`; `HoldsKeys` from #31), `ProviderContext` (with the catalogue, ADR-0027),
  `IHarnessProvider`, `IMachineProvider` (ADR-0043, ADR-0044), `SetupActions` (with `KeySource` from #31),
  `CatalogueComposer.TypeOf`.
- **The host's store** (ADR-0035, ADR-0046): `Store` is `file` or `keyvault`, with `StoreUri` and `StoreName`
  (`StoreOptions.Resolve`). ADR-0035 says `aws` may add a value beside `keyvault` the same way.
- **Keys held by the supervisor** (#31, feature 0031, ADR-0047): protocol `1.7` (`holds_keys`, `custody`) and launcher
  contract `2.4` (`install --key-source secretsmanager --key-source-uri …`) already allow `aws`; #31's comment on this
  issue says `aws` reports `holds_keys` and keeps `harness-<id:N>` in Secrets Manager, read by the instance's role alone.
  **#31 is Ready, not yet implemented** (its work is uncommitted on `wip`); this spec assumes it lands first.
- **No AWS code exists anywhere.** cogitosystems/cogito2#177 (a store key from Secrets Manager) is closed with no code;
  cogito2's only mentions are its custody docs (cogito2 ADR-0544, feature 0281).
- **AWS facts that shape it** (AWS documentation, 2026-12-05):
  - *SSM Run Command* (`SendCommand`, `AWS-RunShellScript`) runs a script on an instance through the SSM Agent, over
    AWS's API, with no network path from the caller; the instance needs an instance profile allowing the agent
    (`AmazonSSMManagedInstanceCore`) and outbound HTTPS to SSM. Canonical's Ubuntu AMIs ship the agent (a snap).
  - **Run Command has no protected parameter**: `SendCommand`'s `Parameters` are returned by `ListCommands` to anyone
    allowed it, for the command history's life. `azure`'s rule, "the connection key travels only as a protected
    parameter", has no direct equivalent.
  - A public IPv4 address is charged per hour since 2024, attached or not. New accounts have a default VPC per region
    whose subnets give instances a public address.

## Decisions

| # | Question | Decided | ADR |
|---|---|---|---|
| D1 | What a harness runs on in AWS, and how the supervisor reaches it | (a) An EC2 instance per harness, driven by SSM Run Command (2026-12-05) | ADR-0048 |
| D2 | How the connection key reaches Setup on the instance | (b) Setup reads it from a one-time Secrets Manager secret, as its machine (launcher contract `2.5`, cogito2) (2026-12-05) | ADR-0049 |
| D3 | What the supervisor may touch in AWS | (a) One account, scoped by the tag `cogito-group`, enforced by IAM (2026-12-05) | ADR-0050 |
| D4 | How a harness's instance is networked | (a) A VPC per region made by the supervisor; a public IPv4 per instance, no inbound; an operator's subnet later, provisional (2026-12-05) | ADR-0051 |
| D5 | What #10 delivers | (a) All of it: provider, variant, image, store, keys and a deployment template; two sessions (2026-12-05) | — |
| D6 | Where an AWS supervisor runs, in the template | (a) ECS on Fargate, one task at a time (2026-12-05) | ADR-0052 |
| D7 | Where an AWS supervisor keeps its identity and connection | (a) `Store=secretsmanager`, `keyvault`'s twin, beside the harness keys (2026-12-05) | ADR-0053 |
| D8 | How a harness's instance alone reads its secrets | (a) One instance role per group; a resource policy on each secret naming the instance (2026-12-05) | ADR-0054 |
| D9 | What the template is written in | (a) CloudFormation, one YAML file (2026-12-05) | ADR-0052 |
| D10 | How an AWS supervisor is given its `appsettings.json` | (a) An SSM parameter, written to `/settings` by an init container (2026-12-05) | ADR-0052 |
| D11 | Which executables carry the Secrets Manager store | (b) Each variant gives the host the stores it opens; the host references no cloud SDK (owner, 2026-12-05) | ADR-0055 |
| D12 | Whether `local` keeps the key source `keyvault` | (b) It is removed: a stated breaking change (owner, 2026-12-05) | ADR-0055 |

### D1 — What a harness runs on, and how the supervisor reaches it

- **(a) An EC2 instance per harness, driven by SSM Run Command** (`azure`'s shape, ADR-0030). cloud-init bootstraps
  Setup as the launcher; the launcher runs through `SendCommand`; no SSH, no inbound, no network path from supervisor to
  instance. Every instance carries an instance profile (for the agent, and later its key, ADR-0047). The connection key
  can't be a parameter (it would be readable from the command history), so how it reaches Setup is a decision of its
  own (D2). Each call costs a few seconds of polling.
- **(b) An EC2 instance per harness, driven over SSH in a shared VPC** (`hetzner`'s shape, cogito2 ADR-0471): fast
  calls, and the key goes on SSH's standard input; but the supervisor must run inside the VPC, hold an SSH key in
  Secrets Manager, pin host keys, and this repository writes an SSH launcher (`hetzner`'s is private).
- **(c) A container per harness** (ECS on Fargate): no instance, but a harness is a bundle Setup installs under
  systemd; there is no harness image, so this is a new way to run harnesses, not a provider.

Recommendation: (a). It is `azure`'s design, so the provider can follow `azure`'s code closely; it needs no network
reach and no SSH key. The connection key is its one real gap, and D2 closes it. **Decided (a)**, ADR-0048.

### D2 — How the connection key reaches Setup

`install` (and a re-key) gives Setup the harness's connection key on standard input (`--key -`). It is the harness's
whole credential until it enrols: whoever enrols with it becomes the harness (cogito2 ADR-0260, ADR-0297). On `azure`
it is a protected parameter, never returned by a read. `SendCommand` has nothing like it.

- **(a) A secret the instance reads once.** Before the call, the supervisor puts the key in Secrets Manager as
  `harness-<id:N>-connection`, readable only by that instance's credentials: a resource policy on the secret, conditioned
  on `ec2:SourceInstanceARN`. The fixed run script reads it (IMDSv2 credentials, `curl --aws-sigv4`, `python3` to take
  `SecretString`) and pipes it to Setup. The supervisor then deletes it with no recovery window. Nothing changes in
  cogito2. It costs about 30 lines of shell, and a Secrets Manager secret per harness for the length of one call.
- **(b) Setup reads the key from Secrets Manager itself** (`install --key-from <secret>`): (a)'s secret, but Setup
  reads it as its machine, as launcher `2.4` already does for the store key. The script stays one line, but it's a
  launcher contract change in cogito2, and `aws` waits for a Setup release.
- **(c) Pass it as a parameter anyway.** This is the simplest, but the key is readable through `ListCommands` by anyone
  in the account allowed it, for as long as the command history keeps it.

Recommendation: (a). It needs nothing from cogito2, and the key is never readable by anything but its instance. (b) can
replace it later without changing the provider's shape.

**Decided (b)**, ADR-0049 (2026-12-05). The run script stays only the launcher. `aws` now depends on a Setup
release with launcher contract `2.5` (Cross-Repository Work).

### D3 — What the supervisor may touch in AWS (Principle 6)

`azure` is given one resource group and is *Contributor* there alone (ADR-0031). AWS has no resource group: IAM
policies scope by account, region, resource ARN and tags. A harness's instance comes with a volume, a network interface
and (perhaps) a public address. It also needs a VPC subnet, a security group and an instance profile. The catalogue's
environments are regions.

- **(a) One account, scoped by tags (ABAC).** The template's policy lets the supervisor run instances only when the
  request tags them `cogito-environment=<name>`, and act on (start, stop, terminate, send commands to) only instances
  carrying that tag. `harness-<id:N>` is the `Name` tag; `cogito-harness` is the harness tag, and nothing without it is
  acted on. The supervisors of an environment share the tag value. IAM itself refuses anything outside it.
- **(b) An AWS account per environment**, with broad EC2 rights in it: the strongest boundary, but an operator makes an
  account (an AWS Organizations member) for each environment.
- **(c) EC2 rights over the whole account, with tags enforced only in code**: the simplest policy, but a compromised
  supervisor reaches every instance in the account.

Recommendation: (a). It is the closest AWS equivalent of `azure`'s one group, and IAM enforces it, not only our code.
**Decided (a)**, ADR-0050 (2026-12-05): the tag is `cogito-group=<Aws:Group>`, a required setting playing the part of
`azure`'s resource group; the account is the credentials' own.

### D4 — How a harness's instance is networked

An instance needs a subnet in its region, outbound HTTPS (its bundle, the platform, SSM, Secrets Manager) and no
inbound at all.

- **(a) The supervisor makes what it needs**, as `azure` does (ADR-0032): on first deploy in a region, a VPC
  `cogito-<group>-<region>` with an internet gateway and one public subnet, and a security group with no inbound rule,
  all tagged with the group and never deleted by it. Each instance gets a public IPv4. There's no setting and no fixed
  cost, and each harness pays for an address (about $3.65 a month).
- **(b) The region's default VPC**: nothing to make, and its subnets give a public address. But many organizations
  delete default VPCs, and the supervisor would launch into a network it didn't make.
- **(c) The operator gives a subnet per environment** (`Aws:Subnets:<region>`), with outbound of their choosing (a NAT
  gateway, about $33 a month per zone, or VPC endpoints), and instances have no public address. This fits a landing
  zone, at a setting per region.

Recommendation: (a), with (c) as a provisional issue (as `azure`'s #28), for when an account needs it. **Decided (a)**,
ADR-0051; (c) to #34, provisional.

### D5 — What #10 delivers (too big?)

`azure` delivered everything in #9 (its D4, the owner's call): the provider, its variant and image, the host's vault
store, and a Bicep template, planned as two sessions (the second proving it in Azure). `aws` has the same parts, plus
some of its own: a Secrets Manager store (the host's `Store`, ADR-0035), the IAM policy (ADR-0050), and #31's keys
through Secrets Manager.

- **(a) All of it in #10**, as `azure`: one spec, two sessions (everything testable here; then the template, proven in
  AWS).
- **(b) Split: #10 is the provider, its variant, image and store**, proven against fakes and, by a manual procedure, in
  a real account stood up with `aws` CLI commands in the variant's README. **A provisional issue takes the deployment
  template** and #31's keys in Secrets Manager (`holds_keys`).
- **(c) Split three ways**: the provider; the template; the keys (`holds_keys`, a harness's key in Secrets Manager).

Recommendation: (a), as `azure`. The parts are known from `azure`, and the template is how anyone runs it. The keys
are small given #31's seam, and `holds_keys` is fixed at enrolment (ADR-0046), so an `aws` supervisor shipped without it
would close its environment to `supervisor` custody. **Decided (a)** (2026-12-05).

### D6 — Where an AWS supervisor runs, in the template

The provider reads AWS through the SDK's default credentials, so it runs anywhere a role reaches AWS. The template needs
one long-running container with an IAM role, its log collected, and never two copies at once (two would be one
supervisor twice). It serves no HTTP and takes no inbound traffic.

- **(a) ECS on Fargate**: a cluster, a task definition (0.25 vCPU, 0.5 GiB, the `aws` image, a task role), and a
  service of one task whose deployments stop the old task before starting the new (`minimumHealthyPercent` 0,
  `maximumPercent` 100), in a public subnet with a public address (or the account's NAT). Its log goes to CloudWatch
  Logs (`awslogs`). This costs about $9 a month, plus about $3.65 for the address. Restarts and image updates are ECS's.
- **(b) An EC2 instance running `deploy/container/compose.yaml`** (a `t4g.nano`, about $3 a month): the shared example
  as is, but an instance to patch and an instance role.
- **(c) App Runner**: the simplest to run, but it requires a service listening on a port with a health check, which a
  supervisor isn't.

Recommendation: (a), the equivalent of `azure`'s Container Apps (ADR-0033).

*Asked (2026-12-05): why not (b), if supervisors patch machines?* Machine work (ADR-0043, ADR-0044) covers a harness's
machine and a machine-bound kind's one machine; an `aws` supervisor's own host is neither, so the platform would never
update or reboot it, and covering it is a third kind of machine in cogito2. **Decided (a)**, ADR-0052.

### D7 — Where an AWS supervisor keeps its identity and connection

A Fargate task's disk is its own and lost with it, so the store (`supervisor-private-key` and the saved connection)
must live elsewhere. `azure` keeps it in a vault shared by an organization's supervisors, each supervisor's entries
named `<StoreName>-<entry>`, beside the harness keys `harness-<id:N>` (ADR-0035, ADR-0046). `aws` must also hold keys
(D5).

- **(a) `Store=secretsmanager`**, `keyvault`'s twin: each entry the secret `<StoreName>-<entry>` in Secrets Manager in
  the region `StoreUri` names (`https://secretsmanager.<region>.amazonaws.com/`), read at start and written through;
  harness keys `harness-<id:N>` beside them. No store key: Secrets Manager encrypts with KMS, and IAM guards it. About
  $0.40 a month per secret (four per supervisor, one per `supervisor`-custody harness).
- **(b) The file store on EFS**, its key from Secrets Manager (a new key source, `secretsmanager`, as cogito2#177
  proposed): today's store unchanged, but an EFS file system and mount targets to make, and harness keys still need
  Secrets Manager.
- **(c) The file store on the task's disk, `KeySource=cogito2`**: nothing to make, but the identity is lost with every
  task, so a restart needs a new connection key. Not workable.

Recommendation: (a). It is ADR-0046 with AWS's names, and one place for the store and the harness keys. **Decided
(a)**, ADR-0053.

### D8 — How a harness's instance, alone, reads its secrets

Two secrets are read by a harness's instance: its connection key, once (ADR-0049), and under `supervisor` custody its
store key, at every gateway start (ADR-0047's `aws` half). Each must be readable by that instance and no other. `azure`
gives each VM a system-assigned identity and grants it *Key Vault Secrets User* on the one secret.

- **(a) One instance role for the group, and a resource policy on each secret.** The template makes one role and
  instance profile, `cogito-<group>-harness` (the SSM agent's permissions, nothing on Secrets Manager). Each secret's
  resource policy lets that role read it only when `ec2:SourceInstanceARN` is the harness's instance. The supervisor
  needs `secretsmanager:PutResourcePolicy` on `harness-*` and `iam:PassRole` on that one role, and nothing in IAM.
- **(b) A role and instance profile per harness**, made by the supervisor, its policy naming its secrets. This is
  `azure`'s shape, but the supervisor needs `iam:CreateRole` and `iam:PutRolePolicy`, which a permissions boundary must
  stop from becoming any permission at all; and two more resources to leave behind on a removal cut short.
- **(c) One instance role, scoped by tags on the secret**: simplest, but an instance's credentials don't carry its
  tags, so every harness instance could read every harness's secrets.

Recommendation: (a). It puts nothing in IAM at run time, and the condition names exactly one instance. **Decided
(a)**, ADR-0054.

### D9 — What the template is written in

`azure`'s is Bicep, Azure's own language, deployed with one `az deployment group create`. The `aws` template makes the
supervisor's roles and policy (ADR-0050), the harness instance role (ADR-0054), a small VPC for the task, a log group,
an ECS cluster, task definition and service (ADR-0052), and passes the connection key.

- **(a) CloudFormation** (one YAML file, `deploy/aws/supervisor.yaml`): AWS's own, needs only the `aws` CLI
  (`aws cloudformation deploy`), and the stack deletes everything it made. Verbose, and no loops.
- **(b) Terraform** (OpenTofu-compatible): widely used for AWS and reads better, but a tool to install and a state file
  for the operator to keep somewhere.
- **(c) AWS CDK**: code, but Node.js and a CDK bootstrap in each account and region, for one stack.

Recommendation: (a). It is AWS's Bicep: nothing to install beyond the CLI, no state to keep. **Decided (a)**, recorded
in ADR-0052.

### D10 — How an AWS supervisor is given its settings file

The image reads `/settings/appsettings.json` when it is there (`SettingsFile`, ADR-0033); `azure` mounts a Container
Apps secret there. ECS can't mount a secret or parameter as a file, the image is chiseled (no shell), and CloudFormation
can't read a file beside the template (no `loadTextContent`). The settings (the provider's options and the catalogue)
are structured, so they stay a JSON file, not environment variables.

- **(a) An SSM parameter, written to `/settings` by an init container.** The operator puts `appsettings.json` in a
  parameter (`aws ssm put-parameter --value file://appsettings.json`, up to 4 KB) and names it to the template. The
  task's first container (`busybox` from ECR Public) is given it as an environment variable, writes it to a shared
  volume at `/settings/appsettings.json` and exits; the supervisor starts after it. No host change. A change is a
  `put-parameter` and a new deployment of the service.
- **(b) The host reads the settings document from one environment variable** (`SettingsJson`, the file's content),
  injected by ECS from the same parameter: one container and a small host change, but the settings travel as an
  environment variable after all, and every variant gains a second way to be given a file.
- **(c) `SettingsFile` may name an SSM parameter** (`ssm:/…`), read by the host through the AWS SDK: no init container,
  but the host learns AWS.

Recommendation: (a). It uses ADR-0033 as it is: the file arrives where the image already looks. **Decided (a)**,
recorded in ADR-0052.

### Smaller choices, following `azure` (accepted by the owner, 2026-12-05)

1. **Sizes** (ADR-0034 as is): every environment lists its sizes, or `Validate` refuses it (exit 1).
   `TypesAsync(region)` answers the instance types offered in the region (`DescribeInstanceTypeOfferings`, then
   `DescribeInstanceTypes` for vCPUs, memory and `x86_64`/`arm64`), read at most once a day per region; preflight
   `aws-sizes` fails a listed type the region doesn't offer.
2. **Image**: Ubuntu 24.04 LTS from Canonical, x64 or Arm64 by the type's architecture, its AMI read from Canonical's
   public SSM parameter (`/aws/service/canonical/ubuntu/server/24.04/stable/current/<amd64|arm64>/hvm/ebs-gp3/ami-id`);
   no setting.
3. **Root volume**: gp3, 64 GiB, encrypted (the account's default EBS key), deleted on termination; the catalogue
   reports `disk_gib` 64.
4. **IMDSv2 only** (`HttpTokens=required`, hop limit 1); the user data holds no credential.
5. **Stopping** (ADR-0036 as is): a stop runs Setup's `stop`, then stops the instance; it is billed only for its volume,
   and its public address is released (a new one at start). Any action that runs it starts it first.
6. **Ready**: after making or starting an instance, wait up to 10 minutes for its SSM agent to be `Online`
   (`DescribeInstanceInformation`), then `cloud-init status --wait` (up to 15 minutes). A bootstrap that failed where
   Setup holds nothing of the harness terminates the instance and fails the action (`azure`'s R7).
7. **The launcher**: `SendCommand` with `AWS-RunShellScript` to the one instance, `executionTimeout` the call's, the
   script `exec /usr/local/sbin/cogito-gateway-setup <args>` (Setup's targets and options only, checked to hold no
   spaces, quotes or glob characters); then `GetCommandInvocation` until it ends. Output beyond 24,000 characters is
   cut by SSM, which Setup's answers never reach.
8. **Bundles**: `azure`'s `VmBundles`, through the launcher's Run Command: the instance fetches the assignment's bundle
   into `/var/lib/cogito/bundles/<sha256>.tar.gz`, checks it, and deletes it once installed.
9. **Machines** (ADR-0043, ADR-0044): `aws` is an `IMachineProvider`. Its machines are the group's instances with a
   harness tag, read only when running; a lock per instance shared with its harness's actions. A reboot is EC2's
   `RebootInstances`, then waiting for the agent to come back `Online` before reading the machine.
10. **Removal** (cogito2 ADR-0489): terminate the instance whatever `keep_data` says, wait for `terminated`, then delete
    the harness's secrets (ADR-0054). The region's network stays.
11. **Provider settings**: `Aws:Group` alone, required (ADR-0050). The account is the credentials'; regions are the
    environments.
12. **Preflight**, each within 10 s and changing nothing: `aws-identity` (`sts:GetCallerIdentity`), `aws-permissions`
    (`iam:SimulatePrincipalPolicy` on its own role for the actions it needs, ADR-0050), `aws-regions` (each environment
    is a region enabled for the account), `aws-sizes`.
13. **Errors**: AWS's throttling, `5xx`, `InsufficientInstanceCapacity`, `VcpuLimitExceeded` or a timeout fail the
    action with AWS's message, and the platform tries again later (`azure`'s *Reliability*).

### D11 — Which executables carry the Secrets Manager store

The host opens the store by `Store` (`SupervisorProgram.Run`), and references `Cogito.Supervisor.Secrets.Azure`
directly, so every variant, `local` included, carries the Azure Key Vault SDK. ADR-0035 said `aws` adds its store "the
same way".

- **(a) The host references `Cogito.Supervisor.Secrets.Aws` too**, as it does `.Azure`: every variant carries
  `AWSSDK.SecretsManager` and `AWSSDK.Core` (a few MB), and any variant may use either store. No seam changes.
- **(b) A variant gives the host the stores it can open**: `SupervisorProgram.Run` takes the variant's store openers,
  `azure`'s `keyvault` and `aws`'s `secretsmanager`, and the host references neither SDK. Smaller executables, but a
  change to the seam forks build on (ADR-0024), `keyvault` moves out of the host, and `local` loses a store no one
  uses with it.
- **(c) (a) now, and (b) when size matters**: (a)'s cost, with the seam left for later.

Recommendation: (a). It is what ADR-0035 promised, and a few MB in a single-file executable doesn't change anything a
user sees.

*Asked (2026-12-05): does each supervisor have a host of its own variant?* Each has its own executable (ADR-0009,
ADR-0024), a thin `Program.cs` over the shared `Cogito.Supervisor.Host`; but that host references
`Cogito.Supervisor.Secrets.Azure`, so `local` already carries the Azure SDK. **Decided (b)** (owner): each variant
carries only its own cloud's code. ADR-0055.

### D12 — Whether `local` keeps the key source `keyvault`

Moving Azure out of the host takes `KeySource=keyvault` (the file store's key from a Key Vault secret,
`KeyVaultStoreKey`) with it. `local`'s README documents it for running `local` in an Azure container or VM, so a
`local` supervisor may be using it: removing it means that supervisor won't start after an upgrade (Principle 2).

- **(a) `local` keeps it**: the seam carries key sources as well as stores, and `local`'s variant offers `keyvault`
  (so `local` alone still carries the Key Vault SDK). Nothing breaks.
- **(b) `local` drops it**: no cloud SDK in `local`; a supervisor using it fails to start (exit 2, naming the key
  source) and is reinstalled with another. A stated breaking change, in the release notes.
- **(c) `azure` keeps the key source and `local` drops it**: but `azure` uses the vault as its store, never a key from
  it, so it would carry a source nothing uses.

Recommendation: (a). It costs `local` the SDK it already carries, and breaks no one. **Decided (b)** (owner), ADR-0055:
the stores move behind `ProviderRegistration.Stores`, and `KeySource=keyvault` is removed, in the release notes.

## Acceptance Signals

- An operator writes `appsettings.json` to an SSM parameter and runs one `aws cloudformation deploy` with
  `deploy/aws/supervisor.yaml`, a group name and a connection key; within minutes the supervisor shows present in the
  web app, its catalogue the regions and sizes the settings list, each with AWS's vCPUs, memory and architecture.
- Deploying a harness to that environment makes `harness-<id>` in the region, tagged with the group and the harness,
  and the harness connects and runs; the web app shows the instance as the work's reference. Nothing untagged in the
  account changes.
- Disabling the harness leaves its instance stopped; enabling it starts it again and the harness reconnects.
- With `supervisor` custody, the harness's store key is `harness-<id>` in Secrets Manager, and only its instance can
  read it; the platform holds no key for it.
- Removing it leaves no instance, volume or address behind, and no secret of the harness live; the region's network
  stays.
- Replacing the task (a new deployment, a crash) needs nothing: the supervisor comes back as itself, from Secrets
  Manager.
- Its log is in CloudWatch Logs.
- `local` and `azure` behave as before, except that `KeySource=keyvault` is gone (ADR-0055); no executable carries
  another cloud's SDK.

## Architectural Fit

- **A provider and its variant** (ADR-0009, ADR-0024): `Cogito.Supervisor.Providers.Aws` and `Cogito.Supervisor.Aws`,
  a container variant, pushed to GHCR per tag (ADR-0021). The provider is `SetupActions` (unchanged) over a Run Command
  launcher and an instance-side bundle source (ADR-0048), wrapped by what is `aws`'s own: the instance, its network,
  its power, its group's tag (ADR-0050, ADR-0051). Its sizes are the catalogue's (ADR-0027, ADR-0034). It is an
  `IMachineProvider` (ADR-0043, ADR-0044), and it holds keys (ADR-0046, ADR-0047, through ADR-0053 and ADR-0054).
- **The store seam** (ADR-0055): `ProviderRegistration.Stores`; the host opens `file` itself and anything else through
  the registration. `KeyVaultSecretsStore` moves behind `azure`'s registration; `SecretsManagerSecretsStore` is new in
  `Cogito.Supervisor.Secrets.Aws`, behind `aws`'s.
- **The launcher contract `2.5`** (ADR-0049): `install --key-uri <secret>`, written in `protocol/launcher.md` here and
  implemented by Setup in cogito2.
- **`deploy/aws/`**: the CloudFormation template, an example settings file and a README (ADR-0052).

## Compatibility

- **Provider kinds:** a new kind, `aws`, `machine_bound: false`, `holds_keys: true`. The platform takes any slug and
  treats it as a cloud kind.
- **The protocol:** unchanged (`1.7`, from #31).
- **The launcher contract:** `2.5`, additive: `install`'s `--key-uri`. Only `aws` uses it; a Setup before `2.5` refuses
  it (exit 2) and the work fails saying so.
- **The store and its key names:** a new value of `Store`, `secretsmanager`, with the secret names
  `<StoreName>-<entry>`, `harness-<id:N>` and `harness-<id:N>-connection`: a stored surface from here on. `file` and
  `keyvault` are unchanged.
- **Breaking: the key source `keyvault` is removed** (ADR-0055). A supervisor with `KeySource=keyvault` stops at start,
  exit 2, saying it is no longer supported and to reinstall with another key source and a new connection key. Stated in
  the release notes; `local`'s README section on it goes.
- **The command line and settings:** `aws`'s `Aws:Group` (exit 1 when missing or malformed, as any provider option). A
  `Store` the variant has no store for exits 2, naming the stores it has.
- **The registration seam:** `ProviderRegistration.Stores`, defaulting to none: a fork's registration builds unchanged.
- **Images:** a new image, `ghcr.io/cogitosystems/supervisor-aws`. No other image changes.

## Requirements

### Functional

- **R1 — The variant.** `src/Cogito.Supervisor.Aws`, an `Exe` named `cogito-supervisor`, declares
  `<SupervisorVariant>aws</SupervisorVariant>` and `<SupervisorContainer>true</SupervisorContainer>`, and runs
  `SupervisorProgram.Run(args, AwsRegistration.Instance, Console.Out)`. It has no `install`.
- **R2 — Options.** `Aws:Group` (1 to 32 lower-case letters, digits and hyphens) is required; every environment in
  `Catalogue:Environments` lists at least one size (ADR-0034); `Store` is `secretsmanager` (ADR-0053).
  `AwsRegistration.Validate` refuses anything else with a `ProviderOptionsException` naming the setting or the
  environment and what to write: exit 1. `MachineBound` is false; `HoldsKeys` is true.
- **R3 — Sizes.** `TypesAsync(region)` answers each instance type offered in the region
  (`DescribeInstanceTypeOfferings`, then `DescribeInstanceTypes`) whose architecture is `x86_64` or `arm64` and that
  supports HVM and EBS, as `ProviderType(name, SizeSpecification(vcpu, memoryMib, 64, null, "x64"|"arm64", "linux"))`.
  Read at most once a day per region; a region AWS doesn't know, or the account hasn't enabled, answers none.
- **R4 — The instance.** A harness's instance is found by the tags `cogito-group=<group>` and `cogito-harness=<id:N>`
  in the assignment's region, among instances not `terminated`; it is named `harness-<id:N>` (`Name`). An instance
  named `harness-<id:N>` without both tags is refused, the action failing with *"harness-<id> in <region> is not this
  harness's instance: nothing was done."* Its region is the assignment's `Environment`; its type
  `CatalogueComposer.TypeOf(context.Catalogue, environment, size, types)`; an environment or size the catalogue doesn't
  declare fails the action, saying which.
- **R5 — Making it** (ADR-0051). A deploy that finds no instance ensures the region's network (R6), then runs one
  instance: Canonical's Ubuntu 24.04 AMI for the type's architecture (its public SSM parameter); the type; R6's subnet
  and security group; a public IPv4; the instance profile `cogito-<group>-harness`; a gp3 root volume of 64 GiB,
  encrypted, deleted on termination; IMDSv2 required, hop limit 1; no key pair; the tags `Name`, `cogito-group`,
  `cogito-harness` and `cogito-environment=<region>` on the instance, its volume and its network interface; and the
  user data `CloudInit.Render` gives (R8). It reports `provisioning` with the reference
  `harness-<id:N> (<region>, <type>, <instance id>)`.
- **R6 — The network** (ADR-0051). `cogito-<group>-<region>`: a VPC `10.0.0.0/16`, an internet gateway attached, a
  route table with `0.0.0.0/0` to it, a subnet `10.0.0.0/20` in the region's first available zone associated with it,
  and a security group `cogito-harnesses` with no inbound rule; each tagged `cogito-group` and `cogito-network=<region>`,
  found by those tags, made or completed when missing, never deleted.
- **R7 — The launcher** (`RunCommandLauncher : ILauncher`, ADR-0048). Each call sends `AWS-RunShellScript` to the one
  instance with `commands` = `exec /usr/local/sbin/cogito-gateway-setup <arguments>` and `executionTimeout` the call's;
  an argument holding anything but letters, digits, `-`, `.`, `/`, `:` and `_` is refused before sending. It polls
  `GetCommandInvocation` (every 2 s) until a final status, and answers its exit code and output. It sends no standard
  input: a connection key is R10's. A command that times out fails the action.
- **R8 — Bootstrap.** `azure`'s user data (`CloudInit.Render`, moved to `Cogito.Supervisor.Providers/Setup` and shared):
  the bundle for the instance's runtime identifier fetched with retries, its SHA-256 checked, Setup placed as the
  launcher. It holds no credential.
- **R9 — Ready.** After making or starting an instance, the provider waits up to 10 minutes for its SSM agent to be
  `Online` (`DescribeInstanceInformation`), then runs `cloud-init status --wait` (up to 15 minutes; exit `2` counts as
  done). A bootstrap that failed where Setup's `status` holds nothing of the harness terminates the instance and fails
  the action, saying the next attempt makes it again; one that failed where something is installed is logged at
  Warning and the action goes on.
- **R10 — The connection key** (ADR-0049). Where `SetupActions` would pass `--key -` and a key, the provider puts the
  key in `harness-<id:N>-connection` (made, or its value replaced), tagged `cogito-harness` and `cogito-group`, with
  ADR-0054's resource policy naming the instance, and calls Setup with `--key-uri
  https://secretsmanager.<store region>.amazonaws.com/harness-<id:N>-connection` instead. After the call, whatever its
  outcome, it deletes the secret with no recovery window. Every action on a harness first deletes one left behind.
- **R11 — Bundles.** `VmBundles`, moved beside `CloudInit` and shared with `azure`, over R7's launcher.
- **R12 — Acting.** Deploy, update, restart, stop and start run `SetupActions` over R7 and R11 for the harness's
  instance, wrapped by R13. An action other than deploy that finds no instance fails, saying there is none for the
  harness. Actions for different harnesses run at once; actions and machine reads on one instance take its lock.
- **R13 — Power** (ADR-0036's rule). An action that leaves the harness stopped stops the instance after Setup has
  stopped the gateway, and waits for `stopped`. Any other action starts an instance it finds `stopped` (waiting out
  `stopping` first), and waits (R9), before Setup. A `stop` that finds the instance `stopped` reports `stopped` and is
  done.
- **R14 — Keys** (ADR-0054). Under `custody: supervisor`, a deploy makes or keeps `harness-<id:N>` (kept, never
  overwritten; restored when scheduled for deletion; otherwise 32 random bytes, base64, tagged), sets its resource
  policy for the instance, and installs with `--key-source secretsmanager --key-source-uri
  https://secretsmanager.<store region>.amazonaws.com/harness-<id:N>`. A deploy that finds the policy naming another
  instance sets it again. `upgrade` names no source.
- **R15 — Removing.** With no instance and no secret: `gone`. Otherwise it reports `removing`, terminates the instance
  whatever `KeepData` says, waits for `terminated`, deletes `harness-<id:N>` (30 days' recovery) and
  `harness-<id:N>-connection` (none), and reports `gone`. A secret already gone is not an error. The network stays.
- **R16 — Machines** (ADR-0043, ADR-0044). `AwsProvider` is an `IMachineProvider`: its machines are the group's
  instances with a harness tag, in every region of the catalogue, read (`machine-status`) only when `running`.
  `configure` and `update` run Setup's targets; `reboot` calls `RebootInstances`, waits for the agent to be `Online`
  again after it (up to 10 minutes), then reads and reports the machine.
- **R17 — Preflight**, beside the shared checks, each within 10 s and changing nothing: `aws-identity`
  (`sts:GetCallerIdentity`), `aws-permissions` (`iam:SimulatePrincipalPolicy` for the caller's role over Design's
  actions, naming those denied), `aws-regions` (each environment is a region enabled for the account), `aws-sizes`
  (each listed type is offered in its region, R3).
- **R18 — The store seam** (ADR-0055). `ProviderRegistration.Stores` (`IReadOnlyList<SecretsStoreKind>`, default
  empty). `StoreOptions.Resolve` answers `file`, or the store's name with `StoreUri` and `StoreName`; the host opens it
  through the registration's kind of that name, or exits 2 naming the stores it has. `azure`'s registration names
  `keyvault` (`KeyVaultSecretsStore`, unchanged in behaviour); `aws`'s `secretsmanager`. `check` opens the same.
  `Cogito.Supervisor.Host` references no cloud's `Cogito.Supervisor.Secrets.*` project.
- **R19 — The Secrets Manager store** (ADR-0053). `SecretsManagerSecretsStore`: `StoreUri` is
  `https://secretsmanager.<region>.amazonaws.com/` (anything else refused, exit 2); at open, it lists the secrets whose
  names begin `<StoreName>-` and reads each; `Set` creates or puts a value, tagged `cogito-store=<StoreName>`; `Remove`
  deletes with no recovery window. Access denied, a missing region or an unreachable endpoint stops the supervisor
  before it connects, exit 2, saying which.
- **R20 — No `keyvault` key source** (ADR-0055). `KeySource=keyvault` stops the supervisor, exit 2: *"The key source
  keyvault is no longer supported (ADR-0055). Reinstall with --key-source cogito2 or systemd and a new connection
  key."* `KeyVaultStoreKey` and `StoreKeySource.KeyVault` are deleted.
- **R21 — The launcher contract `2.5`.** `protocol/launcher.md` documents `install`'s `--key-uri <secret>`: the
  connection key is the value of the Secrets Manager secret at that address, read with the machine's own credentials,
  in place of `--key -` and exclusive with it; a secret that can't be read is exit 2 naming it, before anything
  changes. `protocol/versions.json` is `2.5`. A Setup that answers `--key-uri` with exit 2 and its usage fails the
  work, saying the release's Setup predates launcher `2.5` and nothing was installed.
- **R22 — The template** (ADR-0052). `deploy/aws/supervisor.yaml`, with parameters `Group`, `Version`, `ConnectionKey`
  (`NoEcho`), `SettingsParameter` (the SSM parameter's name), `StoreName` (default the stack's name) and optional
  `Image`. It makes: the supervisor's task role with Design's policy; the group's harness instance role and profile
  (ADR-0054); an execution role (pull, logs, the settings parameter); a VPC with a public subnet for the task; a log
  group (30 days); a cluster; a task definition (0.25 vCPU, 0.5 GiB, `ARM64`) of two containers, `settings`
  (`busybox`, writes the parameter to `/settings/appsettings.json`, not essential) and `supervisor`
  (`ghcr.io/cogitosystems/supervisor-aws:<Version>`, after `settings` succeeds, with `Store=secretsmanager`, `StoreUri`
  for the stack's region, `StoreName`, `Connection__InitialKey`, `awslogs`); and a service of one task
  (`minimumHealthyPercent` 0, `maximumPercent` 100, a public address). `deploy/aws/appsettings.json` is an example:
  `Aws:Group` and one environment with two sizes, one x64 and one Arm64.

### Non-functional

- **Reliability** — every action is safe to repeat: the instance is found by its tags, its state read, and Setup's
  `status` decides the rest; a connection secret left behind is deleted by the next action. A supervisor that dies
  mid-action leaves its assignment to expire and be given again; any supervisor of the group carries on. AWS's
  throttling, `5xx`, `InsufficientInstanceCapacity`, `VcpuLimitExceeded`, `UnauthorizedOperation` or a timeout fails
  the action with AWS's message, and the platform tries again later. A resource policy not yet in effect fails
  `install` (exit 2); the next attempt finds everything made and installs. A replaced task is the same supervisor
  (R19).
- **Security and access** — the supervisor holds no AWS secret: it reads AWS as its task role, scoped by the group's
  tag (ADR-0050). No instance admits inbound traffic, has a key pair, or answers IMDSv1. No key is in a command
  parameter, the user data or a log; a connection key lives in Secrets Manager only for one call, readable by one
  instance (ADR-0049, ADR-0054). An instance not tagged as the harness's is never acted on.
- **Observability** — Information per instance made, started, stopped and terminated (harness, region, type, instance
  ID), per network made, per key made or deleted (its name, never its value); Warning for an instance refused for its
  tags and a failed bootstrap; each launcher call at Debug (target, command ID, exit code). The work report's
  `reference` names the instance. With `Log=console`, all of it is in CloudWatch Logs.
- **Cost** — per harness: its instance, a 64 GiB gp3 volume and a public IPv4 while running; only the volume while
  stopped; about $0.40 a month for a held key. Per supervisor: one small Fargate task and its address, a log group,
  four secrets. No NAT gateway, load balancer or EFS.

## Acceptance Criteria

```gherkin
Feature: The aws provider

  Background:
    Given an aws supervisor with Aws:Group "eu", Store=secretsmanager in eu-west-1 and StoreName "eu-1"
    And Catalogue:Environments lists "eu-west-1" with "small" (t3.medium) and "arm" (t4g.medium, default)

  # R2 — Unit
  Scenario: A missing group is refused at start
    Given Aws:Group is not set
    When "check" runs
    Then it exits 1 naming Aws:Group

  Scenario: An aws supervisor with a file store is refused                       # Sad — Unit
    Given Store is not set
    When the supervisor starts
    Then it exits 1 naming Store and StoreUri

  # R3 — Unit
  Scenario: Sizes come from AWS, read once a day
    Given AWS offers t3.medium (2 vCPU, 4 GiB, x86_64) and t4g.medium (2 vCPU, 4 GiB, arm64) in eu-west-1
    When the catalogue is composed twice within a day
    Then "arm" is reported with 2 vCPU, 4096 MiB, 64 GiB disk, arm64
    And AWS was asked for eu-west-1's types once

  # R4–R12 — Unit
  Scenario: A first deploy makes the harness's instance and installs its gateway
    Given no instance of the harness and no network in eu-west-1
    When a deploy of version 1.2.0, size "arm", custody cogito2, arrives
    Then the network cogito-eu-eu-west-1 is made
    And an instance is run: t4g.medium, Ubuntu 24.04 arm64, a public IPv4, the profile cogito-eu-harness, IMDSv2 only, tagged Name=harness-<id>, cogito-group=eu and cogito-harness=<id>, its user data fetching the linux-arm64 bundle
    And provisioning is reported naming harness-<id>, eu-west-1, t4g.medium and the instance id
    And once its agent is Online and cloud-init is done, Setup's status, install and start run through Run Command
    And install is given --key-uri naming harness-<id>-connection, readable by the instance alone and deleted after the call
    And no command's parameters hold the connection key
    And started is reported

  Scenario: A deploy given again finds the instance and does nothing new          # Edge — Unit
    Given the harness's instance runs, and Setup reports 1.2.0 installed, connected and active
    When the same deploy arrives again
    Then no instance is run, no key is asked for, and started is reported

  Scenario: An instance named for the harness but not tagged for the group is never touched   # Sad — Unit
    Given an instance named harness-<id>, tagged cogito-harness=<id> and with no cogito-group
    When any action for the harness arrives
    Then it fails saying harness-<id> is not this harness's instance, and nothing is done to it

  Scenario: A connection secret left by a supervisor that died is deleted         # Edge — Unit
    Given harness-<id>-connection exists and the harness's instance runs
    When a restart arrives
    Then harness-<id>-connection is deleted before Setup runs

  Scenario: A bootstrap that failed on an empty instance is undone                # Sad — Unit
    Given cloud-init reports an error and Setup's status holds nothing of the harness
    When the deploy waits for the instance
    Then the instance is terminated and the deploy fails saying the next attempt makes it again

  Scenario: AWS has no capacity for the type                                       # Sad — Unit
    When AWS answers RunInstances with InsufficientInstanceCapacity
    Then the deploy fails with AWS's message, and nothing is left behind but the region's network

  Scenario: A Setup before launcher 2.5                                           # Sad — Unit
    Given the release's Setup answers --key-uri with exit 2 and its usage
    When a deploy installs
    Then it fails saying the release's Setup predates launcher 2.5 and nothing was installed
    And harness-<id>-connection is deleted

  # R14 — Unit
  Scenario: A supervisor-custody deploy makes the key and lets the instance alone read it
    Given no secret harness-<id>
    When a deploy with custody supervisor arrives
    Then harness-<id> is made with 32 random bytes, tagged cogito-harness=<id>
    And its resource policy lets cogito-eu-harness read it only from the harness's instance
    And install is given --key-source secretsmanager --key-source-uri https://secretsmanager.eu-west-1.amazonaws.com/harness-<id>

  Scenario: An instance made again is named in the key's policy instead           # Edge — Unit
    Given harness-<id> exists, its policy naming an instance since terminated
    When a deploy with custody supervisor makes a new instance
    Then harness-<id>'s value is unchanged, and its policy names the new instance alone

  # R13 — Unit
  Scenario: Stopping a harness stops its instance
    Given the harness's instance runs with its gateway active
    When a stop arrives
    Then Setup's stop runs, the instance is stopped, and stopped is reported

  Scenario: Stopping a harness already stopped changes nothing                    # Edge — Unit
    Given the harness's instance is stopped
    When a stop arrives
    Then no command is sent, and stopped is reported

  Scenario: Starting a harness starts its instance first
    Given the harness's instance is stopped
    When a start arrives
    Then the instance is started, its agent awaited, Setup's start run, and started is reported

  # R15 — Unit
  Scenario: Removing a harness terminates its instance and deletes its secrets
    Given the harness's instance and harness-<id> exist
    When a remove with keep_data true arrives
    Then removing is reported, the instance is terminated, harness-<id> is deleted with 30 days' recovery, and gone is reported

  Scenario: Removing a harness with nothing left is done                          # Edge — Unit
    Given no instance and no secret of the harness
    When a remove arrives
    Then gone is reported

  # R16 — Unit
  Scenario: A reboot restarts the instance through EC2
    Given the harness's instance runs
    When machine work reboot arrives
    Then rebooting is reported, RebootInstances is called, the agent is awaited, and the machine is read and reported

  # R17 — Unit
  Scenario: Preflight names what the role may not do
    Given the role may not ec2:RunInstances
    When "check" runs
    Then aws-permissions fails naming ec2:RunInstances, and the other aws checks pass

  # R18, R19 — Unit
  Scenario: A supervisor keeps its identity and connection in Secrets Manager
    Given Store=secretsmanager, StoreName "eu-1", and no secret beginning eu-1-
    When the supervisor starts with Connection:InitialKey
    Then it enrols, and eu-1-supervisor-private-key and the three connection secrets are made
    And no secrets.dat is written

  Scenario: A replaced task is the same supervisor                                # Edge — Unit
    Given Secrets Manager holds eu-1's entries, and /data is empty
    When the supervisor starts with a spent Connection:InitialKey
    Then it connects with its saved connection, without enrolling

  Scenario: The store reads only its own entries                                  # Edge — Unit
    Given the secrets eu-2-supervisor-private-key and harness-<id> also exist
    When the eu-1 store opens
    Then it holds only eu-1's entries

  Scenario: A store the variant doesn't have is refused                           # Sad — Unit
    Given a local supervisor with Store=secretsmanager
    When it starts
    Then it exits 2 saying secretsmanager isn't a store it has, which is file

  # R20 — Unit
  Scenario: The key source keyvault is gone
    Given a local supervisor with KeySource=keyvault
    When it starts
    Then it exits 2 saying keyvault is no longer supported, and to reinstall with cogito2 or systemd

  # R1, R18 — Integration
  Scenario: The aws variant is a container variant carrying only AWS
    When ./build.sh archive and ./build.sh image --variant src/Cogito.Supervisor.Aws run
    Then supervisor-aws archives and an image are made
    And no variant's publish holds another cloud's SDK: local neither, azure no AWSSDK, aws no Azure

  # R5–R16, R22 — End to end, manual (Procedure A)
  Scenario: A harness is deployed, disabled, enabled, rebooted and removed in a real account
    Given a supervisor deployed by supervisor.yaml and present in the web app
    When a harness is deployed with custody supervisor, disabled, enabled, rebooted and removed
    Then each step is seen in AWS and the web app as Acceptance Signals say
```

## Scope Boundaries

- **An operator-given subnet**, and instances with no public address (ADR-0051): #34, provisional.
- **Several availability zones, Spot or reserved instances, Auto Scaling groups, Windows or other images.**
- **The supervisor's own host as a machine on the platform** (ADR-0052).
- **A harness's secrets in another region than the store's**, or a customer-managed KMS key for them.
- **Any cloud key source for the file store** (ADR-0055).
- **Moving a supervisor between stores or `StoreName`s:** a new connection key.
- **Setup's side of `--key-uri`:** cogito2's (Cross-Repository Work).
- **The supervisor index listing `aws`'s image as Official:** the releases repository's, as for any variant.

## Design

### Projects

| Project | What |
|---|---|
| `src/Cogito.Supervisor.Providers` | `ProviderRegistration.Stores`; `SecretsStoreKind`; `CloudInit` and `VmBundles` moved here (`Setup/`) from `.Azure`, shared. |
| `src/Cogito.Supervisor.Secrets` | `StoreOptions.Resolve` answers a `StoreChoice` (`file`, or `Name`, `Uri`, `StoreName`); `StoreKeySource.KeyVault` removed. |
| `src/Cogito.Supervisor.Secrets.Azure` | `KeyVaultStoreKey` removed; `KeyVaultSecretsStore` unchanged; `KeyVaultStoreKind`. |
| `src/Cogito.Supervisor.Secrets.Aws` (new) | `SecretsManagerSecretsStore`, `SecretsManagerStoreKind`. `AWSSDK.SecretsManager`. |
| `src/Cogito.Supervisor.Host` | Opens `Store` through the registration; no reference to `Secrets.Azure`; `keyvault` key source refused (R20). |
| `src/Cogito.Supervisor.Providers.Azure` | `AzureRegistration.Stores = [KeyVaultStoreKind]`; references `Secrets.Azure`. |
| `src/Cogito.Supervisor.Providers.Aws` (new) | `AwsRegistration`, `AwsOptions`, `AwsProvider`, `IAwsCloud` + `SdkAwsCloud`, `RunCommandLauncher`, `HarnessSecrets`, `AwsSizes`, `AwsPreflight`. `AWSSDK.EC2`, `.SimpleSystemsManagement`, `.SecretsManager`, `.SecurityToken`, `.IdentityManagement`, versioned centrally. |
| `src/Cogito.Supervisor.Aws` (new) | The variant: `Program.cs`, `appsettings.json` (logging only), the csproj declaring `aws` and `SupervisorContainer`. |
| `tests/Cogito.Supervisor.Providers.Aws.Tests` (new) | The provider against `FakeAwsCloud`; the store against a fake client. |
| `protocol/` | `launcher.md` (`--key-uri`), `versions.json` `2.5`. |
| `deploy/aws/` (new) | `supervisor.yaml`, `appsettings.json`, `README.md`. |

### The store seam

```csharp
// Cogito.Supervisor.Providers
public abstract class SecretsStoreKind
{
    public abstract string Name { get; }                                // "keyvault", "secretsmanager"
    public abstract void Validate(Uri uri);                             // StoreKeyException: exit 2
    public abstract ISecretsStore Open(Uri uri, string storeName);      // StoreKeyException: exit 2
}

public abstract class ProviderRegistration
{
    public virtual IReadOnlyList<SecretsStoreKind> Stores => [];
}
```

### `IAwsCloud` — the seam the provider is tested at

```csharp
internal interface IAwsCloud
{
    Task AuthenticateAsync(CancellationToken ct);                                          // sts:GetCallerIdentity
    Task<IReadOnlyList<ProviderType>> TypesAsync(string region, CancellationToken ct);
    Task<bool> IsRegionAsync(string region, CancellationToken ct);
    Task<HarnessInstance?> FindAsync(string region, string harness, CancellationToken ct);  // by tags, or by Name (then checked)
    Task<IReadOnlyList<HarnessInstance>> ListAsync(IReadOnlyList<string> regions, CancellationToken ct);
    Task<HarnessNetwork> EnsureNetworkAsync(string region, CancellationToken ct);
    Task<HarnessInstance> RunAsync(InstanceRequest request, CancellationToken ct);
    Task StartAsync(HarnessInstance instance, CancellationToken ct);
    Task StopAsync(HarnessInstance instance, CancellationToken ct);                        // waits for stopped
    Task RebootAsync(HarnessInstance instance, CancellationToken ct);
    Task TerminateAsync(HarnessInstance instance, CancellationToken ct);                   // waits for terminated
    Task<bool> AgentOnlineAsync(HarnessInstance instance, CancellationToken ct);
    Task<RunResult> SendAsync(HarnessInstance instance, string command, TimeSpan timeout, CancellationToken ct);
    Task<IReadOnlyList<string>> DeniedAsync(IReadOnlyList<string> actions, CancellationToken ct); // SimulatePrincipalPolicy

    // Harness secrets, in the store's region
    Task<SecretState> SecretAsync(string name, CancellationToken ct);                     // Missing, Present, ScheduledForDeletion
    Task PutSecretAsync(string name, string value, IReadOnlyDictionary<string, string> tags, CancellationToken ct);
    Task RestoreSecretAsync(string name, CancellationToken ct);
    Task SetReaderAsync(string name, string instanceArn, CancellationToken ct);           // ADR-0054's resource policy
    Task DeleteSecretAsync(string name, bool recoverable, CancellationToken ct);
}

internal sealed record HarnessInstance(string Id, string Arn, string Region, string? Name, string? Group, string? Harness,
    string Type, string Architecture, InstanceState State);
internal enum InstanceState { Pending, Running, Stopping, Stopped, ShuttingDown, Other }
internal sealed record InstanceRequest(string Harness, string Region, string Type, string Architecture, string UserData);
internal sealed record HarnessNetwork(string SubnetId, string SecurityGroupId);
```

`SdkAwsCloud` implements it with the SDK's default credentials: EC2 and SSM clients per region, Secrets Manager in the
store's region, STS and IAM global.

### `AwsProvider`

As `azure`'s (feature 0009 Design), the instance in place of the VM: Find → (none: type, `EnsureNetwork`, `Run`,
report provisioning) → (custody `supervisor`: key, policy) → ensure running → ready → `SetupActions` → stop when the
target is stopped. `SetupActions` is unchanged: R10 lives in the launcher. `RunCommandLauncher` is given the harness's
`HarnessSecrets`; when a call carries a key, it puts the connection secret, replaces `--key -` with `--key-uri`, sends,
and deletes the secret.

### The policy the template gives the supervisor (ADR-0050), in summary

| Actions | Resources | Condition |
|---|---|---|
| `ec2:RunInstances` | instance, volume, network interface | `aws:RequestTag/cogito-group` is the group |
| `ec2:RunInstances` | subnet, security group | `ec2:ResourceTag/cogito-group` is the group |
| `ec2:RunInstances` | image | — |
| `ec2:CreateTags` | `*` | `ec2:CreateAction` is one of the creating actions below |
| `ec2:StartInstances`, `StopInstances`, `RebootInstances`, `TerminateInstances` | instance | `ec2:ResourceTag/cogito-group` is the group |
| `ec2:CreateVpc`, `CreateSubnet`, `CreateInternetGateway`, `CreateRouteTable`, `CreateSecurityGroup` | their resources | `aws:RequestTag/cogito-group` is the group |
| `ec2:AttachInternetGateway`, `CreateRoute`, `AssociateRouteTable`, `ModifySubnetAttribute` | their resources | `ec2:ResourceTag/cogito-group` is the group |
| `ssm:SendCommand` | instance; document `AWS-RunShellScript` | instance: `ssm:resourceTag/cogito-group` is the group |
| `ec2:Describe*`, `ssm:GetCommandInvocation`, `ssm:DescribeInstanceInformation`, `ssm:GetParameter` (Canonical's) | `*` | — |
| `secretsmanager:` create, get, put, list, describe, tag, delete, restore, `PutResourcePolicy` | `<StoreName>-*`, `harness-*` | — |
| `iam:PassRole` | `cogito-<group>-harness` | `iam:PassedToService` is `ec2.amazonaws.com` |
| `iam:SimulatePrincipalPolicy` | its own role | — |

### `deploy/aws/appsettings.json` (example)

```json
{
  "Aws": { "Group": "<group>" },
  "Catalogue": {
    "Environments": [
      { "Key": "eu-west-1", "DisplayName": "Ireland",
        "Sizes": [
          { "Key": "small", "Type": "t3.medium" },
          { "Key": "arm", "Type": "t4g.medium", "Default": true } ] }
    ]
  }
}
```

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| Setup implements launcher contract `2.5`: `install --key-uri <secret>`, the connection key read from Secrets Manager with the machine's own credentials (ADR-0049, R21) | cogitosystems/cogito2#285 | Blocks Procedure A, not session 1 |
| Setup implements launcher `2.4` (`--key-source secretsmanager`), from #31 | cogitosystems/cogito2#281 | Blocks Procedure A's custody step |
| Offer *Archive first* for cloud kinds, as for `azure` | cogitosystems/cogito2#276 | Open; not blocking |

## Implementation Plan

Two sessions by design (D5), as `azure`'s: the break falls where the work stops being testable without AWS. Each step
leaves `./build.sh default` green and is committed (`#10 …`). #31 is implemented first.

### Session 1 — everything testable here (R1–R4, R7–R21)

1. **The store seam (R18, R20).** `SecretsStoreKind`, `ProviderRegistration.Stores`, `StoreChoice`;
   `SupervisorProgram.Run` and `CheckCommand` open through the registration; `AzureRegistration.Stores`; the
   `Secrets.Azure` reference moved from the host to `Providers.Azure`; `KeyVaultStoreKey` and `StoreKeySource.KeyVault`
   deleted and `keyvault` refused. Host and Azure tests move with them.
2. **Shared Setup pieces.** `CloudInit` and `VmBundles` moved to `Providers/Setup`; `azure` unchanged.
3. **The Secrets Manager store (R19).** `Cogito.Supervisor.Secrets.Aws`, tested against a fake `IAmazonSecretsManager`.
4. **The provider's skeleton (R2, R3, R17).** `AwsOptions`, `AwsRegistration`, `IAwsCloud`, `AwsSizes`, `AwsPreflight`;
   `FakeAwsCloud`; both projects in `Supervisors.slnx`.
5. **Launcher and connection secret (R7, R10, R21).** `RunCommandLauncher`, `HarnessSecrets`; `protocol/launcher.md`
   and `versions.json` `2.5`; protocol tests.
6. **The provider (R4–R6, R8, R9, R11–R16).** `AwsProvider`'s actions, keys and machines; the Gherkin tagged Unit.
7. **`SdkAwsCloud`.** Built, not run: its proof is session 2.
8. **The variant and image (R1).** `src/Cogito.Supervisor.Aws`; `./build.sh archive smoke image --variant
   src/Cogito.Supervisor.Aws`; a build check that no variant's publish carries another cloud's SDK.
9. **Docs.** README's variants; `local`'s README without `keyvault`; Principle 1's list; release notes for R20;
   `docs/product/UbiquitousLanguage.md` (*Store*).

### Session 2 — the template, proven in AWS (R5–R16 for real, R22)

1. **`deploy/aws/`**: `supervisor.yaml`, `appsettings.json`, `README.md`. `cfn-lint` clean.
2. **Procedure A** in a test account against staging, with a Setup of launcher `2.5`. Fix what it finds in
   `SdkAwsCloud` and the policy.
3. **Record** the results in the spec, and mark it Complete.

## Testing Strategy

| Scenario | Layer | Automated |
|---|---|---|
| Options refused (R2) | Unit (`AwsRegistrationTests`) | Yes |
| Sizes, once a day (R3) | Unit (`AwsSizesTests`, fake time) | Yes |
| First deploy; again; mis-tagged; leftover connection secret; failed bootstrap; no capacity; Setup before 2.5 (R4–R12) | Unit (`AwsProviderTests`, `FakeAwsCloud`) | Yes |
| Keys made; an instance made again (R14) | Unit (`AwsProviderTests`) | Yes |
| Stop, start, already stopped (R13); remove (R15); reboot (R16) | Unit (`AwsProviderTests`) | Yes |
| No key in any command; arguments checked (R7, R10) | Unit (`RunCommandLauncherTests`) | Yes |
| Preflight (R17) | Unit (`AwsPreflightTests`) | Yes |
| The store: enrol, replaced task, own entries only, a store the variant lacks (R18, R19) | Unit (`SecretsManagerSecretsStoreTests`, host tests) | Yes |
| `keyvault` key source refused (R20) | Unit (host) | Yes |
| `azure` unchanged through the seam | Unit (existing `Providers.Azure.Tests`, `Secrets.Tests`) | Yes |
| The variant; no other cloud's SDK in any publish (R1, R18) | Integration (`./build.sh archive smoke image`; CI) | Yes |
| Launcher `2.5` documented and versioned (R21) | Unit (`Protocol.Tests`) | Yes |
| `SdkAwsCloud`, the policy, the template, every action for real (R5–R16, R22) | End to end | Manual: Procedure A |

**Procedure A — in a real account** (session 2; against staging; a test account the owner names):

1. Add a supervisor in staging's web app to a new environment; copy its connection key.
2. Edit `deploy/aws/appsettings.json` (`Aws:Group` `sv-test`; `eu-west-1` with `small` and `arm`), then
   `aws ssm put-parameter --name /sv-test/settings --type String --value file://deploy/aws/appsettings.json`.
3. `aws cloudformation deploy --stack-name sv-test --template-file deploy/aws/supervisor.yaml --capabilities
   CAPABILITY_NAMED_IAM --parameter-overrides Group=sv-test Version=<tag> ConnectionKey=<key>
   SettingsParameter=/sv-test/settings`. Within 5 minutes: present in the web app; both sizes with AWS's figures; the
   log in CloudWatch; `check` (the image run locally with the task role's credentials) passes every `aws-*` check.
4. Deploy a harness at `arm` with custody `supervisor`. In the console: the instance tagged, a public IPv4, no inbound
   rule, IMDSv2 required; the harness connects. `harness-<id>` exists, its policy naming the instance; no
   `harness-<id>-connection` remains; `aws ssm list-commands` shows no key in any parameter.
5. From another instance with the same profile, `get-secret-value` on `harness-<id>` is denied.
6. Disable it: the instance stops. Enable it: it starts and the harness reconnects. Reboot it from the platform: it
   reboots and reports a later `booted_at`.
7. Deploy a second harness at `small`, custody `cogito2`: an x64 instance; both run at once.
8. Force a new deployment of the service: the supervisor returns without enrolling.
9. Remove both: no instance or volume remains; `harness-<id>` is scheduled for deletion; the network stays.
10. Remove `ec2:RunInstances` from the role and run `check`: `aws-permissions` names it. Restore it.
11. Delete the stack, the network, the parameter and the secrets; delete the supervisor in the web app.

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| A test AWS account for Procedure A, and a budget alarm on it | Owner | To do (before session 2) |
| A staging environment and supervisor, and a harness release whose Setup speaks launcher `2.5` | Owner | To do (session 2) |
| Make `ghcr.io/cogitosystems/supervisor-aws` public after its first push | Owner | To do (first tag after session 1) |
| Open the provisional issue for an operator-given subnet (ADR-0051), and add it to the epic | Refinement | Done: #34 |
| Release notes: `KeySource=keyvault` removed (ADR-0055) | Implementer | Session 1 |

## Open Questions

None blocking. Procedure A must confirm, in `SdkAwsCloud` and the policy: that `ec2:SourceInstanceARN` is present on
requests signed with the instance profile's credentials and is matched by the resource policy; Canonical's SSM
parameter names; `ssm:resourceTag` on `SendCommand`; that tags on create need no `CreateTags` beyond
`ec2:CreateAction`; and that the SSM agent's snap runs on first boot.

## Definition of Ready

| Item | Status | Where |
|---|---|---|
| Narrative | Met | Narrative |
| Independent | Deferred | #31 is Ready and implemented first (Met). cogitosystems/cogito2#285 (launcher `2.5`) and cogitosystems/cogito2#281 (launcher `2.4`) are open: they block only session 2's Procedure A, not session 1, which needs nothing from cogito2 (owner, 2026-12-05). Session 2 starts when both are released |
| Single session | Deferred | Two sessions by design (D5), as `azure`'s: session 1 everything testable here, session 2 the template and Procedure A. Each is one session |
| Negotiable | Met | Requirements state outcomes; Design and the plan are means |
| Testable | Met | Testing Strategy: unit tests against `FakeAwsCloud` and a fake Secrets Manager client; CI for the variant; Procedure A for AWS itself |
| Gherkin scenarios | Met | Acceptance Criteria: happy, sad and edge for each requirement |
| Acceptance signals | Met | Acceptance Signals |
| Test layers | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design: projects, the store seam, `IAwsCloud`, `AwsProvider`'s flow, the policy, the example settings; the template's resources (R22) |
| Cross-repository work | Met | cogitosystems/cogito2#285, #281 (blocking session 2), #276 (not blocking) |
| Compatibility surfaces | Met | Compatibility: a new kind; launcher `2.5`; a new store and its secret names; `ProviderRegistration.Stores`; the breaking removal of `KeySource=keyvault`, stated in the release notes |
| Nothing unpublishable | Met | No secret, private hostname or private code; `hetzner` is cited by cogito2 numbers only |
| Private dependencies | Met | None added: the `AWSSDK.*` packages are public on nuget.org |
| ADRs | Met | ADR-0048 to ADR-0055 |
| Secrets | Met | No plaintext at rest: the store is Secrets Manager (ADR-0053); no key pair; the connection key in a one-time secret readable by one instance (ADR-0049, ADR-0054) |
| Access | Met | The task role, scoped by the group's tag (ADR-0050); AWS's `AccessDenied`/`UnauthorizedOperation` reported by `aws-permissions` and by the failing action |
| Observability | Met | Non-functional: Information and Warning lines, the work report's reference, the log in CloudWatch Logs |
| Failure modes | Met | Non-functional *Reliability*: AWS's refusals and timeouts, a failed bootstrap, a leftover connection secret, a policy not yet in effect, a replaced task, the platform unreachable |
| Non-development tasks | Met | Non-Development Tasks |
| DoR walked | Met | 2026-12-05, with the developer |

## References

- Issue #10; the epic #11; #9 (`azure`, feature 0009), #31 (feature 0031), #28, #34; cogitosystems/cogito2#164, #177,
  #276, #281.
- ADR-0030 to ADR-0037, ADR-0043 to ADR-0055.
- cogito2 feature 0173 (`hetzner`), cogito2 ADR-0260, ADR-0297, ADR-0471, ADR-0489, ADR-0544.
