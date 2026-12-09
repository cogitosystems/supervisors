# ADR-0066: Protocol `1.9` breaks version 1 outright, as `1.2` did, because nothing that depends on it is live

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-09 |
| Issue         | #48        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

ADR-0064 adds a required `location` to every catalogue environment and removes `key`, and names an environment by its
location in work and machine messages. Version 1's rules allow neither within a major version: a breaking change is a
new major version under `/v2/`, served beside version 1 for twelve months (`protocol/README.md`, ADR-0011). No
supervisor or platform that depends on the environment's key is live. `1.2` took the same exception, removing
`holds_one_harness` outright because nothing had adopted it.

## Decision

- **The change is `1.9`, at today's routes, taken outright** as `1.2` was; the README's version history says so and why.
  There is no `/v2/` and no period in which both are served.
- **A `1.9` supervisor needs a `1.9` platform, and the reverse**: neither reads the other's older messages. Supervisors
  and the platform are upgraded together, and an existing supervisor is reinstalled with its new configuration
  (Principle 8: nothing is kept only for compatibility when a reinstall will do).
- **The rule stands for what follows**: this is not a precedent for breaking version 1 once anything depends on it.

## Consequences

- No supervisor configured with `Key` or `Environment` starts on `1.9`: its configuration is refused at start (exit 2),
  naming what replaces it.
- cogito2 implements `1.9` (cogitosystems/cogito2#299, #300) before any supervisor of `1.9` meets it.

## Alternatives Considered

- **Version 2 under `/v2/`**, beside version 1 for twelve months: the protocol's own rule, but it serves a version 1
  nobody runs, and doubles the routes on both sides for nothing.
- **`location` optional in `1.9`, required in `2.0`**: the platform could not rely on it, and the takeover it ends would
  stay possible for as long as a supervisor left it out.
