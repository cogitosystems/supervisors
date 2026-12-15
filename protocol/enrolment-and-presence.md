# Enrolment and presence

A supervisor proves who it is with an identity key it makes itself, enrols that key once with a single-use token, and
from then on says it is present with a signed beat every 30 seconds.

## The connection key

An owner adds a supervisor in the web app and is shown its connection key once. It has two forms (the first since
`1.11`):

- **The token alone**: `c2s_` and 43 base64url characters (32 bytes), such as
  `c2s_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA`. It means the supervisor's own configured platform (in this
  repository's supervisors, `Connection:PlatformBaseUrl`), and the id the token derives (below). A supervisor with no
  platform configured refuses it.
- **The JSON key**: base64url (no padding) of a JSON object:

  ```json
  { "url": "https://platform.example.com/", "id": "0f8e7d6c5b4a49388271605f4e3d2c1b", "token": "…" }
  ```

  - `url`: the platform's address, under which every route is. Required.
  - `id`: the supervisor's id, 32 hexadecimal digits: `{id}` in every route. Optional since `1.11`: absent, it is the
    id the token derives.
  - `token`: the enrolment token, single use, and expiring. It is a secret until it's used. Required.

A supervisor resolves either form once, when it reads it, to the address, id and token, and uses those from then on.
A JSON key's `url` is always the address used: the configured platform is only for a token alone.

### How the id is derived

