# ADR-0096: A machine's logs are read through an optional `IMachineLogs`, outside its lock and on a channel of their own

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-24 |
| Issue         | #88        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

cogitosystems/cogito2#358 has a supervisor fetch a machine's latest logs when a person asks (feature 0088): the
platform names a scope (`harness` or `machine`), the harness and the machine; the supervisor runs Setup's `logs`
(launcher contract `2.7`) on the machine and sends what it read. A read is wanted most when the machine is busy, an
install hung, so it may run beside another target (an exception to *one target at a time*), and it must never delay or
fail work.

Today every launcher run on a machine holds its `MachineLocks` lock, and `azure`'s Run Command uses one name per VM,
`cogito-setup`, replaced by each call and deleted after it, which would end a run still going. A provider builds its
launcher and `SetupActions` privately; the host knows providers only through `IHarnessProvider` and the optional
`IMachineProvider`.

## Decision

- **An optional interface, `IMachineLogs`**, in `Cogito.Supervisor.Providers`, beside `IMachineProvider`:

  ```csharp
  public interface IMachineLogs
  {
      // The machine's latest logs, or the harness's on it, as Setup's logs --latest reads them, within what the
      // provider's channel carries. Never under the machine's lock.
      Task<MachineLogs> LatestAsync(Machine machine, string? harness, CancellationToken cancellationToken);
  }
  ```

  `MachineLogs` holds the outcome (`done`, `failed`, `too_old`, `unreachable`), a message, the entries and the logs
  `missing`. `local`, `azure`, `aws` and `gcp` implement it.
- **The read is the provider's**: it checks the machine as it does for work (no server, or one not running, is
  `unreachable`), and runs `SetupActions.LatestLogsAsync(maxBytes)` through a launcher, never under `MachineLocks`.
  `maxBytes` is the provider's, from what its channel carries.
- **`azure` reads on a second run command**, `cogito-logs`, replaced and deleted as `cogito-setup` is, so a read never
  touches a run still going. `aws` and `gcp` send their command as they do now: SSM and SSH run commands in parallel.
  `local` runs its launcher through `sudo` as now.
- **The host's `LogService`** hears the `logs` event, takes what is asked, finds each machine among those held, calls
  `IMachineLogs`, redacts, and sends the answer. It is not work: no slot in `WorkService`, no report, no step.
- **A provider without `IMachineLogs`** (a fork's that hasn't added it) answers each ask `failed`: *This supervisor's
  provider can't read a machine's logs.*

## Consequences

- A fork's provider keeps compiling; it adds logs by implementing one method, as it added machines.
- A read can run beside an install on the same machine. Setup's `logs` is read-only (launcher contract `2.7`), so
  nothing on the machine changes under the other target.
- `azure` can have two run commands on a VM at once, of the 25 it allows.

## Alternatives Considered

- **The method on `IMachineProvider` with a default implementation**: no new type, but the default hides what a fork
  must do.
- **The host running the launcher itself**, given `ILauncher LauncherFor(Machine)`: one read for every provider, but it
  hands the launcher out of the provider and skips the provider's checks of its server; `azure` would still need its
  second channel.
