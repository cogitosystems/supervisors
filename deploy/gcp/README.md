# A gcp supervisor in Google Cloud

A worked example of standing up one supervisor of the `gcp` variant (feature 0051, ADR-0071): one
`gcloud infra-manager deployments apply`. It runs `ghcr.io/cogitosystems/supervisor-gcp:<version>` as a Cloud Run
worker pool of one instance, as a service account that may act only in the group's project (ADR-0069), inside the VPC
`cogito` so that it reaches its machines' VMs over SSH (ADR-0068), with its store and its harnesses' keys in Secret
Manager and its log in Cloud Logging. The template is an example, not the only way: the image runs anywhere the service
account reaches Google Cloud and the VPC ([the container README](../container/README.md)).

> **Not yet proven in Google Cloud.** `terraform validate` passes; Procedure G (feature 0051, session 3) deploys it in a
> test project and records what it finds here.

| File | What |
|---|---|
| [`main.tf`](main.tf) | The APIs, the service account and its roles, the VPC and its SSH rule, this region's router and NAT, the remote repository of ghcr.io, the settings secret, and the worker pool. |
| [`variables.tf`](variables.tf) | What you give it. |
| [`appsettings.json`](appsettings.json) | The supervisor's environments and their sizes, put in a secret and mounted as `/settings/appsettings.json`. An example: edit it. |

## What it makes

In the group's project:

- the **APIs** it needs: Compute Engine, OS Login, Secret Manager, Cloud Run, Artifact Registry, Resource Manager, IAM;
- a **service account**, `cogito-supervisor`, with no key, given on the project `roles/compute.instanceAdmin.v1` (its
  VMs), `roles/compute.networkAdmin` (each region's router and NAT), `roles/compute.osAdminLogin` (root on its VMs),
  `roles/secretmanager.admin` (its store and its harnesses' keys) and `roles/browser` (the project's number), and
  `roles/iam.serviceAccountUser` on itself. The project is the boundary: give it a project of its own (ADR-0069);
- the **VPC `cogito`**, in auto mode, so that every region has its subnet `cogito`, and one firewall rule,
  `cogito-ssh`: TCP 22 from the supervisor's network tag, `cogito-supervisor`, to VMs tagged `cogito-machine`. Nothing
  else is admitted, and no VM has an external address (ADR-0070);
- this region's **router and NAT**, `cogito-<region>`, through which the supervisor and the region's VMs reach out;
- a **remote repository**, `ghcr`, of `ghcr.io`: Cloud Run pulls only from Artifact Registry and Docker Hub;
- a **secret**, `cogito-supervisor-settings` (`appsettings.json`);
- a **Cloud Run worker pool**, `cogito-supervisor`, of exactly one instance (1 vCPU, 512 MiB), with Direct VPC egress
  into this region's `cogito` subnet, tagged `cogito-supervisor`, with `Gcp:Project`, `Store=secretmanager`,
  `StoreUri`, `StoreName`, its name and the connection key (`Connection__InitialKey`) set. The connection key is a
  plain environment variable, which anyone who may read the worker pool can see: it enrols the supervisor once, and is
  spent once it has connected (ADR-0023).

The supervisor makes everything else itself, as the platform has it (feature 0061, ADR-0075): in each other region of
its settings, the router and NAT `cogito-<region>` (kept); per machine the platform names a VM `machine-<id>` with its
disk, labelled `cogito-machine=<id>` and tagged `cogito-machine`, made when the platform provisions the machine, stopped
and started when it stops and starts it, and deleted with its disk when it deprovisions it. Several of an account's
harnesses share one machine's VM, each its own gateway on it; deploying or removing a harness installs or removes its
gateway alone, and never makes, stops or deletes the VM. Each harness whose key it holds has its key `harness-<id>`,
labelled `cogito-harness=<id>`. Its own secrets are `<StoreName>-supervisor-private-key`, `-supervisor-platform-url`,
`-supervisor-node-id` and `-supervisor-enrollment-token`.

A VM is Debian 13 with Shielded VM's vTPM, which seals each of its harnesses' store keys; a type or image without one
makes a weak host, said so in the log. A VM is made only in its environment's region, trying the region's zones that
offer its type in turn when one has no capacity; it is never made in another region (ADR-0072). A VM made before
protocol `1.12`, `harness-<id>`, is not adopted: its harness is deployed again, and you delete it (ADR-0079). A supervisor deployed before then is deployed again with
this template, whose SSH rule targets `cogito-machine` in place of `cogito-harness`.

What it costs, roughly: the worker pool (about $25 a month at 1 vCPU), each region's NAT (about $1 a month per VM and
$0.045 a GB), and Secret Manager ($0.06 a month a secret version: five for the supervisor, one per harness that keeps its
key there). Each machine is its VM and a 64 GiB balanced disk; while the platform has it stopped, only the disk.

## Before

1. **`gcloud`**, signed in as someone who may enable APIs, make service accounts and grant roles in the project, and a
   **project** for the group, with billing.
