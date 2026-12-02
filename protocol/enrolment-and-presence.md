# Enrolment and presence

A supervisor proves who it is with an identity key it makes itself, enrols that key once with a single-use token, and
from then on says it is present with a signed beat every 30 seconds.

## The connection key

An owner adds a supervisor in the web app and is shown its connection key once. The key is base64url (no padding) of a
JSON object:

```json
{ "url": "https://platform.example.com/", "id": "0f8e7d6c5b4a49388271605f4e3d2c1b", "token": "…" }
```

- `url`: the platform's address, under which every route is.
- `id`: the supervisor's id, 32 hexadecimal digits: `{id}` in every route.
- `token`: the enrolment token, single use, and expiring. It is a secret until it's used.

## The identity key

An ECDSA P-256 key pair the supervisor makes the first time it runs and keeps (in this repository's supervisor, in its
encrypted store). Its public half is enrolled; its private half signs every beat and request
([signing.md](signing.md)) and never leaves the machine. A supervisor that loses it can't prove it is that supervisor
again: its owner reissues the connection key, and it enrols a new one.

## `POST /supervisors/{id}/enroll`

Body: [`enroll-request`](schemas/enroll-request.schema.json). Not signed: the token is the proof.

| Property | |
|---|---|
| `enrollment_token` | The connection key's `token`. |
| `public_key` | The identity key's public half: SubjectPublicKeyInfo (DER), standard base64. |
| `provider` | The supervisor's kind: 1 to 32 lower-case letters, digits and single hyphens (`local`, `hetzner`, a fork's own). Absent, it is `local`. |
| `machine_bound` | Whether the kind is bound to its machine (below). Optional. |
| `holds_one_harness` | Whether an environment of the kind holds one harness (below). Optional. |
| `build` | The build digest ([below](#the-build-build)). Optional; added in `1.1`. |

A supervisor enrols when the platform says it isn't enrolled: at its first heartbeat (`409`), and when asking for its
store key (`409`, [store-key.md](store-key.md)). Enrolling with the key already enrolled is harmless; enrolling a new key
with a used token is refused.

| Answer | Meaning | What a supervisor does |
|---|---|---|
| `204` | Enrolled: the platform holds the public key. | Beat at once. |
| `403` | Refused for a reason the problem type names ([refusals.md](refusals.md)). | Exit `3` or `5`, or wait. |
| `409` `urn:cogito2:supervisor:kind`, `…:machine-taken`, `…:too-many-harnesses` | It can't join its environment ([refusals.md](refusals.md)). | Print the `detail`, exit `4`. |
| `400` | The body is missing the token or key, or `provider` isn't a slug. | Log it, and try again after a backoff. |
| `401` | The token is wrong or has expired. | Log that its owner must reissue the connection key, and try again after a backoff. |
| `404` | No supervisor has that id. | As `401`. |
| `409` with no problem type | It isn't registered, or its record changed while it enrolled. | Try again after a backoff. |

### What the kind means: `machine_bound`, `holds_one_harness`

An environment takes the kind of the first supervisor that enrols into it, and a supervisor of another kind can't join
it (cogito2 ADR-0254). Two behaviours depend on the kind
([ADR-0012](../docs/architecture/0012-a-supervisor-reports-what-its-kind-means.md)):

- **Machine-bound**: the environment is one machine, run by one supervisor. Its catalogue declares exactly one
  environment ([catalogue-and-preflight.md](catalogue-and-preflight.md)), and a second supervisor declaring it is refused
  `…:machine-taken` (cogito2 ADR-0339).
- **Holds one harness**: the environment holds at most one harness; joining one that holds more is refused
  `…:too-many-harnesses`.

A supervisor reports both, from its provider's registration (`ProviderRegistration.MachineBound`, `.HoldsOneHarness`,
false unless the provider says otherwise). `local` reports `true` and `true`.

- **With them**, an environment adopts them with its kind, from its first enrolling supervisor, and they never change
  after. A supervisor of the same kind reporting other values is refused `urn:cogito2:supervisor:kind`.
- **Without them**, the platform reads the kind's name as it always has: `local` and `process` are machine-bound, and
  `local` holds one harness; every other kind is neither. So a fork's kind sends both, or is read as neither.
- **A supervisor sends both or neither**, as this repository's always sends both. What the platform makes of one
  alone is not part of the protocol.

Until the platform adopts the fields (cogitosystems/cogito2#262) it ignores them, as a reader ignores what it doesn't
know, and the names decide.

## `POST /supervisors/{id}/heartbeat`

Body: [`signed-beat`](schemas/signed-beat.schema.json), signed in the body ([signing.md](signing.md)).

| Property | |
|---|---|
| `timestamp_utc` | When it was signed: within five minutes of the platform's clock. |
| `signature` | Over `{id}\n{timestamp}` ([signing.md](signing.md#a-beat)). |
| `os`, `architecture`, `version` | The host report: the operating system as a person names it (`Ubuntu 24.04.3 LTS`), `x64` or `arm64`, and the supervisor program's version. Shown to its owners, never relied on, and not signed. |
| `build` | Part of the host report: the build digest ([below](#the-build-build)). Optional; added in `1.1`. |

A supervisor beats every **30 seconds**. The platform counts it connected while beats arrive within **90 seconds** of
each other (cogito2 ADR-0216), and disconnected after. The host report goes with the first beat after the supervisor
starts, or after a beat failed; it may go with every beat.

### The build: `build`

The SHA-256 of the supervisor's own executable (the file the running process was started from), 64 lower-case
hexadecimal digits, computed once when it starts
([ADR-0018](../docs/architecture/0018-a-supervisor-reports-its-build-digest.md)). It goes with enrolment and with the host
report, and is left out when the executable can't be read.

The platform labels a supervisor **Official** when its kind, `version` and `build` match a release in the supervisor
index (`https://downloads.cogito2.ai/supervisor/index.json`, whose archives list `executable_sha256`) for its runtime
identifier, and **Custom** otherwise, including when it sends no `build`. The label is shown to its owners and nothing
depends on it: anything a program sends can be repeated by another, so it proves nothing. A platform that doesn't know
`build` ignores it.

| Answer | Meaning | What a supervisor does |
|---|---|---|
| `204` | Present. | Beat again in 30 seconds. |
| `400` | The timestamp is too far from the platform's clock, or the body is malformed. | Back off and try again; check the clock. |
| `401` | The signature doesn't verify with the enrolled key. | Back off and try again. |
| `403` | Refused ([refusals.md](refusals.md)). | Exit `3` or `5`, or wait. |
| `404` | No supervisor has that id: a wrong id, or one deleted over a day ago. | Back off, doubling, up to an hour. |
| `409` | It hasn't enrolled this key. | Enrol, then beat at once. |
| `5xx`, no answer | | Back off, doubling from 2 seconds up to a minute. |

## `POST /supervisors/{id}/goodbye`

Body: [`signed-beat`](schemas/signed-beat.schema.json), without the host report. Sent once, best effort, when the
supervisor stops gracefully after a beat was accepted: the platform counts it disconnected at once instead of after 90
seconds. The answer is not inspected.
