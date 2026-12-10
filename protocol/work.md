# Work

The platform decides what each harness should be; a supervisor carries out what it is assigned, reports what it
observes, and decides nothing (cogito2 ADR-0300). It learns there is work from its event stream, reads its assignments,
acts on each through its provider, and reports until the assignment ends.

Every route here is a signed request ([signing.md](signing.md)), each for its own purpose.

## `GET /supervisors/{id}/events`

Signed for `cogito2-events`. A Server-Sent Events stream (`text/event-stream`). Only an event's name matters: an event
says *when* to read, never *what*, and carries no data a supervisor needs.

| Event | Sent | What a supervisor does |
|---|---|---|
| `ready` | Once, first, when the stream is subscribed. | Reads its work. |
| `work` | Whenever it is given work, once however many changes were made. | Reads its work. |
| `preflight` | When an owner asks it to check itself. | Runs its preflight and reports it ([catalogue-and-preflight.md](catalogue-and-preflight.md)). |

An event of another name is ignored. A comment line (`:`) is sent when the stream has been quiet (every 20 seconds or
so) and is ignored. The platform ends the stream after a while (10 minutes); a supervisor opens it again at once. A
stream that fails or is refused is opened again after a backoff (1 second, doubling up to 30). The refusals of a signed
request apply ([signing.md](signing.md#answers-to-any-signed-request)).

While a supervisor waits on a refusal ([refusals.md](refusals.md)) it holds no stream and takes no work.

## `GET /supervisors/{id}/work`

Signed for `cogito2-work`, with no body. Answers `200` with [`work-assignments`](schemas/work-assignments.schema.json):
the machines the supervisor holds (`held`), every live assignment of this supervisor (`assignments`), and its live
machine work (`machines`).

Since `1.12`, `held` lists every machine the platform has the supervisor hold, each `{ "machine", "location" }`: the
machine's id, 32 lower-case hexadecimal digits, and its environment's location in the supervisor's catalogue
([machines.md](machines.md#held-the-machines-a-supervisor-holds),
[ADR-0076](../docs/architecture/0076-get-work-lists-the-machines-a-supervisor-holds.md)). It is how a supervisor finds
where a piece of work's machine is.

| Property | |
|---|---|
| `harness` | The harness, 32 hexadecimal digits. |
| `machine` | The machine the harness's gateway is on, 32 lower-case hexadecimal digits, which `held` lists. Since `1.12`, replacing `location` and `size`: the machine's location is in `held`, its size in its `provision`. A supervisor fails an assignment naming a machine it doesn't hold, or one held at a location it doesn't declare, before its provider sees it. |
| `epoch` | The assignment's epoch. Every report and key request for it carries it; a newer assignment of the harness has a greater one. |
| `expires_at` | When the assignment lapses unless a report renews it. Every accepted report renews it. |
| `action` | `deploy`, `update`, `restart`, `stop`, `start` or `remove`. |
| `keep_data` | On `remove`: whether the harness's data stays on the machine. |
| `version` | The harness version to run, or `null` when none is current. |
| `target` | `generation`, the harness's desired generation, and `run`: `running`, `stopped` (a disabled harness) or `absent`. |
| `runtime` | The runtime the harness runs. |
| `bundles` | The version's bundles, one per runtime identifier: `rid`, `address` to download it from, and its `sha256` (lower-case hexadecimal). `null` when no version is targeted. |
| `custody` | Who holds the harness's store key: `cogito2`, the platform, or `supervisor`, the supervisor's vault (below). Absent: `cogito2`. Since `1.7`. |
| `keep_key` | On `remove`: whether the harness's store key stays in the supervisor's vault (below). Absent: `false`. Since `1.8`. |
| `key_of` | The harness, 32 hexadecimal digits, whose store key this harness reads: set for a harness restored from another's archive, on every assignment of it (below). Absent: the harness itself. Since `1.8`. |

Since `1.6` the answer also holds `machines`: the supervisor's live machine work, which since `1.12` runs each machine's
lifecycle (`provision`, `start`, `stop`, `deprovision`) as well as its upkeep (`update`, `reboot`, `maintain`), carried
out beside the assignments under the same rules ([machines.md](machines.md#machine-work)).

A supervisor carries out each assignment it isn't already carrying out, several at once. An assignment for a harness it
is already working on, at a newer epoch, is taken up when the current work ends. It acts on nothing it wasn't assigned.

What an action means is the provider's to carry out. Since `1.12` a harness action acts on the harness's gateway on its
machine alone, and **never makes, starts, stops or deletes a server**: that is machine work, which the platform orders
before and after it ([ADR-0075](../docs/architecture/0075-the-platform-runs-each-machines-lifecycle-and-harness-work-acts-on-gateways-alone.md)).
A harness action on a machine with no server fails, saying the platform provisions it first, except `remove`, which
deletes or keeps the harness's key as below and ends `gone`; on a server that isn't running, every harness action
fails, `remove` too, saying the platform starts it first. For a machine run by Setup ([launcher.md](launcher.md)), each
action reads the harness's `status` first and decides every step from it, so that repeating it is safe:

- `deploy`: install the version and start it, or leave it stopped when `target.run` is `stopped`. A gateway connected as
  this harness keeps its identity; any other is given a new connection key (`work/{harness}/key`). No other harness's
  gateway on the machine is touched.
- `update`: move the installed gateway to the version, then start or stop it as `target.run` says.
- `restart`, `stop`, `start`: as named, on the harness's gateway.
- `remove`: uninstall, keeping the data when `keep_data`, or purge.

Since `1.7` ([ADR-0047](../docs/architecture/0047-a-supervisor-held-key-is-made-before-provisioning-and-read-by-the-vms-own-identity.md)), `custody` says who holds the harness's store key, fixed at its creation (cogito2
ADR-0543). With `cogito2`, or none, the platform holds it and Setup chooses the source, as before. With `supervisor`, a
supervisor that reports `holds_keys` ([enrolment-and-presence.md](enrolment-and-presence.md#holding-harnesses-keys-holds_keys))
makes the key before its first install (32 random bytes, base64, kept if it is there already, never sent anywhere), keeps it
in its vault, and seals it to the machine at every `install` (`--store-key-sealed`, [launcher.md](launcher.md#install-key),
[ADR-0056](../docs/architecture/0056-a-harnesss-keys-are-sealed-to-its-machine-by-its-supervisor-and-setup-knows-no-cloud.md));
a `remove` deletes it. A supervisor that doesn't hold keys, given
`supervisor`, or one given a `custody` it doesn't know, fails the work, saying why, and does nothing.

Since `1.8` ([ADR-0059](../docs/architecture/0059-a-harnesss-key-is-kept-while-the-platform-says-and-a-restore-reads-the-key-it-names.md)), a harness's *key name* is `key_of`, or the harness itself when there is none, and its key is
the secret `harness-<key name>` for every action. The platform sends `key_of` for a harness restored from another's
archive (cogito2 ADR-0549), so that the restore reads the key the archive was made under:

- **`deploy` with `key_of`** makes no key. Before anything is installed, the supervisor finds `harness-<key_of>`: one
  there is used as it is; one deleted, though still recoverable, fails the work naming it (a deletion is the owner's,
  and is not undone); none fails the work, naming the secret and the vault to copy it into.
- **`remove` with `keep_key`** leaves `harness-<key name>` in the vault, whatever `keep_data` says. The platform sets
  it while an archive made under that key is kept, or another live harness reads it, and never asks for a kept key
  to be deleted: the owner does that.
- **`key_of` that isn't 32 hexadecimal digits, or `key_of` without `supervisor` custody,** fails the work before
  anything is done. `key_of` naming the harness itself is read as absent. `keep_key` is honoured under any custody.

A supervisor reporting `holds_keys` honours both. A provider of a fork that holds keys names its key by the key name
(`SetupActions.KeyNameOf`) and honours `keep_key`.

Any answer but `200` (or a body that doesn't parse) means the platform wouldn't say: read again at the next event.

## `POST /supervisors/{id}/work/{harness}/report`

Signed for `cogito2-work-report`. Body: [`work-report`](schemas/work-report.schema.json).

| Property | |
|---|---|
| `epoch` | The assignment's, an integer. Required. |
| `phase` | Required. What the supervisor observes: `pending`, `provisioning`, `started`, `stopped`, `removing`, `gone` or `failed`. |
| `message` | Optional. What is happening, for people (`Downloading 1.4.0.`); on a failure, why. |
| `reference` | Optional. The provider's own reference for the machine, if it has one. |
| `outcome` | `done` or `failed`, on the report that ends the assignment; absent on every other. |

A supervisor reports each phase it reaches, which renews the assignment, and ends it with an `outcome`: `done` when its
provider's action returned, with the last phase it reached (repeated: the ending report is a report of its own);
`failed`, with phase `failed` and why in `message`, when it didn't. The
platform decides what happens after a failure (another attempt, or not).

| Answer | Meaning | What a supervisor does |
|---|---|---|
| `204` | Recorded; the assignment renewed or ended. | Carry on. |
| `409` `urn:cogito2:supervisor:assignment-lost` | The assignment is no longer this supervisor's at that epoch. | Stop acting on the harness. |
| `404` | No such harness: it is gone. | Stop acting on it. |
| `403` | Refused ([refusals.md](refusals.md)). | Stop acting on it. |
| `400`, `401` | The body, the signature or the clock was refused. | Log it. |
| `5xx`, no answer | | The ending report is tried again (three times, two seconds apart). |

## `POST /supervisors/{id}/work/{harness}/key`

Signed for `cogito2-connection-key`. Body: [`connection-key-request`](schemas/connection-key-request.schema.json): the
assignment's `epoch` and an `ephemeral_key`, a P-256 public key made for this request alone, as an uncompressed point,
base64url.

Answers `200` with [`release-response`](schemas/release-response.schema.json): `sealed_key`, the harness's connection key
(UTF-8) sealed to the ephemeral key, and `tenant`. It opens with the ephemeral private key and the `info`
`cogito2-connection-key|{tenant}|{harness}` ([sealing.md](sealing.md)); the private key is then discarded.

**Asking issues a new key, and retires the identity the harness had** (cogito2 ADR-0260, ADR-0298): any machine still
connected as the harness is cut off. So a supervisor asks only for a machine with no identity of the harness's to keep,
and passes the key to the gateway's Setup on standard input alone ([launcher.md](launcher.md)): never in a file, a log or
an argument.

| Answer | Meaning |
|---|---|
| `200` | The sealed key. An answer that doesn't open is not the platform's: fail the action. |
| `409` `urn:cogito2:supervisor:assignment-lost` | The assignment is no longer this supervisor's at that epoch: stop. |
| `404` | No such harness. |
| `403` | Refused ([refusals.md](refusals.md)). |
| `400`, `401` | The body (an epoch or point missing, a point not on the curve), the signature or the clock was refused. |
| `503`, `5xx`, no answer | Try again shortly. |
