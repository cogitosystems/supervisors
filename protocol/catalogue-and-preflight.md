# Catalogue and preflight

What a supervisor offers, and whether it is fit to. Both are signed requests ([signing.md](signing.md)).

## `POST /supervisors/{id}/catalogue`

Signed for `cogito2-catalogue`. Body: [`catalogue`](schemas/catalogue.schema.json): every environment the supervisor
deploys into, each with the sizes it offers there (cogito2 ADR-0459 to ADR-0462). The platform keeps it as the
supervisor's whole catalogue: an environment left out is one the supervisor no longer serves.

| Property | |
|---|---|
| `environments[].key` | The environment's key: 1 to 63 lower-case letters, digits and hyphens, starting with a letter or digit; once in the catalogue. A machine-bound kind declares exactly one environment, `default` unless configured otherwise. |
| `environments[].display_name`, `.tier` | Optional: a name of 1 to 64 characters, and a tier slug of 1 to 32. |
| `environments[].sizes[]` | At most 200 sizes. |
| `sizes[].key` | The size's key, a slug as above, once in its environment. |
| `sizes[].display_name`, `.tier` | Optional, as for an environment. |
| `sizes[].default` | Whether it's the environment's default; at most one is. |
| `sizes[].vcpu`, `.memory_mib`, `.disk_gib`, `.disk_free_gib` | What the machine is: at least one vCPU, some memory, whole GiB of disk from 0, and optionally the disk free. |
| `sizes[].architecture` | `x64` or `arm64`. |
| `sizes[].os` | Optional: the operating system, 1 to 128 characters. |
| `sizes[].gpu` | Optional: `count`, from 1, and `model`. |

At most 50 environments. A size's specification is the provider's own, never typed by a person.

A supervisor reports its catalogue once it is enrolled, at start, and again whenever what it would report differs from
what it last sent (it checks at every preflight run).

| Answer | Meaning | What a supervisor does |
|---|---|---|
| `2xx` | Recorded. | |
| `400` | A validation problem: `errors` names the field (`environments[0].sizes[1].vcpu`) and why. | Log it; don't send it again until it changes. |
| `409` `urn:cogito2:supervisor:machine-taken` | A machine-bound environment it declared is another supervisor's machine. | Log the `detail`; don't send it again until it changes. |
| `409` `urn:cogito2:supervisor:kind` | An environment it declared holds another behaviour for its kind: the supervisor that created it reported another `machine_bound` (ADR-0012), or, since `1.7`, another `holds_keys` (ADR-0047), which the `detail` names. Nothing is saved. | Log the `detail`; don't send it again until it changes. |
| `409` with no problem type | It hasn't enrolled yet. | Try again after a backoff. |
| `403` | Refused ([refusals.md](refusals.md)). | |
| `5xx`, no answer | | Try again after a backoff (1 second, doubling up to 30). |

## `POST /supervisors/{id}/preflight`

Signed for `cogito2-preflight`. Body: [`preflight-report`](schemas/preflight-report.schema.json): the checks a
supervisor ran of what it needs, which change nothing (cogito2 ADR-0329). The platform keeps it as the supervisor's
latest, shows it, and counts a supervisor with a `failed` check as not ready (cogito2 ADR-0331).

| Property | |
|---|---|
| `checks[].name` | The check: a slug of 1 to 64 lower-case letters, digits and single hyphens, once in a report. |
| `checks[].status` | `passed`, `warning` or `failed`. |
| `checks[].message` | What was found and, when not passed, what to do: at most 500 characters, shown and never interpreted. Never a secret. |

At most 32 checks. Which checks to run is the supervisor's: its own (its store, its clock, its catalogue) and its
provider's.

A supervisor runs its preflight once it is enrolled, every 15 minutes, on the stream's `preflight` event, and after an
action it reported `failed`.

| Answer | Meaning | What a supervisor does |
|---|---|---|
| `2xx` | Recorded as its latest. | |
| `409` | It hasn't enrolled yet. | Try again after a backoff. |
| `400` | The report, the signature or the clock was refused; the `detail` says what of the report. | Log it. |
| `403` | Refused ([refusals.md](refusals.md)). | |
| `404` | No such supervisor. | |
| `5xx`, no answer | | Try again after a backoff. |
