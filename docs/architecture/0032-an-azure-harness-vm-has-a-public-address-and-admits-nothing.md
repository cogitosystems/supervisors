# ADR-0032: An Azure harness's VM reaches out through a public address of its own and admits nothing

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-04 |
| Issue         | #9         |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A harness's VM (ADR-0030) needs a subnet in its region and outbound HTTPS: for its bundle, for its gateway's connection
to the platform, and for the VM agent to return a Run Command's result. It needs no inbound traffic, since the
supervisor never reaches it over the network. Subnets of new virtual networks have no default outbound access, so
outbound is a NAT gateway, a load balancer's outbound rules, or a public address on the VM. The supervisor acts only
in its resource group (ADR-0031).

## Decision

- **The supervisor makes a virtual network per region, on its first deploy there**, in its group: `cogito-<region>`,
  one subnet, tagged `cogito-network=<region>`. It is shared by the region's harnesses and never deleted by the
  supervisor; an operator may delete an empty one, and the next deploy makes it again.
- **Each VM has a Standard public IPv4 of its own**, made and deleted with it (ADR-0031). A Standard address admits
  no inbound traffic unless a network security group allows it; the supervisor makes no security group and opens no
  port.
- **Nothing is configured**: no subnet, address range or egress setting.

## Consequences

- No fixed cost per region; about a Standard IPv4's price per harness (~$3.65 a month at list price), around a tenth
  of a small VM's. Above roughly nine harnesses in a region a NAT gateway would be cheaper.
- Each VM has an address on the internet, closed to inbound traffic. An account whose policy forbids public addresses
  can't use `azure` until an operator-given subnet is supported, which is additive (#28, provisional).
- The supervisor's role on its group (ADR-0031) covers the network it makes.
- Every region's network uses the same private address range; they are never peered, so it doesn't matter.

## Alternatives Considered

- **An operator-given subnet per region**, with egress of their choosing (a NAT gateway, a firewall), and no public
  address on a VM — fits a landing zone, at a setting per region and a NAT gateway's fixed price (~$33 a month) per
  region where none exists. Deferred to #28.
- **Both, the subnet when configured** — twice the code and tests before any account needs the second.
- **A free public IPv6 address instead of the IPv4 one** — Azure charges nothing for public IPv6 addresses (bandwidth
  is priced as for IPv4), but a VM can't be IPv6-only: its NIC must have an IPv4 configuration, and with no IPv4 egress
  it can't reach IPv4-only destinations. Those include the Azure endpoints Run Command returns its results through
  (ADR-0030), and possibly the bundle's address and the platform. Reaching them over IPv6 would need NAT64, which only a
  StandardV2 NAT gateway gives, so this is the NAT gateway's fixed price again. Revisit if Azure supports IPv6-only VMs.
