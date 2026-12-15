# Feature 0009: The azure provider

| Field  | Value |
|--------|-------|
| Status | Ready |
| Issue  | [#9](https://github.com/cogitosystems/supervisors/issues/9) |
| ADRs   | ADR-0030 to ADR-0037; ADR-0009, ADR-0021 to ADR-0024, ADR-0027 |

## Narrative

> As an account that runs its harnesses in its own Azure, and as Cogito serving an Azure environment to its tenants
> In order to have harnesses deployed, updated and removed in Azure without a person
> I want an `azure` provider

## Problem

Planned since cogitosystems/cogito2#164: supervisors serve environments of a provider kind, and `azure` is one of them.
It's wanted both for bring-your-own-cloud and as a Cogito-served target. Nothing exists yet.

## Grounding (2026-12-04, `refine-16` at `424a953`)

- **What a provider is given** (`src/Cogito.Supervisor.Providers`): `ProviderRegistration` (`Kind`, `Switches`,
  `MachineBound`, `Validate`, `Create`), `ProviderContext(Configuration, DataDirectory, Loggers, Catalogue)` (#18,
  ADR-0027), `IHarnessProvider` (six actions, `PreflightAsync`, `TypesAsync(environment)`), `IWorkReporter`
  (`ReportAsync`, `GetConnectionKeyAsync`), `WorkAssignment` (`Harness`, `Epoch`, `Action`, `KeepData`, `Version`,
  `Target`, `Bundles`, `Environment`, `Size`).
- **The decisions every Setup-driven provider shares** are public already: `SetupActions` over `ILauncher` and
  `IBundleSource` (`src/Cogito.Supervisor.Providers/Setup`). `local` uses them with `sudo -n` on its own machine;
  `hetzner` (private, cogito2 feature 0173, cogito2 ADR-0471) with `sudo -n` over SSH. A provider that runs Setup on a
  machine of its own needs only a launcher and a bundle source.
- **The type to deploy** is `CatalogueComposer.TypeOf(context.Catalogue, environment, size, types)` (#18), with
  `types` the provider's own `TypesAsync(environment)`.
- **The key source `keyvault`** is here (`Cogito.Supervisor.Secrets.Azure.KeyVaultStoreKey`), reading through
  `DefaultAzureCredential`: a managed identity in Azure.
- **A container variant** is declared by its project (`SupervisorVariant`, `SupervisorContainer`, ADR-0024), built by
  the one Dockerfile (`build/container/Dockerfile`, feature 0008), pushed to GHCR per tag (ADR-0021), and runs the
  archive's single-file executable (ADR-0022) with `Connection:InitialKey` (ADR-0023). `deploy/container/compose.yaml`
  is the shared worked example; a variant's README adds its own. **`azure` would be the first image this repository
  publishes.**
- **The worked example, `hetzner`** (cogito2 feature 0173; private, cited not copied): a VM per harness, named by and
  labelled with the harness, never acted on without its label; bootstrapped by cloud-init (fetch the assignment's
  bundle, check its SHA-256, place Setup as the launcher, a sudoers rule for a deploy user); then `SetupActions` over
  an SSH launcher with a pinned host key; removed by deleting the machine; several supervisors share an environment,
  each finding a harness's machine from the cloud alone.
- **Azure facts that shape it** (Microsoft Learn, 2026-12-04):
  - *Managed Run Command* (`Microsoft.Compute/virtualMachines/runCommands`) runs a script on a VM through the VM
    agent, over ARM, with no network path from the caller to the VM; parallel runs, a caller-set timeout, a chosen
    `runAsUser`, and `protectedParameters` for secrets. Action Run Command (the older one) runs one at a time, 90
    minutes at most, 4 KiB of output. A run takes about 20 seconds at least. Managed Run Commands are limited to 25 per
    VM. It needs `Microsoft.Compute/virtualMachines/runCommand/write` (*Virtual Machine Contributor*).
  - *Default outbound access* is retired for new virtual networks (API versions after 2026-03-31): their subnets are
    private, so a VM reaches the internet (a bundle's address, the platform) only through a NAT gateway, a public IP of
    its own, or a load balancer's outbound rules.

## Decisions

| # | Question | Decided | ADR |
|---|---|---|---|
| D1 | What a harness runs on in Azure, and how the supervisor reaches it | (a) A VM per harness; its launcher run through managed Run Command (2026-12-04) | ADR-0030 |
| D2 | What the supervisor may touch in Azure | (a) One resource group it is given, Contributor there; VMs named and tagged by harness (2026-12-04) | ADR-0031 |
| D3 | How a harness's VM is networked | (a) A VNet per region made by the supervisor; a public IPv4 per VM, no inbound; an operator's subnet later, provisional (2026-12-04) | ADR-0032 |
| D4 | What #9 delivers | (b) All of it: provider, variant, image and a deployment template (owner, 2026-12-04) | — |
| D5 | Where an Azure supervisor runs, in the template | (a) Container Apps, one replica (2026-12-04); `/data` the container's own since D9 | ADR-0033 |
| D6 | The store key, in the template | (a) A vault of the supervisor's own (2026-12-04); since D9 the vault is the store, so there is no store key | ADR-0033, ADR-0035 |
| D7 | The sizes an environment offers | (a) Listed in the settings, required; Azure says what each is (2026-12-04) | ADR-0034 |
| D8 | How an Azure supervisor is given its `appsettings.json` (the image bakes its own into `/app`) | (b) A Container Apps secret mounted at `/settings`, read as `/settings/appsettings.json` (2026-12-04) | ADR-0033 |
| D9 | Where an Azure supervisor keeps its identity and connection | Its Key Vault, a secret per store entry; no share or storage account (owner, 2026-12-04) | ADR-0035 |
| D10 | How a supervisor is told to use the Key Vault store | (a) A host setting `Store` (`file`, `keyvault`) with `StoreUri` (2026-12-04) | ADR-0035 |
| D11 | What stopping an Azure harness does to its VM | (b) Deallocated; started again by any action that runs it (2026-12-04) | ADR-0036 |
| D12 | Where an Azure supervisor's log goes | (a) A host setting `Log` (`file`, `console`); the image sets `console` (2026-12-04) | ADR-0037 |

### D1 — What a harness runs on, and how the supervisor reaches it

- **(a) A VM per harness, driven by Run Command.** cloud-init bootstraps Setup as the launcher (as `hetzner`); the
  launcher is run through managed Run Command over ARM, the connection key as a protected parameter. No SSH, no
  network path from supervisor to VM, no SSH key or host key to hold. Each launcher call costs ~20 s or more, so a
  deploy takes minutes; Run Command runs with the VM agent's rights, but the script it is given is only the launcher.
- **(b) A VM per harness, driven over SSH on a shared virtual network** (`hetzner`'s shape, cogito2 ADR-0471): fast
  calls, but the supervisor joins the VMs' network, holds an SSH key in Key Vault, pins derived host keys, and this
  repository writes its own SSH launcher (`hetzner`'s is private).
- **(c) A container per harness** (Container Apps or ACI): no VM, but a harness is a bundle Setup installs under
  systemd; there is no harness image, so this is a new way to run harnesses, not a provider.

Recommendation: (a). **Decided (a)**, ADR-0030.

### D2 — What the supervisor may touch in Azure (Principle 6)

A harness's VM comes with a NIC, an OS disk and whatever gives it outbound access. The supervisor's identity needs a
role somewhere to make and delete them; the catalogue's environments are Azure regions, and a resource group can hold
resources of any region.

- **(a) One resource group, given to the supervisor.** An operator makes it, grants the supervisor's identity
  *Contributor* on it alone, and names it (`Azure:ResourceGroup`). Every VM is named `harness-<id:N>` and tagged
  `cogito-harness` and `cogito-environment`; nothing untagged is acted on. The VM is made with its NIC, disk (and
  public IP) set to delete with it, so a removal is one delete. The supervisors of an environment share the group.
- **(b) A resource group per harness, made by the supervisor.** A removal deletes the group, so nothing is ever left
  behind; but the identity needs a role over the whole subscription, so a compromised supervisor reaches everything in
  it.
- **(c) (a), with a custom role** of only the compute and network actions it uses: least privilege, but a role
  definition every operator maintains, and a new action breaks deployments that haven't updated it.

Recommendation: (a). **Decided (a)**, ADR-0031.

### D3 — How a harness's VM is networked

A VM's NIC needs a subnet, and a regional one: a virtual network is in one region. The VM needs outbound HTTPS (its
bundle, the platform, the VM agent's results, ADR-0030) and no inbound at all. New virtual networks have no default
outbound access.

- **(a) The supervisor makes what it needs.** A virtual network per region, on first deploy there, in its group
  (`cogito-<region>`, tagged `cogito-network`, never deleted by it); each VM a Standard public IPv4, which admits no
  inbound traffic unless a security group allows it, and none does. No settings, no fixed cost; about a public IP's
  price per harness, and an address on the internet per VM.
- **(b) The operator gives a subnet per environment** (`Azure:Subnets:<region>`), with outbound of their choosing (a
  NAT gateway, a firewall); VMs have no public address. Fits a landing zone that forbids public IPs, at a setting per
  region and a NAT gateway's fixed price per region.
- **(c) (a) by default, (b) where a subnet is configured** — both, at twice the code and tests.

Recommendation: (a), with (b) as a provisional issue, additive, for when an account needs it.

**Cost** (Azure list prices, pay-as-you-go, approximate; to check against the pricing calculator for a region):

| | Fixed, per region | Per harness | Per GB out |
|---|---|---|---|
| (a) | none (a virtual network is free) | a Standard public IPv4, ~$0.005/h, ~$3.65/month | internet egress only |
| (b) | a NAT gateway, ~$0.045/h, ~$33/month, plus its IP; none if the account's landing zone already has egress | none | internet egress, plus ~$0.045/GB processed by the NAT gateway |
| (c) | as (a) or (b), per region | as (a) or (b) | as (a) or (b) |

(a) is cheaper below about nine harnesses in a region and dearer above it. Either way the VM dominates: a 2-vCPU
burstable VM and its disk are roughly $30–40 a month, so the address is about a tenth of a harness's cost. Traffic is
small: a bundle per deploy and update (tens of MB) and the gateway's connection to the platform.

**Decided (a)**, ADR-0032; (b) to #28, provisional.

### D4 — What #9 delivers (too big?)

The whole of "an `azure` provider" is: the provider (types from Azure's SKUs, the VNet, the VM and its cloud-init,
the Run Command launcher, the VM fetching its bundle, removal, preflight); its variant and image, this repository's
first published one; and a way to stand a supervisor up in Azure (a resource group, an identity and its role, a
container with a persistent data volume, its store key). The provider alone is about `hetzner`'s size, which was one
session.

- **(a) Split: #9 is the provider, its variant and image**, proven against fakes and, by a written manual procedure,
  in a real subscription stood up with `az` commands in the variant's README. **A provisional issue takes the
  deployment template** (Bicep: group, identity, role, Container App, storage).
- **(b) All of it in #9** — one spec, but two sessions' work, and the template's choices (Container Apps or ACI,
  store key `keyvault` or `cogito2`) wait on nothing the provider needs.
- **(c) Split three ways**: the Run Command launcher and bundle source as a piece of their own — smaller sessions, but
  that piece delivers nothing anyone runs.

Recommendation: (a). **Decided (b)**, all in #9 (owner, 2026-12-04). The implementation plan has to fit one session
regardless; the DoR walk checks it, and a plan that doesn't fit is split then, at the plan, not by scope.

### D5 — Where an Azure supervisor runs, in the template

The provider reads Azure through `DefaultAzureCredential`, so it runs anywhere an identity reaches Azure; this is what
the template deploys. It needs one long-running container, a managed identity, and `/data` kept across restarts (its
store and connection; ADR-0023).

- **(a) Azure Container Apps**, Consumption: an environment, an app of one replica (min = max = 1), a user-assigned
  identity, `/data` an Azure Files share mounted into it. An idle, outbound-only app is billed mostly at the idle rate,
  inside the monthly free grant for a small one; restarts and image updates are the platform's.
- **(b) Azure Container Instances**: a container group, restart `Always`, the same identity and share. Fewer resources
  (no environment), but billed for its whole allocation all the time, and updating the image is a redeploy of the
  group.
- **(c) A VM running `deploy/container/compose.yaml`** — the shared worked example as is, but a VM to patch, at a VM's
  price, for a process that mostly waits.

Recommendation: (a). **Decided (a)**, Container Apps (2026-12-04).

### D6 — The store key of an Azure supervisor, in the template

The image's default is `KeySource=cogito2` (feature 0008 D5); the issue names `keyvault`.

- **(a) `keyvault`.** The template makes a Key Vault (RBAC), gives the supervisor's identity *Key Vault Secrets
  Officer* on it alone, and sets `KeySource=keyvault`, `KeySourceUri=https://<vault>.vault.azure.net/secrets/supervisor-store-key`.
  The supervisor makes the secret at its first start (`KeyVaultStoreKey`). Nothing on the share is plaintext; a copy
  of the share without the vault opens nothing. Cost: a vault, cents a month.
- **(b) `cogito2`, the image's default.** No vault; but the supervisor's identity and connection are `identity.json`
  on the Azure Files share, in plaintext (the recorded exception for a weak host), and each start needs the platform.
- **(c) A choice in the template**, `keyvault` by default — a parameter for something the environment already decides
  (Principle 8).

Recommendation: (a). Principle 1, at negligible cost, and Azure has the identity to do it. **Decided (a)**, ADR-0033.

### D7 — The sizes an environment offers

*Where the list comes from:* the supervisor's settings (`appsettings.json`, `Catalogue:Environments`) say which
regions are environments and which VM sizes each offers, by the owner's names, and which is the default; Azure's API
says which sizes the subscription may use in a region, and what each is. An environment may list no sizes, and the
existing rule then offers every type the provider has. This decision is only about that case.

`TypesAsync(region)` answers the VM sizes the subscription may use there (the Resource SKUs API: `virtualMachines`,
not restricted for it, x64 or Arm64). An environment with no sizes configured offers every type as a size, the
smallest the default (cogito2#244's rule, `CatalogueComposer`). A region has hundreds of sizes; the protocol allows
200 sizes per environment (`catalogue.schema.json`), and the smallest (`Standard_B1ls`, 0.5 GiB) can't run a harness.

- **(a) `azure` requires sizes.** `Validate` refuses (exit 1) an environment with no sizes configured, naming it and
  saying to list sizes with their `Type`; preflight fails `azure-sizes` for a configured type the region doesn't
  offer the subscription.
- **(b) A built-in default** when none are configured (say, a few B- and D-series sizes, x64 and Arm64) — works with
  no configuration, but this repository then curates Azure's price list, and it ages.
- **(c) Every size, cut to the 200 smallest** — no configuration, but a catalogue nobody can choose from, whose
  default can't run a harness.

Recommendation: (a). **Decided (a)**, ADR-0034.

### D8 — How an Azure supervisor is given its settings file

The host reads `appsettings.json` (and `appsettings.<Environment>.json`) from beside its executable, `/app` in the
image, where the image bakes the variant's own. Container Apps mounts volumes as folders, so a file can't be laid over
`/app/appsettings.json` without hiding the executable. Bicep can't write a file to a share without a deployment script.

- **(a) A settings file in the data folder.** The host also reads `<data>/appsettings.json` when it is there, after
  its own and before the environment and command line; every variant gets it, compose and `local` too. The operator
  uploads it to the share (`az storage file upload`) after the template runs: two steps, and editing it is a change on
  the share and a restart.
- **(b) A settings file in a mounted folder.** The image reads `/settings/appsettings.json` when it is there (the
  Dockerfile names it; the host reads one optional file a setting names). The template puts the file beside it
  (`deploy/azure/appsettings.json`, `loadTextContent`) into a Container Apps secret mounted at `/settings`: one deploy,
  the settings versioned with the deployment, and a change is a redeploy.
- **(c) An image per deployment** (`FROM supervisor-azure`, `COPY appsettings.json`) — no host change, but every
  account builds and hosts an image.

Recommendation: (b).

**Changed by D9** (no share): (a) has nowhere to put the file, so the choice is (b) or (c), and (b) stands.

### D9 — An Azure supervisor keeps its identity and connection in its Key Vault *(owner, 2026-12-04)*

`/data` held only one thing that must survive a restart: `secrets.dat`, the store of the supervisor's identity key and
saved connection (four entries: `supervisor-private-key`, `supervisor-platform-url`, `-node-id`,
`-enrollment-token`). Its log is files in `/data/logs` (see D12); `identity.json` is `cogito2`'s alone;
`azure` keeps no bundles. The owner's call: keep the entries in the supervisor's own Key Vault and drop the share and
storage account.

- The store is `ISecretsStore` (`Get`, `Set`, `Remove`, `Names`), four short entries whose names are valid Key Vault
  secret names. A `KeyVaultSecretsStore` keeps each as a secret of the vault; no store key is needed, since the vault
  encrypts at rest and the identity's role guards it.
- `/data` stays, as the container's own disk: logs, and the preflight's checks of a data folder. Nothing there needs
  to survive.
- One replica, as before: two would be one supervisor twice.
- *To decide (D10):* how a supervisor is told to use it.

### D10 — How a supervisor is told to keep its store in a Key Vault

Today the store is always `<data>/secrets.dat`, and `KeySource` (required) says where its key comes from
(`SecretStoreComposition.Open`). The image sets `KeySource=cogito2`.

- **(a) A host setting, `Store`**: `file` (the default, as today) or `keyvault`, with `StoreUri` the vault
  (`https://<vault>.vault.azure.net/`); `--store`, `--store-uri` on the command line. With `keyvault`, `KeySource` isn't
  read. Any variant can use it (a fork's, `aws` later with its own); the template sets it. A new compatibility surface:
  two settings, and the secret names in the vault.
- **(b) The variant decides**: `ProviderRegistration` gains a way to open the store, and `azure`'s always opens the
  vault its settings name (`Azure:Vault`). No new host setting, but a new member on the registration seam (ADR-0008),
  and an `azure` supervisor can never keep a file store (say, run outside Azure with compose).
- **(c) `KeySource=keyvault` with `KeySourceUri` naming a vault rather than a secret** means "the store is the vault" —
  no new setting, but one setting with two meanings told apart by the shape of a URI.

Recommendation: (a). **Decided (a)**, ADR-0035.

### D11 — What stopping an Azure harness does to its VM

A stop (and an update or deploy whose target is stopped: a disabled harness) runs Setup's `stop`: the gateway stops and
the VM runs on. A running VM is billed for compute; a *deallocated* one only for its disk and address.

- **(a) Stop the gateway, leave the VM running** — `SetupActions` unchanged, as `local` and `hetzner`; a start is one
  launcher call. A disabled harness costs as much as a running one.
- **(b) Stop the gateway, then deallocate the VM**; a start (or an update or deploy that runs it) starts the VM first,
  waits for its agent, then Setup. A disabled harness costs its disk and address (a few dollars a month), not its
  compute; a start takes a minute or two longer. `azure` wraps `SetupActions`' stop and start with the VM's power.
- **(c) Deallocate only after a while stopped** — cheaper for long stops, but a timer the supervisor keeps, which a
  restarted supervisor loses.

Recommendation: (b). **Decided (b)**, ADR-0036.

### D12 — Where an Azure supervisor's log goes

**Correction to D9's grounding:** the supervisor logs only to files, `<data>/logs/supervisor-<date>.log`
(`SupervisorProgram.cs:127`), never to the console, which is kept for the prompt and `check`. With no share, `/data`
is the container's own disk: the log is lost with the container and Container Apps' log stream shows only the few lines
the program prints.

- **(a) A host setting, `Log`**: `file` (the default, as today) or `console`, which writes the same lines to standard
  output and no file. The image sets `console`; `local` is unchanged. Container Apps collects it (its log stream, Log
  Analytics), and so does `docker compose logs` for any container variant.
- **(b) Console whenever output is redirected** — no setting, but `local` under systemd would then write every line to
  the journal as well as its files, and `check`'s output would mix with the log.
- **(c) Both, always, in the image** (a setting that adds the console) — the files are still written to a disk nobody
  reads.

Recommendation: (a). **Decided (a)**, ADR-0037.

### Smaller choices, made in design (accepted by the owner, 2026-12-04, with #8 changed to daily)

1. **VM image**: Ubuntu 24.04 LTS from Canonical, x64 or Arm64 by the size's architecture; no setting.
2. **OS disk**: Standard SSD, 64 GiB, for every size; the catalogue reports `disk_gib` 64.
3. **Run Command runs as root and runs only the launcher** (`exec /usr/local/sbin/cogito-gateway-setup "$@"`): no
   deploy user, no sudoers rule. A second fixed script has the VM fetch a bundle (`curl`, `sha256sum`) into
   `/var/lib/cogito/bundles/`, deleted once installed, as `hetzner`'s VM does.
4. **One run command per VM, `cogito-setup`**, replaced for each call and deleted after it, so no protected parameter
   outlives its run and the limit of 25 is never near.
5. **Provider settings**: `Azure:Subscription` and `Azure:ResourceGroup`, both required (`Validate`, exit 1).
6. **Preflight**, each within 10 s, changing nothing: `azure-identity` (a token is issued), `azure-group` (the group
   exists and the identity may write VMs there), `azure-regions` (each environment is a region of the subscription),
   `azure-sizes` (ADR-0034).
7. **A bootstrap that failed** on a VM where Setup has nothing installed deletes the VM and fails the action, saying
   the next attempt makes it again (`hetzner`'s rule).
8. **Sizes are read from Azure at most once a day** per region (owner, 2026-12-04).
9. **The settings file** is named by a host setting `SettingsFile`, optional; the image sets
   `/settings/appsettings.json`, read when it is there, after the executable's own and before the environment and
   command line.

### Removal (not a decision: cogito2 ADR-0489 settles it)

A removal deletes the VM, with its disk and address (ADR-0031), whatever `KeepData` says: a cloud machine is never
reused, and the platform's archive before removal (cogito2 ADR-0486) is how a harness's data outlives it, as for
`hetzner`. Whether the platform offers *Archive first* rather than *Keep data* for `azure` is cogito2's (Cross-Repository
Work).

Since feature 0031 (ADR-0047), a removal also takes every grant on the harness's key in the supervisor's vault
(`harness-<id>`) and deletes the key, after the VM and whatever `KeepData` or the harness's custody says; a key or grant
already gone is not an error.

## Acceptance Signals

- An operator runs one `az deployment group create` with `deploy/azure/main.bicep`, a settings file and a connection
  key; within minutes the supervisor shows present in the web app, its catalogue the regions and sizes the settings
  list, each with Azure's vCPUs, memory and architecture.
- Deploying a harness to that environment makes `harness-<id>` in the resource group, and the harness connects and
  runs; the web app shows the VM as the work's reference. Nothing else in the subscription changes.
- Disabling the harness leaves its VM deallocated in the portal; enabling it starts it again and the harness reconnects.
- Removing it leaves no VM, disk, NIC or address behind; the region's network stays.
- Replacing the container (a new revision, a crash) needs nothing: the supervisor comes back as itself, from its vault.
- Its log is in Container Apps' log stream.
- `local`, and a compose deployment of any container variant, behave as before, apart from the image's log going to
  the console.

## Architectural Fit

- **A provider and its variant** (ADR-0009, ADR-0024): `Cogito.Supervisor.Providers.Azure` and `Cogito.Supervisor.Azure`,
  a container variant, the first this repository publishes (ADR-0021). The provider is `SetupActions` (unchanged) over
  a Run Command launcher and a VM-side bundle source (ADR-0030), wrapped by what is `azure`'s own: the VM, its network,
  its power (ADR-0031, ADR-0032, ADR-0036). Its sizes are the catalogue's (ADR-0027, ADR-0034).
- **The host** gains three settings, each defaulting to today's behaviour: `Store` and `StoreUri` (ADR-0035), `Log`
  (ADR-0037), `SettingsFile` (ADR-0033).
- **The secret store** gains `KeyVaultSecretsStore` beside the file store, in `Cogito.Supervisor.Secrets.Azure`
  (ADR-0035).
- **The image** sets `Log=console` and `SettingsFile=/settings/appsettings.json` (ADR-0037, ADR-0033).
- **`deploy/azure/`**: the template, an example settings file and a README (ADR-0033).

## Compatibility

- **Provider kinds:** a new kind, `azure`. The platform takes any kind that is a slug (cogito2's `ProviderKind`) and
  treats one that isn't `local` or `process` as a cloud kind, which `azure` also reports (`machine_bound: false`).
- **The protocol:** unchanged.
- **The store and its key names:** unchanged for `Store=file`, the default: `secrets.dat` and its four entry names. New:
  with `Store=keyvault`, the same four names become secret names in the vault, and are a stored surface from here on.
- **The command line and settings:** additive — `--store`, `--store-uri`, `--log`, and the settings `Store`, `StoreUri`,
  `Log`, `SettingsFile`, each absent meaning today's behaviour. New exit causes use existing codes: a bad `Store`,
  `StoreUri` or `Log`, or a vault that can't be opened, exits 2 (as a store key does); `azure`'s own options exit 1 (as
  any provider's do).
- **Images:** the image's log moves from `/data/logs` to the console (`Log=console`). A compose deployment wanting files
  sets `Log=file`. No image has been published yet (ADR-0021), so no deployment changes under anyone.
- **`local`:** untouched.

## Requirements

### Functional

- **R1 — The variant.** `src/Cogito.Supervisor.Azure`, an `Exe` named `cogito-supervisor`, declares
  `<SupervisorVariant>azure</SupervisorVariant>` and `<SupervisorContainer>true</SupervisorContainer>`, and runs
  `SupervisorProgram.Run(args, AzureRegistration.Instance, Console.Out)`. It has no `install`.
- **R2 — Options.** `Azure:Subscription` (a GUID) and `Azure:ResourceGroup` (a name), both required; and every
  environment in `Catalogue:Environments` lists at least one size (ADR-0034). `AzureRegistration.Validate` refuses
  anything else with a `ProviderOptionsException` naming the setting or the environment and what to write: exit 1.
  `MachineBound` is false.
- **R3 — Sizes.** `TypesAsync(region)` answers each Resource SKU of type `virtualMachines` offered in the region with no
  restriction for the subscription and an architecture of x64 or Arm64, as `ProviderType(name, SizeSpecification(vcpu,
  memoryMib, 64, null, "x64"|"arm64", "linux"))`. Read at most once a day per region; a region Azure doesn't know
  answers none.
- **R4 — The VM.** A harness's VM is `harness-<id:N>` in `Azure:ResourceGroup`, tagged `cogito-harness=<id:N>` and
  `cogito-environment=<region>`. Every action finds it by name; a VM of that name whose `cogito-harness` tag is missing
  or different is refused, the action failing with *"harness-<id> in <group> is not this harness's VM: nothing was
  done."* Its region is the assignment's `Environment`; its size `CatalogueComposer.TypeOf(context.Catalogue,
  environment, size, types)`; an environment or size the catalogue doesn't declare fails the action, saying which.
- **R5 — Making it** (ADR-0032). A deploy that finds no VM ensures the region's network `cogito-<region>` (a
  `10.0.0.0/16` with one subnet `harnesses` `10.0.0.0/20`, tagged `cogito-network=<region>`), then makes, in one
  request, the VM with: a Standard static public IPv4 and a NIC, both named `harness-<id:N>`, and its OS disk (Standard
  SSD, 64 GiB), each `deleteOption: Delete`; Ubuntu 24.04 LTS (Canonical, the x64 or Arm64 image by the size's
  architecture); admin user `cogito`, SSH key only, the public half of a key made and discarded for the request;
  no network security group; the tags; and the user data `CloudInit.Render` gives (R6). It reports `provisioning`
  with the reference `harness-<id:N> (<region>, <size type>)`.
- **R6 — Bootstrap** (ADR-0030). The user data fetches the assignment's bundle for the VM's runtime identifier
  (`linux-x64`, `linux-arm64`; none for it fails the action before anything is made) with retries, checks its SHA-256,
  and places its `setup/Cogito2.Gateway.Setup` as `/usr/local/sbin/cogito-gateway-setup` (root's, `0755`). It holds no
  credential and is never logged.
- **R7 — Ready.** After making or starting a VM, the provider waits up to 10 minutes for its VM agent to report ready,
  then waits for the bootstrap's status file to say `done` (`MachineBootstrap.ReadyScript`, up to 15 minutes; it ran
  `cloud-init status --wait` until ADR-0089, 2026-12-15). A bootstrap that failed where Setup's `status` holds nothing
  of the harness deletes the VM and fails the action, saying the next attempt makes it again; one that failed where
  something is installed is logged at Warning and the action goes on.
- **R8 — The launcher** (`RunCommandLauncher : ILauncher`). Each call puts the run command `cogito-setup` on the VM,
  synchronously, with the script `exec /usr/local/sbin/cogito-gateway-setup $SETUP_ARGS` (the connection key, when
  given, piped from the protected parameter `SETUP_INPUT`), the arguments as the parameter `SETUP_ARGS`, running as
  root, its timeout the call's; reads its exit code and output; and deletes it. A run command that doesn't finish in
  its timeout fails the action. Nothing but the launcher is run, apart from R7's ready script and R9's bundle
  script.
- **R9 — Bundles** (`VmBundles : IBundleSource`). `GetAsync` picks the assignment's bundle for the VM's runtime
  identifier and has the VM fetch it, through a fixed run command, into `/var/lib/cogito/bundles/<sha256>.tar.gz`,
  checking its SHA-256 and using one already there; `InstalledAsync` deletes it.
- **R10 — Acting.** Deploy, update, restart, stop and start run `SetupActions` over R8 and R9 for the harness's VM,
  wrapped by R11. An action other than deploy that finds no VM fails, saying there is none for the harness. Actions for
  different harnesses run at once.
- **R11 — Power** (ADR-0036). An action that leaves the harness stopped (a `stop`; an `update` or `deploy` whose target
  is stopped) deallocates the VM after Setup has stopped the gateway. Any other action starts a VM it finds stopped or
  deallocated, and waits (R7), before Setup. A `stop` that finds the VM deallocated reports `stopped` and is done.
- **R12 — Removing.** With no VM: `gone`. Otherwise it reports `removing`, deletes the VM (its disk, NIC and address
  with it, R5) whatever `KeepData` says, and reports `gone`. The region's network stays.
- **R13 — Preflight**, beside the shared checks, each within 10 s and changing nothing: `azure-identity` (the
  workload identity is issued a management token), `azure-providers` (the subscription is registered for
  `Microsoft.Compute` and `Microsoft.Network`, which the identity can't register itself; added after the feature, when
  a first deployment found neither), `azure-group` (the group exists and the identity's permissions on it
  include writing VMs, NICs, public addresses, virtual networks and run commands), `azure-regions` (each environment is
  a region of the subscription), `azure-sizes` (each listed size is offered in its region, R3), `azure-quota` (the subscription's vCPU quotas,
  its family's and the region's total, leave room for one more VM of each listed size; added after the feature, when a
  first deployment's family quotas were 0).
- **R14 — The Key Vault store** (ADR-0035). `Store` is `file` (default) or `keyvault`; with `keyvault`, `StoreUri`
  (an `https` vault address) is required, `KeySource` and `KeySourceUri` aren't read, and the store is
  `KeyVaultSecretsStore`, read whole at start through `DefaultAzureCredential` and written through on `Set`. A bad
  value, a missing or malformed `StoreUri`, or a vault the identity can't list, read or write stops the supervisor
  before it connects, exit 2, saying which. `check` opens the same store.
- **R15 — The log** (ADR-0037). `Log` is `file` (default) or `console`; `console` writes the same lines to standard
  output and no file. Anything else: exit 2, naming both.
- **R16 — The settings file** (ADR-0033). `SettingsFile`, optional, names a JSON settings file read after
  `appsettings.json` and before the environment and command line; a named file that isn't there is skipped, and one
  that isn't JSON stops the supervisor, exit 2, naming it.
- **R17 — The image.** `build/container/Dockerfile` adds `Log=console` and `SettingsFile=/settings/appsettings.json` to
  its `ENV`. `azure`'s image is pushed by `images-push` per tag, as ADR-0021 says.
- **R18 — The template.** `deploy/azure/main.bicep`, deployed to the supervisor's own resource group, with
  parameters `harnessGroup` (the existing group the provider acts in), `version`, `connectionKey` (secure) and the
  settings `loadTextContent('appsettings.json')`. It makes a user-assigned identity; *Contributor* for it on
  `harnessGroup` (a module scoped there); a Key Vault (RBAC, soft delete) with *Key Vault Secrets Officer* for the
  identity; a Container Apps environment (Consumption) and an app of one replica (min = max = 1) running
  `ghcr.io/cogitosystems/supervisor-azure:<version>` as the identity, with the secrets `settings` (mounted at
  `/settings` as `appsettings.json`) and `initial-key` (as `Connection__InitialKey`), and `Store=keyvault`,
  `StoreUri`, `AZURE_CLIENT_ID`. `deploy/azure/appsettings.json` is an example: `Azure:Subscription`,
  `Azure:ResourceGroup`, and one environment with two sizes.

### Non-functional

- **Reliability** — every action is safe to repeat: the VM is found by name, its power read, and Setup's `status`
  decides the rest. A supervisor that dies mid-action leaves its assignment to expire and be given again; any
  supervisor of the environment carries on (ADR-0031). Azure's `429`, `5xx`, a quota or capacity refusal
  (`SkuNotAvailable`, `QuotaExceeded`), or a timeout fails the action with Azure's message, and the platform tries again
  later. Platform unreachable: as today; running harnesses keep running. A replaced container is the same supervisor
  (R14). A bundle download cut short on the VM fails its SHA-256 check and the action; the next attempt fetches again.
- **Security and access** — the supervisor holds no Azure secret: it reads Azure as its managed identity, with
  *Contributor* on one group and *Key Vault Secrets Officer* on one vault. No VM admits inbound traffic; no SSH key is
  kept. The connection key travels only as a run command's protected parameter, never returned by a read, and the run
  command is deleted after its run. The user data holds no credential. A VM not tagged as the harness's is never acted
  on. An unauthorised identity is refused by Azure (`403`), which `azure-group` reports in preflight and an action
  reports as its failure.
- **Observability** — Information per VM made, started, deallocated and deleted (harness, region, size type), and
  per network made; Warning for a VM refused for its tag and a failed bootstrap; each launcher call at Debug (target and
  exit code, never its input). The work report's `reference` names the VM. With `Log=console`, all of it is in Container
  Apps' log stream.
- **Cost** — per harness: its VM, a 64 GiB Standard SSD and a Standard IPv4 while running; disk and IPv4 only while
  deallocated. Per supervisor: an idle one-replica Container App and a vault. No NAT gateway, storage account or load
  balancer.

## Acceptance Criteria

```gherkin
Feature: The azure provider

  Background:
    Given an azure supervisor with Azure:Subscription and Azure:ResourceGroup "harnesses"
    And Catalogue:Environments lists "westeurope" with "small" (Standard_B2s) and "large" (Standard_D4s_v5, default)

  # R2 — Unit
  Scenario: An environment with no sizes is refused at start
    Given Catalogue:Environments also lists "northeurope" with no sizes
    When the supervisor starts
    Then it exits 1 saying northeurope lists no sizes, and to list the VM sizes it offers, each with its Type

  Scenario: A missing resource group is refused at start
    Given Azure:ResourceGroup is not set
    When "check" runs
    Then it exits 1 naming Azure:ResourceGroup

  # R3 — Unit
  Scenario: Sizes come from Azure, read once a day
    Given Azure offers Standard_B2s (2 vCPU, 4 GiB, x64) and Standard_D4ps_v5 (4 vCPU, 16 GiB, Arm64) in westeurope
    When the catalogue is composed twice within a day
    Then "small" is reported with 2 vCPU, 4096 MiB, 64 GiB disk, x64
    And Azure was asked for westeurope's sizes once

  # R4, R5, R6, R7, R10 — Unit
  Scenario: A first deploy makes the harness's VM and installs its gateway
    Given no VM named harness-<id> and no network in westeurope
    When a deploy of version 1.2.0, size "small", arrives
    Then the network cogito-westeurope is made
    And the VM harness-<id> is made: Standard_B2s, Ubuntu 24.04 x64, a public IPv4, tags cogito-harness=<id> and cogito-environment=westeurope, user data fetching the linux-x64 bundle
    And provisioning is reported with the reference "harness-<id> (westeurope, Standard_B2s)"
    And once its agent is ready and cloud-init is done, Setup's status, install and start run through Run Command
    And the connection key is passed only as the protected parameter of the install
    And started is reported

  Scenario: A deploy given again finds the VM and does nothing new                # Edge — Unit
    Given harness-<id> exists, running, and Setup reports 1.2.0 installed, connected and active
    When the same deploy arrives again
    Then no VM is made, no key is asked for, and started is reported

  Scenario: A deploy whose size is not in the catalogue fails                     # Sad — Unit
    When a deploy names size "huge"
    Then it fails saying westeurope offers no size "huge", and nothing is made

  Scenario: A VM of the harness's name that isn't tagged as its own is never touched   # Sad — Unit
    Given a VM harness-<id> in the group with no cogito-harness tag
    When any action for the harness arrives
    Then it fails saying harness-<id> is not this harness's VM, and nothing is done to it

  Scenario: A bootstrap that failed on an empty VM is undone                      # Sad — Unit
    Given cloud-init reports an error and Setup's status holds nothing of the harness
    When the deploy waits for the VM
    Then the VM is deleted and the deploy fails saying the next attempt makes it again

  Scenario: Azure refuses the size for capacity or quota                          # Sad — Unit
    When Azure answers the VM's creation with SkuNotAvailable
    Then the deploy fails with Azure's message, and nothing is left behind but the region's network

  # R11 — Unit
  Scenario: Stopping a harness deallocates its VM
    Given harness-<id> runs with its gateway active
    When a stop arrives
    Then Setup's stop runs, the VM is deallocated, and stopped is reported

  Scenario: Stopping a harness already deallocated changes nothing                # Edge — Unit
    Given harness-<id> is deallocated
    When a stop arrives
    Then no run command is run, and stopped is reported

  Scenario: Starting a harness starts its VM first
    Given harness-<id> is deallocated
    When a start arrives
    Then the VM is started, its agent awaited, Setup's start run, and started is reported

  Scenario: Updating a disabled harness boots, upgrades and deallocates it       # Edge — Unit
    Given harness-<id> is deallocated at 1.2.0 and its target is stopped
    When an update to 1.3.0 arrives
    Then the VM is started, the 1.3.0 bundle fetched on it and upgraded, the gateway stopped, and the VM deallocated

  # R12 — Unit
  Scenario: Removing a harness deletes its VM and everything made with it
    Given harness-<id> exists
    When a remove with keep_data true arrives
    Then removing is reported, the VM is deleted with its disk, NIC and address, and gone is reported

  Scenario: Removing a harness with no VM is done                                 # Edge — Unit
    Given no VM named harness-<id>
    When a remove arrives
    Then gone is reported and nothing is called but the lookup

  # R10 — Unit
  Scenario: An action on a harness with no VM fails
    Given no VM named harness-<id>
    When a restart arrives
    Then it fails saying there is no VM for the harness

  # R13 — Unit
  Scenario: Preflight reports what the identity can't do
    Given the identity can read the group but not write VMs in it
    When "check" runs
    Then azure-group fails naming the missing permissions, and the other azure checks pass

  Scenario: Preflight finds a listed size Azure doesn't offer
    Given Azure doesn't offer Standard_D4s_v5 to the subscription in westeurope
    When "check" runs
    Then azure-sizes fails naming Standard_D4s_v5 and westeurope

  # R14 — Unit, Integration
  Scenario: A supervisor keeps its identity and connection in its vault
    Given Store=keyvault and StoreUri names an empty vault the identity can write
    When the supervisor starts with Connection:InitialKey
    Then it enrols, and the vault holds supervisor-private-key, supervisor-platform-url, -node-id and -enrollment-token
    And no secrets.dat is written

  Scenario: A replaced container is the same supervisor                           # Edge — Unit
    Given the vault holds a supervisor's identity and connection, and /data is empty
    When the supervisor starts with a spent Connection:InitialKey
    Then it connects with its saved connection, without enrolling

  Scenario: A vault the identity can't read stops the supervisor                  # Sad — Unit
    Given Store=keyvault and a StoreUri the identity has no role on
    When the supervisor starts
    Then it exits 2 saying it can't read the vault, naming it

  Scenario: Store unset keeps the file store                                      # Edge — Unit
    Given no Store setting and KeySource=configuration
    When the supervisor starts
    Then it opens secrets.dat as before

  # R15 — Unit
  Scenario: The log goes to the console
    Given Log=console
    When the supervisor starts
    Then its log lines are on standard output and /data/logs is not made

  Scenario: An unknown log is refused                                             # Sad — Unit
    Given Log=syslog
    When the supervisor starts
    Then it exits 2 saying Log is file or console

  # R16 — Unit
  Scenario: The settings file is read between the executable's and the environment
    Given SettingsFile names a file setting Azure:ResourceGroup "a" and the environment sets Azure__ResourceGroup "b"
    When the supervisor starts
    Then it acts in "b"; without the environment variable, in "a"

  Scenario: A settings file that isn't JSON stops it                              # Sad — Unit
    Given SettingsFile names a file that isn't JSON
    When the supervisor starts
    Then it exits 2 naming the file

  # R1, R17 — Integration
  Scenario: The azure variant is a container variant
    When ./build.sh archive and ./build.sh image --variant src/Cogito.Supervisor.Azure run
    Then supervisor-azure archives and an image are made, the image setting Log=console and SettingsFile

  # R5–R12, R18 — End to end, manual (Procedure A)
  Scenario: A harness is deployed, disabled, enabled and removed in a real subscription
    Given a supervisor deployed by main.bicep and present in the web app
    When a harness is deployed, disabled, enabled and removed
    Then each step is seen in Azure and the web app as Acceptance Signals say
```

## Scope Boundaries

- **An operator-given subnet** with egress of its own, and VMs with no public address (ADR-0032): #28, provisional.
- **Backup or reuse of a removed harness's disk:** none; the platform's archive is how data outlives a VM (cogito2
  ADR-0486, ADR-0489).
- **Windows VMs, other images, or an image setting:** Ubuntu 24.04 only.
- **Spot or reserved VMs, availability zones, scale sets.**
- **Several replicas of one supervisor**, or supervisors sharing a vault.
- **Moving a supervisor between `file` and `keyvault` stores:** it is given a new connection key instead.
- **A Key Vault store for `local`**, or a store for `aws` (#10's).
- **Container Apps networking** (a VNet for the supervisor's environment): it needs only outbound to Azure and the
  platform.
- **The supervisor index listing `azure`'s image as Official:** the releases repository's, as for any variant (ADR-0021).

## Design

### Projects

| Project | What |
|---|---|
| `src/Cogito.Supervisor.Providers.Azure` (new) | `AzureRegistration`, `AzureOptions`, `AzureProvider`, `IAzureCloud` + `ArmAzureCloud`, `RunCommandLauncher`, `VmBundles`, `CloudInit`, `AzureSizes`, `AzurePreflight`. References `Cogito.Supervisor.Providers`, `Azure.Identity`, `Azure.ResourceManager.Compute`, `Azure.ResourceManager.Network` (versioned centrally). |
| `src/Cogito.Supervisor.Azure` (new) | The variant: `Program.cs`, `appsettings.json` (logging only), the csproj declaring `azure` and `SupervisorContainer`. |
| `src/Cogito.Supervisor.Secrets.Azure` | `KeyVaultSecretsStore : ISecretsStore`. |
| `src/Cogito.Supervisor.Secrets` | `StoreOptions` (`Store`, `StoreUri`; `--store`, `--store-uri`). |
| `src/Cogito.Supervisor.Host` | `SupervisorProgram.Run`: `SettingsFile`, `Log`, and opening the store by `Store`; `CheckCommand` takes the opened store's opener. |
| `tests/Cogito.Supervisor.Providers.Azure.Tests` (new) | The provider against `FakeAzureCloud`. |
| `build/container/Dockerfile` | `ENV Log=console SettingsFile=/settings/appsettings.json`. |
| `deploy/azure/` (new) | `main.bicep`, `harness-group.bicep` (the role module), `appsettings.json`, `README.md`. |

### `IAzureCloud` — the seam the provider is tested at

```csharp
internal interface IAzureCloud
{
    Task<IReadOnlyList<ProviderType>> SizesAsync(string region, CancellationToken ct);       // Resource SKUs
    Task<bool> IsRegionAsync(string region, CancellationToken ct);
    Task<HarnessVm?> FindAsync(string name, CancellationToken ct);                          // null: none
    Task EnsureNetworkAsync(string region, CancellationToken ct);
    Task<HarnessVm> CreateAsync(VmRequest request, CancellationToken ct);
    Task StartAsync(string name, CancellationToken ct);
    Task DeallocateAsync(string name, CancellationToken ct);
    Task DeleteAsync(string name, CancellationToken ct);
    Task<bool> AgentReadyAsync(string name, CancellationToken ct);
    Task<RunResult> RunAsync(string name, string script, IReadOnlyDictionary<string, string> parameters,
        IReadOnlyDictionary<string, string> protectedParameters, TimeSpan timeout, CancellationToken ct);
    Task<IReadOnlyList<string>> MissingPermissionsAsync(IReadOnlyList<string> actions, CancellationToken ct);
}

internal sealed record HarnessVm(string Name, string? HarnessTag, string Region, string Size, string Architecture, VmPower Power);
internal enum VmPower { Running, Starting, Stopped, Deallocated, Other }
internal sealed record VmRequest(string Name, string Harness, string Region, string Size, string Architecture, string UserData);
internal sealed record RunResult(int ExitCode, string Output, bool TimedOut);
```

`ArmAzureCloud` implements it with `ArmClient(new DefaultAzureCredential())` on
`/subscriptions/<Azure:Subscription>/resourceGroups/<Azure:ResourceGroup>`: `VirtualMachineCollection`,
`VirtualNetworkCollection`, the VM's `GetVirtualMachineRunCommands()` (`VirtualMachineRunCommandData`: `Source.Script`,
`Parameters`, `ProtectedParameters`, `AsyncExecution = false`, `TimeoutInSeconds`; the instance view's exit code and
output), `PowerOnAsync`/`DeallocateAsync`/`DeleteAsync`, the subscription's compute resource SKUs filtered by location,
and the group's permissions. Each VM is made in one `CreateOrUpdate` with its NIC and public address as nested
configurations (`deleteOption: Delete`).

### `AzureProvider`

```csharp
internal sealed class AzureProvider(IAzureCloud cloud, ProviderContext context, AzureSizes sizes, ILogger<AzureProvider> logger) : IHarnessProvider
{
    public string Kind => "azure";
    // DeployAsync: Find → (none: type via TypeOf, EnsureNetwork, Create, report provisioning) → Ensure running → Ready
    //   → SetupActions(status, DeployAsync) → deallocate when the target is stopped
    // UpdateAsync, RestartAsync, StartAsync: Find (none: fail) → Ensure running → Ready → SetupActions → (update: deallocate when stopped)
    // StopAsync: Find (none: fail) → deallocated: report stopped → else SetupActions stop → Deallocate
    // RemoveAsync: Find (none: gone) → report removing → Delete → report gone
}
```

Each action builds `new SetupActions(new RunCommandLauncher(cloud, vm), new VmBundles(cloud, vm, rid), logger,
sudoRefused: "")`: the launcher is bound to the harness's VM. `RunCommandLauncher.RunAsync` never reports
`RefusedBySudo` (no `sudo`), so `sudoRefused` is never shown.

### Run command scripts (fixed, in `RunCommandLauncher` and `VmBundles`)

```sh
# cogito-setup: only the launcher
set -eu
if [ -n "${SETUP_INPUT:-}" ]; then printf '%s' "$SETUP_INPUT" | exec /usr/local/sbin/cogito-gateway-setup $SETUP_ARGS
else exec /usr/local/sbin/cogito-gateway-setup $SETUP_ARGS < /dev/null; fi

# cogito-bundle: fetch and check, or delete
set -eu
dir=/var/lib/cogito/bundles; file="$dir/$BUNDLE_SHA256.tar.gz"
# fetch: reuse a file whose hash matches; else curl --retry 5 to a temporary name, sha256sum -c, rename; print $file
# delete: rm -f "$file"
```

`SETUP_ARGS` holds only Setup's targets and options (no spaces: targets, `--harness <32 hex>`, `--bundle <path>`,
`--key -`); `SETUP_INPUT` is protected.

### Host settings

| Setting | Switch | Values | Default | Read by |
|---|---|---|---|---|
| `Store` | `--store` | `file`, `keyvault` | `file` | `StoreOptions` |
| `StoreUri` | `--store-uri` | `https://<vault>.vault.azure.net/` | — | `StoreOptions` |
| `Log` | `--log` | `file`, `console` | `file` | `SupervisorProgram.Run` |
| `SettingsFile` | — | a path | — | `SupervisorProgram.Run`, before anything reads settings |

### `deploy/azure/appsettings.json` (example)

```json
{
  "Azure": { "Subscription": "<subscription id>", "ResourceGroup": "<group the harnesses go in>" },
  "Catalogue": {
    "Environments": [
      { "Key": "westeurope", "DisplayName": "West Europe",
        "Sizes": [
          { "Key": "small", "Type": "Standard_B2s" },
          { "Key": "large", "Type": "Standard_D4s_v5", "Default": true } ] }
    ]
  }
}
```

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| Offer *Archive first* rather than *Keep data* when removing a harness of a cloud kind (`machine_bound: false`), not only `hetzner`, as cogito2 ADR-0489 decides; or confirm it already does by kind behaviour | cogitosystems/cogito2#276 | Open; not blocking: `azure` works either way, and the dialog is the platform's |

Nothing else: the platform takes the kind `azure` as it is (`ProviderKind` is any slug; `KindBehaviour` makes it a
cloud kind), and the protocol is unchanged.

## Implementation Plan

Two sessions by design (owner, 2026-12-04): the break falls where the work stops being testable without Azure. Each
step leaves `./build.sh default` green and is committed (`#9 …`).

### Session 1 — everything testable here (R1–R4, R8–R17)

1. **Settings file and log (R15, R16).** `SupervisorProgram.Run`: read `SettingsFile` from the builder's
   configuration and `AddJsonFile(path, optional: true)` after `appsettings.{Environment}.json`, before the environment
   and command line are added again; a `FormatException`/`InvalidDataException` from building exits 2 naming the file.
   `Log` (`--log`): `file` builds today's Serilog file sink; `console` a console sink with the same levels and no
   `logs` folder; anything else exits 2. Tests in `Cogito.Supervisor.Host.Tests` (`SettingsFileTests`, `LogTests`).
2. **The store (R14).** `Cogito.Supervisor.Secrets/StoreOptions.cs`: `Store`, `StoreUri`, their switches, `Resolve`
   → `file` or `keyvault(Uri)`, throwing `StoreKeyException` (exit 2) on a bad value or URI.
   `Cogito.Supervisor.Secrets.Azure/KeyVaultSecretsStore.cs`: `Open(Uri vault, TokenCredential)` lists and reads every
   enabled secret into memory, `Set` writes through (`SetSecret`), `Remove` deletes, `Names` from memory; an
   `RequestFailedException` (`401`, `403`, `404`) becomes a `StoreKeyException` naming the vault. An internal
   constructor takes a `SecretClient` factory, as `KeyVaultStoreKey`'s does. `SupervisorProgram.Run` and
   `CheckCommand.RunAsync`: with `keyvault`, register that store and skip `StoreKeyOptions.Resolve`; with `file`,
   unchanged. Tests: `KeyVaultSecretsStoreTests` beside `KeyVaultStoreKeyTests` (its fake `SecretClient`), and host
   tests that `Store` unset keeps `secrets.dat`.
3. **The provider's skeleton (R2, R3, R13).** `Cogito.Supervisor.Providers.Azure`: `AzureOptions` (`Subscription`,
   `ResourceGroup`), `AzureRegistration` (`Kind` `azure`, `Validate` per R2), `IAzureCloud` and its records,
   `AzureSizes` (a day's cache per region over `IAzureCloud.SizesAsync`, `TimeProvider`), `AzurePreflight` (the four
   checks, each bounded to 10 s). `tests/Cogito.Supervisor.Providers.Azure.Tests` with `FakeAzureCloud` (VMs, networks,
   power, run commands recorded with their parameters, scripted results). Add both to `Supervisors.slnx`.
4. **Launcher and bundles (R8, R9).** `RunCommandLauncher` and `VmBundles` with their fixed scripts; tests that the
   key goes only in `protectedParameters`, the arguments in `SETUP_ARGS`, the bundle's SHA-256 is passed and the file
   deleted after install.
5. **The provider (R4–R7, R10–R12).** `CloudInit.Render(bundle)`; `AzureProvider`'s six actions as Design sketches;
   the Gherkin scenarios tagged Unit, against `FakeAzureCloud`.
6. **`ArmAzureCloud`.** The ARM implementation of `IAzureCloud` (Design). Built, not run: its proof is session 2.
7. **The variant and image (R1, R17).** `src/Cogito.Supervisor.Azure` (csproj declaring `azure`, `SupervisorContainer`;
   `Program.cs`; `appsettings.json`). `build/container/Dockerfile`: `ENV Log=console SettingsFile=/settings/appsettings.json`.
   `./build.sh archive` and `./build.sh image --variant src/Cogito.Supervisor.Azure` write and load them; `./build.sh
   smoke` passes `azure`'s refusal of its options (exit 1, feature 0004's amendment).
8. **Docs.** README's variants and projects; `deploy/container/README.md` (logs from `docker compose logs`, `Log`,
   `SettingsFile`); `docs/product/UbiquitousLanguage.md` (*Store*: a file or a Key Vault); `protocol/` unchanged.

### Session 2 — the template, proven in Azure (R5–R12 for real, R18)

1. **`deploy/azure/`**: `main.bicep`, `harness-group.bicep`, `appsettings.json`, `README.md` (prerequisites, one
   command, giving a new key, reading the log, removing it). `az bicep build` clean.
2. **Procedure A** (Testing Strategy) in a test subscription, against staging, with an image from a pre-release tag
   built by `images-push` locally to a scratch GHCR name (or the first real tag). Fix what it finds in `ArmAzureCloud`.
3. **Record** the procedure's results in the spec, and mark it Complete.

## Testing Strategy

| Scenario | Layer | Automated |
|---|---|---|
| Options refused at start (R2) | Unit (`AzureRegistrationTests`) | Yes |
| Sizes from Azure, read once a day (R3) | Unit (`AzureSizesTests`, fake time) | Yes |
| First deploy; deploy again; undeclared size; untagged VM; failed bootstrap; capacity refused (R4–R7, R10) | Unit (`AzureProviderTests`, `FakeAzureCloud`) | Yes |
| Stop deallocates; stop when deallocated; start boots; update of a disabled harness (R11) | Unit (`AzureProviderTests`) | Yes |
| Remove; remove with no VM; action with no VM (R10, R12) | Unit (`AzureProviderTests`) | Yes |
| The key only as a protected parameter; bundle fetched and deleted (R8, R9) | Unit (`RunCommandLauncherTests`, `VmBundlesTests`) | Yes |
| Preflight's checks (R13) | Unit (`AzurePreflightTests`) | Yes |
| The vault store; a replaced container; an unreadable vault; `Store` unset (R14) | Unit (`KeyVaultSecretsStoreTests`, host tests) | Yes |
| The log to the console; an unknown `Log` (R15) | Unit (host) | Yes |
| The settings file's order; a file that isn't JSON (R16) | Unit (host) | Yes |
| The variant is a container variant (R1, R17) | Integration (`./build.sh archive smoke`, `image`; CI) | Yes |
| `local` unchanged | Unit, End to end (existing suites) | Yes |
| `ArmAzureCloud`, the template, and every action for real (R5–R12, R18) | End to end | Manual: Procedure A |

**Procedure A — in a real subscription** (session 2; against staging; a test subscription the owner names):

1. `az group create -n sv-test-harnesses`; `az group create -n sv-test-supervisor`.
2. Add a supervisor in staging's web app to a new environment; copy its connection key.
3. Edit `deploy/azure/appsettings.json`: the subscription, `sv-test-harnesses`, `westeurope` with `small`
   (`Standard_B2s`) and `arm` (`Standard_D2ps_v5`).
4. `az deployment group create -g sv-test-supervisor -f deploy/azure/main.bicep -p harnessGroup=sv-test-harnesses
   version=<tag> connectionKey=<key>`. Within 5 minutes: the supervisor is present; its catalogue shows both sizes with
   Azure's figures; `az containerapp logs show` shows its log; `check` (`az containerapp exec … -- /app/cogito-supervisor
   check`) passes every `azure-*` check.
5. Deploy a harness at `small`. In the portal: `harness-<id>` in `sv-test-harnesses`, tagged, a public IPv4, no NSG;
   the harness connects and runs. `az vm run-command list` on it shows none left.
6. Disable it: the VM is deallocated. Enable it: the VM starts and the harness reconnects.
7. Update it to another version while disabled: it boots, upgrades and is deallocated again.
8. Deploy a second harness at `arm`: an Arm64 VM; both run at once.
9. Restart the container app (`az containerapp revision restart`): the supervisor returns without enrolling; the vault
   holds its four secrets.
10. Remove both harnesses: no VM, disk, NIC or address is left; `cogito-westeurope` stays.
11. Remove the role assignment and run `check`: `azure-group` fails naming the missing permissions. Restore it.
12. Delete both groups and the vault; delete the supervisor in the web app.

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| A test Azure subscription for Procedure A, and a budget alert on it | Owner | To do (before session 2) |
| A staging environment and supervisor for Procedure A | Owner | To do (session 2) |
| Make `ghcr.io/cogitosystems/supervisor-azure` public after its first push (GHCR packages start private) | Owner | To do (first tag after session 1) |
| Add #28 to the epic (#11) beside #9 | Owner | With this spec's commit |

## Open Questions

None. cogitosystems/cogito2#276 is the platform's and doesn't block this: `azure` removes its VM whatever the dialog
offers.

## Definition of Ready

| Item | Status | Where |
|---|---|---|
| Narrative | Met | Narrative |
| Independent | Met | #17 (variants by declaration) and #18 (the catalogue in the context) are implemented and earlier in the epic; cogito2 needs nothing for `azure` to work (cogito2#276 refines the platform's dialog, not a dependency) |
| Single session | Deferred | Two sessions by design (D4, owner): session 1 is everything testable without Azure, session 2 the template and Procedure A. Each is one session |
| Negotiable | Met | Requirements state outcomes; Design and the plan are means |
| Testable | Met | Testing Strategy: unit tests against `FakeAzureCloud` and the vault's fake client; CI for the variant; Procedure A for Azure itself |
| Gherkin scenarios | Met | Acceptance Criteria: happy, sad and edge for each requirement |
| Acceptance signals | Met | Acceptance Signals |
| Test layers | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design: projects, `IAzureCloud`, `AzureProvider`'s flow, the scripts, the host settings, the example settings; the template's resources (R18) |
| Cross-repository work | Met | cogitosystems/cogito2#276 (not blocking) |
| Compatibility surfaces | Met | Compatibility: a new kind; additive settings and switches with today's defaults; the vault's secret names as a new stored surface; the image's log to the console |
| Nothing unpublishable | Met | No secret, private hostname or private code; `hetzner` is cited by cogito2 feature and ADR numbers only, as Refinement.md allows |
| Private dependencies | Met | None added: `Azure.ResourceManager.*` and `Azure.Identity` are public on nuget.org |
| ADRs | Met | ADR-0030 to ADR-0037 |
| Secrets | Met | No plaintext at rest: the store is the vault (ADR-0035); no SSH key; the connection key only as a protected parameter, the run command deleted after |
| Access | Met | The managed identity: *Contributor* on one group, *Key Vault Secrets Officer* on one vault; Azure's `403` is reported by preflight and by the failing action |
| Observability | Met | Non-functional: Information and Warning lines, the work report's reference, the log in Container Apps |
| Failure modes | Met | Non-functional *Reliability*: Azure's refusals and timeouts, a failed bootstrap, a download cut short, a replaced container, the platform unreachable |
| Non-development tasks | Met | Non-Development Tasks |
| DoR walked | Met | 2026-12-04, with the developer |

## Implementation Notes

**Session 1: done (2026-12-04).** R1–R4 and R8–R17 are implemented and tested, and `./build.sh default smoke image
--variant src/Cogito.Supervisor.Azure` passes on Linux. From session 2, `deploy/azure/` (step 1) is written, and
`az bicep build` and `az bicep lint` are clean. What is left is Procedure A (step 2) and recording its results (step 3).
The spec stays Ready until then.

Where session 1 departs from *Design*:

- `IAzureCloud` gains `AuthenticateAsync`, for `azure-identity`. `AzureProvider` also takes `AzureOptions` and a
  `TimeProvider`.
- `sudoRefused` is a real message, not `""`: a missing launcher exits `127`, which `LauncherResult` counts as a sudo
  refusal. It says that the VM's bootstrap didn't place the launcher.
- If creating a VM fails after Azure has begun it, a VM tagged as the harness's is deleted. Only the region's network
  is left.
- A `stop` that finds the VM powered off but still allocated deallocates it and reports `stopped`, without running
  Setup.
- R7's wait (the agent, then the bootstrap's status file) runs on every action that reaches a running VM, as the
  sketch's "Ensure running → Ready" says. Only `done` counts as done (ADR-0089, 2026-12-15: a `cloud-init` exit code
  of `2`, done with warnings, counted until then).
- `RunCommandLauncher` refuses an argument holding spaces, quotes or glob characters, because `$SETUP_ARGS` is
  expanded unquoted.
- A failed delete of the fetched bundle (`InstalledAsync`) is logged at Warning and doesn't fail the action.
- R3's sizes are also narrowed to those that support Hyper-V generation 2, which the Ubuntu 24.04 images need.
- `StoreOptions.Resolve` answers the vault's `Uri`, or none for the file store. `CheckCommand` takes the store's
  opener. A credential that fails, or a vault that can't be reached, also exits `2`.
- Setting `Log=console` writes the file sink's line template to standard output, without colours.

**What a failed VM wrote is read before it fails (#44, 2026-12-14).** Every VM is made with boot diagnostics enabled
and no storage account given, so its serial log is kept in storage Azure manages, which Azure says is not currently
billed. When a VM's agent is never ready, the provider reads the last 64 KB of that log, through the SAS URI
`retrieveBootDiagnosticsData` gives for 5 minutes (`azure-permissions` checks the action; Contributor includes it). When
a bootstrap fails or runs out of time, it runs `tail -n 200 /var/log/cogito/bootstrap.log` through Run Command before
the VM is deleted (`/var/log/cloud-init-output.log` until ADR-0089, 2026-12-15). Either is logged in full at Warning,
with the bootstrap's status, and the failure ends with as many of its last lines as fit within 500 characters
(`MachineOutput`, shared with `aws` and `gcp`). A read that fails (a VM made before boot diagnostics were enabled has no
serial log) is logged, and the failure is as before.

**What Procedure A must check in `ArmAzureCloud`**, which is built but has never run:

- Run commands run as root with `RunAsUser` unset.
- `Parameters` and `ProtectedParameters` reach the script as environment variables.
- A synchronous `CreateOrUpdate` returns once the script ends, and its instance view gives the exit code and output.
- No run command is left on the VM (`az vm run-command list`).
- Which permission managed Run Command needs: preflight checks `Microsoft.Compute/virtualMachines/runCommands/write`.
- The NIC, public IP and disk are named `harness-<id>`.
- The images exist and boot: `Canonical:ubuntu-24_04-lts:server` and `server-arm64`.
- The SKU restriction filter is right.
- A found VM's power state and architecture are read correctly. The architecture is inferred from the image SKU.
- The agent counts as ready when `VmAgent` displays `Ready`.
- Permission matching over `Actions` and `NotActions` is right.
- The user data's assumption holds that Setup is at `setup/Cogito2.Gateway.Setup` in a real bundle.

## References

- Issue #9; the epic #11; #10 (`aws`), #17, #18, #28; cogitosystems/cogito2#276.
- ADR-0009, ADR-0021 to ADR-0024, ADR-0027, ADR-0030 to ADR-0037.
- cogito2 feature 0173 (`hetzner`); cogito2 ADR-0471 (`SetupActions`), ADR-0486, ADR-0489 (removal and archive),
  ADR-0513 (`KindBehaviour`).
- Microsoft Learn: managed Run Command for Linux; default outbound access; IPv6 for Azure Virtual Network.
