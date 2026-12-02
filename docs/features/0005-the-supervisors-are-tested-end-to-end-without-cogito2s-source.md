# Feature 0005: The supervisors are tested end to end without cogito2's source

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #5 |
| ADRs   | ADR-0013 |

## Narrative

> As a contributor to the supervisors
> In order to know a change works against the platform before it's merged
> I want the supervisors tested end to end without cogito2's source

## What has changed since the issue was written

- **The protocol is written down here** (#2, [ADR-0010](../architecture/0010-the-protocol-is-written-down-here.md)),
  with schemas and vectors, and cogito2 checks the platform against a copy of it (cogitosystems/cogito2#263). A stand-in
  platform here can be built against the same schemas, and both sides are held to them.
- **`process` isn't here, and there's no test provider yet beyond #3's R6** (a fake variant proving registration).
- **`local` needs root, systemd and Setup**, and Setup isn't here: the archive has no launcher until #7 settles where
  it comes from (epic notes E5).
- **The real gateway and the echo runtime** are cogito2's, in its private release bundles.

## Grounding (cogito2 `wip`, 2026-12-02)

`supervisor/tests/Supervisor.Tests.Docker` (cogito2 ADR-0306) runs the API's private image with Ironclad and the
shared test environment, and deploys through `process`:

| Test | What it proves | Needs |
|---|---|---|
| `AHarnessAddedIsDeployedAsAGatewayThatConnects` | Work reaches the provider; the harness connects | Platform, gateway |
| `AHarnessIsStoppedAndStartedAsItsPlanSaysAndRemovedAsItsOwnerSays` | The plan's run state and removal are followed | Platform, provider |
| `ARestartIsANewProcess` | A restart is honoured | Provider |
| `AGatewayOutlivesItsSupervisor` | Harnesses survive the supervisor | Provider |
| `TheLocalProviderWithoutItsLauncherIsNotReadyAndItsHarnessWaits` | Preflight says not ready, reported | Platform, `local` |
| `WithoutAGatewayBuildItSaysSoStartsAndIsNotReady` | A missing build is reported | Platform |
| `AnUpdateRunsTheNewGatewayOnTheSameData` | Version update | Platform, gateway |
| `AVersionTheProviderDoesNotHaveFailsNamingIt` | A bad version is reported | Platform, provider |
| `AnAgentAddedAndConfiguredReachesTheRuntime` | The harness's configuration reaches the runtime | Platform, gateway, runtime |

Most of what these prove about the **supervisor** is that it follows what the platform says and reports back
correctly. Only the last, and the "connects" half of the first, are about the gateway and platform together.

## Decisions

### D1 — Approach *(decided: (b), [ADR-0013](../architecture/0013-the-supervisor-is-tested-end-to-end-against-a-stand-in-platform.md))*

- **(a) A public platform test image from cogito2**, with a seeded Ironclad. The real platform, but a new public surface
  for cogito2 to keep, and this repository's CI then depends on another repository's image (Principle 7).
- **(b) A stand-in platform here**: an in-process ASP.NET Core server speaking `protocol/` (enrol, beat, events, work,
  reports, catalogue, preflight, store key), its bodies checked against the schemas, driven by the tests; and a test
  provider recording what it's asked to do. The supervisor's whole loop is tested with nothing of cogito2's. The real
  platform-and-gateway run stays in cogito2, against its copy of the protocol (cogitosystems/cogito2#263).
- **(c) Both.**

#### The owner's proposal (2026-12-02): official supervisors are released by `cogitosystems/releases`

As harness releases are (cogito2 ADR-0452, ADR-0454): this repository only builds the supervisor, as nova builds its
runtime and cogito2 its gateway. The private `cogitosystems/releases` composes, signs and publishes official
supervisors to `downloads.cogito2.ai`, with an index. The platform labels a supervisor installed from there
**Official**; a fork's still works, labelled **Custom**.

What it settles for #5: the real end-to-end run, against the real platform and gateway, belongs to the releases
pipeline, as the gate before an official supervisor is published. It's private, so it can use the platform's private
images. This repository then needs only (b), the stand-in, to know a change is right before it's merged.

What it changes elsewhere (not #5's to decide):

- **#12** becomes "this repository publishes builds the releases repository can fetch", and the composing, signing,
  index and installer move to `cogitosystems/releases`.
- **The label** is new work: how the platform tells an official supervisor from a custom one. Principle 3 (the platform
  trusts nothing reported) bites: a supervisor saying it's official can be a fork saying so. Matching a reported version
  and build digest against the index is forgeable, but only by the machine's own owner, about their own supervisor.

#### How the other components are tested (grounded 2026-12-02)

| Component | Its own tests stand in for | The real neighbours together |
|---|---|---|
| nova (runtime) | the gateway: a copy of the runtime contract (`contract/SOURCE` names the cogito2 commit), tested in-process | nowhere in nova |
| gateway (cogito2) | the platform (`FakePlatform`, `Gateway.Host.Tests`), the runtime (`FakeRuntime`), upstreams (`UpstreamStub`) | — |
| releases | nothing runs: `Build.Tests` checks composition (a bundle is what Setup reads, pins, checksums, signatures) | nowhere in releases |
| everything | — | cogito2's `Supervisor.Tests.Docker`: the platform's image, a supervisor (`process`), the gateway and the echo runtime |

So "end to end" means two things:

1. **The supervisor end to end**: the real supervisor program, running as a process, against a stand-in platform and a
   test provider. This is what the gateway and nova do for their own components, and it needs nothing of cogito2's.
2. **The system end to end**: the real platform, supervisor, gateway and runtime together. Only cogito2 does this, and
   the releases repository doesn't run anything. It stays in cogito2, over its private host (`debug`), as the issue
   already says it would.

Correction to the note above: the releases pipeline wouldn't run the system end to end; it checks composition, as it
does for harnesses.

### D2 — The provider the suite deploys through *(decided: (a), a test variant)*

`tests/Cogito.Supervisor.EndToEnd.Variant`: a thin executable over the host library, as ADR-0009's variants are, first
planned with records in a folder, then amended (below) to run real echo harnesses. `local` in a systemd container isn't planned; `local`'s
logic is covered by its unit tests (`Cogito.Supervisor.Providers.Local.Tests`, #3) and by hand (#3's Testing Strategy).

**Amended by the owner (2026-12-02): the test variant operates a real echo harness.** Its provider runs the published
echo release (`https://downloads.cogito2.ai/harness/index.json`: echo 1.0.0, gateway 0.6.0 and the echo runtime, for
linux-x64, linux-arm64 and win-x64), as cogito2's `process` provider does (`ProcessProvider`, ~400 lines, private, so
written fresh): download the bundle the assignment names, check its SHA-256 and signature
(`Cogito.Supervisor.Bundles`, ADR-0007), `gateway connect --data <folder> --key - --key-source cogito2` with the
connection key from `work/{harness}/key` on standard input, then start the gateway and the runtime detached, their
process ids kept, so they outlive the supervisor. The bundle is public, so this needs nothing private; it does need the
network once (the bundle is cached under `artifacts/`).

So the gateway connects to the stand-in, through the **harness** routes, which aren't in `protocol/` (#2 left them out:
they're the gateway's protocol, cogito2's to own). See D4.

### D4 — How far the stand-in serves the gateway *(decided: (a), connect and beat)*

The stand-in serves the harness's `enroll`, `storekey`, `heartbeat` and `goodbye` (the supervisor's bodies, so the same
schemas), and answers `configuration` and `secrets` with nothing to do. What the gateway does with its configuration is
the gateway's, tested in cogito2. Checked 2026-12-02: echo 1.0.0's linux-x64 bundle matches the index's SHA-256, and its
`bundle.pem` is Setup's `bundle-1`, which `Cogito.Supervisor.Bundles` holds (ADR-0007).

### D3 — The store key *(decided with the design)*

The variant runs with key source `cogito2`: the stand-in serves `storekey`, sealing a store key to the supervisor's
ephemeral key with HPKE. That exercises enrolment, signing and sealing end to end, and needs no systemd or DPAPI. The
gateways it starts use `cogito2` too, as `process` started them.

## Problem

The supervisor's only end-to-end suite is cogito2's, over private images, Ironclad, secrets and the private `process`
provider. Nothing here proves that the supervisor program, as built, enrols, deploys and runs real harnesses as its
work says, and reports back.

## Acceptance Signals

- A contributor runs `./build.sh test` with no login and no secret, and the end-to-end suite runs with the rest, in
  under five minutes. The only network it uses beyond loopback is one download of the echo bundle, cached after.
- A change that breaks the supervisor's loop (enrolment, events, work, deploying, reports, refusals) fails the suite
  with a message naming what the stand-in saw or didn't.
- A body the supervisor or a gateway sends that `protocol/`'s schema rejects fails the suite.

## Architectural Fit

[ADR-0013](../architecture/0013-the-supervisor-is-tested-end-to-end-against-a-stand-in-platform.md) (a stand-in
platform), over [ADR-0010](../architecture/0010-the-protocol-is-written-down-here.md)'s schemas,
[ADR-0009](../architecture/0009-each-provider-is-a-variant-with-its-own-executable.md)'s variants and
[ADR-0007](../architecture/0007-the-bundle-check-is-copied-from-setup.md)'s bundle check. No production code changes.

## Compatibility

None: tests only. The test variant is never archived or released.

## Requirements

### Functional

- **R1 — The test variant.** `tests/Cogito.Supervisor.EndToEnd.Variant`: `Main` calls `SupervisorProgram.Run` with
  `EchoRegistration` (kind `echo-test`, switch `--harnesses` → `Echo:Folder`, not machine-bound, several harnesses).
  Its `EchoProvider` (`IHarnessProvider`), for each assigned harness, in `<folder>/<harness>/`:
  - **deploys**: downloads the assignment's bundle for this machine's rid (`WorkBundle.Address`), checks its SHA-256
    and its signature (`Cogito.Supervisor.Bundles`), extracts it, and runs `gateway/Cogito2.Gateway.Host connect --data
    <folder> --key - --key-source cogito2` with the harness's connection key (`work/{harness}/key`) on standard input
    only;
  - **starts**: the gateway (`--data`, `--key-source cogito2`, `--urls http://127.0.0.1:0`, free loopback ports for its
    proxies) and the runtime (`runtime/Cogito2.Gateway.EchoRuntime --socket <folder>/runtime.sock`), detached, their
    process ids in `gateway.pid` and `runtime.pid`, so they outlive the supervisor;
  - **stops**, **restarts**, **updates** (a new version on the same data) and **removes** (stops, then deletes the
    folder);
  - declares one environment and one size in its catalogue, and one preflight check (the folder is writable).
  Every action is safe to repeat, as `process`'s were.
- **R2 — The stand-in platform.** `tests/Cogito.Supervisor.EndToEnd/StandIn/`: an ASP.NET Core server on a loopback
  port, serving the supervisor routes of `protocol/` and, for gateways, the harness's `enroll`, `storekey`,
  `heartbeat` and `goodbye`, with `configuration` and `secrets` answering nothing to do. It verifies each signed
  request with the enrolled identity key, validates each body against its schema (a failure is recorded and fails the
  test), and records what it received. It serves bundles from the cache at a loopback address, so an assignment names a
  bundle the stand-in serves. Tests drive it: issue connection keys, set the assignments (and raise `work`), refuse an
  enrolment with a problem type, serve a tampered bundle, add an unknown field or event, stop answering.
- **R3 — The echo bundle.** `EchoBundle` downloads echo 1.0.0 for this machine's rid from
  `https://downloads.cogito2.ai/harness/`, pinned by version and the index's SHA-256 in the suite, into
  `artifacts/echo/`, once. A newer echo release is taken by changing the pin.
- **R4 — The run.** `SupervisorRun` starts the built variant as a process with `--data`, `--harnesses`,
  `KeySource=cogito2` and the stand-in's connection key, captures its output, and stops it with `SIGTERM` or kills it.
  Each test kills any gateway and runtime it left (`gateway.pid`, `runtime.pid`).
- **R5 — The scenarios** (below), in `tests/Cogito.Supervisor.EndToEnd/`, run by `./build.sh test` on Linux (x64 and
  arm64 in CI).

### Non-functional

- **Speed** — under five minutes; scenarios run in parallel, each with its own stand-in, port, data and folder.
- **Network** — one download of the bundle, from a public host, cached; everything else on loopback.
- **Hygiene** — no gateway or runtime outlives the suite.

## Acceptance Criteria

> **Enrols and is present**
> Given a stand-in with a connection key for a new supervisor
> When the variant starts with it
> Then the stand-in receives an enrolment of kind `echo-test` with `machine_bound: false`, then heartbeats, each valid
> against its schema and signed by the enrolled key

> **Declares itself**
> Given an enrolled variant
> Then the stand-in receives its catalogue (one environment, one size) and a preflight report whose check passes

> **Releases its store key**
> Given an enrolled variant that has stopped
> When it starts again with no connection key
> Then it asks for its store key, opens its store with what the stand-in sealed, and heartbeats as the same supervisor

> **Deploys a harness that connects**
> Given an enrolled variant
> When the stand-in assigns harness H, echo 1.0.0, running
> Then H's gateway enrols with the stand-in as H and heartbeats, its runtime is running, and the stand-in receives
> reports for H ending in its running phase

> **Follows the plan**
> Given H running
> When H's assignment says stopped, then running, then H is no longer assigned
> Then H's gateway says goodbye and its processes end; then it heartbeats again; then its processes end and its folder
> is gone; each reported

> **Restarts**
> Given H running
> When H's assignment's generation is raised
> Then H's gateway runs as a new process, heartbeats as H, and it's reported

> **Updates on the same data**
> Given H running at 1.0.0
> When H's assignment names version 1.0.1, served by the stand-in from the same bundle
> Then H's gateway runs from the new version's folder, as H, without enrolling again, and it's reported

> **A bundle that isn't there** (sad)
> Given H assigned with a bundle address the stand-in answers `404`
> Then the stand-in receives a failed report for H naming the version, and the variant keeps running

> **A tampered bundle** (sad)
> Given the stand-in serves H's bundle with one file changed, its SHA-256 matching the assignment
> Then nothing of it runs, and the stand-in receives a failed report for H saying its signature doesn't verify

> **Refused at enrolment** (sad)
> Given a stand-in that refuses enrolment as `urn:cogito2:supervisor:kind`
> When the variant starts
> Then it exits with the refusal's code (`protocol/refusals.md`), saying why

> **Invalid options** (sad)
> Given no `--harnesses`
> When the variant starts
> Then it exits 1 with the registration's message, and the stand-in receives nothing

> **The platform away** (edge)
> Given H running
> When the stand-in stops answering for longer than a heartbeat, then answers again
> Then H's processes are the same throughout, and the supervisor's and H's heartbeats resume

> **Outlives its supervisor** (edge)
> Given H running
> When the variant is killed and started again
> Then H's gateway is the same process, still heartbeating, and the stand-in receives a report for H that it's running

> **Forward compatibility** (edge)
> Given the stand-in adds a field the schemas don't name to every response, and sends an event type `unknown`
> When the variant follows its work
> Then it behaves as without them

> **Goodbye** (edge)
> Given an enrolled variant with H running
> When it's stopped with `SIGTERM`
> Then the stand-in receives the supervisor's goodbye, the variant exits 0, and H keeps heartbeating

## Scope Boundaries

Not in scope:

- The system end to end (the real platform with the gateway and runtime): cogito2's, over its private host (ADR-0013).
- What a gateway does with its configuration and secrets (D4): cogito2's.
- `local` end to end in a systemd container (D2).
- What the platform does with reports (actions, statuses): cogito2's.
- Windows in CI (echo has a `win-x64` bundle; the suite isn't run there); the `systemd`, `dpapi`, `configuration` and
  `keyvault` key sources (unit tests cover them).
- Moving or deleting cogito2's `Supervisor.Tests.Docker`: cogito2's decision.

## Design

```
tests/
  Cogito.Supervisor.EndToEnd.Variant/      Exe, not archived
    Program.cs                             SupervisorProgram.Run(args, new EchoRegistration(), Console.Out)
    EchoRegistration.cs
    EchoProvider.cs                        deploy, start, stop, restart, update, remove; preflight; catalogue
    EchoProcesses.cs                       detached starts, pid files, liveness
  Cogito.Supervisor.EndToEnd/              TUnit
    StandIn/
      StandInPlatform.cs                   WebApplication on 127.0.0.1:0; what it received; drives
      SupervisorRoutes.cs, HarnessRoutes.cs, BundleRoutes.cs
      SchemaCheck.cs                       protocol/schemas (#2)
      SignatureCheck.cs                    over Cogito.Supervisor.Sealing
    EchoBundle.cs                          the pinned download, cached in artifacts/echo/
    SupervisorRun.cs                       the variant as a process; SIGTERM; kill; leftover gateways
    EnrolmentTests.cs, WorkTests.cs, BundleTests.cs, RefusalTests.cs, ResilienceTests.cs
```

The suite references the variant's project for its build output only (`ReferenceOutputAssembly=false`): it runs the
program, never calls it in-process.

## Cross-Repository Work

None. cogito2's system end to end is cogitosystems/cogito2#263's. The suite consumes cogito2's published echo release,
which is public.

## Implementation Plan

1. `EchoRegistration`, `EchoProvider`, `EchoProcesses`, `Program.cs`; added to `Supervisors.slnx`, not to `archive`.
2. `EchoBundle`; `StandInPlatform` with the supervisor routes, signature and schema checks.
3. `SupervisorRun`; the enrolment, store key, declaration, invalid options and refusal scenarios.
4. Events, work, reports, connection keys, bundles and the harness routes in the stand-in; deploy, plan, restart,
   update.
5. Bundle failures, platform away, outlives, forward compatibility, goodbye.
6. `./build.sh test` runs it on both CI jobs; check the time.

One session, in two halves (owner, 2026-12-02): steps 1–3 are a usable stopping point (the variant, the stand-in, and
the enrolment and refusal scenarios); 4–6 follow.

## Testing Strategy

| Scenario | Layer | How |
|---|---|---|
| All of the above | End to end (the supervisor's) | `Cogito.Supervisor.EndToEnd`, in `./build.sh test`, CI's x64 and arm64 jobs |
| The stand-in catches a bad body | Manual, once | Break a field in a report on a scratch branch; the suite fails naming it |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Open a provisional issue: official supervisors are released by `cogitosystems/releases`, and the platform labels supervisors Official or Custom (epic notes E13) | Owner, at link-back | Done (#14) |

## Open Questions

None.

## Definition of Ready

Walked 2026-12-02 with the owner.

| Item | | Where |
|---|---|---|
| Narrative | Met | Narrative (the issue's) |
| Independent | Met | Depends on #4, #1, #3 and #2, all Ready and earlier in the epic's order: the variant is #3's seam, the schemas #2's, the bundle check #1's. Consumes echo 1.0.0, published and public. |
| Single session | Met | Implementation Plan: six steps in two halves, the first a usable stopping point |
| Negotiable | Met | Requirements state outcomes |
| Testable | Met | It is the test |
| Gherkin scenarios | Met | Acceptance Criteria: happy (enrol, declare, store key, deploy, plan, restart, update), sad (missing bundle, tampered bundle, refusal, invalid options), edge (platform away, outlives, forward compatibility, goodbye) |
| Acceptance signals | Met | Acceptance Signals |
| Test layers | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design: the variant, the stand-in, the suite |
| Cross-repository work | Met | None |
| Compatibility surfaces | Met | None: tests only |
| Nothing unpublishable | Met | The echo bundle is public; the provider is written fresh, not copied from `process` |
| Private dependencies named | Met | None |
| ADRs | Met | ADR-0013 |
| Secrets | Met | None: the stand-in's keys are made per test; connection keys go on standard input only |
| Access | Met | No root, no systemd, no privileged container |
| Observability | Met | A failure names what the stand-in saw or didn't |
| Failure modes | Met | Missing and tampered bundles, refusal, invalid options, the platform away |
| Non-development tasks | Met | Non-Development Tasks |

## Implementation Notes

- **The layout** is the Design's, plus `EchoHarness.cs` (what one harness's folder holds, and starting and stopping its
  two processes) in the variant and `StandInNode.cs` (a supervisor or harness: its token, enrolled key, store key and
  streams) in the stand-in. A harness lives in `{--harnesses}/{harness}/`: `versions/{version}/` (the bundle, moved
  there only once its SHA-256 and signature were checked), `data/` (the gateway's data folder), `version`, `connected`
  (its identity is held, so no new key is asked for), `gateway.pid` and `runtime.pid`. A version's folder is named by
  the assignment's version, not the manifest's, so 1.0.1 served from echo 1.0.0's bundle is a folder of its own.
- **The runtime needs `--contract`.** Echo 0.6.0's runtime refuses to start without `--contract <folder>`, which the
  manifest's `start` doesn't name; it runs as `--socket data/runtime.sock --contract data/contract`, in the gateway's data
  folder, where a gateway expects its runtime, rather than R1's `<folder>/runtime.sock`.
- **The gateway takes `--urls http://127.0.0.1:0` and no proxy ports.** With no desired state (the stand-in gives no
  configuration) a gateway listens on its admin address alone and composes no proxies, so R1's free ports for them aren't
  needed. It also takes `--Connection:HeartbeatInterval`, passed on from the supervisor's own, so that in the suite both
  beat every 2 seconds.
- **The stand-in serves a little more than R2 lists**: `/health` (the supervisor's preflight reads it), and for each
  gateway its `events` stream (`ready`, then nothing), `secrets/report`, `secrets/ack` and `configuration/report`, each
  signature verified, each answering nothing to do; `configuration` answers `404`, none set. It also holds its own
  `work-assignments` and `release-response` to their schemas. A schema or signature failure is answered `400`/`401` and
  fails the test in its `After(Test)` hook, naming the route, the schema and the body.
- **Scenarios as written, with these readings.** A supervisor never reports `running` (cogito2 ADR-0296), so "ending in its
  running phase" is `started` with outcome `done`. In *Outlives its supervisor* the stand-in assigns H `deploy` again
  after the restart, as a platform reconciling would: H is found running at its version and left be (same process, no
  new key), and reported `started`. The tampered bundle changes `gateway/appsettings.json` and its line in
  `SHA256SUMS`, so the signature over `SHA256SUMS` is what fails ("is verified by no bundle key"), and no key is asked
  for: the bundle is checked before the harness connects. *The platform away* cuts every connection for three
  heartbeats.
- **Linux only.** The suite's classes are `[RunOn(OS.Linux)]` (Scope Boundaries: Windows isn't run), so `./build.cmd`
  skips its 15 tests. The variant runs as `dotnet <its build>` from its own folder, where its `appsettings.json` declares
  its one environment, `echo`; the suite finds it by an assembly attribute its project writes. The supervisor's key goes
  on `--key` (a test key); each harness's goes on the gateway's standard input alone. A process counts as running while
  `/proc/{pid}/exe` is under its harness's folder, so one ended but not yet reaped counts as ended.
- **Speed.** The 15 scenarios run in parallel: 15 s locally, 30–35 s in a container limited to 2 CPUs, and in CI 71 s on
  x64 (with the bundle's download) and 46 s on arm64. Run 4 times in the SDK image, 3 more limited to 2 CPUs, and on both
  CI jobs, with no failure and nothing left running or in `/tmp`.
- **The manual check** (Testing Strategy): with `WorkPhases.Started` changed to `"running"`, the deploy scenario failed
  naming `work-report.schema.json`, `/phase` and the body.
- **Verified** with `./build.cmd` (528 passed, the suite's 15 skipped) and on Linux in the .NET 10 SDK image from a fresh
  clone (`./build.sh default smoke`: 537 passed, the 6 Windows-only skipped, the bundle downloaded once into
  `artifacts/echo/`).

## References

- #5, #2, #3, #4, #7, #11, #12; cogito2 ADR-0279, ADR-0306, ADR-0334, ADR-0452, ADR-0454, ADR-0455;
  cogitosystems/cogito2#263; `cogitosystems/releases` `runtimes/echo/release.json`
