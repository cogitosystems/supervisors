# ADR-0098: Protocol `1.15` asks for logs by an event, a take and an answer, outside work

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-24 |
| Issue         | #88        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

cogito2 feature 0358 (R6 to R8, cogito2 ADR-0679, ADR-0685) has a person ask for a harness's or a machine's latest
logs; the platform asks the supervisor and holds its answer for at most 5 minutes. The supervisor's event stream says
*when* to read, never *what* (`protocol/work.md`), and every route is a signed request with a purpose of its own
(`protocol/signing.md`). The protocol is `1.14` with #87's steps.

## Decision

**The event `logs`**: something is asked of the supervisor. It carries nothing. A supervisor that hears it takes.

**`POST /supervisors/{id}/logs/take`**, signed for `cogito2-logs-take`, no body. Answers `200`
[`logs-asks`](../../protocol/schemas/logs-asks.schema.json): `{ "asks": [ { "id", "scope", "harness", "machine" } ] }`,
each ask given once and never again. `id` the ask's, 32 lower-case hexadecimal digits; `scope` `harness` or `machine`
today, a string the schema leaves open so that a later scope still parses; `harness` the harness's id, with `harness`
scope alone; `machine` the machine's id, with `harness` and `machine` scopes. Any other answer: take again at the next
`logs` or `ready`.

**A scope the supervisor doesn't know** is answered `unknown`, with nothing read. The supervisor can't tell a scope
newer than itself from one that is wrong; the platform, which knows the protocol version it reported, decides what to
show.

**`POST /supervisors/{id}/logs`**, signed for `cogito2-logs`, body [`logs-answer`](../../protocol/schemas/logs-answer.schema.json):
`id`, `outcome` (`done`, `failed`, `too_old`, `unreachable`, `unknown`), `message` (for people, on all but `done`), `entries` and
`missing` (with `done`, as launcher contract `2.7` gives them, redacted). Answers: `204` held; `404` not asked of this
supervisor, or expired (5 minutes after it was asked for), on which the answer is dropped; `413` over 256 KiB; and the
answers to any signed request.

**What each outcome means**:

| Outcome | When |
|---|---|
| `done` | Setup read the logs (some may be `missing`). |
| `too_old` | Setup refused the target, exit `2`, other than `local`'s launcher's own refusal: a Setup before `2.7`. |
| `unreachable` | The machine has no server, or one not running; the channel couldn't run the command, or it ran out of its minute. |
| `unknown` | The ask's `scope` isn't one this supervisor knows. |
| `failed` | Anything else, with why: the machine isn't held, the provider can't read logs (ADR-0096), Setup exited `1`, its line didn't decode. |

**A read isn't work**: it takes no slot, reports nothing, renews nothing, is no step (#87), and never delays or fails
an assignment. An answer is sent once, tried again twice on a transport failure or `5xx`, two seconds apart, then
dropped; `413` is sent once more with the oldest half of the entries left out.

**Additive**: a new event, two routes, two purposes. A supervisor before `1.15` ignores `logs`, and the platform's page
says the supervisor hasn't picked it up (cogito2 feature 0358 R15). A platform before it sends no `logs`.

## Consequences

- An ask is answered by the supervisor that took it, once; one the supervisor loses (it stops mid-read) expires on the
  platform.
- The platform sees only the outcome and redacted entries; what the channel returned otherwise stays in the
  supervisor's log at Debug, its entries never logged.

## Alternatives Considered

- **An unknown scope answered `too_old`** (cogito2 feature 0357 R3 as first written): the supervisor would claim to
  know it is older than the ask, which it can't; and `too_old` already means Setup refused the target. Amended in place
  by #89, before 1.15 was built.
- **The asks carried on `GET work`**: a read isn't work, and reading work is heavier and fenced by epochs it doesn't
  need.
- **The ask in the event's data**: the stream says when, never what (`protocol/work.md`), so that a lost event loses
  nothing a take won't find.
