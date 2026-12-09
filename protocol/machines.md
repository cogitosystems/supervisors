# Machines

A supervisor's provider may have machines to keep up to date
([ADR-0043](../docs/architecture/0043-a-provider-that-has-machines-reports-them-daily.md), cogito2 spec 0267): the
environment's, where its kind is bound to its machine (`local`), and each harness's, where its kind makes a machine per
harness (`azure`). The platform decides how a machine is kept up to date; a supervisor reports what each of its machines
is, as Setup's `machine-status` says ([launcher.md](launcher.md#machine-status)). A provider with no machines (`process`,
say) reports none.

The platform also gives machine work (since `1.6`): configuring a machine's updates, updating it, and rebooting it,
which a supervisor carries out through its provider and Setup's machine targets ([below](#machine-work)).

Each route here is a signed request ([signing.md](signing.md)), for its own purpose.

## `POST /supervisors/{id}/machines/report`

Signed for `cogito2-machine-report`. Since `1.5`. Body: [`machine-report`](schemas/machine-report.schema.json): one
machine, named by exactly one of `location` and `harness`, and what `machine-status` printed of it.

```json
{ "environment": "default", "os": "ubuntu 24.04", "updates_pending": 12, "security_updates_pending": 3,
  "reboot_required": false, "last_updated_at": "2026-12-01T03:12:00Z", "booted_at": "2026-11-30T08:00:00Z",
  "maintenance": "security" }
```

