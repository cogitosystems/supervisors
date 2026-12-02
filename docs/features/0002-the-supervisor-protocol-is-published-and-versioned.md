# Feature 0002: The supervisor protocol is published and versioned

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #2 |
| ADRs   | ADR-0010, ADR-0011, ADR-0012 |

## Narrative

> As someone writing or running a supervisor outside Cogito
> In order to build one that keeps working with Cogito² as both change
> I want the protocol between a supervisor and the platform written down and versioned

## What has changed since the issue was written

- **Two implementations of the client side** ([ADR-0005](../architecture/0005-cogito2-does-not-consume-this-repository.md)):
  this repository's `Cogito.Supervisor.Connection` and `.Sealing`, and cogito2's `Cogito2.Shared.*`, used by the
  gateway. The platform opens what either seals. The written protocol, its schemas and test vectors are now what keeps
  them in step, not a shared library.
- **Forks** ([ADR-0006](../architecture/0006-nothing-is-published-as-a-package-supervisors-are-extended-by-forking.md),
  [ADR-0009](../architecture/0009-each-provider-is-a-variant-with-its-own-executable.md)): a variant with its own
  provider must be able to connect, so the protocol is what a fork relies on.
- **Not in the protocol any more:** `--provider` (#3 D3). The reported kind is the variant's.

## Grounding (cogito2 `wip`, 2026-12-02)

### The routes

The client (`Cogito2.Shared.Connection`) is shared by both node kinds, by route segment (`Connector`: `harnesses` /
`supervisors`). A supervisor uses, under `/supervisors/{id}/`:

| Route | Purpose |
|---|---|
| `POST enroll` | First connect: identity key, host report, kind; refusals `urn:cogito2:supervisor:kind`, `…:machine-taken` |
| `POST heartbeat`, `POST goodbye` | Presence (cogito2 ADR-0216): every 30 s, 90 s deadline; the host report (`os`, `architecture`, `version`) |
| `GET events` | The signed event stream: `ready`, `work`, `preflight` (`EventStream`) |
| `GET work`; `POST work/{harness}/report`; `GET work/{harness}/key` | Assignments (with their epoch, `runtime`, `bundles`), phase reports, the connection key handed to Setup; `…:assignment-lost`, `…:too-many-harnesses` |
| `POST catalogue` | The environments and sizes it declares |
| `POST preflight` | Its preflight report |
| `POST storekey` | The released store key (key source `cogito2`, cogito2 ADR-0276) |

`configuration`, `configuration/report`, `secrets`, `secrets/ack` and `secrets/report` are the harness's only. They
come with the copied library but aren't the supervisor protocol.

Signed requests carry `X-Cogito-Timestamp` and `X-Cogito-Signature` over `"{nodeId}\n{timestamp}"` and a purpose
(`SignedRequestHandler`). Refusals exit 3, 4 or 5 (cogito2 ADR-0334). Sealing is HPKE, RFC 9180 (`Sealing`), also
reproduced by the web app's `sealing/hpke.ts`.

### Versioning today

None. Nothing in a request names a protocol version. The host report's `version` is the program's, shown to people,
not used to decide anything (cogito2 ADR-0216). The platform serves one protocol: the current one.

### Provider kinds (epic notes E7)

cogito2 ADR-0254: the kind is a slug (1–32 lower-case letters, digits, hyphens) **the supervisor reports at enrolment**,
"so a supervisor someone writes for another provider needs no platform change". An environment adopts its first
supervisor's kind. **But two behaviours hang off the kind's name**, in `ProviderKind` (`api/src/Cogito2.Model`):

- `IsMachineBound => Value is "local" or "process"`: one supervisor per environment (cogito2 ADR-0339), a catalogue of
  exactly one environment (`SupervisorCatalogueEndpoints.cs:59`).
- `HoldsOneHarness => Value == "local"`.

So a fork's machine-bound variant named anything else is treated as a cloud provider by the platform, and `process`
renamed `debug` (cogitosystems/cogito2#259) loses its machine-boundness. Meanwhile the supervisor already knows the
answer: its registration's `MachineBound` (#3). The protocol should carry it.

### Precedent

`cogito2/gateway/contract/` holds the runtime contract's JSON Schemas (`agent.schema.json`, `models.schema.json`, …),
samples, and a README, beside the code.

## Decisions

### D1 — Where the protocol lives *(decided: [ADR-0010](../architecture/0010-the-protocol-is-written-down-here.md))*

Here, under `protocol/`, owned here: prose, JSON Schemas, samples and test vectors. This repository's client is tested
against them; cogito2 checks its side against a recorded copy.

### D2 — Versioning *(decided: [ADR-0011](../architecture/0011-the-protocol-is-versioned-by-its-rules-not-on-the-wire.md))*

No version on the wire. The document is `1.0`; additive-only within a major; readers ignore what they don't know
(both sides already do); a breaking change is a new route prefix, the old served twelve months, then `410`.

### D3 — Provider kinds' behaviour *(decided: [ADR-0012](../architecture/0012-a-supervisor-reports-what-its-kind-means.md))*

Enrolment carries optional `machine_bound` and `holds_one_harness`, from the registration; an environment adopts them
with its kind. Absent, the platform reads the name as today. cogito2 work: a cogito2 issue (below). #3's
`ProviderRegistration` gains `HoldsOneHarness`.

### D4 — Scope *(decided: all six parts)*

The prose, the schemas, the vectors, the client tested against them, the two enrolment fields (ADR-0012), and Setup's
launcher contract. The launcher contract is written here on the same terms as the platform protocol (ADR-0010): owned
here, cogito2's Setup checking against a copy. Whether the plan fits one session is settled at the plan.

## Problem

The protocol between a supervisor and the platform exists only as code, in two copies (ADR-0005). Nothing says what a
fork's variant must send to connect, what the platform promises to keep serving, or how the two client copies are
checked against each other. Nor does anything say what the supervisor expects of the Setup it drives.

## Acceptance Signals

- Someone writing a provider reads `protocol/` and knows every request their supervisor makes, every answer and
  refusal, how to sign and seal, and how long a protocol version is served, without reading code.
- This repository's CI fails if the client sends a body the schemas reject, or signs or seals differently from the
  vectors.
- A variant reporting `machine_bound` gets one-supervisor environments from the platform, once cogito2 adopts it.

## Architectural Fit

[ADR-0010](../architecture/0010-the-protocol-is-written-down-here.md) (written down here; cogito2 checks a copy),
[ADR-0011](../architecture/0011-the-protocol-is-versioned-by-its-rules-not-on-the-wire.md) (versioned by rules), and
[ADR-0012](../architecture/0012-a-supervisor-reports-what-its-kind-means.md) (the kind's meaning reported). No change
to how the supervisor behaves beyond the two enrolment fields.

## Compatibility

- **The protocol:** version `1.0` is today's protocol, written down; the routes stay where they are.
- **Enrolment:** two optional fields added. A platform that doesn't know them ignores them (ADR-0011).
- **Store, command line, exit codes:** unchanged.

## Requirements

### Functional

- **R1 — The prose.** `protocol/README.md` (what the protocol is, its version `1.0`, the versioning rules of ADR-0011,
  conventions: snake_case JSON, problem details for refusals, readers ignore what they don't know) and one page each:
  `enrolment-and-presence.md`, `work.md` (the event stream, assignments, reports, the connection key handed to Setup),
  `catalogue-and-preflight.md`, `store-key.md`, `signing.md`, `sealing.md`, `refusals.md` (every problem type, and the
  exit codes 2–5 a supervisor ends with), and `launcher.md`.
- **R2 — Schemas.** `protocol/schemas/` holds JSON Schema (2020-12) for each supervisor body: `enroll-request`,
  `signed-beat`, `release-request`, `release-response`, `work-assignments`, `work-report`, `connection-key-request`,
  `preflight-report`, `catalogue`, `problem`, and `machine-status` (the launcher's `status` line). Each allows
  additional properties (readers ignore what they don't know). `protocol/samples/` holds one valid sample each.
- **R3 — Vectors.** `protocol/vectors/signing.json` (a key pair, node id, timestamp, purpose, and the expected
  signature), `protocol/vectors/sealing.json` (an HPKE suite, recipient key pair, info, plaintext, and a sealed message
  that opens to it). Generated once from today's `Sealing`, with test keys.
- **R4 — The client tested.** `tests/Cogito.Supervisor.Protocol.Tests`: each sample validates against its schema; each
  body the client serializes (built as the client builds it) validates against its schema; the client's signature
  matches the signing vector; the client opens the sealing vector's message, and what it seals opens with the vector's
  recipient key.
- **R5 — The enrolment fields.** `EnrollRequest` gains `machine_bound` and `holds_one_harness`, from the variant's
  registration; `ProviderRegistration` gains `HoldsOneHarness` (false by default); `LocalRegistration` reports
  `true`/`true`. The enrolment page and schema say what the platform does with them and without them.
- **R6 — The launcher contract.** `launcher.md`: the launcher's path and the sudoers rule; its targets (`status`,
  `install`, `upgrade`, `start`, `stop`, `restart`, `uninstall`, `purge`) and options (`--bundle <path>`, `--key -`
  with the key on standard input alone); `status`'s last-line JSON (`machine-status`); exit codes, and how a `sudo`
  refusal is told apart.

### Non-functional

- **Security** — the vectors use test keys made for them. Nothing in `protocol/` is a secret. `signing.md` and
  `sealing.md` say what each purpose and `info` binds, so a fork can't sign something the platform would read as another
  purpose.

## Acceptance Criteria

> **R4 — a body the schema rejects**
> Given the client builds a `WorkReport` without a field the schema requires
> When the protocol tests run
> Then the test for `work-report` fails, naming the property

> **R4 — samples**
> Given `protocol/samples/`
> When the protocol tests run
> Then every sample validates against the schema it's named for

> **R4 — signing**
> Given `vectors/signing.json`
> When the client signs the vector's node id and timestamp for its purpose with the vector's key
> Then the signature verifies with the vector's public key, and a signature for another purpose doesn't

> **R4 — sealing, both ways**
> Given `vectors/sealing.json`
> When the client opens the vector's sealed message with the recipient's private key
> Then it reads the vector's plaintext; and what the client seals to the recipient's public key opens with its private key

> **R4 — sealing, tampered**
> Given the vector's sealed message with one byte changed
> When the client opens it
> Then it refuses

> **R5 — the fields sent**
> Given the `local` variant
> When it enrols
> Then its request carries `machine_bound: true` and `holds_one_harness: true`, and validates against `enroll-request`

> **R5 — a registration that says nothing**
> Given a registration that sets neither property
> When it enrols
> Then the request carries `machine_bound: false` and `holds_one_harness: false`

> **R2 — forward compatibility**
> Given a `work-assignments` body with a property the schema doesn't name
> When it's validated, and when the client reads it
> Then it validates, and the client reads the assignment, ignoring the property

> **R6 — machine status**
> Given a `status` output whose last JSON line is a sample of `machine-status`
> When `MachineStatus.Parse` reads it
> Then it reads every field the schema names

## Scope Boundaries

Not in scope:

- The harness's routes (`configuration`, `secrets`), which the copied library also holds: the gateway's protocol, not
  the supervisor's.
- The platform's side: endpoints, storage, the environment adopting the fields (cogito2, below).
- A version 2, the `410` problem type and its exit code (ADR-0011: defined with the first major version).
- Removing the harness's routes from the copied library.
- The bundle format and its signature (Setup's, cogito2 ADR-0282; this repository's copy, ADR-0007).

## Design

```
protocol/
  README.md                    the protocol, 1.0; conventions; versioning (ADR-0011)
  enrolment-and-presence.md    enroll, heartbeat, goodbye; the host report; machine_bound, holds_one_harness
  work.md                      events (ready, work, preflight); work; work/{harness}/report; work/{harness}/key
  catalogue-and-preflight.md   catalogue; preflight
  store-key.md                 storekey (key source cogito2)
  signing.md                   X-Cogito-Timestamp, X-Cogito-Signature, purposes
  sealing.md                   HPKE (RFC 9180): suite, info per purpose
  refusals.md                  problem types; exit codes 2, 3, 4, 5
  launcher.md                  Setup's launcher: targets, options, status, exit codes
  schemas/*.schema.json
  samples/*.json
  vectors/signing.json, sealing.json
tests/Cogito.Supervisor.Protocol.Tests/
  SchemaTests.cs               samples, client bodies, forward compatibility
  SigningVectorTests.cs
  SealingVectorTests.cs
  MachineStatusTests.cs
```

Schema validation in the tests uses `JsonSchema.Net` (nuget.org). The schemas are copied into the test output.

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| Accept `machine_bound` and `holds_one_harness` at enrolment, adopt them on the environment, read them in place of `ProviderKind`'s names, and refuse a supervisor whose reported behaviour differs from its environment's (ADR-0012) | cogitosystems/cogito2#262 | Open |
| Keep a copy of `protocol/` in its tests, by commit, and check the platform's supervisor endpoints, its gateway client and Setup's launcher against it; commit to ADR-0011's twelve months (ADR-0010) | cogitosystems/cogito2#263 | Open |

## Implementation Plan

First half, the written protocol (R1, R2, R6's prose):

1. `protocol/README.md` and the conventions.
2. One page per area, from `ConnectionClient*.cs`, `ConnectionContracts.cs`, `SignedRequest.cs`, `Hpke.cs`,
   `SetupActions.cs` and `MachineStatus.cs`, read here after #4 and #1.
3. The eleven schemas and their samples.

Second half, the checks and the fields (R3, R4, R5):

4. Generate the vectors with a throwaway program over `Cogito.Supervisor.Sealing`, with fresh test keys.
5. `Cogito.Supervisor.Protocol.Tests`: schema, vector and machine-status tests.
6. `EnrollRequest`, `ProviderRegistration.HoldsOneHarness`, `LocalRegistration`, and the client sending the fields;
   R5's tests.

## Testing Strategy

| Scenario | Layer | How |
|---|---|---|
| Schemas, samples, forward compatibility | Unit | `SchemaTests` |
| Signing, sealing | Unit | the vector tests |
| Machine status | Unit | `MachineStatusTests` |
| The fields sent | Unit | `Cogito.Supervisor.Connection.Tests` |
| The prose is right | Manual | A reader who hasn't seen the code writes the request bodies for an enrolment and a report from the pages alone, and they validate |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Open the two cogito2 issues above | Owner, at link-back | Done (cogitosystems/cogito2#262, #263) |

## Open Questions

None.

## Definition of Ready

Walked 2026-12-02 with the owner.

| Item | | Where |
|---|---|---|
| Narrative | Met | Narrative (the issue's) |
| Independent | Met | Depends on #4, #1 and #3, all Ready and earlier in the revised order (Sequencing). The cogito2 work isn't a dependency: the fields are optional, and the platform ignores them until it adopts them (ADR-0011, ADR-0012). |
| Single session | Met | Implementation Plan: six steps, mostly writing from code already read; the first half is a usable stopping point |
| Negotiable | Met | Requirements state outcomes |
| Testable | Met | Testing Strategy, with a manual check of the prose |
| Gherkin scenarios | Met | Acceptance Criteria: happy (samples, signing, sealing, fields sent), sad (a rejected body, a tampered seal, another purpose's signature), edge (forward compatibility, a registration that says nothing) |
| Acceptance signals | Met | Acceptance Signals |
| Test layers | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design: `protocol/`'s pages, schemas, vectors; the test project |
| Cross-repository work | Met | Two cogito2 issues, to open at link-back |
| Compatibility surfaces | Met | Compatibility: version 1.0 is today's protocol; two optional enrolment fields |
| Nothing unpublishable | Met | The protocol is meant to be public; the vectors use fresh test keys |
| Private dependencies named | Met | None; `JsonSchema.Net` is from nuget.org |
| ADRs | Met | ADR-0010, ADR-0011, ADR-0012 |
| Secrets | Met | No secret in `protocol/`; signing and sealing pages say what each purpose binds |
| Access | Met | Unchanged |
| Observability | Met | Unchanged |
| Failure modes | Met | Covered by the protocol pages: refusals and exit codes (`refusals.md`), retries, a protocol version no longer served (ADR-0011) |
| Non-development tasks | Met | Non-Development Tasks |

## Implementation Notes

- **The fields come from the registration's connector.** `ProviderRegistration.Connector` is
  `Connector.Supervisor with { Provider = Kind, MachineBound, HoldsOneHarness }`, and `SupervisorProgram` uses it, so the
  host and the tests build the enrolment from one place. `Connector` gained `MachineBound` and `HoldsOneHarness`;
  `EnrollRequest` gained them as `bool?`, sent only with a `provider`, so a connector that names none (the gateway's)
  sends neither, as before.
- **Two vectors' extras.** `signing.json` also holds a beat (its assertion and signature), since `heartbeat` and
  `goodbye` are signed in the body by another rule; `sealing.json` holds the recipient's private key as the raw scalar
  `d`, base64url, for implementations outside .NET. Both were made by a throwaway program over
  `Cogito.Supervisor.Sealing` with fresh keys, not kept.
- **What the pages say beyond the code read.** The platform's side (status codes, the five-minute clock skew, the 256 KiB
  body limit, the stream's 20 s comments and 10 min life, the catalogue's and preflight's limits, Setup's exit codes and
  `status`) was read from cogito2 `wip` at `3007f797`, and the schemas follow its validation. `target.run` is `running`,
  `stopped` or `absent`. Setup's `check`, `reconnect`, `windows-dev`, `--key-source` and `--folder` are named in
  `launcher.md` as not used by a supervisor.
- **Tests.** `Cogito.Supervisor.Protocol.Tests` (52): every schema has its sample and the sample validates; every
  schema allows a property it doesn't name; a `work-report` without `phase` fails naming it; the client's bodies for
  every supervisor route, sent through a recording handler and built as the services build them, validate (`local`'s
  enrolment with `true`/`true`, a registration that says nothing with `false`/`false`); the client reads an assignment
  with unknown properties, and the problem sample; the signing and sealing vectors (the client's canonical string and
  signature through `SignedRequestHandler`, another purpose not verifying, a beat; opening, sealing, four tampered bytes
  and another `info` refused); `MachineStatus.Parse` reads every field the schema names. `JsonSchema.Net` 9.7.1
  validates with format checks on. `Connection.Tests` checks the fields are sent with a provider and not without.
- **The manual check** (Testing Strategy): a fresh agent given only `README.md`, `enrolment-and-presence.md`, `work.md`
  and `signing.md` wrote an enrolment and two reports that validate, and the canonical string of a signed `GET work`.
  Where it had to guess, the pages now say: which properties are required, that a failure's why is the `message`, that
  the ending report repeats the last phase, that the canonical string has no trailing line feed, the problem types'
  prefix, joining routes to the address, and sending both enrolment fields or neither.
- **Verified** with `./build.cmd` (528 tests) and on Linux in the .NET 10 SDK image from a fresh clone
  (`./build.sh default smoke`: 522 passed, the 6 Windows-only skipped).

## References

- #2, #3, #7, #11; cogito2 ADR-0216, ADR-0254, ADR-0270, ADR-0276, ADR-0278, ADR-0300, ADR-0323, ADR-0334, ADR-0339,
  ADR-0499; cogitosystems/cogito2#175 (moved here), #259

## Sequencing *(decided: after #3)*

#2 is implemented after #3, which creates `ProviderRegistration` and `LocalRegistration` that R5 extends. The epic's
order becomes #4, #1, #3, #2. The plan is one session, in two halves: the written protocol (steps 1–3) is a usable
stopping point if the session runs short, and the checks and fields (4–6) follow.
