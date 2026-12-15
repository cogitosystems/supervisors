# Feature 0051: The gcp provider

| Field  | Value |
|--------|-------|
| Status | Ready |
| Issue  | [#51](https://github.com/cogitosystems/supervisors/issues/51) |
| ADRs   | ADR-0068 to ADR-0072; ADR-0034, ADR-0036, ADR-0043, ADR-0044, ADR-0053, ADR-0055 to ADR-0060, ADR-0063 to ADR-0065 |

## Narrative

> As an account that runs its harnesses in its own Google Cloud, and as Cogito serving a GCP environment to its tenants
> In order to have harnesses deployed, updated and removed in GCP without a person
> I want a `gcp` provider

## Problem

Supervisors serve environments of a provider kind (cogitosystems/cogito2#164). `azure` (#9) and `aws` (#10) exist;
Google Cloud does not. It's wanted both for bring-your-own-cloud and as a Cogito-served target. Nothing exists yet.

## Grounding (2026-12-09, branch `51` at `e458c88`)

- **`aws` is the worked example** (feature 0010; ADR-0048, ADR-0050 to ADR-0053, ADR-0055 to ADR-0058). Its shape: an
  instance per harness named `harness-<id:N>`, tagged `cogito-group` and `cogito-harness`, never acted on without them;
  Debian 13 (ADR-0057) with a TPM where the type allows (ADR-0058); bootstrapped by cloud-init (`AwsCloudInit`); a
  `RunCommandLauncher : ILauncher` with `CarriesSecretInput => false`, so `SetupActions` seals the connection key
  (ADR-0056); `AwsScripts : IMachineScripts` for `VmBundles`; an `IMachineProvider`; harness keys in the store's
  vault (`SecretsManagerHarnessKeys`); all of AWS behind `IAwsCloud`, tested against a fake, `SdkAwsCloud` proven by a
  manual procedure. `src/Cogito.Supervisor.Providers.Aws` is about 2,400 lines; the variant, its store
  (`Cogito.Supervisor.Secrets.Aws`, about 290) and `deploy/aws` (a CloudFormation template, about 570) beside it.
- **The seams a provider is given** (`src/Cogito.Supervisor.Providers`): `ProviderRegistration` (`Kind`,
  `MachineBound`, `HoldsKeys`, `Stores`, `Validate`, `Create`), `ProviderContext`, `IHarnessProvider`,
  `IMachineProvider`, `SetupActions`. `ILauncher.CarriesSecretInput` (default `true`) already lets a launcher carry the
  connection key on standard input, as `azure` and `local` do; `IMachineScripts` is any channel with the rights its
  scripts need (ADR-0063).
- **A variant declares its clouds** (`<SupervisorClouds>`, ADR-0060); `build/CloudSdks.Clouds` knows `azure` and
  `aws`. A third cloud is "an edit to `CloudSdks.Clouds`, by a decision of its own" (ADR-0060).
- **Locations** (ADR-0064, protocol `1.9`): a cloud kind's location is the narrowest scope it acts in: `azure`'s
  subscription, resource group and region; `aws`'s account, group and region. A cloud with no id for its scope writes a
  marker and reads it back (ADR-0065).
- **GCP facts that shape it** (Google's documentation, 2026-12-09):
  - **No run-command API.** Compute Engine has nothing like Azure's Run Command or SSM's `SendCommand`. What it has:
    SSH (`gcloud compute ssh`, through OS Login or metadata keys, optionally tunnelled by IAP); startup scripts in
    instance metadata, readable by anyone with `compute.instances.get` and run at boot; VM Manager (OS policies,
    declarative and periodic; patch jobs, whose pre-step script runs only around a patch). Guest attributes let the
    guest agent publish values (it publishes the VM's SSH host keys there) readable through the API.
  - **Shielded VM gives a vTPM by default** on images that support it, with integrity monitoring; Secure Boot is off by
    default. So `aws`'s image-of-its-own (ADR-0058) has no GCP twin to build.
  - **Cloud Run worker pools** run continuous background work with no endpoint and CPU for an instance's life, and can
    use Direct VPC egress.
  - Secret Manager is the vault; a VPC is global and its subnets regional; quotas are per project and region, and a zone
    can run out of capacity (`ZONE_RESOURCE_POOL_EXHAUSTED`).

## Decisions

| # | Question | Decided | ADR |
|---|---|---|---|
| D1 | What a harness runs on in GCP, and how the supervisor reaches it | (a) A VM per harness, reached over SSH from inside the VPC, as the supervisor's service account through OS Login (owner, 2026-12-09) | ADR-0068 |
| D2 | What the supervisor may touch in GCP | (a) A project per group, `Gcp:Project`; the project is the boundary (owner, 2026-12-09) | ADR-0069 |
| D3 | How a harness's VM is networked | (a) No public address; an auto-mode VPC `cogito`; Cloud NAT per region made by the supervisor; an operator's subnet later, provisional (owner, 2026-12-09) | ADR-0070 |
| D4 | What #51 delivers | (a) All of it: provider, SSH launcher, variant, image, store, keys and a template; planned in sessions (owner, 2026-12-09) | — |
| D5 | Where a GCP supervisor runs, in the template | (a) A Cloud Run worker pool of one instance, Direct VPC egress tagged `cogito-supervisor`, settings a mounted secret (owner, 2026-12-09) | ADR-0071 |
| D6 | What the template is written in | (a) Terraform in `deploy/gcp/`, deployed by Infrastructure Manager (owner, 2026-12-09) | ADR-0071 |
| D7 | Which zone of a region a VM is made in | (b) The region's zones offering the type, in turn on a stockout; never outside the region (owner, 2026-12-09) | ADR-0072 |

### D1 — What a harness runs on in GCP, and how the supervisor reaches it

A Compute Engine VM per harness is the given (as `azure` and `aws`; a container per harness isn't a provider, feature
0010 D1 (c)). The question is the channel for `ILauncher` and `IMachineScripts`, since GCP has no run-command API.

- **(a) SSH from inside the VPC, as the supervisor's own service account through OS Login.** The supervisor runs in the
  harnesses' VPC (a Cloud Run worker pool with Direct VPC egress, or a VM) and reaches each VM's internal address on
  port 22, allowed by a firewall rule from the supervisor's service account alone. It makes an SSH key in memory at
  start and registers it to its service account with a short lifetime (OS Login's `importSshPublicKey`), so no SSH key
  is ever stored; OS Login gives it root (`roles/compute.osAdminLogin`, scoped by condition to the group's VMs). The
  host key is pinned from the VM's guest attributes (`hostkeys/`), read through the API. Standard input carries the
  connection key (`CarriesSecretInput => true`, `azure`'s and `local`'s path), so nothing is sealed but the store key.
  Calls are fast. Cost: an SSH client in .NET (SSH.NET, MIT), and the supervisor must be in the VPC.
- **(b) SSH through IAP's TCP forwarding**: (a), but the supervisor may run anywhere, reaching the VM through Google's
  IAP tunnel. IAP's tunnel is a WebSocket protocol only `gcloud` implements; this repository would write and keep a
  client for it.
- **(c) An agent of ours on the VM, polling instance metadata.** The supervisor writes a call (sealed, never secret)
  into the VM's metadata; a small agent placed by cloud-init waits on the metadata server, runs Setup and publishes the
  result as guest attributes. No network path in either direction, `aws`'s security model; but it is a run-command
  service we write, version and update on every machine (what feature 0010 withdrew in D14 and D16), with metadata's
  size limits and poll latency.

Recommendation: (a). It is the simplest channel GCP has, uses only its identity, and stores no SSH key. The supervisor
being in the VPC is a property of the template (D-later), which is GCP's natural shape anyway (Cloud NAT and private
addresses). **Decided (a)** (owner, 2026-12-09), ADR-0068.

### D2 — What the supervisor may touch in GCP (Principle 6)

`azure` is given one resource group (ADR-0031); `aws` acts only on what carries `cogito-group`, enforced by IAM
(ADR-0050). GCP's IAM can't condition on **labels**. It can condition on resource names (`resource.name.startsWith(…)`)
and on Resource Manager **tags** (`resource.matchTag`), which are made at the organization or project and need their own
administration. The location (ADR-0064) follows from the scope.

- **(a) A project per group.** The operator gives the supervisor a project of its own, and it has Compute Engine rights
  there alone (instance admin, network and firewall rights, OS Login admin, Secret Manager for its store). The project
  is the boundary, as `azure`'s resource group is. `harness-<id:N>` and the label `cogito-harness` still mark what it
  made, and nothing without the label is acted on. Setting: `Gcp:Project`. The location is the project's number and
  the region. Projects are GCP's ordinary unit and cost nothing.
- **(b) One shared project, scoped by name.** VMs are named `cogito-<group>-harness-<id:N>`, and the role's bindings are
  conditioned on that prefix. But several rights (making a VM, its disk and its address; listing) can't be conditioned
  by name, so the boundary is partly only our code's.
- **(c) One shared project, scoped by Resource Manager tags** (`cogito-group=<group>`, `resource.matchTag`). IAM
  enforces it as on `aws`, but the operator must make a tag key and values and grant tag-user rights, and the supervisor
  binds a tag to every resource it makes, an extra call each.

Recommendation: (a). It is `azure`'s shape with GCP's names: the strongest boundary at the least policy, and nothing in
the template conditions on anything. **Decided (a)** (owner, 2026-12-09), ADR-0069.

### D3 — How a harness's VM is networked

A VM needs outbound HTTPS (its bundle, the platform, Debian's mirrors) and inbound port 22 from the supervisor alone
(ADR-0068). A VPC is global; its subnets are regional; the supervisor runs in one region and reaches every region's
VMs over the VPC. The regions are the catalogue's, which changes without redeploying the template.

- **(a) No public address; Cloud NAT per region, made by the supervisor.** The template makes the VPC `cogito` and the
  supervisor's own subnet. On a region's first deploy the supervisor makes the subnet `cogito-<region>`, a Cloud Router
  and a Cloud NAT gateway there, labelled and never deleted by it (`aws`'s ADR-0051, `azure`'s ADR-0032). One firewall
  rule, made by the template: port 22 from the supervisor's service account to VMs tagged `cogito-harness`. NAT costs
  about $0.0014 per VM-hour (about $1 a month) plus $0.045 per GB processed; nothing is reachable from the internet.
- **(b) A public ephemeral address per VM, no NAT.** The same subnets and rule, no router: about $3.65 a month per VM,
  and each VM has an internet address that admits nothing.
- **(c) The operator gives a subnet per region** (`Gcp:Subnets:<region>`), outbound of their choosing: fits a shared VPC
  or a landing zone, at a setting per region. Later, as `aws`'s #34, if anyone needs it.

Recommendation: (a). GCP's ordinary shape for private VMs, cheaper per VM than an address, and no VM is on the
internet; (c) as a provisional issue.

**Decided (a)** (owner, 2026-12-09), ADR-0070. Refined in writing it: the VPC is **auto mode**, so Google gives it a
subnet in every region at fixed ranges and the supervisor makes no subnet, only each region's Cloud Router and NAT.
(c) to #53, provisional.

### D4 — What #51 delivers (too big?)

`gcp` has `aws`'s parts: the provider behind `IGcpCloud` with its fake; the variant and image; a Secret Manager store
(`Store=secretmanager`) and harness keys there; a deployment template; `CloudSdks.Clouds` learning `gcp`. And one
`aws` didn't: an SSH launcher (ADR-0068), with OS Login and host-key pinning. It has fewer: no image of its own
(Shielded VM's vTPM, D-later), no sealed connection key. `azure` and `aws` each delivered everything in one spec (their
D4 and D5), planned in sessions.

- **(a) All of it in #51**, as `azure` and `aws`: one spec, planned in sessions (the provider, launcher and store
  testable here; then the template, proven in GCP).
- **(b) Split: #51 is the provider, launcher, variant, image and store**, proven against fakes and, by a manual
  procedure, in a project stood up with `gcloud` commands in the variant's README; **a provisional issue takes the
  template**.
- **(c) Split the SSH launcher out first**, as a provider-neutral `Cogito.Supervisor.Ssh` with its own spec, which `gcp`
  then uses (and a fork may, ADR-0063).

Recommendation: (a), as both clouds before it. The parts are known, `holds_keys` is fixed at enrolment (ADR-0046) so
keys can't follow later, and the template is how anyone runs it. The SSH launcher lives in the `gcp` provider's project
until a second user wants it. **Decided (a)** (owner, 2026-12-09).

### D5 — Where a GCP supervisor runs, in the template

It must be one long-running container, never two at once, with a service account, its log collected, inside the VPC
`cogito` (ADR-0068), serving nothing. Its settings file must reach `/settings/appsettings.json` (ADR-0033).

- **(a) A Cloud Run worker pool of one instance, with Direct VPC egress.** Made for continuous background work: no
  endpoint, CPU for the instance's life, its log in Cloud Logging, its service account the supervisor's. Direct VPC
  egress puts it in the region's `cogito` subnet with the network tag `cogito-supervisor`, which the SSH rule admits
  (serverless egress can't be matched by service account, so ADR-0068's and ADR-0070's rule matches the tag). Cloud Run
  mounts a **Secret Manager secret as a file**, so `appsettings.json` is a secret mounted at `/settings`, no init
  container (`aws`'s D10). About $10–15 a month at 0.5 vCPU and 512 MiB. To verify in the procedure: that a new
  revision stops the old instance before the new one starts, or how long they overlap.
- **(b) An `e2-micro` VM running `deploy/container/compose.yaml`** (about $6 a month): the shared example, its service
  account the VM's, a rule by service account; but a VM to patch that the platform never updates (feature 0010 D6).
- **(c) GKE Autopilot, a Deployment of one replica with `Recreate`**: exact single-instance semantics, but a cluster's
  fee (about $73 a month, beyond one free cluster per billing account) and Kubernetes to operate.

Recommendation: (a). It is GCP's twin of Container Apps and Fargate (ADR-0033, ADR-0052), and its secret-as-file
removes `aws`'s init container. **Decided (a)** (owner, 2026-12-09), ADR-0071. ADR-0068's and ADR-0070's SSH rule
admits the source tag `cogito-supervisor`; the template makes its own region's router and NAT.

### D6 — What the template is written in

The template makes: the APIs enabled, the service account and its roles (ADR-0069), the auto-mode VPC and SSH rule
(ADR-0070), its region's router and NAT, the store's and settings' secrets, and the worker pool (ADR-0071), and passes
the connection key. `azure`'s is Bicep, `aws`'s CloudFormation: each cloud's own, needing only its CLI, keeping no
state of the operator's.

- **(a) Terraform, deployed by Infrastructure Manager** (`gcloud infra-manager deployments apply`, from
  `deploy/gcp/`): GCP's own managed way to run Terraform, which keeps the state in the project and deletes what it made;
  the operator needs only `gcloud`. Terraform's `google` provider has every resource above, worker pools included.
  Deployment Manager, GCP's older own language, is deprecated.
- **(b) Terraform run by the operator**: the same files, but Terraform to install and a state file to keep somewhere.
- **(c) A shell script of `gcloud` commands**: nothing to learn, but not declarative: re-running, updating and
  deleting are the script's to get right, in Bash and PowerShell.

Recommendation: (a). It is the nearest GCP has to Bicep and CloudFormation: one CLI, state kept for you, and the same
`.tf` files run under plain Terraform for those who prefer it. **Decided (a)** (owner, 2026-12-09), recorded in
ADR-0071.

### D7 — Which zone of a region a VM is made in

A Compute Engine VM and its disk live in one zone; the catalogue names regions; a machine type may be offered in some
of a region's zones and not others; and a zone can run out of a type (`ZONE_RESOURCE_POOL_EXHAUSTED`). `aws` makes its
instances in one subnet, so one zone (ADR-0051); `azure` asks for no zone.

- **(a) The first zone that offers the type**, in name order: deterministic and simplest. A stockout fails the action,
  and the platform tries again later, in the same zone.
- **(b) The zones that offer the type, in name order, trying the next on a stockout or a zone's quota.** A made VM
  stays in its zone (its disk is there); a start refused by a stockout fails the action and is tried again later.
  Its zone is part of its identity in GCP, so `FindAsync` looks across the region's zones (one aggregated list).
- **(c) Each environment names its zones** (`Catalogue:Environments[].Zones`): the operator's choice, at a setting per
  region, and a stockout still needs (a) or (b).

Recommendation: (b). A few lines over (a), and it turns GCP's commonest creation failure into a VM in the next zone
instead of a retry that may fail the same way.

*Asked (owner, 2026-12-09): we must be strict about regions; we don't want to say Switzerland and run in the UK.* A
zone is part of one region, in its metropolitan area (`europe-west6-a`, `-b`, `-c` are all Zurich), so both (a) and (b)
stay in the region; neither ever leaves it. Recorded as a rule: **a VM is made only in its environment's region; a
region with no capacity fails the action.** **Decided (b)** (owner, 2026-12-09), ADR-0072.

### Smaller choices, following `aws` (proposed)

1. **Store** (ADR-0053's twin): `Store=secretmanager`, each entry the secret `<StoreName>-<entry>` in the group's
   project, harness keys `harness-<id:N>` beside them; `StoreUri` is `https://secretmanager.googleapis.com/` (global,
   automatic replication; a regional store is a later choice). `Cogito.Supervisor.Secrets.Gcp`,
   `SecretManagerStoreKind`, given to the host by `GcpRegistration.Stores` (ADR-0055). One letter from `aws`'s
   `secretsmanager`: each is GCP's and AWS's own product name, and each variant refuses the other's (R2).
2. **Keys** (ADR-0056, ADR-0059): `HoldsKeys => true`. The store key under `supervisor` custody is sealed to the VM
   (`install-key`, `--store-key-sealed`); the connection key goes on SSH's standard input (`--key -`), unsealed, as on
   `azure`. A VM reads no secret and its service account is none (`serviceAccounts` empty).
3. **Image** (ADR-0057): Debian 13 from the family `debian-13` in `debian-cloud`, the architecture's (`-arm64` for
   Arm types); no setting.
4. **TPM** (ADR-0058): Shielded VM with vTPM and integrity monitoring, Secure Boot off (as `aws`). A type or image
   without Shielded VM support is made without, and is a weak host. No image of our own.
5. **Disk**: `pd-balanced`, 64 GiB, deleted with the VM; the catalogue reports `disk_gib` 64.
6. **Sizes** (ADR-0034): every environment lists its sizes, or `Validate` refuses it. `TypesAsync(region)` reads the
   machine types of the region's zones (aggregated list), a type offered if any `UP` zone offers it, with vCPUs, memory
   and architecture; at most once a day per region. Preflight `gcp-sizes` fails a listed type no zone of the region
   offers.
7. **Stopping** (ADR-0036): Setup's `stop`, then `instances.stop`; billed only for its disk. Any action that runs it
   starts it first (D7: in its zone, or fails).
8. **Ready**: after making or starting a VM, wait up to 10 minutes for its host key in guest attributes and an SSH
   login, then the bootstrap's status file, `/var/lib/cogito/bootstrap`, saying `done` (up to 15 minutes; it said
   `cloud-init status --wait` until ADR-0089, 2026-12-15). A bootstrap that failed where Setup holds nothing deletes
   the VM and fails the action (`aws`'s 6).
9. **Bootstrap**: `MachineBootstrap.Render`'s script in the metadata key `startup-script`, which Google's guest agent
   runs as root at every boot; the script runs once to `done` and records how it ended (ADR-0089, feature 0080,
   2026-12-15: this said cloud-init user data in `user-data`, but Debian's GCP images carry no cloud-init). It does as
   `AwsCloudInit`: fetch the assignment's bundle, check its SHA-256, place Setup at
   `/usr/local/sbin/cogito-gateway-setup`. It holds no secret: metadata is readable by the project.
10. **Machines** (ADR-0043, ADR-0044): an `IMachineProvider`; its machines the project's VMs labelled `cogito-harness`,
    read only when running. A reboot is `systemctl reboot` over SSH (Compute Engine's `reset` is a hard reset), then
    waiting for an SSH login again.
11. **Removal** (cogito2 ADR-0489): delete the VM (and its disk) whatever `keep_data` says, then the harness's key as
    ADR-0059 says. The region's router and NAT stay.
12. **Labels**: `cogito-harness=<id:N>` on the VM and its disk; network tag `cogito-harness`; metadata
    `enable-oslogin=TRUE`.
13. **Settings**: `Gcp:Project` alone, required (ADR-0069). The location (ADR-0065) is
    `gcp/<project number>/<region>`.
14. **Preflight**, each within 10 s and changing nothing: `gcp-identity` (the service account the metadata server
    names, and the project's number), `gcp-permissions` (`projects.testIamPermissions` for the rights it needs),
    `gcp-regions` (each environment is a region of Compute Engine's list), `gcp-sizes`, `gcp-oslogin` (registering and
    removing a key works).
15. **Errors**: quota, throttling (`429`, `rateLimitExceeded`), a `5xx`, a stockout in every zone, or a timeout fail
    the action with GCP's message, and the platform tries again later.
16. **Libraries**: `Google.Cloud.Compute.V1`, `Google.Cloud.SecretManager.V1`, `Google.Cloud.ResourceManager.V3`,
    `Google.Cloud.OsLogin.V1`, all Apache-2.0, and `SSH.NET` (MIT). `CloudSdks.Clouds` gains `("gcp", "Google.Cloud.")`;
    the `gcp` variant declares `<SupervisorClouds>gcp</SupervisorClouds>` (ADR-0060).

**Accepted as written** (owner, 2026-12-09).

## Acceptance Signals

- An operator with a GCP project runs one `gcloud infra-manager deployments apply` from `deploy/gcp/`, and a supervisor
  appears in the web app named, online, offering the regions and sizes its settings list.
- A harness created in `europe-west6` comes up on a VM `harness-<id>` in a Zurich zone, with no external address, and
  the reference the work shows names its zone and whether it has a TPM.
- When a zone is out of the type, the work log shows that zone's refusal and the VM made in the next; when the whole
  region is, the work fails naming each zone, and nothing is made in another region.
- The supervisor's log in Cloud Logging shows each SSH call to Setup (target, VM, exit code, duration), and no key.
- Stopping a harness leaves its VM stopped and billed only for its disk; removing it leaves nothing of it in the project
  but its key, until the platform says (ADR-0059).

## Architectural Fit

A provider beside `azure` and `aws`, on the seams they use (`ProviderRegistration`, `IHarnessProvider`,
`IMachineProvider`, `SetupActions`, `ILauncher`, `IMachineScripts`, `VmBundles`, `CloudInit`), with a store kind given
to the host (ADR-0055), a variant declaring its cloud (ADR-0060), and a template in `deploy/gcp/`. New: an SSH launcher
(ADR-0068), the first in this repository. ADRs: ADR-0068 (the VM and the channel), ADR-0069 (the project), ADR-0070
(the network), ADR-0071 (the worker pool and the template), ADR-0072 (zones, and never another region). It follows
ADR-0034, ADR-0036, ADR-0043, ADR-0044, ADR-0053, ADR-0056 to ADR-0059, ADR-0063 to ADR-0065 as they are.

## Compatibility

- **Provider kinds:** a new kind, `gcp`. Nothing existing changes.
- **The store:** a new store kind, `secretmanager`, in the `gcp` variant alone; its entry names are ADR-0053's
  (`<StoreName>-<entry>`, `harness-<id:N>`). `file`, `keyvault` and `secretsmanager` are unchanged.
- **The protocol:** none. `gcp` sends `holds_keys` (protocol `1.7`) as `azure` and `aws` do; its location's scope is
  `gcp/<project number>/<region>` (ADR-0065's rule, added to `catalogue-and-preflight.md` and the vectors).
- **The launcher contract:** none. `gcp` uses `2.4` as rewritten by ADR-0056 (`install-key`, `--store-key-sealed`)
  and `--key -` for the connection key, which `2.4` keeps.
- **The command line and exit codes:** the `gcp` variant's are the host's, as `aws`'s; no `install`.
- **The build:** `CloudSdks.Clouds` gains `gcp` (`Google.Cloud.`); `azure` and `aws` gain a check that they carry no
  `Google.Cloud.*`, as they already do for each other.
- **Packages and images:** `ghcr.io/cogitosystems/supervisor-gcp`, released by the releases repository as the others
  (#12).

## Requirements

### Functional

- **R1 — The variant.** `src/Cogito.Supervisor.Gcp`, an `Exe` named `cogito-supervisor`, declares
  `<SupervisorVariant>gcp</SupervisorVariant>`, `<SupervisorClouds>gcp</SupervisorClouds>` and
  `<SupervisorContainer>true</SupervisorContainer>`, and runs `SupervisorProgram.Run(args, GcpRegistration.Instance,
  Console.Out)`. It has no `install`.
- **R2 — Options.** `Gcp:Project` (a project id: 6 to 30 lower-case letters, digits and hyphens, starting with a
  letter) is required; every environment lists at least one size (ADR-0034); `Store` is `secretmanager`.
  `GcpRegistration.Validate` refuses anything else with a `ProviderOptionsException` naming the setting or environment
  and what to write: exit 1. `MachineBound` is false; `HoldsKeys` is true.
- **R3 — Sizes.** `TypesAsync(region)` answers each machine type offered in at least one `UP` zone of the region
  (`machineTypes.aggregatedList`, filtered to the region's zones), not shared-core-deprecated, as
  `ProviderType(name, SizeSpecification(vcpu, memoryMib, 64, null, "x64"|"arm64", "linux"))`, and keeps the zones
  offering each. Read at most once a day per region; an unknown region answers none.
- **R4 — The VM.** A harness's VM is found across the region's zones by the label `cogito-harness=<id:N>` and the name
  `harness-<id:N>` (`instances.aggregatedList`, filtered to the region). A VM named `harness-<id:N>` without the label is
  refused: *"harness-<id> in <region> is not this harness's VM: nothing was done."* Its region is the environment's
  (ADR-0064's location turned back into its region); its type `CatalogueComposer.TypeOf(…)`; an environment or size not
  declared fails the action, saying which.
- **R5 — Making it** (ADR-0070, ADR-0072). A deploy that finds no VM ensures the region's router and NAT (R6), then
  makes the VM in the first of R3's zones for the type, trying the next on a capacity refusal (ADR-0072), never outside
  the region: Debian 13 from `debian-cloud`'s family for the architecture (`debian-13`, `debian-13-arm64`); a
  `pd-balanced` boot disk of 64 GiB, auto-deleted; Shielded VM with vTPM and integrity monitoring, Secure Boot off,
  where the image and type support it; the region's `cogito` subnet; no access config (no external address); no
  service account; the network tag `cogito-harness`; the label `cogito-harness=<id:N>` on the VM and its disk; metadata
  `enable-oslogin=TRUE` and `user-data` (R8). It reports `provisioning` with the reference
  `harness-<id:N> (<zone>, <type>, TPM|no TPM)`.
- **R6 — The network** (ADR-0070). For the region, the router `cogito-<region>` on the VPC `cogito`, with the NAT
  `cogito-<region>` (automatic addresses, all subnets): found by name, made when missing, never deleted. The VPC and
  the SSH rule are the template's; a VPC `cogito` that doesn't exist fails the action, naming the template.
- **R7 — The launcher** (`SshLauncher : ILauncher`, ADR-0068). Each call is one SSH session to the VM's internal
  address, port 22, as the OS Login user of the supervisor's service account, its host key checked against the VM's
  guest attributes (`hostkeys/ssh-ed25519`), running `sudo /usr/local/sbin/cogito-gateway-setup <arguments>`, standard
  input the call's (or none), bounded by the call's timeout. Arguments are checked as `aws`'s are (letters, digits,
  `-._/:`). `CarriesSecretInput` is `true`. A host key that doesn't match, or none published, refuses the call before
  logging in: *"harness-<id>'s host key is not the one Compute Engine publishes: nothing was sent."*
- **R8 — Bootstrap.** `MachineBootstrap.Render` (was `CloudInit.Render`) with no steps before the bundle's, as the
  metadata key `startup-script`, no `user-data` set (ADR-0089, feature 0080, 2026-12-15): the bundle for the VM's
  runtime identifier fetched with retries, its SHA-256 checked, Setup placed as the launcher. It holds no credential.
- **R9 — Ready.** After making or starting a VM, wait up to 10 minutes for its host key in guest attributes and an SSH
  login, then `MachineBootstrap.ReadyScript` (up to 15 minutes), which waits for `/var/lib/cogito/bootstrap` and passes
  only `done` (ADR-0089, feature 0080, 2026-12-15; it ran `cloud-init status --wait`, which Debian's GCP images don't
  carry). A VM never reachable when just made, or a bootstrap that failed where Setup's `status` holds nothing of the
  harness, deletes the VM and fails the action, saying the next attempt makes it again.
- **R10 — OS Login.** At start, and before the key's lifetime (1 hour) runs out, the supervisor makes an Ed25519 key
  pair in memory and registers it to its service account (`users.importSshPublicKey`, `expirationTimeUsec`), and reads
  its POSIX user name from the login profile. Keys it registered before are left to expire. It never stores a private
  key.
- **R11 — Bundles.** `VmBundles` over `GcpScripts : IMachineScripts`, R7's channel, as root.
- **R12 — Acting.** Deploy, update, restart, stop and start run `SetupActions` over R7 and R11, wrapped by R13. An action
  other than deploy that finds no VM fails, saying there is none. Actions for different harnesses run at once; actions
  and machine reads on one VM take its lock.
- **R13 — Power** (ADR-0036). An action that leaves the harness stopped stops the VM after Setup has stopped the
  gateway (`instances.stop`, waiting for `TERMINATED`). Any other action starts a VM it finds stopped (in its zone,
  ADR-0072), and waits (R9), before Setup. A start refused for capacity fails the action, to be tried again later.
- **R14 — Keys** (ADR-0047 step 1, ADR-0056, ADR-0059). Under `custody: supervisor`, a deploy, before the VM, makes or
  keeps `harness-<id:N>` in the store's project (`SecretManagerHarnessKeys`: kept, never overwritten; otherwise 32
  random bytes, base64, labelled `cogito-harness=<id:N>`). At `install` it is read and sealed (`--store-key-sealed`).
  The connection key goes as `--key -` on R7's standard input. Neither is logged.
- **R15 — Removing.** With no VM and no key to delete: `gone`. Otherwise `removing`; delete the VM whatever `KeepData`
  says, waiting for it to be gone; delete the key as ADR-0059 says; `gone`. The router and NAT stay.
- **R16 — Machines** (ADR-0043, ADR-0044). `GcpProvider` is an `IMachineProvider`: its machines are the project's VMs
  labelled `cogito-harness`, in the catalogue's regions, read only when `RUNNING`. `reboot` runs `systemctl reboot`
  over R7 and waits for a login again (up to 10 minutes), then reads the machine.
- **R17 — Preflight**, each within 10 s and changing nothing: `gcp-identity` (the metadata server's service account,
  and the project's number from Resource Manager), `gcp-permissions` (`projects.testIamPermissions` over Design's
  permissions, naming those missing), `gcp-regions` (each environment is a Compute Engine region), `gcp-sizes` (each
  listed type is offered in an `UP` zone of its region), `gcp-quota` (the series' quota or the region's `CPUS`, and the
  project's `CPUS_ALL_REGIONS`, leave room for one more VM of each listed type; added after the feature by feature
  0075, ADR-0088), `gcp-oslogin` (the login profile is readable).
- **R18 — The store** (ADR-0053's twin). `Cogito.Supervisor.Secrets.Gcp`: `SecretManagerStoreKind` (`secretmanager`;
  `StoreUri` `https://secretmanager.googleapis.com/`; the project `Gcp:Project`) and `SecretManagerSecretsStore`, each
  entry the secret `<StoreName>-<entry>` (automatic replication), read at start and written through as a new version,
  older versions destroyed. `GcpRegistration.Stores` gives it to the host.
- **R19 — The location** (ADR-0065). `gcp/<project number>/<region>`, the number read once at start; added to
  `protocol/catalogue-and-preflight.md` and `protocol/vectors/locations.json`.
- **R20 — The template** (ADR-0069 to ADR-0071). `deploy/gcp/`: `main.tf`, `variables.tf`, `README.md`,
  `appsettings.json`. It enables the APIs (Compute, OS Login, Secret Manager, Cloud Run, Resource Manager, IAM); makes
  the service account `cogito-supervisor` and grants it, on the project, `roles/compute.instanceAdmin.v1`,
  `roles/compute.networkAdmin` (routers and NAT), `roles/compute.osAdminLogin`, `roles/secretmanager.admin`,
  `roles/iam.serviceAccountUser` on itself, and `roles/browser` (the project's number); makes the auto-mode VPC
  `cogito`, the SSH rule (`cogito-supervisor` → `cogito-harness`, TCP 22), and its region's router and NAT; the secrets
  `cogito-supervisor-settings` (from `appsettings.json`) and the connection key's; and the worker pool (ADR-0071). The
  connection key is a variable marked `sensitive`, written to the store's secret, never to the settings.

### Non-functional

- **Reliability** — GCP's `429`, `5xx`, quota, a stockout in every zone, or a timeout fail the action with GCP's message
  and the platform tries again later. An SSH connection dropped mid-call fails the action; `SetupActions` decides the
  next attempt from Setup's `status`, so a retried `install` is safe. A supervisor restarted mid-action registers a new
  login key and finds its VMs by label.
- **Security** — No SSH private key, connection key or store key at rest outside Secret Manager; the store key reaches
  the VM only sealed to it. IAM confines the supervisor to its project (ADR-0069); the firewall admits port 22 only
  from the supervisor's tag, and no VM has an external address. A host key mismatch sends nothing. VMs have no service
  account, so nothing on them can call GCP. Metadata holds no secret.
- **Observability** — Information: each action's phases, the VM's zone and type, a zone refused and the next tried, the
  region's router or NAT made. Debug: each SSH call's target, VM, exit code and duration. Warning: a bootstrap failed
  where something is installed; a login key registered late. Never: a key, the settings.

## Acceptance Criteria

```gherkin
Feature: The gcp provider

  Background:
    Given a gcp supervisor of the project "cogito-test" with the environment europe-west6 offering "e2-standard-2"

  # R2
  Scenario: The project is required
    Given no setting Gcp:Project
    When the supervisor starts
    Then it exits with code 1 saying "Gcp:Project is not set"

  Scenario: Another cloud's store is refused
    Given Store is "secretsmanager"
    When the supervisor starts
    Then it exits with code 1 naming Store=secretmanager

  # R4, R5, R7, R8, R9, R14
  Scenario: A deploy makes a private VM and installs the harness
    Given harness 42 under supervisor custody and no VM for it
    When the platform assigns deploy to harness 42
    Then a VM "harness-42" is made in europe-west6-a with no external address, the tag cogito-harness and the label cogito-harness=42
    And the secret "harness-42" is made before the VM
    And Setup's install is given the connection key on standard input and the store key sealed
    And the work reports provisioning with "harness-42 (europe-west6-a, e2-standard-2, TPM)"

  # R5, ADR-0072
  Scenario: A zone out of capacity is passed over within the region
    Given europe-west6-a refuses with ZONE_RESOURCE_POOL_EXHAUSTED
    When the platform assigns deploy to harness 42
    Then the VM is made in europe-west6-b
    And the work log names europe-west6-a's refusal

  Scenario: A region out of capacity is never left
    Given every zone of europe-west6 refuses with ZONE_RESOURCE_POOL_EXHAUSTED
    When the platform assigns deploy to harness 42
    Then the work fails naming each zone and its refusal
    And no VM is made in any other region

  Scenario: A quota refusal is not tried in another zone
    Given europe-west6-a refuses with QUOTA_EXCEEDED
    When the platform assigns deploy to harness 42
    Then the work fails with GCP's message
    And no other zone is tried

  # R4
  Scenario: A VM of the harness's name it didn't make is refused
    Given a VM "harness-42" in europe-west6 without the label cogito-harness
    When the platform assigns deploy to harness 42
    Then the work fails saying "harness-42 in europe-west6 is not this harness's VM: nothing was done."
    And the VM is not touched

  # R7
  Scenario: A host key that isn't the one published is refused
    Given harness 42's VM answers SSH with a host key other than its guest attributes'
    When the platform assigns update to harness 42
    Then nothing is sent to the VM
    And the work fails saying the host key is not the one Compute Engine publishes

  Scenario: An argument the shell would read otherwise is refused
    When the launcher is called with the argument "a b"
    Then nothing is sent

  # R9
  Scenario: A VM whose bootstrap failed with nothing installed is made again next time
    Given a VM just made whose bootstrap failed and whose Setup status holds nothing
    When the deploy waits for it
    Then the VM is deleted and the work fails saying the next attempt makes it again

  # R10
  Scenario: The login key is renewed before it expires
    Given the supervisor registered its login key 55 minutes ago
    When it next calls a VM
    Then it has registered a new key with a lifetime of one hour
    And no private key was written anywhere

  # R13
  Scenario: Stopping a harness stops its VM
    When the platform assigns stop to harness 42
    Then Setup's stop runs, then the VM is stopped

  Scenario: Starting a stopped VM in a zone out of capacity
    Given harness 42's VM is stopped in europe-west6-a and that zone is out of capacity
    When the platform assigns start to harness 42
    Then the work fails with GCP's message
    And the VM is not made again elsewhere

  # R15
  Scenario: Removing a harness deletes its VM and leaves the network
    When the platform assigns remove to harness 42
    Then the VM is deleted, the key is handled as ADR-0059 says, and the work reports gone
    And the router and NAT cogito-europe-west6 remain

  Scenario: Removing a harness that has nothing
    Given no VM and no key for harness 42
    When the platform assigns remove to harness 42
    Then the work reports gone

  # R6
  Scenario: A region's first deploy makes its router and NAT
    Given no router cogito-europe-west6
    When the platform assigns deploy to harness 42
    Then the router and NAT cogito-europe-west6 are made, then the VM

  Scenario: A project without the template's VPC
    Given no VPC "cogito"
    When the platform assigns deploy to harness 42
    Then the work fails saying the template makes the VPC cogito

  # R16
  Scenario: Rebooting a machine
    When the platform assigns reboot to harness 42's machine
    Then "systemctl reboot" runs over SSH, the supervisor waits for a login again, and reports the machine

  # R17
  Scenario: A missing permission fails preflight
    Given the service account lacks compute.routers.create
    When the supervisor runs preflight
    Then gcp-permissions fails naming compute.routers.create

  Scenario: A size no zone offers fails preflight
    Given europe-west6 lists "c4a-standard-2", offered in none of its zones
    When the supervisor runs preflight
    Then gcp-sizes fails naming the type and the region

  # R18
  Scenario: The store survives a restart
    Given a gcp supervisor that has enrolled
    When its instance is replaced
    Then the new instance reads its identity and connection from Secret Manager and reconnects

  # R19
  Scenario: The location is the project's and the region's
    Given the project's number is 123456789012
    Then europe-west6's location is the HMAC of "gcp/123456789012/europe-west6" as ADR-0065 has it
```

## Scope Boundaries

- **An operator's own subnet or a Shared VPC** (`Gcp:Subnets`): #53, provisional, as `aws`'s #34 (D3).
- **A regional Secret Manager store**, for data residency of the store itself: later, if asked; the store is global with
  automatic replication.
- **IAP, or a supervisor outside the VPC**: not offered (ADR-0068).
- **GPUs, Spot VMs, reservations, sole tenancy**: not offered.
- **Secure Boot**: off, as on `aws` (ADR-0058).
- **Falling back to another region**: never (ADR-0072).
- **The SSH launcher as a provider-neutral library**: it stays in `Providers.Gcp` until a second user (D4).
- **Changes to cogito2**: none (Cross-Repository Work).

## Design

### Projects

| Project | Holds |
|---|---|
| `src/Cogito.Supervisor.Providers.Gcp` | `GcpRegistration`, `GcpOptions`, `IGcpCloud`, `GoogleGcpCloud`, `GcpProvider`, `GcpSizes`, `GcpZones`, `GcpPreflight`, `SshLauncher`, `GcpScripts`, `OsLoginKeys`, `SecretManagerHarnessKeys` |
| `src/Cogito.Supervisor.Secrets.Gcp` | `SecretManagerStoreKind`, `SecretManagerSecretsStore` |
| `src/Cogito.Supervisor.Gcp` | the variant (R1) |
| `tests/Cogito.Supervisor.Providers.Gcp.Tests` | `FakeGcpCloud`, `FakeSsh`, and a test per class |
| `deploy/gcp/` | the template (R20) |

### `IGcpCloud` — the seam the provider is tested at

```csharp
internal interface IGcpCloud
{
    Task<string> ProjectNumberAsync(CancellationToken ct);                       // R17, R19
    Task<IReadOnlyList<GcpZone>> ZonesAsync(string region, CancellationToken ct); // name, UP or not
    Task<IReadOnlyList<GcpType>> TypesAsync(string region, CancellationToken ct); // R3: type, its zones
    Task<HarnessVm?> FindAsync(string region, string harness, CancellationToken ct); // R4
    Task<IReadOnlyList<HarnessVm>> ListAsync(IReadOnlyList<string> regions, CancellationToken ct); // R16
    Task<bool> NetworkExistsAsync(CancellationToken ct);                         // R6: the VPC cogito
    Task EnsureNatAsync(string region, CancellationToken ct);                    // R6
    Task<HarnessVm> CreateAsync(VmRequest request, string zone, CancellationToken ct); // throws ZoneCapacityException on a stockout
    Task StartAsync(HarnessVm vm, CancellationToken ct);
    Task StopAsync(HarnessVm vm, CancellationToken ct);
    Task DeleteAsync(HarnessVm vm, CancellationToken ct);                        // one already gone is not an error
    Task<string?> HostKeyAsync(HarnessVm vm, CancellationToken ct);              // guest attributes hostkeys/ssh-ed25519
    Task<OsLoginUser> RegisterLoginKeyAsync(string publicKey, TimeSpan lifetime, CancellationToken ct); // R10
    Task<IReadOnlyList<string>> MissingPermissionsAsync(IReadOnlyList<string> permissions, CancellationToken ct);
    // Harness keys (R14), in the project
    Task<string?> ReadSecretAsync(string name, CancellationToken ct);
    Task CreateSecretAsync(string name, string value, IReadOnlyDictionary<string, string> labels, CancellationToken ct);
    Task<bool> DeleteSecretAsync(string name, CancellationToken ct);
}

internal sealed record HarnessVm(string Name, string Zone, string? Harness, string Type, string Architecture,
    string? InternalAddress, bool Tpm, VmState State);   // Region => Zone's prefix
internal sealed record VmRequest(string Harness, string Region, string Type, string Architecture, string UserData);
internal sealed record GcpType(ProviderType Type, IReadOnlyList<string> Zones);
internal sealed record OsLoginUser(string Username, DateTimeOffset Expires);
```

`ISshClient` (`RunAsync(host, hostKey, user, privateKey, command, stdin, timeout)`) is the second seam: SSH.NET behind
it, `FakeSsh` in tests. `SshLauncher` and `GcpScripts` take `IGcpCloud`, `ISshClient` and `OsLoginKeys`.

### `GcpZones` (ADR-0072)

`CreateAsync` over `type.Zones ∩ UP zones`, in name order; on `ZoneCapacityException` log the zone and try the next;
any other exception propagates; when all refuse, `WorkFailedException` naming each zone and its message. No region but
the request's is ever read.

### The permissions `gcp-permissions` tests

`compute.instances.{create,get,list,start,stop,delete,setMetadata,setLabels}`, `compute.disks.create`,
`compute.subnetworks.use`, `compute.routers.{create,get,update}`, `compute.networks.get`, `compute.zones.list`,
`compute.machineTypes.list`, `compute.images.useReadOnly` (on `debian-cloud`, through `images.getFromFamily`),
`compute.instances.osAdminLogin`, `secretmanager.secrets.{create,get,delete}`, `secretmanager.versions.{add,access,destroy}`.

### `deploy/gcp/appsettings.json` (example)

```json
{
  "Gcp": { "Project": "my-cogito-harnesses" },
  "Store": "secretmanager",
  "StoreUri": "https://secretmanager.googleapis.com/",
  "StoreName": "supervisor",
  "Catalogue": {
    "Environments": [
      { "Region": "europe-west6", "Name": "Zurich", "Sizes": [ { "Type": "e2-standard-2" }, { "Type": "e2-standard-4" } ] }
    ]
  }
}
```

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| Nothing new for `gcp`: the platform stores a kind it is told, and Setup is reached only through launcher `2.4` | — | — |
| Setup opens keys sealed to its machine (launcher `2.4`), which `gcp`'s store key needs | cogitosystems/cogito2#285 | Open; blocks Procedure G, not sessions 1–2 |
| A harness version's runtime and sandbox on Debian 13 | cogitosystems/cogito2#287 | Open; blocks Procedure G |

## Implementation Plan

Three sessions, as `aws`'s: the break falls where the work stops being testable without a cloud. Each step leaves
`./build.sh default` green and is committed (`#51 …`).

### Session 1 — the store, the SSH launcher and the provider's skeleton (R1–R3, R7, R10, R11, R17–R19)

1. **The store (R18).** `Cogito.Supervisor.Secrets.Gcp`, tested against a fake `SecretManagerServiceClient`.
2. **Skeleton (R2, R3, R17, R19).** `GcpOptions`, `GcpRegistration`, `IGcpCloud`, `GcpSizes`, `GcpPreflight`,
   `FakeGcpCloud`; the location's scope and vectors; projects in `Supervisors.slnx`.
3. **SSH (R7, R10, R11).** `ISshClient` over SSH.NET, `OsLoginKeys`, `SshLauncher`, `GcpScripts`; `FakeSsh`; and one
   integration test of `ISshClient` against a container running `sshd` (Testcontainers), host key pinned and refused.
4. **The variant and build (R1).** `src/Cogito.Supervisor.Gcp`; `CloudSdks.Clouds` gains `gcp`;
   `./build.sh archive smoke image --variant src/Cogito.Supervisor.Gcp`.

### Session 2 — the provider (R4–R6, R8, R9, R12–R16)

1. `GcpZones`; `GcpProvider`'s actions, `SecretManagerHarnessKeys`, machines; the Gherkin above as Unit tests over
   the fakes.
2. `GoogleGcpCloud`: built, not run; its proof is session 3.
3. Docs: `README.md` (projects, the variant), `docs/product/UbiquitousLanguage.md` (*Provider*, *Store*).

### Session 3 — the template, and GCP for real (R20, Procedure G)

1. `deploy/gcp/`: `main.tf`, `variables.tf`, `appsettings.json`, `README.md`; `terraform validate` clean.
2. **Procedure G** in a test project against staging, with a harness release whose Setup speaks launcher `2.4` as
   rewritten: deploy the template; enrol; deploy, stop, start, update, reboot and remove a harness; force a zone
   refusal (a type offered in one zone only, its quota at zero there) and see the next zone used; deploy a second
   revision of the worker pool and record whether two instances overlap (ADR-0071). Fix what it finds.
3. Record the results here, and mark the spec Complete.

## Testing Strategy

| Requirement | Layer | Automated |
|---|---|---|
| R1 (variant, build check) | End to end (`archive`, `smoke`, `image`) | Yes |
| R2 (options) | Unit (`GcpRegistrationTests`) | Yes |
| R3 (sizes) | Unit (`GcpSizesTests`) | Yes |
| R4–R6, R9, R12–R16 (actions, zones, machines) | Unit (`GcpProviderTests`, `GcpZonesTests`, over `FakeGcpCloud`, `FakeSsh`) | Yes |
| R7, R10 (launcher, login keys) | Unit (`SshLauncherTests`, `OsLoginKeysTests`); Integration (`SshClientTests`, `sshd` in a container) | Yes |
| R8 (bootstrap) | Unit (`CloudInit` with no steps) | Yes |
| R11 (bundles) | Unit (`VmBundles` over `GcpScripts`) | Yes |
| R17 (preflight) | Unit (`GcpPreflightTests`) | Yes |
| R18 (store) | Unit (`SecretManagerSecretsStoreTests`) | Yes |
| R19 (location) | Unit (protocol vectors) | Yes |
| R20 and `GoogleGcpCloud` | End to end, in GCP (Procedure G) | Manual |

## Non-Development Tasks

| Task | Owner |
|---|---|
| A test GCP project with billing, for Procedure G | Owner |
| `ghcr.io/cogitosystems/supervisor-gcp` added to the releases repository's matrix (#12) | Owner |
| The provisional issue for an operator's subnet (D3): #53 | Done |

## Open Questions

- Whether a new worker pool revision overlaps the old instance, and for how long (ADR-0071): Procedure G records it.

## Definition of Ready

| Item | Status |
|---|---|
| Narrative | Met |
| Independent | Met: cogitosystems/cogito2#285 and #287 block only Procedure G, as they do `aws`'s |
| Single session | Deferred: three sessions, as `azure`'s and `aws`'s (D4, the owner's call) |
| Negotiable | Met |
| Testable | Met: automated, and Procedure G |
| Gherkin | Met |
| Acceptance signals | Met |
| Test layers | Met |
| Out of scope | Met |
| Design committed | Met |
| Cross-repository work | Met: none new |
| Compatibility | Met |
| Nothing unpublishable | Met |
| Private dependencies | Met: none added (`Google.Cloud.*` Apache-2.0, SSH.NET MIT) |
| ADRs | Met: ADR-0068 to ADR-0072 |
| Secrets | Met: Secret Manager; no SSH key stored; store key sealed |
| Access | Met: IAM to the project; port 22 from the supervisor's tag; host keys pinned |
| Observability | Met |
| Failure modes | Met |
| Non-development tasks | Met |

## References

- Features 0009, 0010; ADR-0031 to ADR-0036, ADR-0043, ADR-0044, ADR-0053, ADR-0055 to ADR-0060, ADR-0063 to ADR-0065.
- Google Cloud: [Shielded VM](https://docs.cloud.google.com/compute/shielded-vm/docs/shielded-vm),
  [Cloud Run worker pools](https://docs.cloud.google.com/run/docs/deploy-worker-pools),
  [Direct VPC egress](https://docs.cloud.google.com/run/docs/configuring/vpc-direct-vpc),
  [VM Manager patch jobs](https://cloud.google.com/compute/vm-manager/docs/patch/create-patch-job).

## Implementation Notes

**Session 1: done (2026-12-09).** R1 to R3, R7, R10, R11 and R17 to R19 are implemented and tested.

**Session 2: done (2026-12-09).** R4 to R6, R8, R9 and R12 to R16 are implemented and tested against fakes
(`FakeGcpCloud`, and `FakeSsh`, whose fake Setup takes the connection key on standard input and opens a store key
sealed to a real P-256 install key). `SshNetClient` is tested against a real `sshd` in a container: a login with a key
made in memory, standard input, exit codes, a timeout, and a host key other than the one given refused with nothing
run. `GoogleGcpCloud` is built and has never run. All four variants archive; the `gcp` archive, run in Debian 13 with no
settings, exits 1 (`Gcp:Project is not set`), and with settings but no credentials exits 2, naming Application Default
Credentials. `smoke` and `image` weren't run (they need Linux).

**Session 3, step 1: done (2026-12-09).** `deploy/gcp/` is written and `terraform validate` (hashicorp/google 7.x)
passes it. Procedure G remains, and needs the test project, staging, and a Setup at launcher `2.4` as rewritten
(cogitosystems/cogito2#285, #287). The spec stays Ready until it is recorded.

Where the build departs from *Design*:

- **A store kind is bound to its setting.** `SecretsStoreKind.Open(uri, storeName)` is given no configuration, and
  Secret Manager's one address names no project. `SecretsStoreKind.For(configuration)` (default: itself) is new, and
  `StoreOptions.Resolve` calls it before it checks the address. `SecretManagerStoreKind.For` binds `Gcp:Project`.
- **The store's seam is `ISecretManager`**, a few methods over `SecretManagerServiceClient` (`GoogleSecretManager`), not
  a fake of the client, whose paged lists are awkward to fake. `GoogleGcpCloud` keeps harness keys through the same
  class. A write adds a version and destroys every other enabled or disabled one.
- **`enable-guest-attributes=TRUE`** is in every VM's metadata beside `enable-oslogin`: the guest agent publishes host
  keys only where guest attributes are enabled.
- **The disk is `hyperdisk-balanced` for the families that take only Hyperdisk** (`c4`, `c4a`, `c4d`, `n4`, `n4a`,
  `n4d`, `m4`, `x4`, `h4d`), `pd-balanced` otherwise. A `pd-balanced` disk can't be attached to them.
- **TPM** is decided by the image: Shielded VM's vTPM when Debian's image is `UEFI_COMPATIBLE` (both families are).
  No machine type is checked.
- **The login key is registered at first use**, not at start, and renewed in its last 10 minutes of the hour. A
  supervisor that acts on nothing registers nothing. `gcp-oslogin` reads the login profile and registers no key.
- **The host-key check** offers only `ssh-ed25519` as the host key algorithm, so the key a VM presents is the kind its
  guest attributes publish, and compares the bytes. A mismatch is `HostKeyRefusedException` from `ISshClient`, which
  `GcpSsh` turns into the work's failure and logs as a warning. A login wait doesn't wait one out.
- **The launcher runs `sudo -n`**, so that a missing OS Login admin role is refused at once (`sudo:`), not left
  prompting. A script runs as `sudo -n /bin/sh -s`, given on standard input after its `export` lines.
- **A reboot** reads `/proc/sys/kernel/random/boot_id` before and waits for a login in a different boot, so that a
  login just before the machine goes down isn't taken for its return.
- **A zone's quota is not tried elsewhere.** D7 (b) says "a stockout or a zone's quota"; ADR-0072 and the Gherkin say
  only capacity refusals (`ZONE_RESOURCE_POOL_EXHAUSTED`, `…_WITH_DETAILS`) move on. The build follows ADR-0072.
- **Removing a key deletes it at once**: Secret Manager has no recovery window, unlike Secrets Manager's 30 days.
- **`gcp-permissions`** tests the project-level permissions in `GcpPreflight.Needed`, which adds to Design's list
  `compute.instances.setTags`, `compute.instances.getGuestAttributes`, `compute.regions.list`,
  `resourcemanager.projects.get`, and the list permissions the store uses. `compute.images.useReadOnly` on
  `debian-cloud` is left out: it isn't the project's to grant.
- **The integration test drives `docker`**, as the image tests do, not Testcontainers, so no package is added for it.

Where the template departs from R20:

- **Cloud Run can't pull from `ghcr.io`**: only from Artifact Registry and Docker Hub. The template makes an Artifact
  Registry remote repository, `ghcr`, of `https://ghcr.io`, and runs the image through it.
- **`Gcp:Project` and the store are the worker pool's environment**, set from the template's variables. So
  `appsettings.json` holds only the catalogue, and can't name another project than the one deployed to.
- **The worker pool has 1 vCPU, not 0.5**: whether a worker pool takes less than one is for Procedure G to find.
- **The connection key is the worker pool's plain environment variable** `Connection__InitialKey`, not a secret
  (owner, 2026-12-09), as on `aws` and `azure` (feature 0010, session 3): it enrols once and is spent once the
  supervisor has connected (ADR-0023).
- **`store_name` can't be `cogito` or `cogito-supervisor`**, whose entries the template's own secrets would be.

**What a failed VM wrote is read before it fails (#44, 2026-12-14).** When a VM can't be logged in to, the provider
reads its first serial port's output (`instances.getSerialPortOutput`, the last 1 MB, of which the last 64 KB is kept;
`gcp-permissions` checks `compute.instances.getSerialPortOutput`, which `roles/compute.instanceAdmin.v1` includes). When
a bootstrap fails or runs out of time, it runs `tail -n 200 /var/log/cogito/bootstrap.log` over SSH before the VM is
deleted (`/var/log/cloud-init-output.log` until ADR-0089, 2026-12-15). Either is logged in full at Warning, with the
bootstrap's status, and the failure ends with as many of its last lines as fit within 500 characters (`MachineOutput`,
shared with `aws` and `azure`). A read that fails is logged, and the failure is as before.
