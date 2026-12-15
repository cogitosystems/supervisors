# An azure supervisor in Azure

A worked example of standing up one supervisor of the `azure` variant (feature 0009, ADR-0033): one
`az deployment group create`. It runs `ghcr.io/cogitosystems/supervisor-azure:<version>` in Azure Container Apps, as a
managed identity that may act in one resource group (ADR-0031), with its store and its harnesses' keys in a Key Vault
its organization's supervisors share (ADR-0035, ADR-0046, ADR-0047) and its log on the app's console (ADR-0037). The template is an example, not the only way: the image runs anywhere a
managed identity reaches Azure ([the container README](../container/README.md)).

| File | What |
|---|---|
| [`main.bicep`](main.bicep) | The identity, its role on the harnesses' group, the vault (unless one is given), the Container Apps environment and the app. |
| [`harness-group.bicep`](harness-group.bicep) | *Contributor* for the identity on the harnesses' group alone, a module scoped there. |
| [`vault.bicep`](vault.bicep) | The identity's roles on the vault, a module scoped to the vault's group. |
| [`kept-settings.bicep`](kept-settings.bicep) | The settings the app runs with, read back from it for a redeploy that gives none (ADR-0085). |
| [`appsettings.json`](appsettings.json) | The supervisor's settings, given as `settings` and mounted at `/settings/appsettings.json`. An example: edit it. |

## What it makes

In the resource group you deploy it to:

- a user-assigned **managed identity**, which the supervisor reads Azure as (`AZURE_CLIENT_ID`);
- a **Key Vault** (`sv-<hash>`, Azure RBAC, soft delete), unless `vault` names one an earlier supervisor of the
  organization made: one vault holds every supervisor's store and every harness's key (ADR-0046). The supervisor's
  identity key and connection are its secrets `<name>-supervisor-private-key`, `<name>-supervisor-platform-url`,
  `<name>-supervisor-node-id` and `<name>-supervisor-enrollment-token`; a harness whose owner chose *Its supervisor's
  vault* has its store key in `harness-<id>`, which the supervisor alone reads, and seals to the harness's install on its
  machine's VM each time (ADR-0056);
- on the vault, for the identity: *Key Vault Secrets Officer*, and *Reader*, so it finds the vault by its name;
- a **Container Apps environment** (Consumption) and an **app** of exactly one replica, with no ingress, `Store=keyvault`,
  `StoreUri` the vault and `StoreName` its name, the secret `settings` (mounted at `/settings`), and
  `Connection__InitialKey`. The connection key is a plain environment variable, which anyone who may read the app can
  see: it enrols the supervisor once, and is spent once it has connected (ADR-0023).

In the harnesses' group: *Contributor* for the identity. The supervisor makes everything else there itself, as it
does the platform's work: a virtual network per region (`cogito-<region>`, kept); per machine the platform names a VM
`machine-<id>`, tagged `cogito-machine=<id>`, with its disk, network interface and public address (feature 0061,
ADR-0075); and per harness its key `harness-<id>` in the vault, if it has one. The platform runs each machine's life: it
provisions the VM before the machine's first harness is deployed, stops it (deallocating it) and starts it, and
deprovisions it, deleting it with its disk, interface and address, once its last harness is removed. Several harnesses of
one account share their machine's VM, each its own gateway and key; deploying, stopping or removing a harness acts on its
gateway alone, and never makes, starts, stops or deletes a VM. The supervisor acts only on a VM tagged with the machine's
id. A VM `harness-<id>` made before protocol `1.12` is not adopted: its harness is deployed again, and you delete it.
Each VM is Debian 13 with Trusted Launch, whose vTPM seals its harnesses' store keys (ADR-0057, ADR-0058); a size that
can't have Trusted Launch makes a weak host, said so in the provision's progress (`with no TPM`) and the log. A VM has no
identity and is granted nothing.

