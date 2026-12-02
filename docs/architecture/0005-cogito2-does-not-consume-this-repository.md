# ADR-0005: cogito2 does not consume this repository; only private supervisor hosts do

| Field         | Value      |
|---------------|------------|
| Status        | Accepted, superseded in part |
| Date          | 2026-12-02 |
| Issue         | #1         |
| Supersedes    | —          |
| Superseded by | ADR-0006, in part: private hosts consume source, not packages |

## Context

ADR-0001 kept cogito2 and this repository apart *until the code here is settled*, leaving open whether cogito2 would
later consume the node libraries back (`Connection`, `Sealing`, `Secrets`, `Secrets.Azure`) as packages. The issue
(#1) assumed it would: the gateway and the platform use them too. Naming them (#1, D3) needed that answered.

## Decision

- **cogito2's platform and gateway never depend on this repository.** cogito2 keeps its own `Cogito2.Shared.*`
  libraries. The copies here are this repository's own, named for it, and duplication between the two is accepted.
- **Only private supervisor hosts consume this repository**: Cogito's host with `hetzner` and `debug`, in cogito2 or in
  a repository of its own (for example `supervisors-private`). They consume the host library and the provider
  abstractions (#3) as packages, and whatever those bring with them.
- **The libraries here are named for the supervisor**: `Cogito.Supervisor.Connection`, `.Sealing`, `.Secrets`,
  `.Secrets.Azure`, `.Host`, `.Providers`.

## Consequences

- Nothing here constrains cogito2's code, and nothing in cogito2 constrains this repository's, beyond the protocol.
- **The protocol is the only thing keeping the two in step.** The client side of the wire is implemented twice: here,
  and in cogito2's gateway. So is `Sealing`'s HPKE, which the platform opens what a supervisor seals with. A change on
  either side that the other doesn't make breaks the wire. #2's written protocol, its schemas and its test vectors
  (sealing included) are what catch that, and must cover both copies.
- Fixes to the shared logic (a connection retry, a sealing bug) are made twice, by hand.
- The bundle-check library (#1) no longer has to serve Setup, which keeps its own. It serves only what runs bundles
  here, or a private host.
- Package consumers are Cogito's private hosts and anyone writing a provider of their own. That shapes the feed (#1).

## Alternatives Considered

- **cogito2 consumes the node libraries back as packages** — one implementation of each side of the wire, but cogito2
  then depends on a public repository's release cadence, and the libraries' names and API become a contract with
  cogito2.
- **Keep the `Cogito2.Shared.*` names here** — they'd read as cogito2's code, which these copies no longer are.
