# ADR-0044: Machine work is carried out through the machine provider; `local` reboots through Setup, `azure` through Azure

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #29        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

The platform gives machine work (cogito2 ADR-0533, ADR-0536, ADR-0537): `configure` to a level, `update`, and
`reboot`, read with the harness assignments at `GET work` and reported at a route of its own. A `reboot` ends, to the
platform, when a machine report arrives with a later `booted_at` and the machine's harnesses beat again; the supervisor
reports `rebooting` and need not report `done` (cogito2 spec 0267, R17). ADR-0043 gave providers that have machines
`IMachineProvider`, its lock per machine, and a read after any work.

## Decision

- **Protocol `1.6`**: `GET work`'s `200` gains `machines`, each `{ environment | harness, epoch, expires_at, action,
  maintenance }`, `action` `configure`, `update` or `reboot`; `POST /supervisors/{id}/machines/work/report`, signed
  for `cogito2-machine-work-report`, `{ environment | harness, epoch, phase, message?, outcome? }`, `phase` `pending`,
  `running`, `rebooting`, `done` or `failed`, answered as a harness's report is. **Launcher contract `2.3`**:
  `machine-configure --maintenance off|security|managed`, `machine-update`, `machine-reboot`.
- **`IMachineProvider` gains** `ConfigureAsync`, `UpdateAsync` and `RebootAsync`, each given an `IMachineWorkReporter`
  (the assignment, and `ReportAsync(phase, message)`), each safe to repeat, as a harness action is (ADR-0305 in
  cogito2): returning is `done`, `WorkFailedException` is `failed`.
- **The work loop** (`WorkService`) takes machine assignments beside harness ones, keyed apart (`machine:<key>`,
  `harness:<id>`), with the same rules: one piece of work per key, a newer epoch taken up when the current ends, an
  assignment lost stops it. A supervisor whose provider isn't an `IMachineProvider` fails each machine assignment at
  once, saying so.
- **`configure` and `update`** run Setup's target under the machine's lock, report `running` first, then read the
  machine and report it (ADR-0043), and end `done`. `update`'s exit 2 (a dependency below its minimum) fails it with
  Setup's last line.
- **`reboot`** reports `rebooting`, then:
  - **`local`** runs `machine-reboot`, which exits 0 before the reboot takes the supervisor with it. No `done` is sent;
    the supervisor's next start reads and reports the machine.
  - **`azure`** restarts the VM through Azure (`IAzureCloud.RestartAsync`, the VM's `restart` operation, which ends
    when it runs again), then reads and reports the machine. No `done` is sent: the platform ends it.

## Consequences

- One work loop for both kinds of work; a provider without machines is told plainly.
- `machine-reboot` is used by `local` only; on `azure` Azure knows when its restart has finished, and a Run Command whose
  VM goes down under it would be ambiguous.
- A `reboot` that never comes back is the platform's to fail (R17's 15 minutes), not the supervisor's.

## Alternatives Considered

- **`azure` reboots through `machine-reboot` over Run Command** — one path for both, but a Run Command cut off by its
  own reboot can't be told from one that failed.
- **A loop of its own for machine work** — kept apart, but a second copy of the epoch, lease and lost-assignment rules.
- **The supervisor reports `done` after a reboot** — explicit, but the platform must still see the harnesses back,
  and on `local` the process that would send it is gone.
