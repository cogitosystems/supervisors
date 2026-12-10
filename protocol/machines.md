# Machines

A machine is the platform's: an aggregate of its own, with an id, that several of an account's harnesses may share
(cogito2 ADR-0573, ADR-0576), made and removed when the platform decides (cogito2 ADR-0574). A supervisor holds the
machines the platform gives it ([below](#held-the-machines-a-supervisor-holds)): a machine-bound environment's
(`local`), its own host, held from the claim; and, where its kind makes servers (`azure`, `aws`, `gcp`), a server per
machine, made by the machine's `provision` and deleted by its `deprovision`. It reports what each is, as Setup's
`machine-status` says ([launcher.md](launcher.md#machine-status),
[ADR-0043](../docs/architecture/0043-a-provider-that-has-machines-reports-them-daily.md), cogito2 spec 0267), and
carries out the machine work the platform gives ([below](#machine-work)). A provider with no machines (`process`, say)
holds none, and reports none.

Each route here is a signed request ([signing.md](signing.md)), for its own purpose.

## `held`: the machines a supervisor holds

Since `1.12` ([ADR-0076](../docs/architecture/0076-get-work-lists-the-machines-a-supervisor-holds.md)), `GET work`'s
answer ([work.md](work.md#get-supervisorsidwork)) holds `held`: every machine the platform has the supervisor hold.

```json
{ "held": [ { "machine": "3f8e7d6c5b4a49388271605f4e3d2c1b", "location": "c93af13b7a01449a86dbfab4b3f7b0ec" } ] }
```

| Property | |
|---|---|
| `machine` | The machine's id, 32 lower-case hexadecimal digits. |
| `location` | Its environment's location in the supervisor's catalogue ([catalogue-and-preflight.md](catalogue-and-preflight.md#how-a-location-is-derived)): how a provider finds the machine's region. |

A machine-bound environment's machine is held from the claim, so that a supervisor learns its id at its first read of
its work, before it has a harness; a cloud machine is held from its `provision` until its `deprovision` ends. A
supervisor keeps the `held` of its latest `GET work`, and reads and reports exactly those machines: never one it
doesn't hold. Every piece of work names its machine by id, and is carried out in the environment its `held` location
declares; work naming a machine not held, or held at a location the supervisor doesn't declare, fails before its
provider sees it (`Machine 3f8e… is not one this supervisor holds.`). An answer without `held` (a platform before
`1.12`) holds no machine: none is read or reported, which the supervisor logs.

## `POST /supervisors/{id}/machines/report`

Signed for `cogito2-machine-report`. Since `1.5`. Body: [`machine-report`](schemas/machine-report.schema.json): one
machine, named by its id, and what `machine-status` printed of it.

```json
{ "machine": "3f8e7d6c5b4a49388271605f4e3d2c1b", "os": "ubuntu 24.04", "updates_pending": 12,
  "security_updates_pending": 3, "reboot_required": false, "last_updated_at": "2026-12-01T03:12:00Z",
  "booted_at": "2026-11-30T08:00:00Z", "maintenance": "security" }
```

| Property | |
|---|---|
| `machine` | The machine, by its id, as `held` lists it. Since `1.12`, replacing `location` and `harness`. |
| `os` | The operating system, `ID` and `VERSION_ID` of `/etc/os-release` (`ubuntu 24.04`), at most 64 characters; `null` when it can't be read. |
| `updates_pending` | How many packages have an update the package manager would install, from 0. |
| `security_updates_pending` | How many of them are security updates; `null` where the package manager can't say. |
| `reboot_required` | Whether the machine says it needs a reboot to finish an update. |
| `last_updated_at` | When packages were last upgraded on the machine, or `null`. |
| `booted_at` | When the machine last booted. |
| `maintenance` | The level Setup last configured the machine's updates to, `off`, `security` or `managed`, or `null` when it has configured none. |

Every field is written, nulls too.

A supervisor reads and reports **every machine it holds at its start**, once it is enrolled and has read its work;
**every machine it holds once a day** after that; and **a machine again after any harness action or machine work on it
ends**, done or failed. The platform takes a report older than 26 hours as not known (asked of
cogitosystems/cogito2#267). A machine that can't be read now (a stopped server, or none made yet), or whose Setup
refuses `machine-status`, is not reported, and is read again at its next read. A read never runs beside a harness action
or machine work on the same machine.

| Answer | Meaning | What a supervisor does |
|---|---|---|
| `204` | Recorded as the machine's latest. | |
| `400` | No `machine`, or a field out of range. | Log it; report the machine again at its next read. |
| `404` | No such machine of this supervisor's, or a platform before `1.5`, which doesn't know the route. | Log a warning; report the machine again at its next read. |
| `409` | It hasn't enrolled yet. | At start, try again after a backoff (1 second, doubling up to 30); otherwise at the next read. |
| `403` | Refused ([refusals.md](refusals.md)). | |
| `5xx`, no answer | | At start, try again after a backoff; otherwise at the next read, never in a loop. |

The refusals of a signed request apply ([signing.md](signing.md#answers-to-any-signed-request)).

## Machine work

Since `1.6` (cogito2 spec 0267,
[ADR-0044](../docs/architecture/0044-machine-work-is-carried-out-through-the-machine-provider.md)); since `1.12` it runs
each machine's lifecycle too
([ADR-0075](../docs/architecture/0075-the-platform-runs-each-machines-lifecycle-and-harness-work-acts-on-gateways-alone.md)).
The platform decides when a machine is made, started, stopped, worked on and removed; a supervisor carries out what it
is given and reports it, as it does a harness's assignment ([work.md](work.md)). A harness action never makes, starts,
stops or deletes a server: the platform orders `provision` before a machine's first `deploy`, `stop` after its
harnesses' stops, and `deprovision` after its last `remove`.

### `machines` in `GET /supervisors/{id}/work`

`GET work`'s answer ([`work-assignments`](schemas/work-assignments.schema.json)) holds `machines` beside `assignments`:
every live piece of the supervisor's machine work, at most one per machine, and none on a machine while a harness
assignment is live there.

```json
{ "machine": "3f8e7d6c5b4a49388271605f4e3d2c1b", "epoch": 1, "expires_at": "2026-12-06T03:00:00Z",
  "action": "provision", "size": "b2s", "version": "1.4.0", "bundles": [ … ] }
```

| Property | |
|---|---|
| `machine` | The machine, by its id, as `held` lists it. Since `1.12`, replacing `location` and `harness`. |
| `epoch` | The work's epoch. Every report on it carries it; newer work on the machine has a greater one. |
| `expires_at` | When the work lapses unless a report renews it. Every accepted report renews it. |
| `action` | `provision`, `start`, `stop`, `update`, `reboot`, `maintain` or `deprovision`. `maintain` was `configure` before `1.12`. |
| `maintenance` | On `maintain`: the environment's level, `off`, `security` or `managed`, which the machine is configured to. |
| `size` | On `provision`: the key of the machine's size in its environment ([ADR-0077](../docs/architecture/0077-a-provision-carries-the-versions-bundles-which-bootstrap-the-server.md)). |
| `version`, `bundles` | On `provision`: the platform's current harness version and its bundles, as a `deploy` carries them ([work.md](work.md)), whose Setup the server's bootstrap places as its launcher. A `provision` with no `version` fails: none is current. |

A supervisor carries out each piece it isn't already carrying out, beside its harnesses' assignments and under the same
rules: one piece of work at a time on a machine, newer work at a greater epoch taken up when the current ends, and work
it loses acted on no further. Its provider runs the work under the machine's lock, which its harness actions on the
machine also take (Setup assumes one target at a time, launcher contract `2.2`). A supervisor whose provider has no
machines reports each piece `failed` at once, saying so. Each is safe to repeat: every step reads the server first.

- `provision`: report `provisioning`; a server there and tagged as the machine's has its bootstrap checked and is done;
  otherwise it is made at the `size` in the machine's environment, bootstrapped with the bundle for its runtime
  identifier, and its agent and bootstrap waited for. A bootstrap that fails deletes the server and fails the work. Read
  the machine and report it; end `done`.
- `start`: report `starting`; start the server (done when it runs) and wait for its agent. Read the machine and report
  it; end `done`. Each gateway on it that was left running comes back by its own service (launcher contract `2.6`).
- `stop`: report `stopping`; stop the server (`azure` deallocates it; done when it is stopped already). End `done`.
- `deprovision`: report `removing`; delete the server with its disk, interface and address, whatever it holds; done
  when there is none. End `done`; the machine leaves `held`.
- `maintain`: report `running`; run Setup's `machine-configure --maintenance <level>`
  ([launcher.md](launcher.md#the-machines-work)); read the machine and report it; end `done`.
- `update`: report `running`; run `machine-update`; read the machine and report it; end `done`. Its exit `2`, a
  dependency the update would leave below its minimum, ends it `failed` with Setup's line.
- `reboot`: report `rebooting`, and reboot the machine; **send no `done`**. The platform ends it once a machine report
  arrives with a later `booted_at` and the machine's harnesses beat again, or fails it when they don't within 15 minutes.
  A supervisor running on the machine reboots it with Setup's `machine-reboot` and goes down with it; its next start
  reports the machine. One that reaches its machines from outside restarts them by its own means (`azure`: the VM's
  restart), then reads and reports the machine. Either takes the same work up again, still live, as done.

A machine-bound kind (`local`) is never given `provision`, `start`, `stop` or `deprovision`, and fails them: its
machine is its own host, there from the claim (cogito2 ADR-0574).

Each piece of work that changed the machine, or tried to, has its machine read and reported again, unless it is gone or
stopped.

### `POST /supervisors/{id}/machines/work/report`

Signed for `cogito2-machine-work-report`. Body: [`machine-work-report`](schemas/machine-work-report.schema.json).

```json
{ "machine": "3f8e7d6c5b4a49388271605f4e3d2c1b", "epoch": 2, "phase": "done", "outcome": "done" }
```

| Property | |
|---|---|
| `machine` | The machine, by its id, as the work names it. Since `1.12`, replacing `location` and `harness`. |
| `epoch` | The work's, an integer. Required. |
| `phase` | Required. What the supervisor observes: `pending`, `provisioning`, `starting`, `running`, `stopping`, `rebooting`, `removing`, `done` or `failed`. `1.12` added `provisioning`, `starting`, `stopping` and `removing`. |
| `message` | Optional. What is happening, for people (`Making machine-3f8e…, Standard_B2s in westeurope.`); on a failure, why. |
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