Azure makes one more thing by itself: the first virtual network in a region of the subscription turns on Network
Watcher there, unless the region already has it, as `NetworkWatcher_<region>` in a group `NetworkWatcherRG` that Azure
creates if it doesn't exist. Making it yourself first, in the harnesses' group, keeps that group from appearing
([Before](#before), step 2). It is the
subscription's, not the supervisor's, and costs nothing unless its paid features (flow logs, connection monitor) are
turned on. Deleting it turns Network Watcher off in that region until the next virtual network made there turns it
on again. A subscription that doesn't want it at all can opt out, though Microsoft advises against it:

```bash
az feature register --namespace Microsoft.Network --name DisableNetworkWatcherAutocreation
az provider register -n Microsoft.Network
```

### A vault deployed before ADR-0056

A vault deployed with this template before ADR-0056 gave the identity *Role Based Access Control Administrator* on it,
conditioned to *Key Vault Secrets User*, which nothing uses now. Redeploying doesn't take it away. Remove it:

```bash
principal=$(az identity show -g supervisor -n supervisor --query principalId -o tsv)
az role assignment delete --assignee "$principal" --role "Role Based Access Control Administrator" \
  --scope "$(az keyvault show -n <vault> --query id -o tsv)"
```

A VM made then keeps its system-assigned identity, and its grant on its harness's key until the harness is removed,
which takes it.

What it costs, roughly: an idle one-replica app (mostly inside Container Apps' monthly free grant) and a vault (cents
a month). Each harness is its VM, a 64 GiB Standard SSD and a Standard public IPv4; deallocated while it is disabled,
only the disk and the address.

## Before

1. **A resource group for the harnesses**, which the supervisors of one environment share (ADR-0031), and one for the
   supervisor:

   ```bash
   az group create -n harnesses -l westeurope
   az group create -n supervisor -l westeurope
   ```

   You need to be able to assign roles on both, and on the vault if you give one (*Owner*, or *User Access
   Administrator* beside *Contributor*).

2. **The subscription registered for VMs and networks**, once per subscription:

   ```bash
   az provider register -n Microsoft.Compute --wait
   az provider register -n Microsoft.Network --wait
   ```

   The deployment registers what it makes itself, but the supervisor makes the VMs and networks, and its identity can't
   register a provider: that needs a role on the subscription (*Contributor* or *Owner*). Until both are registered,
   preflight fails `azure-providers` and no harness can be deployed. Registering is free and makes nothing.

   *Optionally*, Network Watcher in the harnesses' group, for each region the settings list, so that Azure doesn't make
   `NetworkWatcherRG` for it (see [What it makes](#what-it-makes)):

   ```bash
   az network watcher list --query "[].{region:location, group:resourceGroup}" -o table
   az network watcher configure -g harnesses -l westeurope --enabled true
   ```

   A subscription has at most one per region. Where a region already has one, the command leaves it in its group and
   succeeds: its output's `resourceGroup` says where it is. To have it in the harnesses' group instead, delete it first
   (with it go any flow logs and connection monitors it holds), then run the command again:

   ```bash
   az network watcher configure -g NetworkWatcherRG -l westeurope --enabled false
   az network watcher configure -g harnesses -l westeurope --enabled true
   ```

   and delete `NetworkWatcherRG` once it is empty (`az resource list -g NetworkWatcherRG`). One made in the harnesses'
   group goes with it if it is deleted, and Network Watcher is then off in its region for the whole subscription until
   a virtual network made there turns it on again.

3. **vCPU quota for the sizes you'll list.** Azure limits the vCPUs a subscription may run in each region, per VM family
   (`standardBasv2Family`, `standardDASv5Family`, ...) and in total (`cores`). A new subscription's family quotas are
   often 0. A quota counts vCPUs, not VMs: a family of 2-vCPU sizes at 6 holds 3 VMs. See what you have:

   ```bash
   az vm list-usage -l <region> -o table
   ```

   and ask for more, per family and region, in the portal (*Quotas* → *Compute* → *My quotas* → *New Quota Request*)
   or with the `quota` extension (which needs `az provider register -n Microsoft.Quota --wait` once):

   ```bash
   az quota update --resource-name standardBasv2Family --resource-type dedicated --limit-object value=6 \
     --scope /subscriptions/<subscription>/providers/Microsoft.Compute/locations/<region>
   ```

   A small request is usually granted in minutes; one that isn't links to a support request. Raising a family raises
   the region's total with it. Preflight fails `azure-quota` while a listed size has no room left in its family or
   its region, so you see it at start rather than when a harness can't be made.

4. **A supervisor in the web app**. Copy the connection key it shows. Its environments are the regions its settings
   list (cogito2 feature 0244): you don't choose one when adding it.

5. **The settings**: edit `appsettings.json` (or a copy of it), which the deployment is given as `settings`.

   | Setting | What |
   |---|---|
   | `Azure:Subscription` | The subscription's id. |
   | `Azure:ResourceGroup` | The harnesses' group: the same as `harnessGroup` below. |
   | `Catalogue:Environments` | Each a region (`Region`, as `westeurope`) and the VM sizes it offers, each by your name (`Key`) and Azure's (`Type`, as `Standard_B2s`); one is the `Default`. Every environment lists at least one size (ADR-0034). Azure says what each size is: its vCPUs, memory and architecture, x64 or Arm64. |

## Deploying it

```bash
az deployment group create -g supervisor -f deploy/azure/main.bicep \
  -p name=eu-1 harnessGroup=harnesses version=<version> connectionKey=<connection key> \
     settings=@deploy/azure/appsettings.json
```

`name` is the supervisor's: its resources', and what its secrets in the vault begin with. It is also what the
web app calls the supervisor, unless `supervisorName` gives another (up to 64 characters, sent once when it enrols,
ADR-0067). The deployment's outputs are
the vault's address (`vault`) and resource id (`vaultId`).

**Another supervisor of the organization** (of this environment, or another) shares the vault: deploy it with its own
name and the first's `vaultId`, to a group of its own:

```bash
az group create -n supervisor-2 -l westeurope
az deployment group create -g supervisor-2 -f deploy/azure/main.bicep \
  -p name=eu-2 vault=<vaultId> harnessGroup=harnesses version=<version> connectionKey=<its connection key> \
     settings=@deploy/azure/appsettings.json
```

Every supervisor on the vault can read every secret in it: they are one organization's, each already able to run
commands on every harness's VM in the group it acts in. An organization that wants them apart gives each its own vault,
but then a supervisor can't reach a key another made for a harness of their environment.

Within a few minutes the web app shows the supervisor present, and its catalogue the regions and sizes the settings
list. The identity's roles can take a minute or two to reach Azure: until they do, the supervisor can't open its vault,
exits `2` and is started again by Container Apps.

A first deploy gives `settings`: without them, and with no app yet to read them from, it fails naming the container
app it couldn't find, and makes no app.

### A new version

From a clone of this repository at the version's tag:

```bash
az deployment group create -g <group> -f deploy/azure/main.bicep \
  -p name=<name> harnessGroup=<harnessGroup> version=<version>
```

It needs neither the connection key nor the settings: the app keeps the settings it runs with, which
`kept-settings.bicep` reads back from it, and the vault keeps its connection (ADR-0085). Its revision replaces the
running one, and comes back as the same supervisor, from its vault. Reading the settings back needs
`Microsoft.App/containerApps/listSecrets/action` on the app, which *Contributor* has.

### Changed settings

The same command, with the changed settings:

```bash
az deployment group create -g <group> -f deploy/azure/main.bicep \
  -p name=<name> harnessGroup=<harnessGroup> version=<version> settings=@deploy/azure/appsettings.json
```

## Its log

The app's console:

```bash
az containerapp logs show -g supervisor -n supervisor --follow
```

Container Apps keeps the log stream only while it is shown. To keep it, give the environment a Log Analytics workspace
(`appLogsConfiguration`).

To run its checks:

```bash
az containerapp exec -g supervisor -n supervisor --command "/app/cogito-supervisor check --data /data"
```

## Giving it a new key

`Connection__InitialKey` is read only while the vault holds no connection (ADR-0023). To give it a new identity and
connection, delete and purge its four secrets, then deploy again with the new key:

```bash
for secret in supervisor-private-key supervisor-platform-url supervisor-node-id supervisor-enrollment-token; do
  az keyvault secret delete --vault-name <vault> -n <name>-$secret
  az keyvault secret purge --vault-name <vault> -n <name>-$secret
done
az deployment group create -g supervisor -f deploy/azure/main.bicep \
  -p name=<name> harnessGroup=harnesses version=<version> connectionKey=<new connection key>
```

The settings are kept, as on [a new version](#a-new-version); give `settings` too to change them.

Deleting and purging needs a role on the vault's secrets yourself (*Key Vault Secrets Officer*): the vault uses Azure
RBAC, so *Owner* of the group isn't enough.

## Where it is deployed

The template tells the supervisor where it is deployed, `Deployment__resource_group` (this resource group),
`Deployment__name` and `Deployment__harness_group`, and the supervisor reports them to the web app (protocol `1.13`,
[ADR-0090](../../docs/architecture/0090-a-supervisor-reports-its-deployment-setting-whole.md)), so that upgrading or
removing it there needn't ask. They are names, never credentials. A supervisor deployed before `1.13` reports them once
it is deployed again at a version that does.

## Upgrading

An upgrade applies the new tag's template over what the last one made. A change to this template keeps every
resource's identity, its type, name and scope (ADR-0086), so nothing the supervisor keeps is made again. A change that
can't is listed here, under `### <version>`, naming the resource in backticks as the build's `templates` check prints
it (`<type> <name expression>`), with the step you take before or after upgrading to that version. The check fails a
change that loses a resource not named here.

There are none yet.

## When it's refused

As any container variant ([the container README](../container/README.md#when-its-refused)): refused, it stays up and
asks again every hour, and its log says why.

## Removing it

1. Remove its harnesses in the web app (each removal deletes its VM), then delete the supervisor there.
2. Delete what the template made, and the identity's role on the harnesses' group:

   ```bash
   principal=$(az identity show -g supervisor -n supervisor --query principalId -o tsv)
   az role assignment delete --assignee "$principal" -g harnesses
   az group delete -n supervisor
   ```

   Delete its four secrets (`<name>-…`) from the vault, and its roles on it. The vault itself, once no supervisor uses
   it, is kept soft-deleted for 90 days when deleted: `az keyvault purge -n <vault>` removes it now. Don't delete it while
   a harness's key is in it: that harness couldn't open its store again. The region's network in
   the harnesses' group stays, for the environment's other supervisors; delete it once none is left. `NetworkWatcherRG`,
if Azure made it, stays as well: it is Azure's, not the template's (see [What it makes](#what-it-makes)).
