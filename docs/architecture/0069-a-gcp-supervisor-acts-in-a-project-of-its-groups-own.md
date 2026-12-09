# ADR-0069: A GCP supervisor acts in a project of its group's own (`Gcp:Project`), and the project is the boundary

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-09 |
| Issue         | #51        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

Principle 6: a provider acts only on what it made and can prove it made. `azure` is confined to one resource group
(ADR-0031); `aws` to what carries its group's tag, enforced by IAM (ADR-0050). GCP's IAM can't condition on labels. It
can condition on resource names, though not for every right a supervisor needs (making a VM, its disk and its address;
listing), and on Resource Manager tags, which the operator would make and administer, and the supervisor bind to every
resource with a call of its own. A location is the narrowest scope a provider acts in (ADR-0064).

## Decision

- **A GCP supervisor is given a project of its own group's**, `Gcp:Project` (its id), required. Its service account
  has its rights in that project alone, granted by the template, unconditioned: Compute Engine instance admin, network
  and firewall rights for what it makes, OS Login's admin login (ADR-0068), and Secret Manager for its store.
- **The supervisors that share an environment share the project.** There is no `Gcp:Group`: the project is the group.
- **Inside it, a provider still acts only on what it made**: a VM named `harness-<id:N>` with the label
  `cogito-harness=<id:N>`; one of that name without the label is refused, never touched.
- **The location** (ADR-0064, ADR-0065) is derived from the project's **number**, read from Resource Manager at start
  (its id can't be reused, but the number is the project's own), and the region.

## Consequences

- IAM is the boundary, with no condition to get wrong: a compromised supervisor reaches its own project and no other.
- The operator makes a project per group, GCP's ordinary unit, at no charge; the template is deployed into it.
- Another workload in the same project is within the supervisor's reach, as another resource in `azure`'s group is: the
  template's README says the project is for the supervisor alone.
- The project's quotas (vCPUs per region and family, addresses, disk) are the group's alone.

## Alternatives Considered

- **One shared project, scoped by a name prefix** (`cogito-<group>-…`) in IAM conditions: several rights can't be
  conditioned by name, so part of the boundary would be our code's only.
- **One shared project, scoped by Resource Manager tags** (`resource.matchTag`): enforced by IAM as `aws` is, but a tag
  key and values for the operator to make and grant, and a binding call for every resource made.
