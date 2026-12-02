# ADR-0013: The supervisor is tested end to end against a stand-in platform

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #5         |
| Supersedes    | —          |
| Superseded by | —          |

## Context

cogito2's `Supervisor.Tests.Docker` (cogito2 ADR-0306) tests the whole system: the platform's private image, Ironclad,
a supervisor deploying through `process`, the gateway and the echo runtime. None of it is public, `process` isn't here
(ADR-0001), and this repository depends on no other (Principle 7).

The other components are tested the same way as each other: each against stand-ins for its neighbours. nova against a
copy of the runtime contract; the gateway against `FakePlatform`, `FakeRuntime` and `UpstreamStub`. The releases
repository runs nothing: it checks composition. Only cogito2 runs the real pieces together.

## Decision

- **"End to end" here means the supervisor end to end**: the real supervisor program, run as a process, against a
  stand-in platform and a test provider, from enrolment to reports.
- **The stand-in platform** is an in-process server in the test suite speaking `protocol/` (ADR-0010). It checks every
  body it receives against the schemas, and the tests drive it: they give work, change plans, and read what was
  reported.
- **The system end to end stays in cogito2**, over its private host, against its copy of the protocol
  (cogitosystems/cogito2#263).
- A stand-in tests the supervisor, not the platform: what the platform does with a report is cogito2's to test.

## Consequences

- This repository's CI needs nothing of cogito2's: no image, no login, no secret.
- The stand-in and the real platform can drift only as far as the schemas allow; both are held to `protocol/`.
- A behaviour that needs the real platform's logic (adopting a kind, deriving actions) isn't tested here.

## Alternatives Considered

- **A public platform test image from cogito2**, with a seeded Ironclad: the real platform, but a public surface for
  cogito2 to keep, and a dependency on another repository's image.
- **Both** — the image's cost, for what cogito2's own suite already proves.
