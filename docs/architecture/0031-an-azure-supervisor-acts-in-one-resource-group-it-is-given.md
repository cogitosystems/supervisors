# ADR-0031: An Azure supervisor acts in one resource group it is given, on what it named and tagged

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-04 |
| Issue         | #9         |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A harness's VM (ADR-0030) comes with a network interface, an OS disk and whatever gives it outbound access, and the
supervisor's identity needs a role to make and delete them. A provider acts only on what it can prove it made
(Principle 6). The catalogue's environments are Azure regions; a resource group holds resources of any region.

## Decision

- **An operator makes one resource group for the supervisors of an environment, grants each supervisor's identity
  *Contributor* on that group alone, and names it in the supervisor's configuration** (`Azure:Subscription`,
  `Azure:ResourceGroup`). The supervisor never acts outside it.
- **A harness's VM is named `harness-<id:N>` and tagged `cogito-harness=<id:N>` and `cogito-environment=<region>`.**
  Every action finds it by name; a VM so named without the matching tag is refused, and the action fails saying it is
  not a harness's.
- **What a VM is made with is deleted with it** (`deleteOption: Delete` on its OS disk, network interface and public
  address), so a removal is one delete, and a removal that finds no VM is done.
- The supervisors of one environment share its group; every action finds its VM from Azure alone, so any of them
  carries on what another began.

## Consequences

- A compromised supervisor reaches one resource group, not the subscription.
- The operator makes the group and the role assignment before the supervisor starts; the worked example does both.
- Two environments sharing a group would see each other's VMs by name, but never act on another environment's
  harness: a harness id is unique across the platform, and the tag names the environment.

## Alternatives Considered

- **A resource group per harness, made by the supervisor** — a removal deletes the group and leaves nothing, but the
  identity needs a role over the whole subscription.
- **A custom role of only the actions used** — least privilege, but a definition every operator maintains, which a new
  action breaks.
