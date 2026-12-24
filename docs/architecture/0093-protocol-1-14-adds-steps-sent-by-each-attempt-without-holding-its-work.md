# ADR-0093: Protocol `1.14` adds steps, sent by each attempt's own sender without holding its work

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-24 |
| Issue         | #87        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

cogitosystems/cogito2#356 keeps a history of each *attempt* (a harness's assignment or a machine's work, at its epoch)
and its *steps*: what was run, how it ended and what it wrote. The work reports have nowhere to put a step: they carry
a phase, a sentence and an outcome. The platform must keep accepting supervisors that send none, so the change is a
minor version, made here first (README, *Changing the protocol*).

A step is evidence, not work: losing one must never fail the attempt, and a slow platform must never slow it.

## Decision

**The route.** `POST /supervisors/{id}/steps`, signed for `cogito2-steps`, body
[`step`](../../protocol/schemas/step.schema.json): `work` (`harness` or `machine`), `subject` (the harness's or
machine's id), `epoch`, `number` (from 1 within the attempt), `kind` (`program`, `script` or `cloud`), `name`,
`arguments`, `started_at`, `ended_at`, `outcome` (`done`, `failed` or `timed_out`), `exit_code` (absent for `cloud`),
`output`, `cut`. One route for both kinds of work, since a step is the same whatever its attempt.

**The answers.** `204` recorded, or held already (a repeat of its `number`); `404` no such attempt of this
supervisor's, which an older platform also answers for the route; `413` too large; and the answers to any signed
request. None of them affects the work, and a step does not renew the assignment.

**The sender.** Each attempt's step scope (ADR-0092) has its own sender: a queue of at most 64 steps and one task that
sends them in order. Recording adds to the queue and returns at once; a full queue drops the step, logged.

- A transport failure or `5xx` is tried again twice more, two seconds apart, then the step is given up, logged.
- `413` is sent again once with the output halved, from its end, and `cut` set; refused again, given up.
- `404` stops the attempt's sender: nothing more is sent for it, whether the platform is older or the attempt gone.
- `400`, `401`, `403`, `409`: that step is given up, logged; the next is still sent.
- The ending report is not held for the queue. When the attempt ends its sender drains for at most 30 seconds more;
  what is left then, or when the supervisor stops, is lost, logged as a count.

**Versioning.** Additive: a new route and purpose. A platform before `1.14` answers `404`, which stops the sender after
an attempt's first step.

## Consequences

- An attempt's evidence reaches the platform even when the VM is then deleted, and work runs as fast as before
  whatever the platform's state.
- The history can miss steps (a stopped supervisor, a full queue, a platform out of reach); `number` shows the gap.
- A step may arrive after the ending report; the platform keys it by its attempt, not by arrival.
- An older platform costs one `404` per attempt.

## Alternatives Considered

- **Steps inside the work reports**: they renew the assignment and are retried as work; a large output would hold the
  report that matters most.
- **Sending inline**, the recording awaiting the send: simplest, but a slow platform delays every step.
- **One sender for the supervisor**: one task, but it needs each attempt's state anyway (the `404` stop, ordering),
  and one slow attempt holds back the others.
