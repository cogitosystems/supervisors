# ADR-0051: An AWS harness's instance has a public address, in a VPC the supervisor makes per region, and admits nothing

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #10        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

An instance needs a subnet in its region, outbound HTTPS (its bundle, the platform, SSM's endpoints, Secrets Manager)
and no inbound at all (ADR-0048). A VPC is regional. A public IPv4 address costs about $0.005 an hour. A NAT gateway
costs about $0.045 an hour per availability zone, plus a charge per GB it processes. Many organizations delete
their accounts' default VPCs. `azure` makes a network per region, and gives each VM a public address and no inbound
rule (ADR-0032).

## Decision

- **The supervisor makes a VPC per region** on the first deploy there, in its group (ADR-0050): `cogito-<group>-<region>`
  (`10.0.0.0/16`), with an internet gateway, a route table sending `0.0.0.0/0` to it, one subnet `10.0.0.0/20` in the
  region's first available zone, and a security group `cogito-harnesses` with no inbound rule and all outbound. Each is
  tagged `cogito-group=<group>` and `cogito-network=<region>`. The supervisor never deletes them.
- **Each instance is given a public IPv4 address** at launch (`AssociatePublicIpAddress`), released with it.
- **A network found incomplete** (a supervisor died making it) is completed, found by its tags; nothing untagged is
  used.
- **An operator-given subnet, with no public addresses**, is #34, provisional and additive, as `azure`'s #28.

## Consequences

- No setting and no fixed cost; each harness pays for an address while it runs.
- Every instance has an address on the internet that admits nothing.
- One availability zone per region: a zone's outage stops that region's harnesses until it returns. Harnesses are
  single instances anyway.
- An account whose policies forbid public addresses waits for the provisional issue.

## Alternatives Considered

- **The region's default VPC** — nothing to make, but it is often deleted, and the supervisor would launch into a
  network it didn't make.
- **An operator-given subnet per region** — fits a landing zone, but a setting per region and a NAT gateway's or
  endpoints' fixed cost; kept for later, additive.
