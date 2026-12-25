# The supervisor protocol, version 1.16

What a supervisor and the Cogito² platform say to each other, and what a supervisor expects of the Setup it drives on a
harness's machine. It is written down here, owned here, and public with this repository
([ADR-0010](../docs/architecture/0010-the-protocol-is-written-down-here.md)). This repository's client is tested against
it; the platform checks its side against a copy.

Someone writing a provider of their own (a fork's variant, [ADR-0009](../docs/architecture/0009-each-provider-is-a-variant-with-its-own-executable.md))
needs nothing else to connect: every request, every answer and refusal, how to sign and seal, and how long a version is
served.

## The pages

| Page | What it covers |
|---|---|
| [enrolment-and-presence.md](enrolment-and-presence.md) | The connection key; `enroll`, `heartbeat`, `goodbye`; the host report; `machine_bound`; `build`; `key_source`, `key_protection`; `deployment` |
| [work.md](work.md) | The event stream (`ready`, `work`, `preflight`, `logs`); `work`; `work/{harness}/report`; `work/{harness}/key`; `steps`, each step of an attempt |
| [catalogue-and-preflight.md](catalogue-and-preflight.md) | `catalogue`; `preflight` |
| [machines.md](machines.md) | `held`, the machines a supervisor holds; `machines/report`: what each is, and when it is reported; machine work, its lifecycle and upkeep, `GET work`'s `machines` and `machines/work/report` |
| [logs.md](logs.md) | The event `logs`; `logs/take` and `logs`: a machine's, a harness's or the supervisor's own latest logs, read when a person asks |
| [store-key.md](store-key.md) | `storekey`: the store key the platform holds and releases at every start |
| [signing.md](signing.md) | The identity key; a beat's signature; a signed request's headers and purposes |
| [sealing.md](sealing.md) | HPKE (RFC 9180): the suite, and what each `info` binds |
| [refusals.md](refusals.md) | Every problem type, and the exit codes a supervisor ends with |
| [launcher.md](launcher.md) | Setup's launcher: its path and sudoers rule, targets, options, `status`, `machine-status`, the machine's work, exit codes |

[`schemas/`](schemas/) holds a JSON Schema (2020-12) for every body, [`samples/`](samples/) a valid sample of each, and
[`vectors/`](vectors/) a signature and a sealed message, made with test keys, that an implementation can check itself
against.

| Body | Schema | Sent with |
|---|---|---|
| Enrolment | [`enroll-request`](schemas/enroll-request.schema.json) | `POST enroll` |
| A beat | [`signed-beat`](schemas/signed-beat.schema.json) | `POST heartbeat`, `POST goodbye` |
| Asking for a sealed key | [`release-request`](schemas/release-request.schema.json), [`connection-key-request`](schemas/connection-key-request.schema.json) | `POST storekey`, `POST work/{harness}/key` |
| A sealed key | [`release-response`](schemas/release-response.schema.json) | their `200` |
| Held machines, assignments and machine work | [`work-assignments`](schemas/work-assignments.schema.json) | `GET work`'s `200` |
| A report on an assignment | [`work-report`](schemas/work-report.schema.json) | `POST work/{harness}/report` |
| Preflight | [`preflight-report`](schemas/preflight-report.schema.json) | `POST preflight` |
| Catalogue | [`catalogue`](schemas/catalogue.schema.json) | `POST catalogue` |
| A machine | [`machine-report`](schemas/machine-report.schema.json) | `POST machines/report` |
| A report on machine work | [`machine-work-report`](schemas/machine-work-report.schema.json) | `POST machines/work/report` |
| A step of an attempt | [`step`](schemas/step.schema.json) | `POST steps` |
| The logs asked for | [`logs-asks`](schemas/logs-asks.schema.json) | `POST logs/take`'s `200` |
| An answer to an ask for logs | [`logs-answer`](schemas/logs-answer.schema.json) | `POST logs` |
| A refusal | [`problem`](schemas/problem.schema.json) | any `4xx` that names a reason |
| What a harness's gateway is | [`gateway-status`](schemas/gateway-status.schema.json) | Setup's `status --harness` (not the platform's) |
| What a machine is | [`machine-status`](schemas/machine-status.schema.json) | Setup's `machine-status` (not the platform's) |
| A machine's latest logs | [`machine-logs`](schemas/machine-logs.schema.json) | Setup's `logs --latest`, decoded (not the platform's) |

## Conventions

- **Routes.** Every route is relative to the platform's address, as the connection key gives it (one `/` between
  them): `/supervisors/{id}/…`, where `{id}` is the supervisor's id as the connection key gives it or derives it
  ([enrolment-and-presence.md](enrolment-and-presence.md#how-the-id-is-derived)), 32 lower-case hexadecimal digits.
- **Bodies.** Each page names a body's properties; its schema says which are required and their types. A property a
  page calls optional may be left out.
- **JSON** is UTF-8, `application/json`, with `snake_case` names. A property that is absent and one that is `null` mean
  the same.
- **Binary values** are base64url without padding, except the identity key and a beat's signature, which are standard
  base64 with padding, as they always have been.
- **Times** are RFC 3339 in bodies, and Unix seconds in the `X-Cogito-Timestamp` header.
- **Refusals** are problem details (RFC 9457, `application/problem+json`): a supervisor acts on the status and the
  `type`, and shows the `detail` to people. [refusals.md](refusals.md) lists them; `…:machine-taken` there and
  elsewhere is short for `urn:cogito2:supervisor:machine-taken`.
- **Readers ignore what they don't know**: a property, an event, a problem type, a field of Setup's `status`. Both sides
  do, and must, so that either can add to the protocol without the other changing (below).
- **Retries.** A transport failure or a `5xx` is never a refusal: try again, backing off. Each page says which answers
  are worth trying again.

## Versioning

[ADR-0011](../docs/architecture/0011-the-protocol-is-versioned-by-its-rules-not-on-the-wire.md): the protocol is
versioned by its rules, not on the wire.

- **This document is version `1.16`.** Nothing in a request names a version. `1.16` adds the scope `supervisor` to
  asking for logs: the supervisor's own latest log lines, read from the JSON lines it now writes wherever it runs
  ([logs.md](logs.md#the-scope-supervisor),
  [ADR-0100](../docs/architecture/0100-protocol-1-16-adds-the-scope-supervisor-answered-from-its-own-recent-log.md)), and
  `supervisor` to an entry's `log`; a supervisor at `1.15` answers the scope `unknown`, one before it ignores the
  event, and a platform before `1.16` never asks it. `1.15` added asking a supervisor for a
  machine's or a harness's latest logs: the event `logs`, `POST /supervisors/{id}/logs/take`, signed for
  `cogito2-logs-take`, which gives each ask once, and `POST /supervisors/{id}/logs`, signed for `cogito2-logs`, its
  answer, read with the launcher's `logs` and redacted ([logs.md](logs.md),
  [ADR-0098](../docs/architecture/0098-protocol-1-15-asks-for-logs-by-an-event-a-take-and-an-answer.md)); a supervisor
  before `1.15` ignores the event, and a platform before it never sends it. `1.14` added the route
  `POST /supervisors/{id}/steps`, signed for `cogito2-steps`: each step of an attempt (a harness's assignment or a
  machine's work at its epoch), what was run, how it ended and what it wrote, redacted and cut
  ([work.md](work.md#post-supervisorsidsteps),
  [ADR-0093](../docs/architecture/0093-protocol-1-14-adds-steps-sent-by-each-attempt-without-holding-its-work.md)); a
  platform before `1.14` answers `404`, on which a supervisor sends nothing more for that attempt. `1.13` added where a supervisor is
  deployed, `deployment`, to enrolment and the host report: a flat object of names the platform keeps unread and its
  owners' wizard reads, with the keys each kind reports
  ([enrolment-and-presence.md](enrolment-and-presence.md#where-it-is-deployed-deployment),
  [ADR-0090](../docs/architecture/0090-a-supervisor-reports-its-deployment-setting-whole.md)); a platform before `1.13`
  ignores it. `1.12` gives machines ids of their own,
  which several of an account's harnesses share (cogito2 ADR-0573, ADR-0580): `GET work`'s answer gains `held`, every
  machine the supervisor holds with its environment's location, and a supervisor reads and reports those alone
  ([machines.md](machines.md), [ADR-0076](../docs/architecture/0076-get-work-lists-the-machines-a-supervisor-holds.md));
  a harness assignment names its `machine`, in place of `location` and `size`; machine work names its `machine`, in
  place of `location` or `harness`, and gains the machine's lifecycle, `provision`, `start`, `stop` and `deprovision`,
  `configure` becoming `maintain`; a `provision` carries the machine's `size` and the current version's `bundles`; and
  a harness action acts on its gateway alone, never making, starting, stopping or deleting a server
  ([work.md](work.md), [machines.md](machines.md#machine-work),
  [ADR-0075](../docs/architecture/0075-the-platform-runs-each-machines-lifecycle-and-harness-work-acts-on-gateways-alone.md),
  [ADR-0077](../docs/architecture/0077-a-provision-carries-the-versions-bundles-which-bootstrap-the-server.md)). Machine
  reports and reports on machine work name `machine` alone, and the latter gain the phases `provisioning`, `starting`,
  `stopping` and `removing`. Like `1.9`, it is taken outright, at today's routes
  ([ADR-0079](../docs/architecture/0079-protocol-1-12-breaks-version-1-outright-and-cloud-harnesses-are-deployed-again.md)):
  every assignment and report changes shape, a handful of supervisors exist, and they and the platform are released
  together, every supervisor installed again. A cloud server made before it, `harness-<id>`, is not adopted: its
  harness is deployed again, or restored from its archive, and the server deleted. `1.11` added the connection key's
  second form, the enrolment token alone (`c2s_…`), meaning the supervisor's configured platform, made the JSON key's
  `id` optional, and wrote down how a supervisor's id is derived from its token
  ([enrolment-and-presence.md](enrolment-and-presence.md#the-connection-key),
  [ADR-0074](../docs/architecture/0074-a-bare-token-connects-to-the-variants-configured-platform-and-a-keys-address-wins.md));
  a heartbeat's `409` may now also be for a pending enrolment, which a supervisor already answers by enrolling. A
  platform before `1.11` issues only JSON keys with `id`, and a supervisor before it refuses a token alone, so the
  platform issues one only to supervisors that read it. `1.10` added the rest of the host report,
  `os`, `architecture` and `version`, to enrolment, so that the platform can judge a supervisor Official before it
  beats, and the problem types `urn:cogito2:supervisor:kind-not-offered` and `…:not-official`, by which an account's
  plan refuses an enrolment for its kind or its build, exit `3`
  ([enrolment-and-presence.md](enrolment-and-presence.md#the-build-build), [refusals.md](refusals.md),
  [ADR-0073](../docs/architecture/0073-a-plan-may-require-the-official-label-which-still-proves-nothing.md)); a
  platform before `1.10` ignores the fields and never sends the types, and a supervisor before it reads them as
  `disabled`. `1.9` names an environment by its
  location, not a key: `location`, 32 lower-case hexadecimal digits the supervisor derives from where the environment is,
  replaces `environments[].key` in a catalogue and `environment` on an assignment, a machine and the reports on them
  ([catalogue-and-preflight.md](catalogue-and-preflight.md#how-a-location-is-derived),
  [ADR-0064](../docs/architecture/0064-an-environment-is-named-by-a-location-its-supervisor-derives.md),
  [ADR-0065](../docs/architecture/0065-a-location-is-an-app-specific-id-under-one-published-uuid.md)). Like `1.2`, it
  is an exception to the rule below, taken outright ([ADR-0066](../docs/architecture/0066-protocol-1-9-breaks-version-1-outright-as-1-2-did.md)):
  a supervisor and a platform move to it together, and every supervisor is installed again. It also added the optional
  `name` at enrolment and the problem type `urn:cogito2:supervisor:plan-limit`
  ([enrolment-and-presence.md](enrolment-and-presence.md), [ADR-0067](../docs/architecture/0067-a-supervisor-names-itself-at-enrolment-and-stops-on-the-plan-limit.md)),
  which an older platform ignores and never sends. `1.8` added keeping and sharing a
  harness's store key: `keep_key` on an assignment, which leaves the key in the supervisor's vault on `remove`, and
  `key_of`, the harness whose key a restored harness reads, on every assignment ([work.md](work.md), [ADR-0059](../docs/architecture/0059-a-harnesss-key-is-kept-while-the-platform-says-and-a-restore-reads-the-key-it-names.md));
  a supervisor reporting `holds_keys` honours both, and a platform before `1.8` sends neither, which a supervisor reads
  as `1.7` did. `1.7` added who holds a harness's
  store key: the optional `holds_keys` at enrolment, sent by a supervisor that can hold its harnesses' keys
  ([enrolment-and-presence.md](enrolment-and-presence.md#holding-harnesses-keys-holds_keys)), and `custody` on an
  assignment, `cogito2` or `supervisor` ([work.md](work.md)), with the launcher's `2.4`
  ([ADR-0047](../docs/architecture/0047-a-supervisor-held-key-is-made-before-provisioning-and-read-by-the-vms-own-identity.md)); a platform before `1.7` ignores `holds_keys` and sends no `custody`, which a supervisor reads as
  `cogito2`. `1.6` added machine work: `machines` in
  `GET work`'s answer, each a machine's `configure`, `update` or `reboot`, and the route
  `POST /supervisors/{id}/machines/work/report`, signed for `cogito2-machine-work-report`
  ([machines.md](machines.md#machine-work),
  [ADR-0044](../docs/architecture/0044-machine-work-is-carried-out-through-the-machine-provider.md)); a supervisor
  that doesn't know `machines` ignores it, and a platform before `1.6` sends none. `1.5` added the route
  `POST /supervisors/{id}/machines/report`, signed for `cogito2-machine-report`: what each of a supervisor's machines
  is, read with Setup's `machine-status` ([machines.md](machines.md),
  [ADR-0043](../docs/architecture/0043-a-provider-that-has-machines-reports-them-daily.md)); a platform that doesn't
  know the route answers `404`, which a supervisor logs, reporting the machine again at its next read. `1.4` added the optional `key_source`
  and `key_protection` to enrolment and the host report: the store key's source and what protects the store
  ([enrolment-and-presence.md](enrolment-and-presence.md#the-stores-protection-key_source-and-key_protection),
  [ADR-0038](../docs/architecture/0038-a-supervisor-reports-its-key-source-and-what-it-means.md)); a platform
  that doesn't know them ignores them. `1.3` added `urn:cogito2:supervisor:kind`
  to a catalogue's `409` answers ([refusals.md](refusals.md)): a catalogue declaring an environment whose kind holds
  another `machine_bound` is logged and not sent again until it changes. The platform already sent it; an older
  supervisor reads it as any other `409`. `1.2` removed enrolment's optional
  `holds_one_harness` and the problem type `urn:cogito2:supervisor:too-many-harnesses`
  ([ADR-0029](../docs/architecture/0029-no-kind-holds-one-harness.md)): an exception to the rule below, taken outright
  because nothing had adopted them, and harmless on the wire (a platform ignores the absent field; a supervisor treats
  the type as any other `409`). `1.1` added the optional `build` to enrolment and the host report
  ([enrolment-and-presence.md](enrolment-and-presence.md#the-build-build),
  [ADR-0018](../docs/architecture/0018-a-supervisor-reports-its-build-digest.md)); `1.0` was the protocol as first
  written down.
- **Within a major version, changes are additive only:** new optional properties, new routes, new event types, new
  problem types. A required property is never added, and nothing is removed or changes meaning. A schema changes within a
  major version only by adding optional properties. A minor version (`1.1`) says what was added.
- **Every reader ignores what it doesn't know**, so an older supervisor keeps working with a newer platform, and a newer
  supervisor with an older one: what it adds is ignored.
- **A breaking change is a new major version under a new route prefix** (`/v2/supervisors/…`). The platform serves it
  beside the old one for **twelve months** from its release.
- **After that, the old prefix answers `410 Gone`**, with a problem type naming the supervisor too old, on which a
  supervisor exits with a code of its own so that a service manager doesn't restart it. The type and the code are
  defined with the first major version that needs them.
- Version 1 is today's routes, at today's paths: no prefix.

The [launcher contract](launcher.md) is versioned by the same rules: `status` only ever gains fields, a target or option
is never removed or changed in meaning within a major version. Its version is `2.8`, which adds the target `logs`,
read-only, the one target that may run beside another
([ADR-0097](../docs/architecture/0097-launcher-contract-2-8-adds-logs-read-only-and-beside-another-target.md)); `2.7`'s
`status` says a sandbox is
`unsupported` on a machine without the cgroup controllers `cpu`, `memory` and `pids`, which it states as a machine
requirement (cogito2 ADR-0698); `2.6`'s `stop` disables a gateway's units and its `start` and `restart` enable them, so
that a stopped gateway stays stopped when its machine starts or reboots
([ADR-0078](../docs/architecture/0078-launcher-contract-2-6-a-stopped-gateway-stays-stopped-across-boots.md)); [launcher.md](launcher.md) says
what each minor added. `2.3` added the targets `machine-configure`, `machine-update` and `machine-reboot`
([ADR-0044](../docs/architecture/0044-machine-work-is-carried-out-through-the-machine-provider.md)); `2.2` added the
target `machine-status` ([ADR-0043](../docs/architecture/0043-a-provider-that-has-machines-reports-them-daily.md)); `2.1`
added `runtime` and `sandbox` to `status`
([ADR-0041](../docs/architecture/0041-launcher-contract-2-1-adds-the-runtime-and-the-sandbox.md)). `2.0`
broke `1.0` to give a machine a gateway per harness
([ADR-0028](../docs/architecture/0028-setup-holds-a-gateway-per-harness.md)); with no `local` machine in use, the break
was taken outright, and a `1.0` machine is reinstalled.

[`versions.json`](versions.json) holds both versions, `MAJOR.MINOR`, for a reader of a copy of `protocol/`
([ADR-0042](../docs/architecture/0042-the-contracts-versions-are-in-protocol-versions-json.md)). A change that moves a
version changes it and the prose together, and the protocol's tests check that they agree.

## Changing the protocol

A change is made here first: the page, the schema and sample, the client and its tests, with an ADR when it's material.
The platform then refreshes its copy and changes its side. The order is the rules above: the platform can add before any
supervisor uses what it added, and a supervisor can send what the platform will ignore until it adopts it.
