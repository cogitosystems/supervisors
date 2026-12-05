# Machines

A supervisor's provider may have machines to keep up to date
([ADR-0043](../docs/architecture/0043-a-provider-that-has-machines-reports-them-daily.md), cogito2 spec 0267): the
environment's, where its kind is bound to its machine (`local`), and each harness's, where its kind makes a machine per
harness (`azure`). The platform decides how a machine is kept up to date; a supervisor reports what each of its machines
is, as Setup's `machine-status` says ([launcher.md](launcher.md#machine-status)). A provider with no machines (`process`,
say) reports none.

The route here is a signed request ([signing.md](signing.md)), for its own purpose.

## `POST /supervisors/{id}/machines/report`

Signed for `cogito2-machine-report`. Since `1.5`. Body: [`machine-report`](schemas/machine-report.schema.json): one
machine, named by exactly one of `environment` and `harness`, and what `machine-status` printed of it.

```json
{ "environment": "default", "os": "ubuntu 24.04", "updates_pending": 12, "security_updates_pending": 3,
  "reboot_required": false, "last_updated_at": "2026-12-01T03:12:00Z", "booted_at": "2026-11-30T08:00:00Z",
  "maintenance": "security" }
```

| Property | |
|---|---|
| `environment` | The machine of a machine-bound environment: the environment's key in the supervisor's catalogue ([catalogue-and-preflight.md](catalogue-and-preflight.md)). |
| `harness` | The machine of a harness, where the supervisor's kind makes a machine per harness: the harness, 32 hexadecimal digits. |
| `os` | The operating system, `ID` and `VERSION_ID` of `/etc/os-release` (`ubuntu 24.04`), at most 64 characters; `null` when it can't be read. |
| `updates_pending` | How many packages have an update the package manager would install, from 0. |
| `security_updates_pending` | How many of them are security updates; `null` where the package manager can't say. |
| `reboot_required` | Whether the machine says it needs a reboot to finish an update. |
| `last_updated_at` | When packages were last upgraded on the machine, or `null`. |
| `booted_at` | When the machine last booted. |
| `maintenance` | The level Setup last configured the machine's updates to, `off`, `security` or `managed`, or `null` when it has configured none. |

Every field but the one of `environment` and `harness` that isn't the machine's is written, nulls too.

A supervisor reads and reports **every machine at its start**, once it is enrolled; **every machine once a day** after
that; and **a machine again after any harness action on it ends**, done or failed: a harness's own machine, or its
environment's where the kind is machine-bound. The platform takes a report older than 26 hours as not known (asked of
cogitosystems/cogito2#267). A machine that can't be read now (a stopped harness's deallocated VM), or whose Setup refuses
`machine-status`, is not reported, and is read again at its next read. A read never runs beside a harness action on the
same machine.

| Answer | Meaning | What a supervisor does |
|---|---|---|
| `204` | Recorded as the machine's latest. | |
| `400` | Both of `environment` and `harness`, or neither, or a field out of range. | Log it; report the machine again at its next read. |
| `404` | No such machine of this supervisor's (an environment it doesn't hold, a harness not assigned it), or a platform before `1.5`, which doesn't know the route. | Log a warning; report the machine again at its next read. |
| `409` | It hasn't enrolled yet. | At start, try again after a backoff (1 second, doubling up to 30); otherwise at the next read. |
| `403` | Refused ([refusals.md](refusals.md)). | |
| `5xx`, no answer | | At start, try again after a backoff; otherwise at the next read, never in a loop. |

The refusals of a signed request apply ([signing.md](signing.md#answers-to-any-signed-request)).
