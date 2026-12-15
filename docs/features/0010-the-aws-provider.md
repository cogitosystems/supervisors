# Feature 0010: The aws provider

| Field  | Value |
|--------|-------|
| Status | Ready (re-refined 2026-12-06: cogito2 carries no cloud, D13) |
| Issue  | [#10](https://github.com/cogitosystems/supervisors/issues/10) |
| ADRs   | ADR-0048, ADR-0050 to ADR-0053, ADR-0055 to ADR-0058 (ADR-0049, ADR-0054 superseded by ADR-0056); ADR-0009, ADR-0021, ADR-0024, ADR-0027, ADR-0034, ADR-0036, ADR-0043 to ADR-0047 |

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
  *Reopened 2026-12-06:* #31 is delivered (`8f54353`, merged to `main`, unreleased): `KeySource`, `KeyVaultHarnessKeys`,
  the VM's identity and grant (`EnsureIdentityAsync`, `GrantSecretAsync`, `RevokeSecretAsync`), `azure-vault`'s
  role-assignment actions and `vault.bicep`'s conditioned role. R23 takes them to ADR-0056's state.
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
| D2 | How the connection key reaches Setup on the instance | ~~(b) Setup reads it from a one-time Secrets Manager secret (2026-12-05)~~ Superseded by D13, D20 (2026-12-06) | ~~ADR-0049~~ ADR-0056 |
| D3 | What the supervisor may touch in AWS | (a) One account, scoped by the tag `cogito-group`, enforced by IAM (2026-12-05) | ADR-0050 |
| D4 | How a harness's instance is networked | (a) A VPC per region made by the supervisor; a public IPv4 per instance, no inbound; an operator's subnet later, provisional (2026-12-05) | ADR-0051 |
| D5 | What #10 delivers | (a) All of it: provider, variant, image, store, keys and a deployment template; two sessions (2026-12-05) | — |
| D6 | Where an AWS supervisor runs, in the template | (a) ECS on Fargate, one task at a time (2026-12-05) | ADR-0052 |
| D7 | Where an AWS supervisor keeps its identity and connection | (a) `Store=secretsmanager`, `keyvault`'s twin, beside the harness keys (2026-12-05) | ADR-0053 |
| D8 | How a harness's instance alone reads its secrets | ~~(a) One instance role per group; a resource policy on each secret~~ Superseded by D13: no instance reads a secret (2026-12-06) | ~~ADR-0054~~ ADR-0056 |
| D9 | What the template is written in | (a) CloudFormation, one YAML file (2026-12-05) | ADR-0052 |
| D10 | How an AWS supervisor is given its `appsettings.json` | (a) An SSM parameter, written to `/settings` by an init container (2026-12-05) | ADR-0052 |
| D11 | Which executables carry the Secrets Manager store | (b) Each variant gives the host the stores it opens; the host references no cloud SDK (owner, 2026-12-05) | ADR-0055 |
| D12 | Whether `local` keeps the key source `keyvault` | (b) It is removed: a stated breaking change (owner, 2026-12-05) | ADR-0055 |
| D13 | Where the code that gets a harness's keys lives | (d) In the supervisor alone: it seals each key to the machine once; Setup decrypts and seals it locally; nothing on the machine reads a cloud (owner, 2026-12-06). Supersedes D2 (b) | ADR-0056 |
| D14 | How the key agent reaches a harness's machine | *Withdrawn*: no agent under D13 (d) | — |
| D15 | How the launcher contract changes | (a) `2.4` rewritten in place, `--key-credential <path>` for `--key-source …`; no harness release carries cogito2#281's `2.4` before cogito2#285 (owner, 2026-12-06) | ADR-0056 |
| D16 | What the key agent is built as | *Withdrawn*: no agent under D13 (d) | — |
| D17 | A `supervisor`-custody harness on a machine without a TPM | (b) The provider asks for a TPM where it can; without one the machine installs as a weak host, reported so, and the owner is told at creation (owner, 2026-12-06) | ADR-0056, ADR-0058 |
| D18 | Whether `aws` makes an image with NitroTPM | (a) The provider registers its own TPM image per region and architecture from the chosen distribution's current AMI (owner, 2026-12-06) | ADR-0058 |
| D19 | Which distribution a harness's machine runs, on `aws` and `azure` | (b) Debian 13 on both; cloud-init installs the SSM Agent on `aws`; `azure`'s VMs made from now on (owner, 2026-12-06) | ADR-0057 |
| D20 | How a key is sealed to a machine: the launcher's shape | (a) A key pair per install (`install-key`), HPKE base mode, `install --key-sealed` / `--store-key-sealed` (owner, 2026-12-06) | ADR-0056 |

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

### D2 — How the connection key reaches Setup (superseded by D13 and D20)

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

### D8 — How a harness's instance, alone, reads its secrets (superseded by D13)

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
2. **Image**: ~~Ubuntu 24.04 LTS from Canonical~~ Debian 13, from Debian's public SSM parameter, through the group's
   NitroTPM image where the type allows (D18, D19; ADR-0057, ADR-0058); no setting.
3. **Root volume**: gp3, 64 GiB, encrypted (the account's default EBS key), deleted on termination; the catalogue
   reports `disk_gib` 64.
4. **IMDSv2 only** (`HttpTokens=required`, hop limit 1); the user data holds no credential.
5. **Stopping** (ADR-0036 as is): a stop runs Setup's `stop`, then stops the instance; it is billed only for its volume,
   and its public address is released (a new one at start). Any action that runs it starts it first.
6. **Ready**: after making or starting an instance, wait up to 10 minutes for its SSM agent to be `Online`
   (`DescribeInstanceInformation`), then the bootstrap's status file saying `done` (up to 15 minutes; `cloud-init
   status --wait` until ADR-0089, 2026-12-15). A bootstrap that failed where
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
    the harness's key (ADR-0056). The region's network and the group's image stay.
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

### Reopened (2026-12-06)

The owner's rule, as ADR-0055's for the supervisor's own executables: **the platform, cogito2, knows nothing of the
infrastructure**. That includes what it ships to a harness's machine, Setup and the gateway. D2 (b) and #31's launcher
`2.4` put Azure Key Vault and AWS Secrets Manager into Setup and the gateway (cogito2 ADR-0544,
`Cogito2.Gateway.Secrets.Aws`). Neither has been released on either side: this repository's last tag, `0.1.1`,
predates #31, and cogitosystems/cogito2#281 is being merged unreleased. So nothing installed depends on them. #31 is
delivered (`8f54353`), so #10 brings `azure` to the target state as well. cogitosystems/cogito2#285 is rewritten to
bring cogito2 there.

### D13 — Where the code that reads a harness's keys from a cloud lives

A harness's machine reads two keys from its supervisor's vault: the connection key, once per `install`, and under
`supervisor` custody the store key, at every gateway start and at `connect`. The gateway's `systemd` key source
already reads `$CREDENTIALS_DIRECTORY/store-key`, which systemd fills from the unit's `LoadCredential*=` line (cogito2
ADR-0262, ADR-0263). Since systemd 247, `LoadCredential=<id>:<path>` may name an `AF_UNIX` stream socket: systemd
connects to it at unit start and reads the credential from the connection. The connecting socket's address names the
unit and the credential (`…/unit/<unit>/<id>`).

- **(a) Setup and the gateway read each cloud's vault** (D2 (b), launcher `2.4` as delivered): no code on the machine
  of ours, but cogito2 carries each cloud's SDK and its identity rules, and each new cloud is a cogito2 release.
- **(b) A key agent per cloud, from this repository, on the machine.** `cogito-key-agent`, built per provider
  (`azure`'s reads Key Vault as the VM's managed identity, `aws`'s reads Secrets Manager as the instance profile),
  serves a root-only socket. Setup is given a credential path: the unit says `LoadCredential=store-key:<path>`, and
  `connect` reads the same path once. The gateway is unchanged: it is its `systemd` source. The connection key is
  piped by the run script from the agent to `install --key -`. cogito2 knows "a credential at a path" and nothing more.
- **(c) The run script and a unit drop-in fetch with each cloud's CLI** (`aws`, `az`): no binary of ours, but the
  key lands on `tmpfs` in plain text before each start, and Canonical's Ubuntu ships neither CLI.

*Decided (b)* (owner, 2026-12-06), then **reopened** (owner, 2026-12-06) on the question "why can't the code that gets
the key live in the supervisor?". The supervisor can't be what reads the store key at a gateway start: a start follows a
reboot, a crash or an instance started again, the supervisor isn't on that path, and it has no network path to the
machine nor the machine to it. The code can live in the supervisor only if the machine never fetches anything:

- **(d) The supervisor seals each key to the machine, once.** Setup gains a target that prints a public key whose
  private half it makes on the machine and seals with `systemd-creds` (the TPM where there is one). The supervisor
  encrypts the connection key, and under `supervisor` custody the store key, to it, and passes the ciphertext as an
  ordinary argument: harmless in `ListCommands`, so `aws` needs no one-time secret and no protected parameter. Setup
  decrypts and seals the store key as the `systemd` source does (cogito2 ADR-0263); the gateway is unchanged. The
  vault's copy is the supervisor's, for an `install` again. No agent, and nothing on the machine reads a cloud: cogito2
  learns "print a public key" and "take a key encrypted to it", and nothing of any cloud.
  - *At rest*, the key is as safe as the machine's sealing: a TPM's (Azure's Trusted Launch vTPM; AWS's NitroTPM, which
    needs an AMI registered for it and UEFI boot, and isn't on every instance type), or, without one, the host key on
    the disk: a weak host (ADR-0040), where the disk alone opens the store. Under (b), the disk alone never does: the
    vault also needs the machine's identity.
  - *Revocation*: under (b), deleting the secret or its policy stops the next start; under (d), a sealed key stays on
    the machine until it is removed.

Recommendation: (d). It is the simpler design, needs no code of ours on the machine, and is the `systemd` source
cogito2 already has. Its cost is the at-rest guarantee where a machine has no TPM.

**Decided (d)** (owner, 2026-12-06), ADR-0056. D14 and D16 are withdrawn: there is no agent. D15's choice, `2.4`
rewritten in place, stands for (d)'s options. What a machine without a TPM does is D17.

### D14 — How the key agent reaches a harness's machine

The agent is versioned with the supervisor, not the harness. A machine lives through many supervisor releases.

- **(a) cloud-init installs it** at first boot (`CloudInit.Render`, beside Setup): simplest, but user data runs once.
  A newer agent needs a second path anyway, and `azure`'s VMs made before this have none until they are made again.
- **(b) An "ensure the agent" step through the launcher's Run Command before every `install` and `upgrade`**, as
  `VmBundles` brings bundles: the machine compares the installed agent's SHA-256 with the one the supervisor carries,
  fetches the provider's agent from this repository's release when it differs, checks it, places it at
  `/usr/local/libexec/cogito/cogito-key-agent`, and enables `cogito-key-agent.socket`. One path for first install and
  every update, and existing VMs get it at their next action.
- **(c) Both**: cloud-init for a fast first boot, (b) for updates; two paths to test for one file.

Recommendation: (b). **Decided (b)** (owner, 2026-12-06), ADR-0056.

### D15 — How the launcher contract changes

`2.4` names `--key-source keyvault|secretsmanager`. Removing an option within a major version breaks the contract's own
rule, but `2.4` has been released by neither side.

- **(a) Rewrite `2.4` in place**: `--key-credential <path>` in place of `--key-source …`; no version is spent on
  options nobody ever ran. cogitosystems/cogito2#281's merge and #285 change Setup together before any release.
- **(b) `2.5` adds `--key-credential`, and `3.0` removes `--key-source`**: by the book, but a major version for
  options no one has run, and a supervisor that must speak both meanwhile.
- **(c) `3.0` at once**: honest about the removal, but every supervisor then needs a `3.0` Setup for anything.

Recommendation: (a). **Decided (a)** (owner, 2026-12-06), ADR-0056, on the condition that no harness release carries
cogitosystems/cogito2#281's `2.4` before cogitosystems/cogito2#285 rewrites it.

### D16 — What the key agent is built as

It runs on every harness machine for as long as the machine runs, as an unprivileged user of its own (below), and is fetched there by D14's step before
each `install` and `upgrade`. The supervisors are self-contained single-file .NET executables (ADR-0009, about 70 MB),
published per tag as unsigned inputs and signed by the releases repository (ADR-0014, ADR-0015).

- **(a) Native AOT .NET, one executable per cloud, with that cloud's SDK** (`AWSSDK.SecretsManager`; `Azure.Identity`
  and `Azure.Security.KeyVault.Secrets`): a few MB per architecture, starts in milliseconds, the SDKs sign and fetch
  credentials. Both SDKs are trimmable and AOT-compatible, which the build proves by publishing with warnings as
  errors.
- **(b) Self-contained single-file .NET, as the supervisors are**: no AOT risk, but about 70 MB fetched to every
  machine and slower to start at every gateway start.
- **(c) .NET without the SDKs**: `HttpClient` against IMDS or the managed identity endpoint and each vault's REST API,
  with AWS's SigV4 written here. The smallest, but signing and credential refresh are ours to own and test.

Recommendation: (a). It is the smallest thing that keeps signing in the SDKs.

*Asked (2026-12-06): why would the agent run as root?* It needn't. Nothing it does needs root: any local user
reaches IMDS or the managed identity endpoint, and its socket is made by systemd. So the socket units are
root-owned, `0600` (only root connects: systemd, which loads the credential, and Setup's `connect`), and the agent runs
as `DynamicUser=yes` with `NoNewPrivileges=yes`, `ProtectSystem=strict`, `ProtectHome=yes`, `PrivateTmp=yes`, no
capabilities, and nothing writable.

### D17 — A `supervisor`-custody harness on a machine without a TPM

Under D13 (d) a machine keeps its store key sealed by `systemd-creds`: by its TPM where it has one, otherwise by a host
key on its own disk, where a copied disk is the key (cogito2 ADR-0541's table). `supervisor` custody's vault copy stays,
because a harness's backups are restored with the key its owner reads there (cogito2 ADR-0543), but it no longer guards
the machine. Azure: Trusted Launch gives a vTPM at no charge, but `ArmAzureCloud` doesn't ask for it today. AWS:
NitroTPM is free, but needs an AMI registered with `TpmSupport=v2.0` and UEFI boot, on an instance type that supports
it; whether Canonical's Ubuntu 24.04 AMIs are registered so is not yet known.

- **(a) The provider makes every machine with a TPM where it can** (Trusted Launch; NitroTPM where the AMI and type
  allow), and a `supervisor`-custody install on a machine without one fails, before anything is installed, naming the
  size: the owner chooses a size that has one.
- **(b) The same, but a machine without a TPM installs as a weak host** (ADR-0040's word), reported so (`key_protection`),
  and the owner is told at creation.
- **(c) Without a TPM, `supervisor` custody isn't offered** for that size: the catalogue marks a size's TPM, and the
  platform refuses the custody at creation. Earliest, but a protocol and platform change.

Recommendation: (a). It keeps (d)'s promise, that a copied disk opens nothing, without new protocol. **Decided (b)**
(owner, 2026-12-06), ADR-0056.

### D18 — Whether `aws` makes an image with NitroTPM

Canonical's Ubuntu AMIs are not registered with `TpmSupport=v2.0`; no Linux AMI is by default. Canonical's own guide
copies its AMI and registers the copy with `--boot-mode uefi --tpm-support v2.0` (and, for Secure Boot, its variable
store). NitroTPM is free, but only on some instance types, and not in Local Zones, Outposts or Wavelength. Under D17
(b), an `aws` machine without it is a weak host: a copied volume opens its store, which `cogito2` custody's revocable
release (cogito2 ADR-0541) would not allow.

- **(a) The provider registers its own TPM image per region**, from Canonical's current AMI for each architecture:
  `CopyImage`, then `RegisterImage` from the copy's snapshot with UEFI and `TpmSupport=v2.0`, named
  `cogito-<group>-ubuntu-24.04-<arch>-<canonical ami>` and tagged with the group; made when Canonical's parameter moves
  on; the old one deregistered and its snapshot deleted once no instance uses it. Used for a type that supports
  NitroTPM; Canonical's AMI as is for one that doesn't. About $0.40 a month per region and architecture for the
  snapshot; `ec2:CopyImage`, `RegisterImage`, `DeregisterImage`, `DeleteSnapshot`, scoped by the group's tag.
- **(b) The operator names an AMI per architecture** (`Aws:Images`), made by the template or by hand; the provider uses
  it as given. No image code here, but every operator keeps their images current themselves.
- **(c) No TPM on `aws` for now**: every `aws` machine is a weak host, said in the README; (a) as a provisional issue.

Recommendation: (a). Without it, `supervisor` custody on `aws` is weaker than the default custody it is meant to
improve on. **Decided (a)** (owner, 2026-12-06), ADR-0058; from whichever distribution D19 chooses.

### D19 — Which distribution a harness's machine runs

Asked by the owner (2026-12-06): why Ubuntu, and could it be Debian or another? No machine needs a desktop. What a
harness's machine needs: systemd 250 or later with `systemd-creds` (cogito2 ADR-0263); a package manager Setup's
machine targets know, `apt` or `dnf` (cogito2 feature 0267: `-security` origins, `unattended-upgrades`, `dnf
--security`); Podman for a version with a sandbox; and the cloud's agent that Run Command needs (SSM Agent; Azure's
VM agent). `azure` runs Canonical's Ubuntu 24.04 today (feature 0009), proven by its procedure; cogito2 proved its
runtime on Ubuntu 24.04 (feature 0246) and its `local` supervisor on Debian 13 (features 0166, 0171).

| | Ubuntu 24.04 LTS | Debian 13 | Amazon Linux 2023 |
|---|---|---|---|
| Clouds | Both, from Canonical | Both, from Debian's cloud team | AWS only |
| systemd / Podman | 255 / 4.9 | 257 / 5.4 | 252 / not in its repositories |
| SSM Agent | In the AMI (a snap) | Not in the AMI: cloud-init installs AWS's signed package | In the AMI |
| Azure VM agent | In the image | In the image | — |
| Setup's machine targets | `apt`, proven | `apt`, `-security` origin as Ubuntu's | `dnf` |
| Security support | 2029 (2034 with Ubuntu Pro) | about 2028, LTS to about 2030 | 2029 |
| Extra | `snapd` running on every machine | Smallest; no snap | — |

- **(a) Ubuntu 24.04 on both**, as today: nothing new to bootstrap; `snapd` on every machine.
- **(b) Debian 13 on both**: leaner, newer systemd and Podman, no snap; cloud-init installs the SSM Agent on `aws`
  before the provider can reach the instance, and `azure`'s new VMs change distribution (existing ones keep Ubuntu,
  which Setup handles alike).
- **(c) Amazon Linux 2023 on `aws`, Ubuntu on `azure`**: AWS's own, agent built in; but no Podman, and two
  distributions to keep working.

Recommendation: (a), narrowly. It is what both providers and cogito2's runtime are proven on, and needs no agent
installed by us; (b) is a sound choice if the owner prefers it, at the cost of the SSM Agent's install in the user
data and a fresh proof on both clouds. **Decided (b)** (owner, 2026-12-06), ADR-0057. It is this repository's choice for
the machines its providers make (`aws`, `azure`); what Cogito's own machines run elsewhere is cogito2's.

### D20 — How a key is sealed to a machine: the launcher's shape

D13 (d) needs, from Setup, a public key, and an `install` that takes keys encrypted to it as arguments (R7's launcher
allows only letters, digits, `-`, `.`, `/`, `:` and `_`, so base64url). Two keys may travel: the connection key, and
under `supervisor` custody the store key.

- **(a) One key pair per install.** A new target, `install-key --harness <id>`, makes a key pair, keeps the private
  half sealed by `systemd-creds` under the harness's state, and prints the public half as its last JSON line. The
  supervisor seals with HPKE (RFC 9180, base mode, DHKEM(P-256, HKDF-SHA256), HKDF-SHA256, AES-256-GCM, the harness's
  id as `info`); `install` takes `--key-sealed <base64url>` in place of `--key -`, and `--store-key-sealed <base64url>`;
  it deletes the private half once used. A ciphertext opens once, on one machine, for one harness. Two calls per
  install.
- **(b) One key pair per machine**, its public half in `machine-status`: one call fewer, but the private half lives as
  long as the machine, and an old ciphertext in `ListCommands` opens again until the machine is gone.
- **(c) (a)'s pair, but the supervisor's own ECIES** (ECDH P-256, HKDF, AES-GCM) in place of HPKE: the same primitives,
  fewer pages to read, but a scheme of our own in a contract cogito2 implements against.

Every provider seals the store key. `azure` keeps the connection key as a protected parameter on standard input
(`--key -`); `local` too; `aws` seals it.

Recommendation: (a). The ciphertext in the command history is useless once used, and HPKE is a standard both sides can
test against its published vectors. **Decided (a)** (owner, 2026-12-06), ADR-0056.

*Asked (2026-12-06): a supervisor's install exchanges a single-use key for its identity and seals its store key on the
machine; can a gateway's not do the same?* It already does, but for one key. The connection key is the single-use key: the
gateway enrols with it, and it is spent (cogito2 ADR-0260). Under `cogito2` custody, and on a machine sealing for itself,
the store key is made on the machine, as a supervisor's is. Only a `supervisor`-custody store key has to cross from the
supervisor, because a copy must live outside the machine for its owner to restore backups with (cogito2 ADR-0543). The
machine could make it and send it back sealed to the supervisor instead, but Run Command's output is kept in its history
as its parameters are, so that is the same sealing the other way round, with nothing gained. The connection key is
sealed on `aws`, not merely trusted to be spent, because an install that fails before enrolling leaves it unspent in the
command history.

## Acceptance Signals

- An operator writes `appsettings.json` to an SSM parameter and runs one `aws cloudformation deploy` with
  `deploy/aws/supervisor.yaml`, a group name and a connection key; within minutes the supervisor shows present in the
  web app, its catalogue the regions and sizes the settings list, each with AWS's vCPUs, memory and architecture.
- Deploying a harness to that environment makes `harness-<id>` in the region, Debian 13, tagged with the group and the
  harness, with a TPM where its type has one; the harness connects and runs; the web app shows the instance as the
  work's reference. Nothing untagged in the account changes.
- Disabling the harness leaves its instance stopped; enabling it starts it again and the harness reconnects.
- With `supervisor` custody, the harness's store key is `harness-<id>` in Secrets Manager, readable by the supervisor
  alone; the instance holds it sealed by its TPM; the platform holds no key for it.
- No command in the account's Run Command history holds a key that opens: only ciphertext for an install that has run.
- Removing it leaves no instance, volume or address behind, and no secret of the harness live; the region's network and
  the group's image stay.
- Replacing the task (a new deployment, a crash) needs nothing: the supervisor comes back as itself, from Secrets
  Manager.
- Its log is in CloudWatch Logs.
- `azure` makes its new VMs Debian 13 with Trusted Launch, gives them no identity and grants them nothing, and seals a
  held key to the VM; its supervisor's identity needs no role-assignment right.
- `local` behaves as before, except that `KeySource=keyvault` is gone (ADR-0055); no executable carries another cloud's
  SDK; Setup and the gateway carry none (ADR-0056).

## Architectural Fit

- **A provider and its variant** (ADR-0009, ADR-0024): `Cogito.Supervisor.Providers.Aws` and `Cogito.Supervisor.Aws`,
  a container variant, pushed to GHCR per tag (ADR-0021). The provider is `SetupActions` over a Run Command launcher and
  an instance-side bundle source (ADR-0048), wrapped by what is `aws`'s own: the instance, its image, its network, its
  power, its group's tag (ADR-0050, ADR-0051, ADR-0057, ADR-0058). Its sizes are the catalogue's (ADR-0027, ADR-0034).
  It is an `IMachineProvider` (ADR-0043, ADR-0044), and it holds keys (ADR-0046, ADR-0047 step 1, ADR-0053).
- **Sealing, shared** (ADR-0056): `SetupActions` asks Setup for an install key and seals with HPKE, for every provider.
  A launcher says whether it carries standard input secretly (`ILauncher.CarriesSecretInput`); one that doesn't gets
  the connection key sealed too. `KeySource` is gone.
- **The store seam** (ADR-0055): `ProviderRegistration.Stores`; the host opens `file` itself and anything else through
  the registration. `KeyVaultSecretsStore` moves behind `azure`'s registration; `SecretsManagerSecretsStore` is new in
  `Cogito.Supervisor.Secrets.Aws`, behind `aws`'s.
- **The launcher contract `2.4`, rewritten** (ADR-0056): `install-key`, `install --key-sealed`, `--store-key-sealed`,
  written in `protocol/launcher.md` here and implemented by Setup in cogito2.
- **`azure` to the same state** (ADR-0056, ADR-0057, ADR-0058): #31's identity, grant and key source go; Debian 13 and
  Trusted Launch come.
- **`deploy/aws/`**: the CloudFormation template, an example settings file and a README (ADR-0052).

## Compatibility

- **Provider kinds:** a new kind, `aws`, `machine_bound: false`, `holds_keys: true`. The platform takes any slug and
  treats it as a cloud kind.
- **The protocol:** unchanged (`1.7`, from #31).
- **The launcher contract:** `2.4` is **rewritten in place**, as it was released by neither side (this repository's last
  tag `0.1.1` predates #31; cogitosystems/cogito2#281 is unreleased): `install-key` added; `install`'s `--key-sealed`
  and `--store-key-sealed` in place of `--key-source`, `--key-source-uri` and `--key-source-identity`; `status`'s
  `key_source` back to `systemd`, `cogito2` or `null`. A Setup without `install-key` refuses it (exit 2) and the work
  fails saying the release's Setup predates launcher `2.4`. **Condition:** no harness release carries
  cogitosystems/cogito2#281's `2.4` before cogitosystems/cogito2#285 rewrites it.
- **The store and its key names:** a new value of `Store`, `secretsmanager`, with the secret names
  `<StoreName>-<entry>` and `harness-<id:N>`: a stored surface from here on. `file` and `keyvault` are unchanged.
- **Breaking: the key source `keyvault` is removed** (ADR-0055). A supervisor with `KeySource=keyvault` stops at start,
  exit 2, saying it is no longer supported and to reinstall with another key source and a new connection key. Stated in
  the release notes; `local`'s README section on it goes.
- **`azure`'s deployment:** `deploy/azure/vault.bicep` no longer grants *Role Based Access Control Administrator*. A
  vault deployed with #31's template keeps that assignment until the operator removes it (the README says how), and
  nothing uses it. #31 is unreleased, so no supervisor in use has it.
- **`azure`'s VMs:** made from now on Debian 13 with Trusted Launch. VMs already made keep Ubuntu, and keep a
  system-assigned identity if #31 gave them one, granted nothing once their key's grants are taken (R23).
- **The command line and settings:** `aws`'s `Aws:Group` (exit 1 when missing or malformed, as any provider option). A
  `Store` the variant has no store for exits 2, naming the stores it has.
- **The registration and launcher seams:** `ProviderRegistration.Stores`, defaulting to none;
  `ILauncher.CarriesSecretInput`, defaulting to `true`: a fork's registration and launcher build unchanged.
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
  supports HVM and EBS, as `ProviderType(name, SizeSpecification(vcpu, memoryMib, 64, null, "x64"|"arm64", "linux"))`,
  and keeps for each whether it supports NitroTPM `2.0` and UEFI boot (R25). Read at most once a day per region; a
  region AWS doesn't know, or the account hasn't enabled, answers none.
- **R4 — The instance.** A harness's instance is found by the tags `cogito-group=<group>` and `cogito-harness=<id:N>`
  in the assignment's region, among instances not `terminated`; it is named `harness-<id:N>` (`Name`). An instance
  named `harness-<id:N>` without both tags is refused, the action failing with *"harness-<id> in <region> is not this
  harness's instance: nothing was done."* Its region is the assignment's `Environment`; its type
  `CatalogueComposer.TypeOf(context.Catalogue, environment, size, types)`; an environment or size the catalogue doesn't
  declare fails the action, saying which.
- **R5 — Making it** (ADR-0051, ADR-0057, ADR-0058). A deploy that finds no instance ensures the region's network (R6)
  and its image (R25), then runs one instance: R25's image; the type; R6's subnet and security group; a public IPv4; the
  instance profile `cogito-<group>-harness`; a gp3 root volume of 64 GiB, encrypted, deleted on termination; IMDSv2
  required, hop limit 1; no key pair; the tags `Name`, `cogito-group`, `cogito-harness` and
  `cogito-environment=<region>` on the instance, its volume and its network interface; and the user data R8 gives. It
  reports `provisioning` with the reference `harness-<id:N> (<region>, <type>, <instance id>, TPM|no TPM)`.
- **R6 — The network** (ADR-0051). `cogito-<group>-<region>`: a VPC `10.0.0.0/16`, an internet gateway attached, a
  route table with `0.0.0.0/0` to it, a subnet `10.0.0.0/20` in the region's first available zone associated with it,
  and a security group `cogito-harnesses` with no inbound rule; each tagged `cogito-group` and `cogito-network=<region>`,
  found by those tags, made or completed when missing, never deleted.
- **R7 — The launcher** (`RunCommandLauncher : ILauncher`, ADR-0048). Each call sends `AWS-RunShellScript` to the one
  instance with `commands` = `exec /usr/local/sbin/cogito-gateway-setup <arguments>` and `executionTimeout` the call's;
  an argument holding anything but letters, digits, `-`, `.`, `/`, `:` and `_` is refused before sending. It polls
  `GetCommandInvocation` (every 2 s) until a final status, and answers its exit code and output.
  `CarriesSecretInput` is `false`: a call given standard input is refused before sending (R24 seals instead). A command
  that times out fails the action.
- **R8 — Bootstrap** (ADR-0057). `CloudInit.Render`, moved to `Cogito.Supervisor.Providers/Setup` and shared, takes
  steps to run before the bundle's. `aws`'s: the SSM Agent's regional package for the architecture fetched with
  retries, its `.deb.sig` checked with `gpg` against AWS's signing key (carried in `AwsCloudInit`), installed with
  `dpkg -i`, enabled and started; a failed check installs nothing and fails the bootstrap. Then, as `azure`'s, the
  bundle for the instance's runtime identifier fetched with retries, its SHA-256 checked, Setup placed as the launcher.
  It holds no credential.
- **R9 — Ready.** After making or starting an instance, the provider waits up to 10 minutes for its SSM agent to be
  `Online` (`DescribeInstanceInformation`), then runs `MachineBootstrap.ReadyScript` (up to 15 minutes), which waits for
  `/var/lib/cogito/bootstrap` and passes only `done` (ADR-0089, feature 0080, 2026-12-15; it ran `cloud-init status
  --wait`, exit `2` counting as done, until then). An agent never online on an instance just made, or a bootstrap that
  failed where Setup's `status` holds nothing of the harness, terminates the instance and fails the action, saying the
  next attempt makes it again. A bootstrap that failed where something is installed is logged at Warning, and the
  action goes on.
- **R10 — The connection key** (ADR-0056). As R7's launcher carries no secret input, R24 seals the connection key:
  `install` is given `--key-sealed`, never `--key -`. No secret is made for it.
- **R11 — Bundles.** `VmBundles`, moved beside `CloudInit` and shared with `azure`, over R7's launcher.
- **R12 — Acting.** Deploy, update, restart, stop and start run `SetupActions` over R7 and R11 for the harness's
  instance, wrapped by R13. An action other than deploy that finds no instance fails, saying there is none for the
  harness. Actions for different harnesses run at once; actions and machine reads on one instance take its lock.
- **R13 — Power** (ADR-0036's rule). An action that leaves the harness stopped stops the instance after Setup has
  stopped the gateway, and waits for `stopped`. Any other action starts an instance it finds `stopped` (waiting out
  `stopping` first), and waits (R9), before Setup. A `stop` that finds the instance `stopped` reports `stopped` and is
  done.
- **R14 — Keys** (ADR-0047 step 1, ADR-0053, ADR-0056). Under `custody: supervisor`, a deploy, before the instance,
  makes or keeps `harness-<id:N>` in the store's region (`SecretsManagerHarnessKeys`: kept, never overwritten; restored
  when scheduled for deletion; otherwise 32 random bytes, base64, tagged `cogito-harness=<id:N>` and `cogito-group`),
  with no resource policy. At `install` it reads the value and hands it to R24 as the store key. `upgrade` carries no
  key. The key is in memory only between being read and sealed, and is never logged.
- **R15 — Removing.** With no instance and no secret: `gone`. Otherwise it reports `removing`, terminates the instance
  whatever `KeepData` says, waits for `terminated`, deletes `harness-<id:N>` (30 days' recovery), and reports `gone`. A
  secret already gone is not an error. The network and the image stay.
- **R16 — Machines** (ADR-0043, ADR-0044). `AwsProvider` is an `IMachineProvider`: its machines are the group's
  instances with a harness tag, in every region of the catalogue, read (`machine-status`) only when `running`.
  `configure` and `update` run Setup's targets; `reboot` calls `RebootInstances`, waits for the agent to be `Online`
  again after it (up to 10 minutes), then reads and reports the machine.
- **R17 — Preflight**, beside the shared checks, each within 10 s and changing nothing: `aws-identity`
  (`sts:GetCallerIdentity`), `aws-permissions` (`iam:SimulatePrincipalPolicy` for the caller's role over Design's
  actions, R25's included, each on an example of the resource the policy scopes it to, naming those denied), `aws-regions` (each environment is a region enabled for the account),
  `aws-sizes` (each listed type is offered in its region, R3; one without NitroTPM passes, named as a weak host),
  `aws-quota` (the account's on-demand vCPU quotas, read from Service Quotas, with their use summed from the region's
  running instances, leave room for one more instance of each listed type; one in no known quota passes, named; added
  after the feature by feature 0075, ADR-0088).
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
- **R21 — The launcher contract `2.4`, rewritten** (ADR-0056). `protocol/launcher.md`:
  - `2.4`'s paragraph and the `install` row say what ADR-0056 says.
  - A new section, `install-key`: its last line is `{"public_key":"<base64url>"}`, schema
    `schemas/install-key.schema.json`.
  - The options `--key-sealed` and `--store-key-sealed`, the HPKE suite, the `info` strings and the value's encoding.
  - `status`'s `key_source` without `keyvault` and `secretsmanager`, and `gateway-status.schema.json` likewise.
  - `versions.json` stays `2.4`. Protocol tests check the schema, a sample, and the suite's identifiers against RFC 9180.
- **R22 — The template** (ADR-0052). `deploy/aws/supervisor.yaml`, with parameters `Group`, `Version`, `ConnectionKey`
  (`NoEcho`), `SettingsParameter` (the SSM parameter's name), `StoreName` (default the stack's name) and optional
  `Image`. It makes:
  - the supervisor's task role with Design's policy;
  - the group's harness instance role and profile (`AmazonSSMManagedInstanceCore` alone, ADR-0056);
  - an execution role (pull, logs, the settings parameter);
  - a VPC with a public subnet for the task, and a log group (30 days);
  - a cluster, and a task definition (0.25 vCPU, 0.5 GiB, `ARM64`) of two containers: `settings` (`busybox`, writes
    the parameter to `/settings/appsettings.json`, not essential) and `supervisor`
    (`ghcr.io/cogitosystems/supervisor-aws:<Version>`, after `settings` succeeds, with `Store=secretsmanager`,
    `StoreUri` for the stack's region, `StoreName`, `Connection__InitialKey`, `awslogs`);
  - a service of one task (`minimumHealthyPercent` 0, `maximumPercent` 100, a public address).

  `deploy/aws/appsettings.json` is an example: `Aws:Group` and one environment with two sizes, one x64 and one Arm64.
- **R23 — `azure` to the same state** (ADR-0056, ADR-0057, ADR-0058).
  - *Keys:* under `supervisor` custody, a deploy keeps or makes `harness-<id:N>` as before (`IHarnessKeys.EnsureAsync`).
    At `install` it reads the key (`IHarnessKeys.ReadAsync`, new) and hands it to R24. No identity is given to the VM
    and nothing is granted. `IAzureCloud.EnsureIdentityAsync`, `GrantSecretAsync`, `HarnessVm.PrincipalId`,
    `IHarnessKeys.UriOf`, `AzureProvider.GrantKeyAsync` and `KeySource` go. A removal still takes every grant on the
    secret (`RevokeSecretAsync`, kept for #31's VMs) before deleting it.
  - *Machines:* new VMs come from Debian's `debian-13` Gen2 image for the architecture, with
    `securityType: TrustedLaunch`, vTPM and Secure Boot on. A size whose SKU says `TrustedLaunchDisabled` is made
    without, and its reference says `no TPM`. `CloudInit` gives `azure` no extra step: Debian's Azure image carries the
    VM agent.
  - *Preflight:* `azure-vault` checks the secret data actions and the vault's read alone; the
    `Microsoft.Authorization/roleAssignments/*` actions go from it.
  - *Template:* `deploy/azure/vault.bicep` drops the conditioned *Role Based Access Control Administrator* assignment,
    and the README says how to remove one already made.
- **R24 — Sealing, shared** (ADR-0056). `SetupActions.DeployAsync` takes the store key (`HeldKey?`, the value) in place
  of `KeySource`.
  - It seals when it installs with a store key, or with a connection key on a launcher whose `CarriesSecretInput` is
    `false`. It first runs `install-key --harness <id>` (1 minute) and reads its last JSON line.
  - It seals each key with `Cogito.Supervisor.Sealing`'s `Hpke.Seal` (the suite of `protocol/sealing.md`: DHKEM(P-256,
    HKDF-SHA256), HKDF-SHA256, AES-256-GCM), with no AAD and `info`
    `cogito-gateway:connection:<id:N>` or `cogito-gateway:store:<id:N>`. It passes `--key-sealed` or
    `--store-key-sealed`, each the base64url of `enc` and the ciphertext.
  - Otherwise it passes `--key -` on standard input, as before.
  - `install-key` refused as unknown (exit 2 with its usage) fails the work: *"A Setup before launcher contract 2.4
    can't take a sealed key, which this harness needs: make a newer release current."* A public key that isn't a P-256
    point fails the work, naming the release.
- **R25 — The image** (ADR-0058). `AwsImages.ForAsync(region, arch, type)`:
  - The source is Debian's AMI from `/aws/service/debian/release/13/latest/<amd64|arm64>`. If it has
    `TpmSupport=v2.0`, it is used as it is.
  - Otherwise the image is the group's `cogito-<group>-debian-13-<arch>-<source AMI>`, found by its name and tags or
    made: `CopyImage`, then `RegisterImage` from the copy's root snapshot with UEFI, `TpmSupport=v2.0` and ENA, tagged
    `cogito-group` and `cogito-source-image`, then the copy deregistered. It is waited for up to 20 minutes. A name
    taken by another supervisor of the group is found, not made.
  - A type without NitroTPM `2.0` or UEFI (R3) gets Debian's AMI as it is.
  - After making an image, and at most once a day per region, the group's images that aren't current and that no
    instance uses (other than one `terminated`) are deregistered, and their snapshots deleted.

### Non-functional

- **Reliability** — every action is safe to repeat: the instance and the image are found by their tags, their state
  read, and Setup's `status` decides the rest. An install key never used (an install that never ran) is replaced by the
  next `install-key`. A supervisor that dies mid-action leaves its assignment to expire and be given again; any
  supervisor of the group carries on. AWS's throttling, `5xx`, `InsufficientInstanceCapacity`, `VcpuLimitExceeded`,
  `UnauthorizedOperation` or a timeout fails the action with AWS's message, and the platform tries again later. An
  image still being copied after 20 minutes fails the deploy; the next attempt waits again. A replaced task is the same
  supervisor (R19).
- **Security and access** — the supervisor holds no AWS secret: it reads AWS as its task role, scoped by the group's
  tag (ADR-0050). No instance admits inbound traffic, has a key pair, answers IMDSv1, or can read any secret. No key is
  in a command parameter, the user data or a log: only HPKE ciphertext for one install key, whose private half Setup
  deletes when the install ends (ADR-0056). A machine with a TPM keeps its store key sealed by it; one without is a weak
  host, reported so. An instance not tagged as the harness's is never acted on.
- **Observability** — Information per instance made, started, stopped and terminated (harness, region, type, instance
  ID, TPM or not), per network and image made or deleted, and per key made or deleted (its name, never its value).
  Warning for an instance refused for its tags, a failed bootstrap, and a weak host made. Each launcher call at Debug
  (target, command ID, exit code; a sealed value's length, never its content). The work report's `reference` names the
  instance. With `Log=console`, all of it is in CloudWatch Logs.
- **Cost** — per harness: its instance, a 64 GiB gp3 volume and a public IPv4 while running; only the volume while
  stopped; about $0.40 a month for a held key. Per group: an image's snapshot per region and architecture in use, under
  $0.50 a month each. Per supervisor: one small Fargate task and its address, a log group, four secrets. No NAT gateway,
  load balancer or EFS.

## Acceptance Criteria

```gherkin
Feature: The aws provider, and sealing a harness's keys to its machine

  Background:
    Given an aws supervisor with Aws:Group "eu", Store=secretsmanager in eu-west-1 and StoreName "eu-1"
    And Catalogue:Environments lists "eu-west-1" with "small" (t3.medium) and "arm" (t4g.medium, default)
    And t4g.medium supports NitroTPM 2.0 and UEFI, and t3.medium does not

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

  # R4–R12, R25 — Unit
  Scenario: A first deploy makes the harness's instance and installs its gateway
    Given no instance of the harness, no network and no image of the group in eu-west-1
    And Debian's arm64 AMI is ami-d13 without TPM support
    When a deploy of version 1.2.0, size "arm", custody cogito2, arrives
    Then the network cogito-eu-eu-west-1 is made
    And the image cogito-eu-debian-13-arm64-ami-d13 is registered from a copy of ami-d13, with UEFI and TPM 2.0
    And an instance is run from it: t4g.medium, a public IPv4, the profile cogito-eu-harness, IMDSv2 only, tagged Name=harness-<id>, cogito-group=eu and cogito-harness=<id>, its user data installing the SSM Agent and fetching the linux-arm64 bundle
    And provisioning is reported naming harness-<id>, eu-west-1, t4g.medium, the instance id and TPM
    And once its agent is Online and cloud-init is done, Setup's status, install-key, install and start run through Run Command
    And install is given --key-sealed, which opens with install-key's private half to the connection key, under info cogito-gateway:connection:<id>
    And no command's parameters hold the connection key
    And started is reported

  Scenario: A size without NitroTPM gets Debian's AMI and is a weak host           # Edge — Unit
    When a deploy at size "small" makes its instance
    Then it is run from Debian's amd64 AMI as it is, no image is registered for it, and its reference says no TPM
    And a Warning names it a weak host

  Scenario: Debian's AMI already supports a TPM                                    # Edge — Unit
    Given Debian's arm64 AMI is registered with TpmSupport v2.0
    When a deploy at size "arm" makes its instance
    Then it is run from Debian's AMI, and no image is copied or registered

  Scenario: Another supervisor of the group registered the image first           # Edge — Unit
    Given RegisterImage answers that cogito-eu-debian-13-arm64-ami-d13 already exists
    When a deploy makes its instance
    Then it finds that image by name and tags, waits for it, and runs the instance from it

  Scenario: An image not yet available after 20 minutes                           # Sad — Unit
    Given the group's image stays pending
    When a deploy waits for it
    Then the deploy fails saying the image is still being made and the next attempt goes on, and no instance is run

  Scenario: Images no longer current and unused are removed                       # Edge — Unit
    Given the group's images for ami-d12 and ami-d13 in eu-west-1, ami-d13 current, and no instance from ami-d12's
    When a new image is made, or a day has passed since the last check
    Then ami-d12's image is deregistered and its snapshot deleted, and ami-d13's stays

  Scenario: A deploy given again finds the instance and does nothing new          # Edge — Unit
    Given the harness's instance runs, and Setup reports 1.2.0 installed, connected and active
    When the same deploy arrives again
    Then no instance is run, no key is asked for, no install-key runs, and started is reported

  Scenario: An instance named for the harness but not tagged for the group is never touched   # Sad — Unit
    Given an instance named harness-<id>, tagged cogito-harness=<id> and with no cogito-group
    When any action for the harness arrives
    Then it fails saying harness-<id> is not this harness's instance, and nothing is done to it

  Scenario: An SSM Agent that never comes online on a new instance                # Sad — Unit
    Given the instance just made never reports its agent Online within 10 minutes
    When the deploy waits for it
    Then the instance is terminated and the deploy fails saying the next attempt makes it again

  Scenario: A bootstrap that failed on an empty instance is undone                # Sad — Unit
    Given cloud-init reports an error and Setup's status holds nothing of the harness
    When the deploy waits for the instance
    Then the instance is terminated and the deploy fails saying the next attempt makes it again

  Scenario: AWS has no capacity for the type                                       # Sad — Unit
    When AWS answers RunInstances with InsufficientInstanceCapacity
    Then the deploy fails with AWS's message, and nothing is left behind but the region's network and image

  # R14 — Unit
  Scenario: A supervisor-custody deploy makes the key and seals it to the instance
    Given no secret harness-<id>
    When a deploy with custody supervisor arrives
    Then harness-<id> is made with 32 random bytes, tagged cogito-harness=<id> and cogito-group=eu, with no resource policy
    And install is given --key-sealed and --store-key-sealed, the latter opening to harness-<id>'s value under info cogito-gateway:store:<id>
    And no install option names a secret or a vault

  Scenario: An instance made again is given the same key                          # Edge — Unit
    Given harness-<id> exists, and the harness's instance was terminated
    When a deploy with custody supervisor makes a new instance
    Then harness-<id>'s value is unchanged, and is sealed to the new instance's install key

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
  Scenario: Removing a harness terminates its instance and deletes its key
    Given the harness's instance and harness-<id> exist
    When a remove with keep_data true arrives
    Then removing is reported, the instance is terminated, harness-<id> is deleted with 30 days' recovery, and gone is reported
    And the network and the image stay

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
    Given the role may not ec2:RegisterImage
    When "check" runs
    Then aws-permissions fails naming ec2:RegisterImage, and the other aws checks pass
    And aws-sizes passes, naming small (t3.medium) a weak host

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

  # R24 — Unit (SetupActions, over a fake launcher)
  Scenario: A launcher that carries secret input installs as before under cogito2 custody
    Given a launcher whose CarriesSecretInput is true
    When a deploy with custody cogito2 installs
    Then install is given --key - and the connection key on standard input, and install-key does not run

  Scenario: A held key is sealed even where the launcher carries secret input     # Edge — Unit
    Given a launcher whose CarriesSecretInput is true
    When a deploy with a held store key installs
    Then install-key runs, install is given --key - and --store-key-sealed, and no standard input holds the store key

  Scenario: A Setup without install-key                                           # Sad — Unit
    Given the release's Setup answers install-key with exit 2 and its usage
    When a deploy that must seal installs
    Then it fails saying the release's Setup predates launcher 2.4 and can't take a sealed key, and install never ran

  Scenario: A public key that isn't a P-256 point                                 # Sad — Unit
    Given install-key's last line is {"public_key":"AAAA"}
    When a deploy that must seal installs
    Then it fails naming the release, and install never ran

  Scenario: A sealed value opens only for its harness and its purpose             # Edge — Unit (Hpke)
    Given a value sealed under info cogito-gateway:store:<id>
    Then it doesn't open under cogito-gateway:connection:<id>, nor under cogito-gateway:store:<another id>
    And a value SetupActions seals opens with Hpke.Open and the harness's private half

  # R23 — Unit (azure)
  Scenario: An azure supervisor-custody deploy seals the key and grants nothing
    Given an azure supervisor and no secret harness-<id> in its vault
    When a deploy with custody supervisor arrives
    Then harness-<id> is made, the VM is made from Debian 13 with Trusted Launch and no identity
    And no role is assigned to anything
    And install is given --key - and --store-key-sealed

  Scenario: An azure size without Trusted Launch is a weak host                   # Edge — Unit (azure)
    Given the size's SKU says TrustedLaunchDisabled
    When a deploy makes its VM
    Then it is made without Trusted Launch, and its reference says no TPM

  Scenario: Removing a VM that #31 granted takes the grant                        # Edge — Unit (azure)
    Given a VM with an identity granted Key Vault Secrets User on harness-<id>
    When a remove arrives
    Then the VM is deleted, the grant taken, and harness-<id> deleted

  Scenario: azure-vault no longer needs a role-assignment right                   # Unit (azure)
    Given the identity is Key Vault Secrets Officer on the vault, and nothing more
    When "check" runs
    Then azure-vault passes

  # R21 — Unit
  Scenario: The launcher contract is 2.4 as rewritten
    When the protocol tests run
    Then launcher.md documents install-key, --key-sealed and --store-key-sealed, and no --key-source
    And install-key's sample validates against install-key.schema.json, and versions.json says 2.4

  # R1, R18 — Integration
  Scenario: The aws variant is a container variant carrying only AWS
    When ./build.sh archive and ./build.sh image --variant src/Cogito.Supervisor.Aws run
    Then supervisor-aws archives and an image are made
    And no variant's publish holds another cloud's SDK: local neither, azure no AWSSDK, aws no Azure

  # R5–R16, R22, R25 — End to end, manual (Procedure A)
  Scenario: A harness is deployed, disabled, enabled, rebooted and removed in a real account
    Given a supervisor deployed by supervisor.yaml and present in the web app
    When a harness is deployed with custody supervisor, disabled, enabled, rebooted and removed
    Then each step is seen in AWS and the web app as Acceptance Signals say

  # R23 — End to end, manual (Procedure B)
  Scenario: An azure harness under supervisor custody runs on Debian with a vTPM
    Given an azure supervisor deployed by main.bicep without the role-assignment right
    When a harness is deployed with custody supervisor, rebooted and removed
    Then the VM is Debian 13 with Trusted Launch and no identity, the gateway starts after the reboot, and the key is deleted with it
```

## Scope Boundaries

- **An operator-given subnet**, and instances with no public address (ADR-0051): #34, provisional.
- **Several availability zones, Spot or reserved instances, Auto Scaling groups, Windows or other images.**
- **Secure Boot on `aws`** (ADR-0058).
- **Moving `azure`'s existing VMs to Debian**, or giving them a TPM: they keep what they were made with.
- **The supervisor's own host as a machine on the platform** (ADR-0052).
- **A harness's secrets in another region than the store's**, or a customer-managed KMS key for them.
- **Any cloud key source for the file store** (ADR-0055).
- **Moving a supervisor between stores or `StoreName`s:** a new connection key.
- **Setup's side of the sealing, and the gateway's:** cogito2's (Cross-Repository Work).
- **The supervisor index listing `aws`'s image as Official:** the releases repository's, as for any variant.

## Design

### Projects

| Project | What |
|---|---|
| `src/Cogito.Supervisor.Providers` | `ProviderRegistration.Stores`; `SecretsStoreKind`; `Setup/`: `CloudInit` (with steps before the bundle's) and `VmBundles` moved here from `.Azure`; `ILauncher.CarriesSecretInput`; `SetupActions` seals (R24) with `Cogito.Supervisor.Sealing`'s `Hpke`; `InstallKey.cs`; `HeldKey` in place of `KeySource` (deleted). |
| `src/Cogito.Supervisor.Secrets` | `StoreOptions.Resolve` answers a `StoreChoice` (`file`, or `Name`, `Uri`, `StoreName`); `StoreKeySource.KeyVault` removed. |
| `src/Cogito.Supervisor.Secrets.Azure` | `KeyVaultStoreKey` removed; `KeyVaultSecretsStore` unchanged; `KeyVaultStoreKind`. |
| `src/Cogito.Supervisor.Secrets.Aws` (new) | `SecretsManagerSecretsStore`, `SecretsManagerStoreKind`. `AWSSDK.SecretsManager`. |
| `src/Cogito.Supervisor.Host` | Opens `Store` through the registration; no reference to `Secrets.Azure`; `keyvault` key source refused (R20). |
| `src/Cogito.Supervisor.Providers.Azure` | `AzureRegistration.Stores = [KeyVaultStoreKind]`; references `Secrets.Azure`. R23: `IHarnessKeys.ReadAsync`; identity and grant removed; Debian 13 image constants and Trusted Launch in `ArmAzureCloud.CreateAsync`; `TrustedLaunchDisabled` read with the sizes; `AzurePreflight`'s vault actions; `RunCommandLauncher.CarriesSecretInput` true. |
| `src/Cogito.Supervisor.Providers.Aws` (new) | `AwsRegistration`, `AwsOptions`, `AwsProvider`, `IAwsCloud` + `SdkAwsCloud`, `RunCommandLauncher`, `SecretsManagerHarnessKeys`, `AwsImages`, `AwsCloudInit` (the SSM Agent step and AWS's signing key), `AwsSizes`, `AwsPreflight`. `AWSSDK.EC2`, `.SimpleSystemsManagement`, `.SecretsManager`, `.SecurityToken`, `.IdentityManagement`, versioned centrally. |
| `src/Cogito.Supervisor.Aws` (new) | The variant: `Program.cs`, `appsettings.json` (logging only), the csproj declaring `aws` and `SupervisorContainer`. |
| `tests/Cogito.Supervisor.Providers.Tests` | `SetupActionsTests` for sealing. |
| `tests/Cogito.Supervisor.Providers.Aws.Tests` (new) | The provider against `FakeAwsCloud`; the store against a fake client; `AwsImagesTests`. |
| `protocol/` | `launcher.md` (`2.4` rewritten), `schemas/install-key.schema.json`, a sample, `gateway-status.schema.json`. |
| `deploy/aws/` (new) | `supervisor.yaml`, `appsettings.json`, `README.md`. |
| `deploy/azure/` | `vault.bicep` without the conditioned role; README. |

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

### Sealing (R24)

```csharp
// Cogito.Supervisor.Providers.Setup
public interface ILauncher
{
    // Whether standard input reaches Setup without being kept or shown anywhere (azure's protected parameter, local's
    // pipe): true. A launcher that would keep it (SSM Run Command's parameters) answers false and refuses it.
    bool CarriesSecretInput => true;
}

// A harness's store key held by its supervisor, read from its vault for one install. Never logged: ToString redacts.
public sealed class HeldKey(string value) { /* Value; ToString() => "HeldKey(redacted)" */ }

// SetupActions.DeployAsync(IWorkReporter work, GatewayStatus status, CancellationToken ct, HeldKey? storeKey = null)

// Sealing reuses Cogito.Supervisor.Sealing.Hpke as it stands (protocol/sealing.md's suite, already pinned by
// HpkeTests against RFC 9180 A.3 and by protocol/vectors/sealing.json):
//   Hpke.Seal(recipient point, info, aad: [], plaintext) => enc (65 bytes) || ciphertext || tag
//   Hpke.Open(ECDiffieHellman recipient, info, aad: [], sealed)   // tests, and the stand-in Setup
```

The flow of an `install` that seals: `install-key --harness <id>` → `InstallKey.Parse` (last JSON line; a P-256
uncompressed point) → `Hpke.Seal` per key → `install --bundle <path> [--key -|--key-sealed <v>]
[--store-key-sealed <v>]`. A refusal of `install-key` as unknown is R24's message. A refusal of `install` keeps
`SetupActions`' existing reading.

### `IAwsCloud` — the seam the provider is tested at

```csharp
internal interface IAwsCloud
{
    Task AuthenticateAsync(CancellationToken ct);                                          // sts:GetCallerIdentity
    Task<IReadOnlyList<AwsType>> TypesAsync(string region, CancellationToken ct);          // with NitroTPM 2.0 and UEFI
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
    Task<IReadOnlyList<PermissionProbe>> DeniedAsync(IReadOnlyList<PermissionProbe> probes, CancellationToken ct); // SimulatePrincipalPolicy

    // Images (R25)
    Task<SourceImage> DebianImageAsync(string region, string arch, CancellationToken ct);  // Debian's public parameter, its TpmSupport
    Task<GroupImage?> FindImageAsync(string region, string name, CancellationToken ct);
    Task<IReadOnlyList<GroupImage>> GroupImagesAsync(string region, CancellationToken ct);
    Task<GroupImage> RegisterTpmImageAsync(string region, SourceImage source, string name, CancellationToken ct); // copy, register, deregister the copy; Duplicate → found
    Task<ImageState> ImageStateAsync(string region, string imageId, CancellationToken ct);
    Task DeleteImageAsync(GroupImage image, CancellationToken ct);                          // deregister, delete its snapshot

    // Harness keys, in the store's region
    Task<SecretState> SecretAsync(string name, CancellationToken ct);                     // Missing, Present, ScheduledForDeletion
    Task PutSecretAsync(string name, string value, IReadOnlyDictionary<string, string> tags, CancellationToken ct);
    Task<string> ReadSecretAsync(string name, CancellationToken ct);
    Task RestoreSecretAsync(string name, CancellationToken ct);
    Task DeleteSecretAsync(string name, bool recoverable, CancellationToken ct);
}

internal sealed record AwsType(ProviderType Type, bool NitroTpm2, bool Uefi);
internal sealed record HarnessInstance(string Id, string Arn, string Region, string? Name, string? Group, string? Harness,
    string Type, string Architecture, string ImageId, InstanceState State);
internal enum InstanceState { Pending, Running, Stopping, Stopped, ShuttingDown, Other }
internal sealed record InstanceRequest(string Harness, string Region, string Type, string Architecture, string ImageId, string UserData);
internal sealed record HarnessNetwork(string SubnetId, string SecurityGroupId);
internal sealed record SourceImage(string ImageId, string Architecture, bool TpmSupport);
internal sealed record GroupImage(string ImageId, string Name, string SourceImageId, string SnapshotId);
internal enum ImageState { Pending, Available, Failed }
```

`SdkAwsCloud` implements it with the SDK's default credentials: EC2 and SSM clients per region, Secrets Manager in the
store's region, STS and IAM global.

### `AwsProvider`

As `azure`'s (feature 0009 Design), the instance in place of the VM:

1. Find the instance.
2. If there is none: the type, `EnsureNetwork`, `AwsImages.ForAsync`, `Run`, and report provisioning.
3. Under custody `supervisor`: ensure the key.
4. Ensure the instance is running, then ready.
5. `SetupActions`, given the key read when it installs.
6. Stop the instance when the target is stopped.

`RunCommandLauncher.CarriesSecretInput` is `false`, so `SetupActions` seals the connection key too.

### The policy the template gives the supervisor (ADR-0050), in summary

| Actions | Resources | Condition |
|---|---|---|
| `ec2:RunInstances` | instance, volume, network interface | `aws:RequestTag/cogito-group` is the group |
| `ec2:RunInstances` | subnet, security group | `ec2:ResourceTag/cogito-group` is the group |
| `ec2:RunInstances` | image | — |
| `ec2:CreateTags` | `*` | `ec2:CreateAction` is one of the creating actions below |
| `ec2:StartInstances`, `StopInstances`, `RebootInstances`, `TerminateInstances`, `GetConsoleOutput` | instance | `ec2:ResourceTag/cogito-group` is the group |
| `ec2:CreateVpc`, `CreateSubnet`, `CreateInternetGateway`, `CreateRouteTable`, `CreateSecurityGroup` | their resources | `aws:RequestTag/cogito-group` is the group |
| `ec2:AttachInternetGateway`, `CreateRoute`, `AssociateRouteTable`, `ModifySubnetAttribute` | their resources | `ec2:ResourceTag/cogito-group` is the group |
| `ec2:CopyImage`, `RegisterImage` | image, snapshot | `aws:RequestTag/cogito-group` is the group (the source image: none) |
| `ec2:DeregisterImage`, `DeleteSnapshot` | image, snapshot | `ec2:ResourceTag/cogito-group` is the group |
| `ssm:SendCommand` | instance; document `AWS-RunShellScript` | instance: `ssm:resourceTag/cogito-group` is the group |
| `ec2:Describe*`, `ssm:GetCommandInvocation`, `ssm:DescribeInstanceInformation`, `ssm:GetParameter` (Debian's) | `*` | — |
| `secretsmanager:` create, get, put, list, describe, tag, delete, restore | `<StoreName>-*`, `harness-*` | — |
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
| **Rewritten:** Setup implements launcher `2.4` as ADR-0056 has it: `install-key` (a P-256 pair per install, its private half sealed by `systemd-creds`, deleted when `install` ends); `install --key-sealed` and `--store-key-sealed` (HPKE, the suite and `info` strings of R21), the store key sealed as the `systemd` source; `--key-source keyvault\|secretsmanager`, `--key-source-uri`, `--key-source-identity` removed from Setup; the gateway's `keyvault` and `secretsmanager` sources removed (`KeyVaultStoreKey`, `Cogito2.Gateway.Secrets.Aws`, cogito2 ADR-0265's hand-run source); the PCRs `systemd-creds` binds to chosen so that a firmware or Secure Boot update doesn't lock a gateway out (ADR-0058); the warning at a `supervisor`-custody harness's creation that a machine without a TPM is a weak host; cogito2 ADR-0544 superseded in part. **No harness release carries cogitosystems/cogito2#281's `2.4` before it.** | cogitosystems/cogito2#285 | To rewrite; blocks Procedures A and B, not sessions 1 and 2 |
| Setup implements launcher `2.4` (`--key-source`), from #31 | cogitosystems/cogito2#281 | Merged unreleased; superseded in part by #285 |
| Prove a harness version's runtime and sandbox on Debian 13 (ADR-0057) | cogitosystems/cogito2#287 | Blocks Procedures A and B |
| Offer *Archive first* for cloud kinds, as for `azure` | cogitosystems/cogito2#276 | Open; not blocking |

## Implementation Plan

Three sessions: the break falls where the work changes subject, and then where it stops being testable without a
cloud. Each step leaves `./build.sh default` green and is committed (`#10 …`).

### Session 1 — sealing, and `azure` to the target state (R18, R20, R21, R23, R24)

1. **The store seam (R18, R20).** `SecretsStoreKind`, `ProviderRegistration.Stores`, `StoreChoice`;
   `SupervisorProgram.Run` and `CheckCommand` open through the registration; `AzureRegistration.Stores`; the
   `Secrets.Azure` reference moved from the host to `Providers.Azure`; `KeyVaultStoreKey` and `StoreKeySource.KeyVault`
   deleted and `keyvault` refused. Host and Azure tests move with them.
2. **Shared Setup pieces.** `CloudInit` (with steps before the bundle's) and `VmBundles` moved to `Providers/Setup`;
   `azure` unchanged.
3. **HPKE.** Nothing new: `Cogito.Supervisor.Sealing`'s `Hpke` is the suite already, tested against RFC 9180 A.3
   (the KEM and key schedule) and `protocol/vectors/sealing.json` (AES-256-GCM). `Providers` reaches it through
   `Connection`.
4. **The launcher contract (R21).** Written at refinement (`launcher.md`, `install-key.schema.json` and its sample,
   `gateway-status.schema.json`, `work.md`), so cogito2 refines against it. Here: the suite's identifiers checked in
   protocol tests (the same suite as `sealing.md`), and the stand-in Setup of the end-to-end tests answering
   `install-key` and opening sealed values.
5. **Sealing in `SetupActions` (R24).** `ILauncher.CarriesSecretInput`, `HeldKey`, `InstallKey`; `KeySource` deleted;
   `SetupActionsTests`.
6. **`azure` (R23).** `IHarnessKeys.ReadAsync`; identity and grant removed; Debian 13 and Trusted Launch in
   `ArmAzureCloud`; `TrustedLaunchDisabled`; `AzurePreflight`; `vault.bicep` and the README; the azure Gherkin.
7. **Docs.** `local`'s README without `keyvault`; Principle 1's list; release notes (R20, and `vault.bicep`'s role);
   `docs/product/UbiquitousLanguage.md` (*Store*, *Sealed key*, *Weak host*).

### Session 2 — the `aws` provider, testable here (R1–R17, R19, R22's policy, R25)

1. **The Secrets Manager store (R19).** `Cogito.Supervisor.Secrets.Aws`, tested against a fake `IAmazonSecretsManager`.
2. **The provider's skeleton (R2, R3, R17).** `AwsOptions`, `AwsRegistration`, `IAwsCloud`, `AwsSizes`, `AwsPreflight`;
   `FakeAwsCloud`; both projects in `Supervisors.slnx`.
3. **Launcher and bootstrap (R7, R8, R10).** `RunCommandLauncher`, `AwsCloudInit` with AWS's signing key.
4. **Images (R25).** `AwsImages`, `AwsImagesTests`.
5. **The provider (R4–R6, R9, R11–R16).** `AwsProvider`'s actions, `SecretsManagerHarnessKeys` and machines; the aws
   Gherkin tagged Unit.
6. **`SdkAwsCloud`.** Built, not run: its proof is session 3.
7. **The variant and image (R1).** `src/Cogito.Supervisor.Aws`; `./build.sh archive smoke image --variant
   src/Cogito.Supervisor.Aws`; a build check that no variant's publish carries another cloud's SDK.

### Session 3 — the template, and both clouds for real (R22, Procedures A and B)

1. **`deploy/aws/`**: `supervisor.yaml`, `appsettings.json`, `README.md`. `cfn-lint` clean.
2. **Procedure A** in a test AWS account, and **Procedure B** in a test Azure subscription, against staging, with a
   harness release whose Setup speaks launcher `2.4` as rewritten. Fix what they find in `SdkAwsCloud`,
   `ArmAzureCloud`, the policy and the templates.
3. **Record** the results in the spec, and mark it Complete.

## Testing Strategy

| Scenario | Layer | Automated |
|---|---|---|
| Options refused (R2) | Unit (`AwsRegistrationTests`) | Yes |
| Sizes, once a day, with TPM and UEFI (R3) | Unit (`AwsSizesTests`, fake time) | Yes |
| First deploy; again; mis-tagged; agent never online; failed bootstrap; no capacity (R4–R12) | Unit (`AwsProviderTests`, `FakeAwsCloud`) | Yes |
| Images: made, Debian's already TPM, found when another made it, still pending, cleaned up; a size without NitroTPM (R25) | Unit (`AwsImagesTests`) | Yes |
| Keys made, sealed, an instance made again (R14) | Unit (`AwsProviderTests`) | Yes |
| Stop, start, already stopped (R13); remove (R15); reboot (R16) | Unit (`AwsProviderTests`) | Yes |
| No key in any command; arguments checked; standard input refused (R7, R10) | Unit (`RunCommandLauncherTests`) | Yes |
| Preflight (R17) | Unit (`AwsPreflightTests`) | Yes |
| The store: enrol, replaced task, own entries only, a store the variant lacks (R18, R19) | Unit (`SecretsManagerSecretsStoreTests`, host tests) | Yes |
| `keyvault` key source refused (R20) | Unit (host) | Yes |
| `info` binding: a value opens only for its harness and purpose (R24) | Unit (`SetupActionsTests`) | Yes |
| Sealing in `SetupActions`: when, what, a Setup without `install-key`, a bad public key (R24) | Unit (`SetupActionsTests`) | Yes |
| `azure`: sealed key, no identity or grant, Trusted Launch, a size without it, #31's grant taken on removal, `azure-vault` (R23) | Unit (`Providers.Azure.Tests`) | Yes |
| A sealed install end to end, through the stand-in Setup (R21, R24) | End to end (`Cogito.Supervisor.EndToEnd`) | Yes |
| Launcher `2.4` documented and versioned (R21) | Unit (`Protocol.Tests`) | Yes |
| The variant; no other cloud's SDK in any publish (R1, R18) | Integration (`./build.sh archive smoke image`; CI) | Yes |
| `SdkAwsCloud`, the policy, the template, every `aws` action for real (R5–R16, R22, R25) | End to end | Manual: Procedure A |
| `ArmAzureCloud`'s Debian, Trusted Launch and sealing for real (R23) | End to end | Manual: Procedure B |

**Procedure A — in a real AWS account** (session 3; against staging; a test account the owner names):

1. Add a supervisor in staging's web app to a new environment; copy its connection key.
2. Edit `deploy/aws/appsettings.json` (`Aws:Group` `sv-test`; `eu-west-1` with `small` and `arm`), then
   `aws ssm put-parameter --name /sv-test/settings --type String --value file://deploy/aws/appsettings.json`.
3. `aws cloudformation deploy --stack-name sv-test --template-file deploy/aws/supervisor.yaml --capabilities
   CAPABILITY_NAMED_IAM --parameter-overrides Group=sv-test Version=<tag> ConnectionKey=<key>
   SettingsParameter=/sv-test/settings`. Within 5 minutes: present in the web app; both sizes with AWS's figures; the
   log in CloudWatch; `check` (the stack's check task, run with `aws ecs run-task` as `deploy/aws/README.md` says)
   passes every `aws-*` check, naming `small` a weak host.
4. Deploy a harness at `arm` with custody `supervisor`. In the console:
   - the group's image `cogito-sv-test-debian-13-arm64-…` with `TpmSupport` `v2.0`;
   - the instance from it, tagged, a public IPv4, no inbound rule, IMDSv2 required.

   The harness connects. On the instance, `systemd-creds has-tpm2` succeeds, and the gateway's store key is a TPM-sealed
   credential. `harness-<id>` exists with no resource policy. `aws ssm list-commands` shows only ciphertext, and
   opening it again on the instance (`install` with the same value) fails.
5. On the instance, as another user and as root, the instance profile's credentials can't `get-secret-value`
   `harness-<id>`.
6. Disable it: the instance stops. Enable it: it starts and the harness reconnects, with no supervisor action between.
   Reboot it from the platform: it reboots, the gateway starts, and a later `booted_at` is reported.
7. Deploy a second harness at `small`, custody `cogito2`: an x64 instance from Debian's AMI, reported as no TPM; both
   run at once.
8. Force a new deployment of the service: the supervisor returns without enrolling.
9. Remove both: no instance or volume remains; `harness-<id>` is scheduled for deletion; the network and the image stay.
10. Remove `ec2:RegisterImage` from the role and run `check`: `aws-permissions` names it. Restore it.
11. Delete the stack, the network, the image and its snapshot, the parameter and the secrets; delete the supervisor in
    the web app.

**Procedure B — `azure` in a real subscription** (session 3):

1. Deploy `deploy/azure/` as its README says, with the new `vault.bicep`: no *Role Based Access Control Administrator*
   on the vault. `check` passes `azure-vault`.
2. Deploy a harness with custody `supervisor`: the VM is Debian 13, Trusted Launch with vTPM and Secure Boot, and has no
   identity. The harness connects; `harness-<id>` is in the vault; no role assignment names it.
3. Reboot it from the platform: the gateway starts with its sealed key.
4. Remove it: the VM is gone, and `harness-<id>` deleted (soft-deleted).

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| A test AWS account for Procedure A, and a budget alarm on it | Owner | To do (before session 3) |
| A test Azure subscription for Procedure B | Owner | To do (before session 3) |
| A staging environment and supervisors, and a harness release whose Setup speaks launcher `2.4` as rewritten (cogitosystems/cogito2#285) | Owner | To do (session 3) |
| Hold cogito2's harness releases until cogitosystems/cogito2#285 lands, if any would carry cogitosystems/cogito2#281's `2.4` | Owner | To do (now) |
| Rewrite cogitosystems/cogito2#285; open the cogito2 issue for Debian 13's runtime and sandbox | Refinement | To do (with the owner's go-ahead) |
| Make `ghcr.io/cogitosystems/supervisor-aws` public after its first push | Owner | To do (first tag after session 2) |
| Open the provisional issue for an operator-given subnet (ADR-0051), and add it to the epic | Refinement | Done: #34 |
| Release notes: `KeySource=keyvault` removed (ADR-0055); `vault.bicep`'s role dropped (R23) | Implementer | Session 1 |
| Carry AWS's next SSM Agent signing key in `AwsCloudInit` before the current one expires on 2027-11-25 | Owner | To do (before 2027-11) |

## Open Questions

None blocking. Procedures A and B must confirm:

- **AWS** (`SdkAwsCloud` and the policy): Debian's SSM parameter names; `ssm:resourceTag` on `SendCommand`; that tags
  on create need no `CreateTags` beyond `ec2:CreateAction`; the conditions `CopyImage` and `RegisterImage` accept; that
  a copied Debian AMI's snapshot registers with UEFI and NitroTPM and boots; which current types (`t4g` and `t3`
  included) report NitroTPM `2.0`; and that the SSM Agent's package installs on Debian 13 once `gpgv` has checked it
  (the key's fingerprint is checked: Implementation Notes, session 2).
- **Azure:** Debian's `debian-13` Gen2 image names for x64 and Arm64, and that it boots under Trusted Launch with Secure
  Boot.

Not blocking:

- **The machine's identity is reachable by any process on it.** A local process can fetch the instance profile's
  credentials. Under ADR-0056 those credentials read no secret, so this no longer exposes a key; it remains the SSM
  Agent's permissions.

## Definition of Ready

| Item | Status | Where |
|---|---|---|
| Narrative | Met | Narrative |
| Independent | Deferred | #31 is implemented (Met). cogitosystems/cogito2#285 (launcher `2.4` rewritten) and cogitosystems/cogito2#287 (the Debian 13 proof) are cogito2's, open: they block only session 3's procedures, not sessions 1 and 2, which need nothing from cogito2 (owner, 2026-12-05; reaffirmed 2026-12-06) |
| Single session | Deferred | Three sessions by design (owner, 2026-12-06): sealing and `azure`; the `aws` provider; the template and both procedures. Each is one session |
| Negotiable | Met | Requirements state outcomes; Design and the plan are means |
| Testable | Met | Testing Strategy: unit tests against fakes, sealing with the HPKE already tested against RFC 9180 and `protocol/vectors/sealing.json`; the end-to-end suite's stand-in Setup; CI for the variant; Procedures A and B for the clouds |
| Gherkin scenarios | Met | Acceptance Criteria: happy, sad and edge for each requirement |
| Acceptance signals | Met | Acceptance Signals |
| Test layers | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design: projects, the store seam, sealing, `IAwsCloud`, `AwsProvider`'s flow, the policy, the example settings; the template's resources (R22) |
| Cross-repository work | Met | cogitosystems/cogito2#285 (rewritten 2026-12-06), cogitosystems/cogito2#287 (opened 2026-12-06), #281, #276 |
| Compatibility surfaces | Met | Compatibility: a new kind; launcher `2.4` rewritten in place, on a stated condition; a new store and its secret names; `ProviderRegistration.Stores` and `ILauncher.CarriesSecretInput`; the breaking removal of `KeySource=keyvault`; `vault.bicep`'s role |
| Nothing unpublishable | Met | No secret, private hostname or private code; `hetzner` is cited by cogito2 numbers only |
| Private dependencies | Met | None added: the `AWSSDK.*` packages are public on nuget.org; HPKE is `Cogito.Supervisor.Sealing`'s, over .NET's own primitives |
| ADRs | Met | ADR-0048, ADR-0050 to ADR-0053, ADR-0055 to ADR-0058 |
| Secrets | Met | No plaintext at rest off a TPM-sealed credential, except on a weak host, which is reported. The store is Secrets Manager (ADR-0053); no key pair. Keys travel only as HPKE ciphertext to a one-install key (ADR-0056) |
| Access | Met | The task role, scoped by the group's tag (ADR-0050); no instance reads a secret; AWS's `AccessDenied`/`UnauthorizedOperation` reported by `aws-permissions` and by the failing action |
| Observability | Met | Non-functional: Information and Warning lines, the work report's reference with TPM or not, the log in CloudWatch Logs |
| Failure modes | Met | Non-functional *Reliability*: AWS's refusals and timeouts, a failed bootstrap, an agent never online, an image still pending, a Setup without `install-key`, a replaced task, the platform unreachable |
| Non-development tasks | Met | Non-Development Tasks |
| DoR walked | Met | Walked again with the developer, 2026-12-06, after the reopening |

## References

- Issue #10; the epic #11; #9 (`azure`, feature 0009), #31 (feature 0031), #28, #34; cogitosystems/cogito2#164, #177,
  #276, #281, #285, #287.
- ADR-0030 to ADR-0037, ADR-0043 to ADR-0058.
- cogito2 feature 0173 (`hetzner`), cogito2 ADR-0260, ADR-0262, ADR-0263, ADR-0265, ADR-0297, ADR-0471, ADR-0489,
  ADR-0540, ADR-0541, ADR-0543, ADR-0544.
- RFC 9180 (HPKE); Debian's cloud images (wiki.debian.org/Cloud/AmazonEC2Image); AWS's SSM Agent on Debian and its
  signature; Canonical's and AWS's NitroTPM guides.

## Implementation Notes

**Session 1: done (2026-12-06).** R18, R20, R21 (its tests), R23 and R24 are implemented and tested, and the whole
suite passes.

**Session 2: done (2026-12-06).** R1 to R17, R19 and R25 are implemented and tested against fakes (`FakeAwsCloud`, and
`FakeInstances`, a fake Setup that makes real P-256 install keys), and the whole suite passes. `SdkAwsCloud` is built and
has never run. All three variants archive, and `supervisor-aws`'s image builds and refuses bad settings as R2 and R19
say. `smoke` wasn't run (it needs Linux; the image was run by hand in its place). Session 3 remains: `deploy/aws/` (R22,
whose policy `AwsPreflight.Actions` lists), and Procedures A and B. The spec stays Ready until they are recorded.

Where session 1 departs from *Design*:

- `SecretsStoreKind` and `StoreChoice` are in `Cogito.Supervisor.Secrets`, not `Cogito.Supervisor.Providers`, beside
  `ISecretsStore` and `StoreKeyException`, so that `Cogito.Supervisor.Secrets.Azure` (and later `.Aws`) needs no
  reference to the providers. `ProviderRegistration.Stores` names them. `SecretsStoreKind` also has an `Address`
  (what its `StoreUri` looks like), which the refusals quote. `StoreOptions.Resolve(configuration, kinds)` refuses a
  store the variant lacks, naming `file` and the kinds it has.
- `VmBundles` runs its script through `IMachineScripts` (one fixed script and its non-secret environment), which `azure`
  implements over managed Run Command as `AzureScripts`. `aws` will implement it over `SendCommand`.
- `SetupActions.Installs(status, version)` tells a provider whether a deploy will install, so that a held key is read
  only for an install. `upgrade` reads none, and neither does a deploy that finds the gateway at its version.
- `install-key` runs after the bundle is fetched, and the connection key is fetched only once it has answered, so that
  a Setup too old to seal to retires no key. Either way the bundle is deleted.
- `Hpke.IsPoint` is new and public. `InstallKey.Parse` refuses anything that isn't an uncompressed P-256 point on the
  curve.
- `azure`'s sizes come with whether they allow Trusted Launch (`AzureSize`). `AzureSizes.TrustedLaunchAsync` answers
  it from the same daily read. The provisioning reference is `harness-<id> (<region>, <size>, TPM|no TPM)`.
- The provider's `azure-vault` check asks for `Microsoft.KeyVault/vaults/read` and the secret data actions, with
  `getSecret` added, since the supervisor now reads each held key.
- *Plan step 4's stand-in Setup:* the end-to-end variant (`echo-test`) never drives Setup through a launcher, so it
  has no stand-in Setup to teach `install-key`. A sealed install is proven against a fake Setup that makes real P-256
  install keys and opens the values sealed to them: `Providers.Tests`' `FakeLauncher` and `Providers.Azure.Tests`'
  `FakeVms`. An end-to-end proof waits for a real Setup at `2.4` (Procedure B).

Where session 2 departs from *Design*:

- `IAwsCloud`, as built: `FindAsync` answers the instance tagged as the group's and the harness's, else one named for
  the harness however tagged, for the provider to refuse. `InstanceRequest` carries the `HarnessNetwork`, which says
  whether anything was made; `HarnessInstance` has no ARN. `AgentOnlineAsync` takes a `since`, so that a reboot waits
  for a ping after it. Secrets are `CreateSecretAsync` (not `Put`) and `DeleteSecretAsync`, always with 30 days'
  recovery, `false` for a secret missing or already scheduled.
- Images: `RegisterTpmImageAsync` is three calls. `CopyImageAsync` makes `<name>-copy`, and `RegisterTpmImageAsync`
  registers from its root snapshot; then `DeregisterImageAsync(copy, deleteSnapshot: false)`. A copy left by an earlier
  attempt is found and carried on from, and one 20-minute limit covers the copy and the image. `ImageInUseAsync` is
  new. Clean-up deletes a snapshot only when no image kept has it, since a copy and its image share one. It runs only
  where a group image is used: Debian's AMI with `TpmSupport` needs none.
- R8's check is `gpgv --keyring`, not `gpg`: `gpgv` needs no key import. (It does not come with apt on Debian 13, whose
  apt checks with `sqv`: see *The first deployment*, below.)
  `AwsCloudInit` carries AWS's key unarmored, in base64, and `base64 -d` writes it as the keyring. The key was taken
  from AWS's page *Verifying the signature of SSM Agent* on 2026-12-06. Its fingerprint, `1C5B 395C BE5E 74E2 F1CA 2159
  2784 DBF3 88D1 9D46`, matches that page, and a test pins it. `gpgv` verified the current `debian_arm64` package
  against it, and refused a tampered copy. **The key expires 2027-11-25**: AWS publishes the next one before then, and
  `AwsCloudInit` must carry it (Non-Development Tasks).
- The launcher sends `exec /usr/local/sbin/cogito-gateway-setup <arguments> < /dev/null`. A script's environment is
  sent as `export NAME='value'` lines before the script (`AwsScripts`). R9 runs `MachineBootstrap.ReadyScript`, as
  `azure` and `gcp` do (`cloud-init status --wait --long` until ADR-0089, 2026-12-15).
- An action whose assignment names no environment, and any machine work, looks for the instance in every region of the
  catalogue.
- `aws-sizes` passes when a type lacks NitroTPM, and names it as a weak host in its message: a `Passed`, not a
  `Warning`.
- `aws-permissions` simulates the role the task's session is (`SdkAwsCloud.RoleOf`, which assumes a role with no path,
  as the template's will be). It passes the context the policy's conditions read: the group as `aws:RequestTag`,
  `ec2:ResourceTag` and `ssm:resourceTag`, `ec2:CreateAction=RunInstances`, `iam:PassedToService=ec2.amazonaws.com`.
- The build's check that no variant carries another cloud's SDK is `build/CloudSdks.cs`. Run by `Archive.PublishAsync`
  after each publish, it reads the variant's `obj/project.assets.json`: `Azure.*` packages only in `azure`, `AWSSDK.*`
  only in `aws`.
- With no credentials, the store's refusal carries the SDK's own message, which lists every credential source it tried:
  long, but it says what was looked for.

**Session 3, step 1: done (2026-12-06).** `deploy/aws/` is written and `cfn-lint` (1.61) passes it. Procedures A and
B remain, and need the test account and subscription, staging, and a Setup at launcher `2.4` as rewritten
(cogitosystems/cogito2#285).

Where session 3 departs from *Design* and R22:

- `ConnectionKey` is the task's plain environment variable `Connection__InitialKey`, not a secret (owner,
  2026-12-06): a connection key enrols once and is spent once the supervisor has connected (ADR-0023), so a secret would
  cost $0.40 a month to guard a key that is no use to anyone. `azure`'s template was changed to match: its
  `initial-key` Container Apps secret is gone, and the key is the app's environment variable.
- A parameter R22 doesn't name, `MakesHarnessRole` (default `true`): IAM is the account's, so a second stack of a group
  (another supervisor of the environment, in any region) would collide on `cogito-<group>-harness`. It gives `false`.
- A second task definition, `cogito-<stack>-check`, whose entry point is `check`: the image has no shell, and ECS
  overrides a command but not an entry point. It runs as the task role, which is what `aws-permissions` must be run as.
  Procedure A's step 3 uses it.
- The policy splits Design's rows where one statement would let a request's tag stand for a resource's: `CreateSubnet`,
  `CreateRouteTable` and `CreateSecurityGroup` in a VPC need the VPC's tag (`ec2:ResourceTag`), not only the new
  resource's (`aws:RequestTag`). `RegisterImage` is also allowed on a snapshot carrying the group's tag, in case EC2
  reads `aws:RequestTag` per resource. `ssm:GetParameter` is scoped to `/aws/service/debian/*`, and the
  `AWS-RunShellScript` document has a statement of its own, without the instance's tag condition.
- `AwsPreflight.Actions` gains the store's `secretsmanager:PutSecretValue`, `ListSecrets` and `TagResource` (which
  `CreateSecret` with tags needs). A test (`TheTemplatesPolicyAllowsEveryActionChecked`) reads the template and fails if
  its policy doesn't name every action the check asks about.
- The template doesn't take an operator's subnet for the task (ADR-0052 allows it); #34 is where an operator's subnets
  are taken up.

**What Procedure A must check in `SdkAwsCloud`**, beside the Open Questions:

- `SendCommand` with `commands` as one element per line (heredocs included), `executionTimeout` in seconds, and a
  delivery `TimeoutSeconds` of 120. An invocation's `ResponseCode` is Setup's exit code. A delivery failure (no
  `ResponseCode`) fails the action, quoting SSM's `StatusDetails`.
- `RunInstances` with `IamInstanceProfile` by name, IMDSv2 required with one hop, a public address on the interface, and
  the root device name read from the image. Its tags on create need nothing beyond the `ec2:CreateAction` condition.
- `CopyImage` with `TagSpecifications` on the image and its snapshot, and `RegisterImage` from the copy's snapshot with
  `BootMode=uefi`, `TpmSupport=v2.0` and `ImdsSupport=v2.0`. `InvalidAMIName.Duplicate` is the code a taken name gives.
- `DescribeInstanceInformation`'s `LastPingDateTime` after a reboot is later than the reboot.
- The simulation's context keys satisfy the template's conditions, so that `aws-permissions` passes a correct role.
  It simulates against the resource `*`, which must match the policy's statements whose resources are ARN patterns.
- In the template: that the `settings` container's file is readable by the image's user `1654` on the shared volume;
  that `AWS::IAM::RolePolicy` attaches before the service's first task starts; and that `CopyImage` and `RegisterImage`
  are allowed by `MakeImages`, or else by `RegisterFromGroupsSnapshot`, with no wider grant.

**The first deployment (2026-12-07, account `cogito2`, Frankfurt and Zürich)** answered two of those questions:

- Simulating against `*` does not match the policy's statements whose resources are ARN patterns: every scoped action
  was reported denied while the role allowed it, and the 754-character message made the platform refuse the whole
  report. `AwsPreflight.Actions` became `Probes`, a `PermissionProbe` per action and resource kind (an instance, a VPC,
  an image, a secret `harness-*`, the harness role, or `*` where nothing scopes it), each simulated on an example ARN
  in the supervisor's region; and `ConnectionClient` shortens any check's message to the platform's 500 characters, so a
  long message costs its end, not the report.
- `CopyImage` is authorized on its source as well as on the copy (EC2's resource-level permissions for the source AMI,
  since 2024-10-28), and Debian's AMI carries no request tag: the first harness failed with `UnauthorizedOperation` on
  Debian's image. The policy gains `CopyFromDebiansImages`, `ec2:CopyImage` on images and snapshots whose `ec2:Owner`
  is `amazon`, and the probes ask it so, without the group's tags, as AWS does. Debian publishes as a verified
  provider: IAM's `ec2:Owner` for its AMIs is the alias `amazon`, not its account `136693071363` (decoded from the
  refusal), so a first fix naming the account matched nothing.
- **The check asked about Debian's snapshot, which AWS does not.** On `0.2.1` `aws-permissions` failed on
  `ec2:CopyImage (from Debian's image)` though copies succeeded: the refusal AWS decoded names the source image alone,
  and IAM's simulator does not apply `ec2:Owner` to a snapshot, so a probe of Debian's snapshot is denied by any policy
  that conditions on it. The probe went; the policy keeps the snapshot ARN, which does no harm.
- **Debian 13's `/tmp` is in memory.** With the agent online, the bootstrap failed unpacking the bundle: Debian 13
  mounts `/tmp` as tmpfs of half the memory (about 480 MB on a t3.micro), and the bundle is about 210 MB with 380 MB
  unpacked (`No space left on device`, reproduced in a container with that `/tmp`). The bootstrap's work folder is now
  under `/var/tmp`, on the disk, for every provider.
- **What a failed machine wrote is read before it is terminated** (#44). Each failure above was found by reading
  the machine by hand. Now, before R9 terminates an instance, or fails an action, because its agent is not online,
  the provider reads its console output (`ec2:GetConsoleOutput`, the latest on a Nitro instance; the policy and
  `aws-permissions` gain it); for a bootstrap that failed or ran out of time, it runs
  `tail -n 200 /var/log/cogito/bootstrap.log` over SSM (`/var/log/cloud-init-output.log` until ADR-0089, 2026-12-15).
  Either is logged in full at Warning, with the bootstrap's status, and the failure ends with as many of its last lines
  as fit within 500 characters. A read that fails is logged, and the failure is as before. Every provider's
  `SetupActions` logs all that Setup wrote when a target fails, where the failure says its last line alone.

- **Debian 13 has no `gpgv`, and `sqv` refuses AWS's key.** The first harness's cloud-init failed at once
  (`cloud-final.service` failed, from the console): Debian's package list for the AMI has `sqv` and no `gpgv`, as
  Debian 13's apt verifies with Sequoia. `sqv` refuses AWS's key ("SHA1 is not considered secure since 2023-02-01":
  its self-signature is SHA-1), and telling it to apply an older policy would accept SHA-1 signatures on the package
  too. So the steps install `gpgv` from Debian's archive first (`apt-get update`, then `install --no-install-recommends
  gpgv`, waiting up to 5 minutes for dpkg's lock), which apt verifies. Proved in `debian:trixie` with `gpgv` purged and
  the lists empty: both architectures' packages for `eu-central-2` check, a tampered copy is refused, and the agent
  (3.3.5828.0) installs.

**For the release notes** (the releases repository writes them):

- *Breaking:* the key source `keyvault` is removed (ADR-0055). A supervisor started with `--key-source keyvault` stops
  with exit code 2, saying so. Reinstall it with `--key-source systemd` or `cogito2` and a new connection key. Run a
  supervisor in Azure as the `azure` variant, whose store is the vault.
- `deploy/azure/vault.bicep` no longer gives the supervisor *Role Based Access Control Administrator* on the vault. A
  vault deployed before keeps that assignment until it is removed (`deploy/azure/README.md` says how).
- `azure` makes new VMs Debian 13 with Trusted Launch, with no identity, and seals a held key to the VM. Needs a harness
  release whose Setup speaks launcher contract `2.4` as rewritten (cogitosystems/cogito2#285).
- *New:* the variant `aws` and its image `ghcr.io/cogitosystems/supervisor-aws` (feature 0010), with the store
  `secretsmanager`, and its CloudFormation template, `deploy/aws/supervisor.yaml`.

**What Procedure B must check in `ArmAzureCloud`**, which is built but has never run:

- Debian's image names: `Debian:debian-13:13-gen2` and `13-arm64`. The architecture is still inferred from the SKU
  (`arm64` in it).
- `SecurityProfile` with `TrustedLaunch`, vTPM and Secure Boot boots Debian 13 on both architectures.
- `TrustedLaunchDisabled` is the capability's name and value (`True`) in Resource SKUs.
