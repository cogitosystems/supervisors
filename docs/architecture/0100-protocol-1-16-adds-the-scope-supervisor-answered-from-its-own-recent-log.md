# ADR-0100: Protocol `1.16` adds the scope `supervisor`, answered from its own recent log

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-24 |
| Issue         | #89        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

cogito2 feature 0357 (R2, R3; cogito2 ADR-0686) asks a supervisor for its own log the way feature 0358 asks for a
machine's: #88's event, take and answer (ADR-0098, protocol `1.15`). A supervisor now keeps its recent log as JSON lines
(ADR-0099). A protocol version names the rules a supervisor keeps (ADR-0011), and #88 can ship before this.

## Decision

**The scope `supervisor`**: an ask `{ "id", "scope": "supervisor" }`, with neither `harness` nor `machine`; one that
carries either is `failed`. It asks for the log of the supervisor that takes it.

**Its answer** is ADR-0098's, `done` with:

- `entries`: the latest of its recent log (ADR-0099), oldest first, `log` `supervisor`, each with `time`, `level`,
  `source` when it has one, `text` and `cut`; read to at most 240 KiB of entries, then redacted as #88's (R7), then the
  oldest dropped until the answer is at most 256 KiB;
- `missing`: empty. No entries yet (a supervisor just started in a new container) is `done` with none.

A folder that can't be read is `failed`, with why. It is read without any machine's lock, one read of its own log at a
time, and is no work (ADR-0098).

**Schemas**: `logs-answer`'s `log` gains `supervisor`; `logs-asks`' `scope` lists `supervisor` among those known (it
stays an open string). The launcher contract is unchanged at `2.8`: Setup has no part in it. `versions.json`
`{ "protocol": "1.16", "launcher": "2.8" }`.

**Additive**: a supervisor at `1.15` answers the scope `unknown` (ADR-0098); one before `1.15` ignores `logs` and the ask
expires. The platform, knowing what the supervisor reported, says which (cogito2 feature 0357 R5's *too old*).

## Consequences

- The platform reads any supervisor's recent log through one route, whatever it runs on; a container's lines go back to
  its last restart.
- What it sends is what its own log holds, redacted again; nothing else on its disk is read.

## Alternatives Considered

- **Folded into `1.15`**: one version, but `1.15` would mean two things if #88 shipped first.
- **A route of its own (`GET /supervisors/{id}/log`)**: the platform calls no supervisor; the stream says when and a take
  says what (`protocol/work.md`).
