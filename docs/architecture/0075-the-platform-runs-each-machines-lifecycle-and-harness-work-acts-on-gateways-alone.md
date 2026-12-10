# ADR-0075: The platform runs each machine's lifecycle, and harness work acts on gateways alone

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-10 |
| Issue         | #61        |
| Supersedes    | ADR-0036; the part of ADR-0030, ADR-0048 and ADR-0068 that makes a server per harness in its `deploy` and deletes it in its `remove` |
| Superseded by | —          |

## Context

A cloud provider (`azure`, `aws`, `gcp`) makes one server per harness: `deploy` makes it, `stop` stops it (ADR-0036),
`start` starts it, `remove` deletes it. cogitosystems/cogito2#313 makes machines aggregates that several of an
account's harnesses share (cogito2 ADR-0573, ADR-0576), and the platform decides when a machine is made and removed
(cogito2 ADR-0574). A supervisor carries out what it is assigned and decides nothing (cogito2 ADR-0300). With harnesses
sharing a server, a harness action can no longer tell whether it should make, stop or delete the server without a view
of the server's other harnesses.

## Decision

**Protocol `1.12` splits the platform's instructions in two. Machine work runs a machine's lifecycle; harness work
acts on one harness's gateway on a machine it names, and never makes, starts, stops or deletes a server.**

| Machine work (names `machine`) | Harness assignment (names `harness` and `machine`) |
|---|---|
| `provision`: make the server, at the machine's size, with the version's bundles (ADR-0077) | `deploy`: install the version, and start it or leave it stopped as `target.run` says |
| `start`, `stop`: the server (`azure` deallocates a stopped one) | `update`: move the gateway to the version |
| `update`: Setup's `machine-update` | `start`, `stop`, `restart`: the gateway's service |
| `reboot`: as since `1.6` | `remove`: uninstall or purge the gateway; then its key, as today |
| `maintain`: Setup's `machine-configure` (`1.6`'s `configure`, renamed) | |
| `deprovision`: delete the server, its disk, interface and address | |

- A harness assignment names its machine alone: `location` and `size` leave it (the machine's location is in `held`,
  ADR-0076; its size in its `provision`). One naming a machine the supervisor doesn't hold fails.
- A harness action on a machine with no server fails, except `remove`, which deletes the harness's key and is done (the
  platform may deprovision first). On a server that isn't running, every harness action fails.
- `deploy` no longer purges a machine connected as another harness: each harness has its own gateway (ADR-0028).
- Work on one machine, of either kind, runs one piece at a time under the machine's lock: Setup assumes one target at a
  time (launcher contract `2.2`). The platform never gives machine work while a harness assignment is live on the
  machine (protocol `1.6`), so it orders `provision` before the first `deploy`, `stop` after the harnesses' stops, and
  `deprovision` after the last `remove`.
- A machine-bound kind (`local`) is never given `provision`, `start`, `stop` or `deprovision`, and fails them: its
  machine is its own host, there from the claim (cogito2 ADR-0574).

## Consequences

- A provider has one meaning per method. It finds its server by the machine's id, and holds no view of what is on it.
- ADR-0036's rule (a stopped harness's server is stopped) is the platform's to keep now, by stopping a machine all of
  whose harnesses are stopped, or that is disabled.
- cogito2 orders machine work against harness work, which spec 0313's phase 1 does not: it is a correction there.
- `IHarnessProvider` loses every server step; `IMachineProvider` gains `ProvisionAsync`, `StartAsync`, `StopAsync` and
  `DeprovisionAsync`.

## Alternatives Considered

- **Harness assignments carry hints** (`remove` with `last`, `stop` with `idle`): less change in cogito2, but each
  harness action keeps two meanings, and a hint can be stale by the time it is acted on.
- **The server's tags record its harnesses**, or **Setup is asked what the machine holds**: each makes the supervisor
  judge a machine's lifecycle, which is the platform's; Setup also can't be asked while the server is stopped.
