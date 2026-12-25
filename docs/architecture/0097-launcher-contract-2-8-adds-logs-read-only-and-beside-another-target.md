# ADR-0097: Launcher contract `2.8` adds `logs`, read-only, which may run beside another target

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-24 |
| Issue         | #88        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

cogito2 feature 0358 (R1 to R5) has Setup read a fixed list of a machine's logs: a harness's `gateway`, `runtime` and
`sandbox`; the machine's `system`, `updates` and `bootstrap`. Its supervisor fetches the latest through the launcher
when a person asks (feature 0088, ADR-0096). This repository owns the launcher contract (ADR-0010); cogito2 builds
Setup's side from it. A channel carries only so much (Azure the last 4 KB of a stream), and the read is wanted most
while another target is stuck.

## Decision

**The target**, since `2.8`: `logs [--harness <id>] --latest --max-bytes <n>`. One minute allowed.

- With `--harness`, that harness's `gateway`, `runtime` and `sandbox`; without, the machine's `system`, `updates` and
  `bootstrap` (cogito2 feature 0358 R1, R2). No other log, path, unit or command is ever read.
- `--latest` is required: the latest entries, each log given an equal share of `n` and what one doesn't use given to
  the others. It is the only mode a supervisor uses (cogito2's `--serve` is Setup's own, for the gateway).
- `--max-bytes <n>`, from 1,000 to 262,144: the last line's length, at most.
- **It changes nothing**, and so **may run while another target runs**, whichever harness that names: the one exception
  to *one target at a time*.
- **Its output**: log lines, then one last line, at most `n` bytes: the UTF-8 JSON below, compressed with Brotli, in
  standard base64 with padding.

  ```json
  {"entries":[{"time":"2026-12-23T14:02:11.204Z","level":"error","source":"Cogito2.Gateway","log":"gateway","text":"…","cut":false}],"missing":["sandbox"]}
  ```

  `entries` in time order, oldest first, the logs interleaved: `time` (RFC 3339; a `bootstrap` line takes its file's),
  `level` (`fatal`, `error`, `warning`, `information`, `debug`, or absent for `updates` and `bootstrap`), `source`
  (optional), `log` (one of the six names), `text`, `cut` (whether Setup shortened the line). `missing`: the logs of the
  scope that aren't on the machine. The schema is [`machine-logs`](../../protocol/schemas/machine-logs.schema.json).
- **Exit codes**: `0` read (even with every log missing); `2` refused, the usage or a harness id of another form, and a
  Setup before `2.8` for the unknown target; `1` any other failure.

**What a supervisor gives `n`**: what its channel carries less room for the line's newline and the lines before it:
`azure` 4,000; `aws`, `gcp` and `local` 23,000 (feature 0088, *Size*). It decodes the last line that is base64,
decompresses it, and reads it as above, ignoring a field it doesn't know.

**Additive** (`2.7` is the sandbox's `unsupported`, cogito2 feature 0343, written by #86): a Setup before `2.8` refuses the target (`2`), which a supervisor answers `too_old`. `versions.json`
says `2.8`.

## Consequences

- Setup has two readers that may run together on a machine; `logs` must take no lock Setup's other targets take, and
  write nothing (its own log lines go to its output alone).
- The answer for a quiet log isn't hidden by a busy one: each has a share.
- `local`'s launcher passes `logs` to its resident Setup; on a machine where no bundle has yet run it refuses (`2`) with
  a `cogito-launcher:` line, which a supervisor reports `failed` with that line, not `too_old`.

## Alternatives Considered

- **Plain JSON as the last line**: half as many lines through Azure's 4 KB, or fewer.
- **Each log read by a target of its own** (`logs gateway`): six runs, each a channel call, for one read.
- **Several lines of output**, an entry each: Azure's channel keeps the last 4 KB of the stream, so the newest entries
  would survive and the share per log would not.
