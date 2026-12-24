# ADR-0094: A launcher returns what it read when it runs out of time, and `aws` keeps the end of its output

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-24 |
| Issue         | #87        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A step's output is the evidence of why it failed (feature 0087), and a step that ran out of time is the one whose
evidence matters most. Today every launcher throws on its timeout and drops what it read: `azure` and `aws`
`RunCommandLauncher` and `gcp` `SshLauncher` throw `WorkFailedException`; `local`'s `Processes` cancels its reads with
the process and throws `OperationCanceledException`. `IMachineScripts` already answers `ScriptResult(ExitCode, Output,
TimedOut)`.

The clouds cut output, each its own way. SSM Run Command returns the *first* 24,000 characters of standard output (and
fewer of standard error), so a long install's failure, at its end, is the part lost. Azure's managed Run Command
returns the *last* 4 KB of each stream, which is the right end. `SetupActions` reads `status` and `install-key` from
what the launcher answers, so their short output must reach it exactly as now.

`ILauncher` is an extension point: a fork's provider may implement it (ADR-0009).

## Decision

- **`LauncherResult` gains `TimedOut`**, an optional last parameter defaulting to `false`, and **`Cut`**, likewise:
  whether the channel left any of the output out. A launcher that runs out of time returns what it read with
  `TimedOut`, instead of throwing; `SetupActions` records the step `timed_out` and then throws the
  `WorkFailedException` it throws today, with the same message.
- **`local`'s `Processes`** reads both streams as they come, so a process killed at its timeout still answers what it
  wrote, and `ProcessResult` gains `TimedOut` likewise.
- **`aws`'s commands keep the end.** `SdkAwsCloud.SendAsync`, through which every SSM command goes (the launcher, the
  fixed scripts, the bootstrap's wait and log), wraps the command: both streams into a temporary file made with
  `mktemp` and removed on exit, the command's own exit code kept, and the file printed whole when it is at most 24,000
  bytes; past that, a first line `[cut: <n> bytes left out]` and then the file's last bytes, the two together at most
  24,000. It removes the line and sets `Cut` on its result. Short output, every `status` and `install-key`, is exactly
  as before.
- **`azure`** takes the last 4 KB of each stream as Run Command returns them; `ArmAzureCloud.RunAsync` sets `Cut` when
  either stream is at that limit.
- **`ScriptResult` gains `Cut`** likewise, so a fixed script's step says when its channel cut it.
- A launcher that throws for a timeout, a fork's, still works: its step is recorded `failed`, with the exception's
  message as its output.

## Consequences

- A step that ran out of time carries what the machine wrote up to then, on every provider here.
- `LauncherResult` and `ProcessResult` are positional records: a fork that constructs them positionally is unaffected
  by the new optional parameters; one that deconstructs them gets a source break, which is acceptable for a fork's
  rebase.
- Every `aws` command is longer, still one `AWS-RunShellScript` command; it holds no secret, as before (ADR-0056).

## Alternatives Considered

- **A `LauncherTimedOutException` carrying the output**: no record change, but output travels in an exception, and a
  fork that throws today's `WorkFailedException` loses it anyway.
- **Reading an `aws` command's output from S3** (Run Command can write it there in full): a bucket, rights and a
  lifecycle for each supervisor's group, for what the last 24,000 bytes almost always hold.
