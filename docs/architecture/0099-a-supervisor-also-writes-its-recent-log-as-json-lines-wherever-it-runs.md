# ADR-0099: A supervisor also writes its recent log as JSON lines, wherever it runs

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-24 |
| Issue         | #89        |
| Supersedes    | —          |
| Superseded by | —          |

Amends ADR-0037.

## Context

cogito2 ADR-0686 has every supervisor keep log files and send its latest lines from them when asked. A supervisor
writes either a text file a day (`Log=file`, `local`) or its console alone (`Log=console`, the image: `azure`, `aws`,
`gcp`; ADR-0037). The text template has no source, and an exception runs over several lines, so neither gives back an
entry's `time`, `level`, `source` and `text` without a parser of a format written for people. A container's `/data` is
its own disk, gone when it is replaced; on Cloud Run it is memory.

## Decision

- **A second sink, always, whatever `Log` says**: Serilog's file sink with Serilog's own
  `JsonFormatter(renderMessage: true)` (in `Serilog`, already restored: no new package), at the logger's levels, to
  `<data>/logs/recent/supervisor.json`: one JSON object a line, rolled at 1 MiB (`rollOnFileSizeLimit`, the sink's
  `_NNN` names), 10 files kept: **10 MiB in all**. `Log` keeps its meaning: `file` still writes the text file a day, 14
  kept; `console` still writes standard output, and now this folder too.
- **What an entry is, read back**: `time` the event's `Timestamp`; `level` its level in lower case (`Verbose` and
  `Debug` are `debug`, `Information` `information`, `Warning` `warning`, `Error` `error`, `Fatal` `fatal`); `source`
  the `SourceContext` property, absent when there is none; `text` the `RenderedMessage`, then a newline and the
  `Exception` when there is one; `log` `supervisor`. Other properties are written but never read back.
- **One entry is at most 16 KiB of text**: a longer one keeps its first 16 KiB, `cut` true. An answer is never one
  exception.
- **Read newest first**: the files by their order of writing, newest last line backwards, opened to share reading and
  writing with the sink; a line that doesn't parse (one being written, or cut by a crash) is skipped. Reading stops when
  the next entry wouldn't fit what it was given; what is returned is oldest first.
- **Nothing is attached to keep it** (cogito2 ADR-0686): a container that is replaced starts with an empty folder.

## Consequences

- Every supervisor can send the same entries, whatever it runs on, from one reader.
- Each line is written twice: once as `Log` says, once here. On a machine, at most 10 MiB more; on Cloud Run, at most 10
  MiB of the container's memory: 2% of the `gcp` template's 512 MiB (`deploy/gcp/main.tf`), left as it is.
- People on a local supervisor's machine read the text files as today; the folder `recent` is for the supervisor.
- The folder holds what the log holds, no more: the log already never holds a secret (Principle 1); answers are still
  redacted (#88 R7) in case.

## Alternatives Considered

- **Parse the text files as written** (A): one set of files, but a parser of a human format, no `source` unless the
  template changes what people see, and a message that spans lines is ambiguous.
- **Memory alone** (C): no files, but a machine loses its recent lines at each restart, against cogito2 ADR-0686.
- **`Log=both`**: a third value for a choice nobody makes; the structured file is for the supervisor, not its runtime.
- **Serilog.Formatting.Compact (CLEF)**: smaller lines, but a package more, for 10 MiB.
