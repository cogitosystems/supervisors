# ADR-0071: A GCP supervisor is deployed as a Cloud Run worker pool of one instance, in the VPC, its settings a mounted secret

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-09 |
| Issue         | #51        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A GCP supervisor must run inside the VPC `cogito` to reach its harnesses over SSH (ADR-0068, ADR-0070): one
long-running container, never two at once, with its project's service account (ADR-0069), its log collected, serving
nothing. The image reads `/settings/appsettings.json` when it is there (ADR-0033). `azure` runs on Container Apps
(ADR-0033), `aws` on ECS on Fargate with an init container writing its settings file (ADR-0052).

## Decision

- **A Cloud Run worker pool `cogito-supervisor`**, one instance (manual scaling), 0.5 vCPU and 512 MiB, the `gcp`
  image, the service account `cogito-supervisor@<project>`, in the template's region.
- **Direct VPC egress** into the region's `cogito` subnet, all traffic, with the network tag `cogito-supervisor`.
  **The SSH rule admits TCP 22 from the source tag `cogito-supervisor`** to the target tag `cogito-harness` (serverless
  egress can't be matched by service account). Outbound to the internet goes through the region's Cloud NAT, which the
  template makes for its own region (ADR-0070's router and NAT, by the same names, so the supervisor finds them).
- **Its settings are a Secret Manager secret, `cogito-supervisor-settings`, mounted as `/settings/appsettings.json`.**
  A change is a new secret version and a new revision.
- **Its log goes to Cloud Logging**, as Cloud Run collects standard output.

## Consequences

- Restarts, image updates and logs are Cloud Run's; nothing to patch.
- About $10–15 a month for the instance, plus NAT for its traffic.
- Whether a new revision's instance overlaps the old one's, and for how long, is verified by the manual procedure. Two
  instances of one supervisor for seconds is what a restart of any supervisor already risks; if it is longer, the
  procedure says to deploy a revision with zero instances first.
- The supervisor's own region needs its NAT before the supervisor starts, so the template makes it, not the supervisor.

## Alternatives Considered

- **An `e2-micro` VM running the shared compose file** (about $6 a month): a VM to patch that the platform never
  updates (feature 0010 D6).
- **GKE Autopilot, one replica, `Recreate`**: exact single-instance semantics, but a cluster's fee and Kubernetes to
  operate.
- **A Cloud Run service with minimum one instance and CPU always allocated**: it needs a port and a health check, which
  a supervisor doesn't serve.

## Addendum: the template (feature 0051 D6, 2026-12-09)

- **The template is Terraform, in `deploy/gcp/`, deployed by Infrastructure Manager**
  (`gcloud infra-manager deployments apply`), which keeps its state in the project and deletes what it made. The
  operator needs only `gcloud`; the same files run under Terraform or OpenTofu for those who prefer it.
- Rejected: Terraform run by the operator (a tool to install and a state file to keep); a script of `gcloud` commands
  (not declarative: re-running, updating and deleting are the script's to get right); Deployment Manager (deprecated).