| Property | |
|---|---|
| `location` | The machine of a machine-bound environment: the environment's location in the supervisor's catalogue ([catalogue-and-preflight.md](catalogue-and-preflight.md#how-a-location-is-derived)). Since `1.9`, replacing `environment`. |
| `harness` | The machine of a harness, where the supervisor's kind makes a machine per harness: the harness, 32 hexadecimal digits. |
| `os` | The operating system, `ID` and `VERSION_ID` of `/etc/os-release` (`ubuntu 24.04`), at most 64 characters; `null` when it can't be read. |
| `updates_pending` | How many packages have an update the package manager would install, from 0. |
| `security_updates_pending` | How many of them are security updates; `null` where the package manager can't say. |
| `reboot_required` | Whether the machine says it needs a reboot to finish an update. |
| `last_updated_at` | When packages were last upgraded on the machine, or `null`. |
| `booted_at` | When the machine last booted. |
| `maintenance` | The level Setup last configured the machine's updates to, `off`, `security` or `managed`, or `null` when it has configured none. |

Every field but the one of `location` and `harness` that isn't the machine's is written, nulls too.

A supervisor reads and reports **every machine at its start**, once it is enrolled; **every machine once a day** after
that; and **a machine again after any harness action or machine work on it ends**, done or failed: a harness's own
machine, or its environment's where the kind is machine-bound. The platform takes a report older than 26 hours as not
known (asked of cogitosystems/cogito2#267). A machine that can't be read now (a stopped harness's deallocated VM), or
whose Setup refuses `machine-status`, is not reported, and is read again at its next read. A read never runs beside a
harness action or machine work on the same machine.

| Answer | Meaning | What a supervisor does |
|---|---|---|
| `204` | Recorded as the machine's latest. | |
| `400` | Both of `location` and `harness`, or neither, or a field out of range. | Log it; report the machine again at its next read. |
| `404` | No such machine of this supervisor's (an environment it doesn't hold, a harness not assigned it), or a platform before `1.5`, which doesn't know the route. | Log a warning; report the machine again at its next read. |
| `409` | It hasn't enrolled yet. | At start, try again after a backoff (1 second, doubling up to 30); otherwise at the next read. |
| `403` | Refused ([refusals.md](refusals.md)). | |
| `5xx`, no answer | | At start, try again after a backoff; otherwise at the next read, never in a loop. |

The refusals of a signed request apply ([signing.md](signing.md#answers-to-any-signed-request)).

## Machine work

Since `1.6` (cogito2 spec 0267,
[ADR-0044](../docs/architecture/0044-machine-work-is-carried-out-through-the-machine-provider.md)). The platform
decides when a machine is worked on; a supervisor carries out what it is given and reports it, as it does a harness's
assignment ([work.md](work.md)).

### `machines` in `GET /supervisors/{id}/work`

`GET work`'s answer ([`work-assignments`](schemas/work-assignments.schema.json)) holds `machines` beside `assignments`:
every live piece of the supervisor's machine work, at most one per machine, and none on a machine while a harness
assignment is live there.

```json
{ "harness": "0f8e7d6c5b4a49388271605f4e3d2c1b", "epoch": 2, "expires_at": "2026-12-06T03:00:00Z",
  "action": "update", "maintenance": "managed" }
```

| Property | |
|---|---|
| `location`, `harness` | The machine, named by exactly one, as a report names it ([above](#post-supervisorsidmachinesreport)). |
| `epoch` | The work's epoch. Every report on it carries it; newer work on the machine has a greater one. |
| `expires_at` | When the work lapses unless a report renews it. Every accepted report renews it. |
| `action` | `configure`, `update` or `reboot`. |
| `maintenance` | The environment's level, `off`, `security` or `managed`: what `configure` configures the machine to. |

A supervisor carries out each piece it isn't already carrying out, beside its harnesses' assignments and under the same
rules: one piece of work at a time on a machine, newer work at a greater epoch taken up when the current ends, and work
it loses acted on no further. Its provider runs the work under the machine's lock, which its harness actions also take.
A supervisor whose provider has no machines reports each piece `failed` at once, saying so.

- `configure`: report `running`; run Setup's `machine-configure --maintenance <level>`
  ([launcher.md](launcher.md#the-machines-work)); read the machine and report it; end `done`.
- `update`: report `running`; run `machine-update`; read the machine and report it; end `done`. Its exit `2`, a
  dependency the update would leave below its minimum, ends it `failed` with Setup's line.
- `reboot`: report `rebooting`, and reboot the machine; **send no `done`**. The platform ends it once a machine report
  arrives with a later `booted_at` and the machine's harnesses beat again, or fails it when they don't within 15 minutes.
  A supervisor running on the machine reboots it with Setup's `machine-reboot` and goes down with it; its next start
  reports the machine. One that reaches its machines from outside restarts them by its own means (`azure`: the VM's
  restart), then reads and reports the machine. Either takes the same work up again, still live, as done.

Each piece of work that changed the machine, or tried to, has its machine read and reported again.

### `POST /supervisors/{id}/machines/work/report`

Signed for `cogito2-machine-work-report`. Body: [`machine-work-report`](schemas/machine-work-report.schema.json).

```json
{ "harness": "0f8e7d6c5b4a49388271605f4e3d2c1b", "epoch": 2, "phase": "done", "outcome": "done" }
```

| Property | |
|---|---|
| `location`, `harness` | The machine, named by exactly one, as the work names it. |
| `epoch` | The work's, an integer. Required. |
| `phase` | Required. What the supervisor observes: `pending`, `running`, `rebooting`, `done` or `failed`. |
| `message` | Optional. What is happening, for people (`Updating the machine's packages.`); on a failure, why. |
| `outcome` | `done` or `failed`, on the report that ends the work; absent on every other, and on a `reboot`'s. |

It is answered as a harness's report is ([work.md](work.md#post-supervisorsidworkharnessreport)):

| Answer | Meaning | What a supervisor does |
|---|---|---|
| `204` | Recorded; the work renewed or ended. | Carry on. |
| `409` `urn:cogito2:supervisor:assignment-lost` | The work is no longer this supervisor's at that epoch. | Stop acting on the machine. |
| `404` | No such machine of this supervisor's. | Stop acting on it. |
| `403` | Refused ([refusals.md](refusals.md)). | Stop acting on it. |
| `400`, `401` | The body, the signature or the clock was refused. | Log it. |
| `5xx`, no answer | | The ending report is tried again (three times, two seconds apart). |

The refusals of a signed request apply ([signing.md](signing.md#answers-to-any-signed-request)).
