# ADR-0041: Launcher contract 2.1 adds the runtime and the sandbox; a started harness's report names them, and they fail nothing

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #27        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A harness version may carry an agent runtime and a sandbox engine of its own beside its gateway (cogito2 ADR-0529 to
ADR-0531). Either can fail while the gateway runs, and a runtime waits, indefinitely and correctly, until the gateway
has written its configuration. cogito2's Setup already writes `runtime` and `sandbox` in `status --harness` as its own
addition (cogito2 ADR-0532) and asks for them in the launcher contract (`protocol/launcher.md`, `2.0`, ADR-0028).

A supervisor reads `status` only before an action (`SetupActions.StatusAsync`), shared by `local` and `azure`. A person
sees what an action did in the web app, from its work reports.

## Decision

- **Launcher contract `2.1`** adds two fields to `status`, both nullable, which a `2.1` Setup writes every time:

  | Field | Values |
  |---|---|
  | `runtime` | `running` (its service is active), `waiting` (its path unit is active and the service not: no configuration yet), `failed` (the service failed), `stopped` (neither is active), or `null` (the version installed has no runtime, or none is installed) |
  | `sandbox` | `ready` (the harness's Podman socket answers and its image tag is there), `unavailable` (the version has a sandbox that isn't ready), or `null` (the version has none, or none is installed) |

  The schema does not require them: a `2.0` Setup, which a launcher may still be, writes neither, and a supervisor reads
  absent as `null`. A value a supervisor doesn't know is shown as it is.
- **`GatewayStatus` gains `string? Runtime` and `string? Sandbox`.**
- **An action that leaves a harness started reads `status` again** and its `started` report's message names them where
  they are not `null`: `The gateway is started at version 1.4.0; its runtime is waiting for its configuration.`, `…;
  its runtime failed.`, `…; its sandbox is unavailable.` A stopped harness's report doesn't read again.
- **They fail nothing.** The phase stays `started` and the action ends `done`: the gateway runs, `waiting` is normal,
  and a runtime or sandbox may recover on its own. A second read that fails is logged and the report is sent without
  them.

## Consequences

- A person sees a broken or waiting runtime in the work history, where they already look, with no protocol change.
- One more `status` per action that leaves a harness started: about a second on `local`, one more Run Command on
  `azure`.
- Nothing watches a harness between actions: a runtime that fails later is seen at the next action. A preflight
  warning per harness is left to its own issue.

## Alternatives Considered

- **The contract only** — nothing for a person to see until another change.
- **A preflight warning per harness** — continuous, but the preflight is the machine's, would have to learn the
  assignments, and `azure` would need the same over Run Command.
- **A `failed` runtime fails the action** — loud, but the gateway runs, and the next attempt would install the same
  version again to no effect.
- **Naming them from the status read before the action** — no extra read, but it describes the machine before the
  install or start.
