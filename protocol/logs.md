# Logs

Since `1.15` ([ADR-0098](../docs/architecture/0098-protocol-1-15-asks-for-logs-by-an-event-a-take-and-an-answer.md)), a
person may ask for a machine's latest logs, or a harness's on its machine, through the supervisor that holds it: what
they need most when the harness's gateway can't send them itself (cogitosystems/cogito2#358). The supervisor reads them
with Setup's `logs` ([launcher.md](launcher.md#logs), launcher contract `2.8`) and sends what it read. Since `1.16`
([ADR-0100](../docs/architecture/0100-protocol-1-16-adds-the-scope-supervisor-answered-from-its-own-recent-log.md)), a
person may also ask for the supervisor's own latest log lines (cogitosystems/cogito2#357), which it reads from its own
recent log ([below](#the-scope-supervisor)). It fetches **the
latest entries alone, and only when asked**: no search, no filter, nothing sent unasked.

Every route here is a signed request ([signing.md](signing.md)), each for its own purpose. Asking, who may ask and how
long an answer is held are the platform's.

## The event `logs`

Sent on the event stream ([work.md](work.md#get-supervisorsidevents)) when something is asked of the supervisor. Like
every event it carries nothing: a supervisor that hears it, or `ready`, takes what is asked (below). A supervisor before
`1.15` ignores it, as it ignores any event it doesn't know.

## `POST /supervisors/{id}/logs/take`

Signed for `cogito2-logs-take`, with no body. Answers `200` with [`logs-asks`](schemas/logs-asks.schema.json): every ask
made of this supervisor since it last took, **each given once and never again**.

```json
{ "asks": [ { "id": "5d4c3b2a19084f7e8d6c5b4a39281706", "scope": "harness", "harness": "a1b2c3d4e5f64a5b9c8d7e6f5a4b3c2d", "machine": "3f8e7d6c5b4a49388271605f4e3d2c1b" } ] }
```

| Property | |
|---|---|
| `id` | The ask's id, 32 lower-case hexadecimal digits, which its answer names. |
| `scope` | What is asked for: `harness`, a harness's `gateway`, `runtime` and `sandbox` on its machine; `machine`, the machine's own `system`, `updates` and `bootstrap`; since `1.16`, `supervisor`, the supervisor's own log. An open string, so that a later scope still parses. |
| `harness` | The harness, 32 lower-case hexadecimal digits: with the scope `harness` alone. |
| `machine` | The machine, 32 lower-case hexadecimal digits, as `held` lists it ([machines.md](machines.md)): with the scopes `harness` and `machine`, never with `supervisor`. |

Any answer but `200` (a transport failure, a `5xx`, a refusal): the supervisor takes again at the next `logs` or
`ready`. The refusals of a signed request apply ([signing.md](signing.md#answers-to-any-signed-request)).

**A scope the supervisor doesn't know** is answered `unknown`, with nothing read. It can't tell a scope newer than itself
from one that is wrong; the platform, which knows the protocol version the supervisor reported, decides what to show.

**What a supervisor reads.** For each ask of the scope `harness` or `machine`, it checks the ids are 32 lower-case hexadecimal digits
and that `harness` is given exactly when the scope is `harness`, finds the machine among those it holds, and runs
Setup's `logs` on it, `--harness` for a harness's scope, `--latest`, and `--max-bytes` what its channel carries
([launcher.md](launcher.md#logs)). It gives Setup a scope and an id, never a path, unit or command. A read is **not
work**: it takes no slot, holds no machine's lock, renews nothing, reports nothing, is no step
([work.md](work.md#post-supervisorsidsteps)), and never delays or fails an assignment or machine work. Asks for one
machine are read one at a time; for different machines, at once.

### The scope `supervisor`

Since `1.16` ([ADR-0100](../docs/architecture/0100-protocol-1-16-adds-the-scope-supervisor-answered-from-its-own-recent-log.md)):
an ask `{ "id", "scope": "supervisor" }` asks for the log of the supervisor that takes it. It carries neither `harness`
nor `machine`; one that carries either is `failed`, with nothing read.

```json
{ "asks": [ { "id": "7f6e5d4c3b2a49588d7c6b5a49382716", "scope": "supervisor" } ] }
```

Every supervisor, wherever it runs and whatever its `Log` setting, also writes its log as JSON lines to
`<data>/logs/recent/` (at most 10 files of 1 MiB;
[ADR-0099](../docs/architecture/0099-a-supervisor-also-writes-its-recent-log-as-json-lines-wherever-it-runs.md)). It
answers the scope from there alone: an ask names no path, and nothing else on its disk is read. It reads newest first,
skipping a line it can't parse (one being written), until the next entry wouldn't fit 240 KiB of entries, and answers
`done` with them oldest first, each `log` `supervisor`, `missing` empty. Each entry's `text` is its message, then a
newline and its exception when it has one, at most 16 KiB (`cut` true when shortened); `level` is `debug`,
`information`, `warning`, `error` or `fatal`; `source` is where in the supervisor it was written, when it says. A
supervisor with nothing written yet (just started in a new container: nothing is kept across one) answers `done` with
no entries; a folder it can't read is `failed`, with why. Like a machine's, the read is not work, holds no machine's
lock, and is done one at a time.

A supervisor at `1.15` answers the scope `unknown`; one before `1.15` ignores the event, and the ask expires.

## `POST /supervisors/{id}/logs`

Signed for `cogito2-logs`. Body: [`logs-answer`](schemas/logs-answer.schema.json), at most 256 KiB.

```json
{ "id": "5d4c3b2a19084f7e8d6c5b4a39281706", "outcome": "done", "entries": [ { "time": "2026-12-23T14:02:11.204Z", "level": "error", "source": "Cogito2.Gateway.Host", "log": "gateway", "text": "…", "cut": false } ], "missing": ["sandbox"] }
```

| Property | |
|---|---|
| `id` | The ask's id. Required. |
| `outcome` | Required. One of the outcomes below. |
| `message` | For people, on every outcome but `done`: why. |
| `entries` | With `done`: the entries Setup read, oldest first, as [`machine-logs`](schemas/machine-logs.schema.json) gives them (`time`, `level`, `source`, `log`, `text`, `cut`), redacted (below); for the scope `supervisor`, the entries of its own recent log, `log` `supervisor`. |
| `missing` | With `done`: the logs of the scope that aren't on the machine; empty for the scope `supervisor`. |

| Outcome | When |
|---|---|
| `done` | Setup read the logs (some may be `missing`), or the supervisor read its own. |
| `too_old` | Setup refused the target, exit `2`, other than `local`'s launcher's own refusal (its line starting `cogito-launcher:`): a Setup before launcher contract `2.8`. |
| `unreachable` | The machine has no server, or one not running; the channel couldn't run the command, or it ran out of its minute. |
| `unknown` | The ask's `scope` isn't one this supervisor knows. |
| `failed` | Anything else, with why: the ask names what its scope doesn't take, the machine isn't held, the provider can't read logs, Setup exited `1` (its last line), its last line didn't decode, `local`'s launcher refused, the supervisor's own recent log couldn't be read. |

**What entries hold.** Before anything leaves the supervisor, each entry's `text` and `source` are redacted of the
secrets it knows (its own store key and identity key), each replaced by `[redacted]`, and of the password in any
`scheme://user:password@host`, which becomes `[redacted]`, then left without control characters other than newline and
tab, as a step's output is ([work.md](work.md#post-supervisorsidsteps),
[ADR-0095](../docs/architecture/0095-a-steps-output-is-redacted-of-the-attempts-secrets-and-address-passwords-then-cut.md)).
Then the oldest entries are left out until the answer is at most 256 KiB. Nothing is kept: the entries are in memory
between the read and the answer, and none is logged.

| Answer | Meaning | What a supervisor does |
|---|---|---|
| `204` | Held. | Nothing more. |
| `404` | Not asked of this supervisor, or expired (the platform holds an ask for 5 minutes). | Drop it, logging it. |
| `413` | Over 256 KiB. | Send it once more with the oldest half of its entries left out; refused again, drop it. |
| `400`, `401`, `403`, `409` | The body, the signature or the clock was refused, or the supervisor is ([refusals.md](refusals.md)). | Drop it, logging it. |
| `5xx`, no answer | | Try again twice more, two seconds apart, then drop it, logging it. |

An answer is sent once. An ask the supervisor loses (it stops mid-read, or drops its answer) expires on the platform.

The refusals of a signed request apply ([signing.md](signing.md#answers-to-any-signed-request)).