2. **Infrastructure Manager's service account**, which runs the template: make one and give it the roles to make what
   the template makes (for a project of its own, `roles/owner` on it is simplest), and enable Infrastructure Manager:

   ```bash
   gcloud services enable config.googleapis.com --project <project>
   gcloud iam service-accounts create infra-manager --project <project>
   gcloud projects add-iam-policy-binding <project> --role roles/owner \
     --member serviceAccount:infra-manager@<project>.iam.gserviceaccount.com
   gcloud projects add-iam-policy-binding <project> --role roles/config.agent \
     --member serviceAccount:infra-manager@<project>.iam.gserviceaccount.com
   ```

3. **vCPU quota** for the VMs you'll run: a new project's is low, per region and family (`gcloud compute regions
   describe <region>`). A type counts against its series' quota where the region has one (`N2_CPUS` for
   `n2-standard-2`), otherwise the region's `CPUS`, and always the project's `CPUS_ALL_REGIONS` (`gcloud compute
   project-info describe`). A quota refusal fails the work with Google's message, and is not tried in another zone, so
   preflight fails `gcp-quota` while a listed type has no room left, and you see it at start rather than when a
   harness can't be made. Ask for more in the console (*IAM & Admin* → *Quotas & System Limits*).
4. **A supervisor in the web app**. Copy the connection key it shows.
5. **The settings**: edit `appsettings.json` beside the template. Each environment is a region (`Region`, as
   `europe-west6`) and the machine types it offers, each by your name (`Key`) and Google's (`Type`, as
   `e2-standard-2`); one is the `Default`. Every environment lists at least one size (ADR-0034). `Gcp:Project` and the
   store are set by the template.

## Deploying it

```bash
gcloud infra-manager deployments apply projects/<project>/locations/<region>/deployments/cogito-supervisor \
  --service-account projects/<project>/serviceAccounts/infra-manager@<project>.iam.gserviceaccount.com \
  --local-source deploy/gcp \
  --input-values project=<project>,region=<region>,supervisor_version=<version>,connection_key=<connection key>
```

Plain Terraform runs the same files (`terraform apply -var project=…`), keeping its state where you keep it. Within a
few minutes the web app shows the supervisor present, and its catalogue the regions and sizes the settings list.

### A new version

From this repository's source at the version's tag (a clone at the tag, as `--local-source deploy/gcp`), apply again
without the connection key:

```bash
gcloud infra-manager deployments apply projects/<project>/locations/<region>/deployments/cogito-supervisor \
  --service-account projects/<project>/serviceAccounts/infra-manager@<project>.iam.gserviceaccount.com \
  --local-source deploy/gcp \
  --input-values project=<project>,region=<region>,supervisor_version=<version>
```

with `supervisor_name=<name>` too if the first deploy gave it. `connection_key` is empty and not read: the store holds
the connection (ADR-0085), and the worker pool's new revision comes back as the same supervisor. The settings become
the tag's `appsettings.json`: a `gcp` supervisor offers the standard regions and sizes its release lists (cogito2
ADR-0596).

## Its checks

`gcp-identity`, `gcp-permissions` (the service account's permissions on the project, naming any it lacks),
`gcp-regions`, `gcp-sizes`, `gcp-quota` (room under the vCPU quotas for one more VM of each type listed) and
`gcp-oslogin` run when the platform asks for preflight. To run them yourself, run a job of the same image and service
account with the argument `check`.

## Giving it a new key

`Connection__InitialKey` is read only while the store holds no connection (ADR-0023). To give it a new identity, delete
its four secrets, apply again with the new `connection_key`, and the worker pool's new revision enrols:

```bash
for secret in supervisor-private-key supervisor-platform-url supervisor-node-id supervisor-enrollment-token; do
  gcloud secrets delete supervisor-$secret --project <project> --quiet
done
```

## Where it is deployed

The template tells the supervisor where it is deployed, `Deployment__project` and `Deployment__region`, and the
supervisor reports them to the web app (protocol `1.13`,
[ADR-0090](../../docs/architecture/0090-a-supervisor-reports-its-deployment-setting-whole.md)), so that upgrading or
removing it there needn't ask. They are names, never credentials. A supervisor deployed before `1.13` reports them once
it is deployed again at a version that does.

## Upgrading

An upgrade applies the new tag's template over what the last one made. A change to this template keeps every
resource's address (ADR-0086), with a `moved` block for one renamed, so nothing the supervisor keeps is made again. A
change that can't is listed here, under `### <version>`, naming the resource in backticks as the build's `templates`
check prints it (`<type>.<name>`), with the step you take before or after upgrading to that version. The check fails
a change that loses a resource not named here or moved.

There are none yet.

## Removing it

1. Remove its harnesses in the web app (each removal removes its gateway and deletes its key; the platform deprovisions
   each machine left with none, which deletes its VM), then delete the supervisor there.
2. Delete the deployment:

   ```bash
   gcloud infra-manager deployments delete projects/<project>/locations/<region>/deployments/cogito-supervisor
   ```

   Then its four secrets (as above), and, in each other region it used, the router `cogito-<region>`, which the
   supervisor made, not the template.
