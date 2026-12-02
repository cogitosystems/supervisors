# ADR-0001: The supervisors start here standalone, without `hetzner` or `process`

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #4         |
| Supersedes    | —          |
| Superseded by | —          |

## Context

The supervisor's code lives in cogito2, beside two providers that are to stay private: `hetzner` (its own library,
compiled into the host by `IncludeHetzner`) and `process` (inside `Supervisor.Host`, to become `debug`,
cogitosystems/cogito2#259). The epic (#11) moves the code here first and reshapes it here (#1, #3). The question was
what happens to the private providers and to cogito2's copy during that reshaping.

## Decision

- **Only the public-bound code moves.** `Supervisor.Host` (with `local`), `Supervisor.Providers`, their unit tests, and
  the client libraries they build against. `hetzner` and `process` don't move: their code is removed from the moved
  host (`Providers/Process`, the `#if HETZNER` blocks, `IncludeHetzner`, and the tests that cover them).
- **The target state here has neither.** This repository's supervisors are `local`, later `azure` and `aws`.
- **No dependency in either direction until the code here is settled.** Nothing here references cogito2. cogito2's
  `supervisor/` and client libraries are not changed by this move, and cogito2 does not consume anything from here.
- **cogito2 rebuilds its private supervisors afterwards** (its host, `hetzner`, `debug`), on the code here once it is
  published. That work, and retiring cogito2's own `supervisor/`, are cogito2's, planned there and outside this epic's
  specs.

## Consequences

- The move is a one-way copy. Nothing in cogito2 has to keep working against code here while #1 and #3 reshape it, so
  names, packages and structure can change freely until it's published.
- Two copies exist and drift until cogito2 switches. A fix made in one is not made in the other; cogito2's copy is
  frozen in intent but not in fact.
- #3's plug-in point is designed for `local`, `azure` and `aws`, and for providers outside this repository, without
  `hetzner` or `debug` to validate against here. cogito2's rebuild is its first external user.
- Nothing here can lean on cogito2's suites. The moved unit tests and #5 are the only safety net.
- Specs here carry no cogito2 work while the copies are separate. *Cross-repository work* stays empty until cogito2
  starts consuming.

## Alternatives Considered

- **Strip on move and keep cogito2 in step until #3** — cogito2 would be changed or kept compatible during the
  reshaping, which constrains #1 and #3 for no benefit before anything here is published.
- **Extract `process` in cogito2 first, then move** — cogito2 work done for a copy it will rebuild anyway.
- **Do #3 as part of the move** — not one session, and it designs the plug-in point before the code is here to
  reshape.
