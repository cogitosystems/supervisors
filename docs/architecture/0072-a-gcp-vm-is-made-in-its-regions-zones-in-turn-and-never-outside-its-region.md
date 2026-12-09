# ADR-0072: A GCP harness's VM is made in its environment's region alone, trying the region's zones that offer its type in turn

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-09 |
| Issue         | #51        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A Compute Engine VM and its disk live in one zone, and every zone is part of one region, in that region's metropolitan
area (`europe-west6-a`, `-b` and `-c` are all Zurich). The catalogue names regions (ADR-0064), and an environment
offered as a region is a promise about where a harness runs. The owner, 2026-12-09: "we don't want to say Switzerland
then release in the UK". A machine type may be offered in some of a region's zones and not others, and a zone can run
out of a type (`ZONE_RESOURCE_POOL_EXHAUSTED`).

## Decision

- **A VM is made only in its environment's region.** The provider never makes one, nor moves one, outside it. A region
  with no capacity for the type fails the action, and the platform tries again later.
- **The zones tried are the region's zones that offer the type and are `UP`, in name order.** A creation refused for
  capacity (`ZONE_RESOURCE_POOL_EXHAUSTED`, `ZONE_RESOURCE_POOL_EXHAUSTED_WITH_DETAILS`) is tried in the next zone; any
  other refusal (quota, a bad request, permission) fails the action at once. When every zone refuses, the action fails
  naming each zone and its refusal.
- **A made VM stays in its zone**: its disk is there. Starting a stopped VM in a zone out of capacity fails the action,
  to be tried again later; it is never made again elsewhere.
- A VM is found across its region's zones (an aggregated list filtered to the region), so its zone is never stored.

## Consequences

- GCP's commonest creation failure costs a second attempt in the same region, not a retry later that may fail the same
  way.
- A harness's region is exactly what its environment says, whatever the capacity: the owner may wait, never move.
- The reference the provider reports names the zone, so an operator can see where each VM is.

## Alternatives Considered

- **The first zone that offers the type, only**: simplest, but a stockout there fails every attempt until it clears.
- **Zones named per environment** (`Catalogue:Environments[].Zones`): a setting per region, and a stockout still needs
  one of the above.
- **Falling back to another region**: refused by the owner. A region is where the harness runs, not a preference.
