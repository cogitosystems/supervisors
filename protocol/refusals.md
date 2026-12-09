# Refusals

When the platform says no for a reason a supervisor must act on, it answers a problem
([RFC 9457](https://www.rfc-editor.org/rfc/rfc9457), `application/problem+json`,
[`problem`](schemas/problem.schema.json)) whose `type` names the reason. A supervisor acts on the status and the `type`;
the `detail` says what happened and what would undo it, for people, and a supervisor prints it as it stops. A `type` it
doesn't know is read as the status alone, as below.

## Problem types

### The supervisor is refused: `403`

On any route (enrolment, a beat, any signed request), before anything else is looked at (cogito2 ADR-0334).

| `type` | Why | Undone by | Exit |
|---|---|---|---|
| `urn:cogito2:supervisor:disabled` | It is disabled, or its account's plan doesn't hold it enabled. | Enabling it. | `3` |
| `urn:cogito2:supervisor:tenant-disabled` | Its tenant isn't enabled. | Enabling the tenant. | `3` |
| `urn:cogito2:supervisor:account-removed` | Its account was removed. | Restoring the account. | `3` |
| `urn:cogito2:supervisor:account-suspended` | Its account is suspended. | Support lifting the suspension. | `3` |
| `urn:cogito2:supervisor:deleted` | It was deleted. | Nothing: remove it from its machine. | `5` |
| `urn:cogito2:supervisor:plan-limit` | At enrolment: its account's plan allows no more supervisors (since `1.9`, ADR-0067). | Removing a supervisor, or changing the plan; then a new connection key, since its own may have expired. | `3` |
| `urn:cogito2:supervisor:kind-not-offered` | At enrolment: its account's plan doesn't offer its kind (since `1.10`, ADR-0073). | Changing the plan, or running a kind it offers. | `3` |
| `urn:cogito2:supervisor:not-official` | At enrolment: its account's plan admits only Official supervisors, and its kind, `version` and `build` match no published release, or it sent no `version` or `build` ([enrolment-and-presence.md](enrolment-and-presence.md#the-build-build); since `1.10`, ADR-0073). | Running an official release, or changing the plan. | `3` |

A `403` with any other `type`, or none, is read as `disabled`.

A refused supervisor does one of two things, as it is started (`--on-refusal`, cogito2 ADR-0333):

- **`exit`** (the default): it stops with the exit code above, so that whoever runs it decides whether to start it again.
  `local`'s systemd unit doesn't restart it on `2` to `5`, except a weak host's (key source `cogito2`), which restarts
  on `2`, a platform it couldn't reach at its start (ADR-0040).
- **`wait`**: it stays up, holds no event stream, takes no work, and asks again (beats) every hour; refused for good, it
  doesn't ask again and says so in its log once a day. The next accepted beat lets it carry on.

### It can't join its environment: `409` at enrolment or at its catalogue

| `type` | Why | Exit |
|---|---|---|
| `urn:cogito2:supervisor:kind` | Its environment is of another kind; or the same kind reported with another `machine_bound` (ADR-0012), or, since `1.7`, another `holds_keys` (ADR-0047). | `4` |
| `urn:cogito2:supervisor:machine-taken` | Its environment is machine-bound, and another supervisor runs its machine: on one machine, or on a clone that kept its machine id ([catalogue-and-preflight.md](catalogue-and-preflight.md#how-a-location-is-derived)). | `4` |

Each carries `kind`, the environment's kind. Both are also answers of a [catalogue](catalogue-and-preflight.md):
`machine-taken` to one that declares such an environment, and `kind` to one that declares an environment created by a
supervisor of the same kind that reported another `machine_bound`, which saves nothing. At its catalogue the supervisor
doesn't exit: it logs the `detail` at Error and doesn't send that catalogue again until it changes. The exit code is for
an enrolment. `1.1`'s `urn:cogito2:supervisor:too-many-harnesses` is gone (ADR-0029): no kind
holds one harness, and how many harnesses an environment takes is its `Capacity`, which its owner sets on the platform. A
`409` of a type a supervisor doesn't know is any other `409`.

### Work and keys: `409`

| `type` | Route | Why | What a supervisor does |
|---|---|---|---|
| `urn:cogito2:supervisor:assignment-lost` | `work/{harness}/report`, `work/{harness}/key` | The assignment is no longer this supervisor's at that epoch. | Stops acting on the harness. |
| `urn:cogito2:supervisor:key-not-held` | `storekey` | The platform holds no key for it: its environment keeps its keys elsewhere. | Stops: it was started with the wrong key source. |

### No type

| Answer | Meaning |
|---|---|
| `400` | The body, a header or the clock was refused. On `catalogue`, a validation problem whose `errors` names the field. |
| `401` | A token or signature that doesn't verify. |
| `404` | No such supervisor (or harness). |
| `409` | Not enrolled: enrol, then try again. |
| `413` | A body over 256 KiB. |
| `5xx` | The platform failed: try again, backing off. |

Other `urn:cogito2:supervisor:…` types the platform answers (`environment-declared`, `not-connected`, `unavailable`) are
answers to people managing supervisors in the web app, never to a supervisor.

## Exit codes

What a supervisor process ends with, so that a service manager, or a person, knows whether starting it again could help.

| Code | Meaning | Restart? |
|---|---|---|
| `0` | Stopped when asked. | |
| `1` | An argument, or a provider's option, isn't one it takes. | No: fix the command line. |
| `2` | It can't open its store: no key from its key source, or a key that doesn't open the store; or its `Catalogue` configuration isn't one it can declare. | No: fix its configuration or key source; but yes for a weak host whose platform couldn't be reached. |
| `3` | Refused until allowed: disabled, tenant not enabled, account removed or suspended, the plan limit, a kind the plan doesn't offer, not an official build. | Once it's let back in. |
| `4` | It can't join its environment: another kind, another `machine_bound` for its kind, another supervisor's machine. | No: move it to another environment, or change what's there. |
| `5` | Refused for good: deleted. | Never. |

Setup, which a supervisor runs on a harness's machine, has exit codes of its own, passing the gateway's `3` to `5`
through ([launcher.md](launcher.md#exit-codes)); a supervisor reports those as a failed action, and doesn't exit on them.

A version of the protocol no longer served will answer `410 Gone` with a problem type and an exit code of their own,
defined with the first major version that needs them
([ADR-0011](../docs/architecture/0011-the-protocol-is-versioned-by-its-rules-not-on-the-wire.md)).