Since `1.11`, the platform makes a supervisor's id from its token, so a key need not carry it: the first 16 bytes of
SHA-256 over the UTF-8 of `cogito2-supervisor-id|` followed by the token, as 32 lower-case hexadecimal digits. The
token `c2s_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA` derives `21e6e02dbfc35cf80ba91775613bdd16`;
[`vectors/supervisor-id.json`](vectors/supervisor-id.json) has more.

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
| `build` | The build digest ([below](#the-build-build)). Optional; added in `1.1`. |
| `key_source`, `key_protection` | The store key's source and what protects the store ([below](#the-stores-protection-key_source-and-key_protection)). Optional; added in `1.4`. |
| `holds_keys` | `true` when the supervisor holds its harnesses' store keys when their owners choose (below). Optional; added in `1.7`. |
| `name` | What the supervisor is called: the name it was given (`--name`, `Connection:Name`), or its host name, 1 to 64 characters ([below](#its-name-name)). Optional; added in `1.9`. |
| `os`, `architecture`, `version` | The rest of the host report, as the heartbeat carries it ([below](#post-supervisorsidheartbeat)), so that the platform has the supervisor's host, and can judge it Official ([below](#the-build-build)), from enrolment. Each optional; added in `1.10`. |
| `deployment` | Where the supervisor is deployed, as the heartbeat carries it ([below](#where-it-is-deployed-deployment)). Optional; added in `1.13`. |

A supervisor enrols when the platform says it isn't enrolled: at its first heartbeat (`409`), and when asking for its
store key (`409`, [store-key.md](store-key.md)). Enrolling with the key already enrolled is harmless; enrolling a new key
with a used token is refused.

| Answer | Meaning | What a supervisor does |
|---|---|---|
| `204` | Enrolled: the platform holds the public key. | Beat at once. |
| `403` | Refused for a reason the problem type names ([refusals.md](refusals.md)). | Exit `3` or `5`, or wait. |
| `403` `urn:cogito2:supervisor:plan-limit` | The account's plan allows no more supervisors (since `1.9`; [refusals.md](refusals.md)). | Exit `3`, or wait. |
| `403` `urn:cogito2:supervisor:kind-not-offered` | The account's plan doesn't offer the supervisor's kind (since `1.10`; [refusals.md](refusals.md)). | Exit `3`, or wait. |
| `403` `urn:cogito2:supervisor:not-official` | The account's plan admits only Official supervisors, and this one isn't, or sent no `version` or `build` (since `1.10`; [below](#the-build-build)). | Exit `3`, or wait. |
| `409` `urn:cogito2:supervisor:kind`, `…:machine-taken` | It can't join its environment ([refusals.md](refusals.md)). | Print the `detail`, exit `4`. |
| `400` | The body is missing the token or key, or `provider` isn't a slug. | Log it, and try again after a backoff. |
| `401` | The token is wrong or has expired. | Log that its owner must reissue the connection key, and try again after a backoff. |
| `404` | No supervisor has that id. | As `401`. |
| `409` with no problem type | It isn't registered, or its record changed while it enrolled. | Try again after a backoff. |

### Its name: `name`

The platform creates a supervisor when it enrols, so nothing names it beforehand: the supervisor says what it is called
([ADR-0067](../docs/architecture/0067-a-supervisor-names-itself-at-enrolment-and-stops-on-the-plan-limit.md)). It
sends the name it was given (`--name`, the setting `Connection:Name`; `local`'s install writes `--name` into its unit,
and the cloud deployments set it from their `SupervisorName` parameter), else its host name, trimmed and cut to 64
characters. Only enrolment carries it: a name changed afterwards changes nothing, and its owner renames it in the web app.

### What the kind means: `machine_bound`

An environment takes the kind of the first supervisor that enrols into it, and a supervisor of another kind can't join
it (cogito2 ADR-0254). One behaviour depends on the kind
([ADR-0012](../docs/architecture/0012-a-supervisor-reports-what-its-kind-means.md)):

- **Machine-bound**: the environment is one machine, run by one supervisor. Its catalogue declares exactly one
  environment ([catalogue-and-preflight.md](catalogue-and-preflight.md)), and a second supervisor declaring it is refused
  `…:machine-taken` (cogito2 ADR-0339).

A supervisor reports it from its provider's registration (`ProviderRegistration.MachineBound`, false unless the
provider says otherwise). `local` reports `true`.

- **With it**, an environment adopts it with its kind, from its first enrolling supervisor, and it never changes
  after. A supervisor of the same kind reporting another value is refused `urn:cogito2:supervisor:kind`.
- **Without it**, the platform reads the kind's name as it always has: `local` and `process` are machine-bound; every
  other kind is not. So a fork's kind sends it, or is read as not machine-bound.

How many harnesses an environment takes is not the kind's to say: it is the environment's `Capacity`, which its owner
sets on the platform (cogito2 ADR-0316). `1.1`'s `holds_one_harness` is gone
([ADR-0029](../docs/architecture/0029-no-kind-holds-one-harness.md)): a supervisor doesn't send it, and a platform
ignores it from an older one.

Until the platform adopts the field (cogitosystems/cogito2#262) it ignores it, as a reader ignores what it doesn't know,
and the names decide.

### Holding harnesses' keys: `holds_keys`

Since `1.7` ([ADR-0047](../docs/architecture/0047-a-supervisor-held-key-is-made-before-provisioning-and-read-by-the-vms-own-identity.md)), a supervisor that can hold its harnesses' store keys sends `holds_keys: true`: given
an assignment whose `custody` is `supervisor` ([work.md](work.md)), it makes the harness's key in a vault of its own,
seals it to the harness's machine at each `install` (launcher `2.4`, ADR-0056). Its registration
says so (`ProviderRegistration.HoldsKeys`): `azure` and `aws` send it, `local` doesn't. A supervisor that doesn't hold
keys leaves it out. From `1.8` it also means the supervisor honours `keep_key` and `key_of` ([work.md](work.md),
[ADR-0059](../docs/architecture/0059-a-harnesss-key-is-kept-while-the-platform-says-and-a-restore-reads-the-key-it-names.md)).

The platform adopts it with the kind and `machine_bound`, from an environment's first supervisor, and offers a harness's
owner `supervisor` custody only where the environment holds keys (cogito2 ADR-0543). A later supervisor of the
environment reporting otherwise has its catalogue refused `urn:cogito2:supervisor:kind`, its `detail` naming
`holds_keys`. A platform before `1.7` ignores it.

## `POST /supervisors/{id}/heartbeat`

Body: [`signed-beat`](schemas/signed-beat.schema.json), signed in the body ([signing.md](signing.md)).

| Property | |
|---|---|
| `timestamp_utc` | When it was signed: within five minutes of the platform's clock. |
| `signature` | Over `{id}\n{timestamp}` ([signing.md](signing.md#a-beat)). |
| `os`, `architecture`, `version` | The host report: the operating system as a person names it (`Ubuntu 24.04.3 LTS`), `x64` or `arm64`, and the supervisor program's version. Shown to its owners, never relied on, and not signed. |
| `build` | Part of the host report: the build digest ([below](#the-build-build)). Optional; added in `1.1`. |
| `key_source`, `key_protection` | Part of the host report: the store key's source and what protects the store ([below](#the-stores-protection-key_source-and-key_protection)). Optional; added in `1.4`. |
| `deployment` | Part of the host report: where the supervisor is deployed ([below](#where-it-is-deployed-deployment)). Optional; added in `1.13`. |

A supervisor beats every **30 seconds**. The platform counts it connected while beats arrive within **90 seconds** of
each other (cogito2 ADR-0216), and disconnected after. The host report goes with the first beat after the supervisor
starts, or after a beat failed; it may go with every beat.

### The build: `build`

The SHA-256 of the supervisor's own executable (the file the running process was started from), 64 lower-case
hexadecimal digits, computed once when it starts
([ADR-0018](../docs/architecture/0018-a-supervisor-reports-its-build-digest.md)). It goes with enrolment, which since
`1.10` carries the whole host report, and with the heartbeat's host report, and is left out when the executable can't be read.

The platform labels a supervisor **Official** when its kind, `version` and `build` match a release in the supervisor
index (`https://downloads.cogito2.ai/supervisor/index.json`, whose archives list `executable_sha256`) for its runtime
identifier, and **Custom** otherwise, including when it sends no `version` or `build`. It judges the label at enrolment,
from the host report enrolment carries (since `1.10`), and again on each host report. The label is shown to its owners,
and an account's plan may admit only Official supervisors, and only the kinds it names: such a plan refuses an enrolment
`…:not-official` or `…:kind-not-offered` ([refusals.md](refusals.md),
[ADR-0073](../docs/architecture/0073-a-plan-may-require-the-official-label-which-still-proves-nothing.md)). The
label still proves nothing: anything a program sends can be repeated by another, so the plan's check is what the plan
supports, not authorization, which is by the identity key alone. A platform that doesn't know `build` ignores it.

### The store's protection: `key_source` and `key_protection`

How the supervisor's secret store is protected, which differs widely from one machine to another
([ADR-0038](../docs/architecture/0038-a-supervisor-reports-its-key-source-and-what-it-means.md)). Both go
with enrolment and with the host report, and each is left out when the supervisor doesn't know it.

- `key_source`: the name of the store key's source, as `--key-source` takes it (`systemd`, `dpapi`, `keyvault`,
  `configuration`, `cogito2`, or a fork's own): 1 to 32 lower-case letters, digits and single hyphens. Absent when the
  store is a Key Vault (`--store keyvault`), which has no key.
- `key_protection`: what protects the store, one of:

| Value | Meaning |
|---|---|
| `hardware` | Sealed with this machine's TPM: the disk alone doesn't give it away. |
| `vault` | Held in a cloud vault, read through the workload identity (`keyvault`, or `--store keyvault`). |
| `platform` | Released by Cogito² at every start (`cogito2`, [store-key.md](store-key.md)); disabling the supervisor stops it. |
| `account` | Protected by the operating-system account it runs as (`dpapi`). |
| `disk` | Sealed with a secret on the same disk: whoever has the disk has the key. |
| `configuration` | Given in configuration, in the clear to whoever can read it (`configuration`). |

`systemd` reports `hardware` or `disk` as its installer sealed the key
([ADR-0039](../docs/architecture/0039-the-installer-records-how-it-sealed-the-store-key.md)), and nothing when its unit
doesn't say. A later minor version may add a value: a reader treats one it doesn't know as absent. Neither field
carries the key or anything about where it is kept. They are shown to owners and grant nothing: anything a program
sends can be repeated by another, so they prove nothing. A platform that doesn't know them ignores them.

### Where it is deployed: `deployment`

Since `1.13`, where the supervisor is deployed, so that its owners can upgrade or remove it without saying again where it
is ([ADR-0090](../docs/architecture/0090-a-supervisor-reports-its-deployment-setting-whole.md), cogito2 ADR-0609): a
JSON object of at most 16 keys, each 1 to 32 lower-case letters, digits and single underscores
(`^[a-z0-9]+(_[a-z0-9]+)*$`), and each value a string of 1 to 256 characters. It goes with enrolment and with the host
report, and is left out when the supervisor has none. The platform keeps it without reading it, and drops the whole
object when it breaks these rules, so a supervisor leaves out a key that would. In this repository's supervisors it is
the setting `Deployment` as the deployment sets it: each template in the container's environment (`Deployment__stack`,
…), and `local`'s installer in the unit it writes; a key it can't know is left out.

| Kind | Key | What it names |
|---|---|---|
| `gcp` | `project` | The group's project ([ADR-0069](../docs/architecture/0069-a-gcp-supervisor-acts-in-a-project-of-its-groups-own.md)). |
| `gcp` | `region` | The region the supervisor's worker pool runs in. |
| `azure` | `resource_group` | The resource group the supervisor is deployed in. |
| `azure` | `name` | The deployment's `name`: its container app, and its entries' prefix in the vault. |
| `azure` | `harness_group` | The resource group of its harnesses ([ADR-0031](../docs/architecture/0031-an-azure-supervisor-acts-in-one-resource-group-it-is-given.md)). |
| `aws` | `stack` | The CloudFormation stack. |
| `aws` | `region` | The stack's region. |
| `aws` | `store_name` | The prefix of its secrets in Secrets Manager ([ADR-0053](../docs/architecture/0053-a-supervisors-store-may-be-secrets-manager.md)). |
| `aws` | `settings_parameter` | The SSM parameter holding its settings, as it was given. |
| `local` | `unit` | The installation's name, as `--unit` takes it (`supervisor`, `edge-2`). |

A fork's kind reports keys of its own, and a reader ignores a key, or a kind, it doesn't know. The values are names,
never credentials: they are shown to owners and grant nothing, and anything a program sends can be repeated by another,
so they prove nothing. A platform before `1.13` ignores `deployment`.

| Answer | Meaning | What a supervisor does |
|---|---|---|
| `204` | Present. | Beat again in 30 seconds. |
| `400` | The timestamp is too far from the platform's clock, or the body is malformed. | Back off and try again; check the clock. |
| `401` | The signature doesn't verify with the enrolled key. | Back off and try again. |
| `403` | Refused ([refusals.md](refusals.md)). | Exit `3` or `5`, or wait. |
| `404` | No supervisor has that id: a wrong id, or one deleted over a day ago. | Back off, doubling, up to an hour. |
| `409` | It hasn't enrolled this key, or its enrolment is pending: it was given a key and hasn't used it, expired or not (since `1.11`). | Enrol, then beat at once. |
| `5xx`, no answer | | Back off, doubling from 2 seconds up to a minute. |

## `POST /supervisors/{id}/goodbye`

Body: [`signed-beat`](schemas/signed-beat.schema.json), without the host report. Sent once, best effort, when the
supervisor stops gracefully after a beat was accepted: the platform counts it disconnected at once instead of after 90
seconds. The answer is not inspected.
