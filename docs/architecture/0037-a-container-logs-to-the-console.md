# ADR-0037: A supervisor logs to files or to the console, chosen by `Log`; the image chooses the console

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-04 |
| Issue         | #9         |
| Supersedes    | —          |
| Superseded by | —          |

Amended by ADR-0099: whatever `Log` says, a supervisor also writes its recent log as JSON lines.

## Context

The supervisor logs only to files, `<data>/logs/supervisor-<date>.log`, a file a day for two weeks, and never to the
console, which it keeps for the connection-key prompt and `check`'s output. A container variant whose `/data` is the
container's own disk (ADR-0035) loses its log with the container, and its runtime (Container Apps, Docker) collects
only standard output.

## Decision

- **A host setting, `Log`** (`--log`): `file`, the default and today's behaviour, or `console`, which writes the same
  lines, at the same levels, to standard output, and no file. Anything else stops the supervisor at start, exit 2,
  naming the two values.
- **The image sets `Log=console`.** `local` and its `install` are unchanged.
- `check` prints its report as it does today; with `console`, its log lines precede the report on the same stream.

## Consequences

- An Azure supervisor's log is in Container Apps' log stream and Log Analytics; `docker compose logs` shows any
  container variant's whole log, and `deploy/container/README.md` no longer copies it out of the volume.
- One more setting (Principle 8), for a choice only the runtime can make.
- A compose deployment with a volume for `/data` that wants files sets `Log=file`.

## Alternatives Considered

- **The console whenever output is redirected** — no setting, but `local` under systemd would write every line to the
  journal as well as its files, and `check`'s output would mix with the log.
- **Both, always, in the image** — files written to a disk nobody reads.
