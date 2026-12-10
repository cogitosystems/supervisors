# ADR-0043: A provider that has machines lists and reads them; the supervisor reports each daily, after work, and at start

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #29        |
| Supersedes    | —          |
| Superseded by | ADR-0076 (in part) |

## Context

The platform keeps machines up to date (cogitosystems/cogito2#267, cogito2 ADR-0533 to ADR-0537) and needs each
supervisor to report the update state of its machines: the environment, where its kind is machine-bound (`local`);
each harness, where its kind makes a machine per harness (`azure`). Setup reads a machine's state with
`machine-status`, which takes no `--harness`. A supervisor doesn't learn its harnesses from `GET work`, which lists only
live assignments; its provider knows its machines. Setup assumes one target at a time on a machine. On `azure` each read
is a managed Run Command (ADR-0030), and a deallocated VM can't run one (ADR-0036).

## Decision

- **`IMachineProvider`**, an optional interface in `Cogito.Supervisor.Providers` beside `IHarnessProvider`:

  ```csharp
  public interface IMachineProvider
  {
      // The machines it has now: an environment's (its catalogue key) or a harness's (32 hexadecimal digits).
      Task<IReadOnlyList<Machine>> MachinesAsync(CancellationToken cancellationToken);

      // The machine's state as Setup's machine-status says it; null when it can't be read now (a deallocated VM).
      Task<MachineStatus?> StatusAsync(Machine machine, CancellationToken cancellationToken);
  }

  public sealed record Machine(string? Environment, string? Harness);
  ```

  Phase 2 adds its work methods. A provider that doesn't implement it takes no part: no reads, no reports.
- **`local`** has one machine, the environment its catalogue declares (machine-bound, one environment). **`azure`**
  has a machine per VM in its resource group that carries a harness tag (`IAzureCloud.ListAsync`, new), read only when
  running.
- **One target at a time on a machine**: a provider never reads a machine while it acts on a harness there. `local`
  takes its `acting` semaphore; `azure` takes a lock per VM that its harness actions take too.
- **When**: the host's `MachineReportService` reads and reports every machine once a day, at the supervisor's start,
  and reads and reports a machine after any harness or machine work on it (for `azure`, the harness's VM; for `local`,
  its one machine). A machine that can't be read is skipped and reported at its next read. The platform takes a report
  older than 26 hours as not known (asked of cogitosystems/cogito2#267's phase 3).
- **Protocol `1.5`** adds the report, `POST /supervisors/{id}/machines/report`, signed for `cogito2-machine-report`, as
  cogito2 ADR-0534 has it; **launcher contract `2.2`** adds `machine-status`. Phase 2 adds machine work in `1.6` and
  `2.3`.

## Consequences

- A machine is read about once a day, and more only when something was done to it: on `azure`, one Run Command per VM
  a day plus those after work.
- `updates_pending` may be up to a day old when a `managed` window opens; the window's `update` reads afresh.
- A stopped harness's VM goes unknown on the platform, and isn't updated, until it runs again.
- A fork's provider gains machines by implementing the interface, without changing the host.

## Alternatives Considered

- **Members on `IHarnessProvider` with defaults** — one interface, but five more members on a provider's harness
  contract, and taking no part becomes an empty list rather than a type.
- **The host runs Setup itself** — no seam, but it ties the host to Setup-driven providers and to how each reaches its
  machines.
- **Every 15 minutes, at the preflight's cadence** (cogito2 ADR-0534 as written) — a report always within the
  platform's hour, but four Run Commands an hour per `azure` VM for facts that change about daily.
- **Only after work** — fewest reads, but stale between work, so a `managed` window would update nothing.
