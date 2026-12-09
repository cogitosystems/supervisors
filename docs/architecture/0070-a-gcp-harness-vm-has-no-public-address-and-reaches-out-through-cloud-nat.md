# ADR-0070: A GCP harness's VM has no public address and reaches out through Cloud NAT, which the supervisor makes per region in an auto-mode VPC

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-09 |
| Issue         | #51        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A harness's VM needs outbound HTTPS (its bundle, the platform, Debian's mirrors) and SSH from its supervisor alone
(ADR-0068), in the group's project (ADR-0069). A GCP VPC is global and its subnets regional, so a supervisor in one
region reaches VMs in every region over it. The regions are the catalogue's, which changes without redeploying the
template. `azure` and `aws` make their region's network on first deploy and give each machine a public address
(ADR-0032, ADR-0051).

## Decision

- **The template makes the VPC `cogito` in auto mode**: Google gives it a subnet in every region, at fixed ranges in
  `10.128.0.0/9`, and in every region added later. It makes one firewall rule: TCP 22 from the source tag
  `cogito-supervisor` (ADR-0071) to instances with the network tag `cogito-harness`. Nothing else is admitted.
- **On a region's first deploy the supervisor makes** the Cloud Router `cogito-<region>` and its Cloud NAT
  `cogito-<region>` (automatic addresses, all of the region's subnets). A missing one is made on the next deploy; one
  made by another supervisor of the project is found by its name. The supervisor never deletes them.
- **A VM has no external address.** It carries the network tag `cogito-harness`.

## Consequences

- No harness's VM is reachable from the internet, nor has an internet address.
- NAT is about $0.0014 per VM-hour (about $1 a month) plus $0.045 per GB processed: less than an address per VM.
- The supervisor makes no subnet: it needs `compute.routers.create`, `get` and `update`, in its project only.
- The project is the group's alone (ADR-0069), so auto mode's fixed ranges collide with nothing of the operator's; a
  VPC peered elsewhere is the operator's-subnet issue.
- An organization policy forbidding external addresses (`compute.vmExternalIpAccess`) doesn't stop it.
- An operator's own subnet (a shared VPC, a landing zone) is a provisional issue, as `aws`'s #34.

## Alternatives Considered

- **A public ephemeral address per VM, no NAT**: about $3.65 a month a VM, and every VM on the internet, admitting
  nothing.
- **The operator gives a subnet per region** (`Gcp:Subnets:<region>`): fits a landing zone, at a setting per region;
  later, if needed.
- **A custom-mode VPC whose subnets the supervisor makes**: a range per region for it to choose and two supervisors
  to agree on, for nothing auto mode doesn't give.
- **The template makes every region's network**: the catalogue's regions would also have to be the template's, two
  lists to keep in step.
