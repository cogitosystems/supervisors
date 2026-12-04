# Feature 0016: A catalogue refused for its kind's behaviour is not retried

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #16   |
| ADRs   | ADR-0011, ADR-0012, ADR-0029 (no new ADR: see *Approach*) |

## Narrative

> As someone running a supervisor
> In order to see at once why its catalogue was refused, and not have it sent again and again for nothing
> I want a catalogue the platform refuses for its kind's behaviour treated as final, as `machine-taken` is

## Problem

ADR-0012 has a supervisor report `machine_bound` at enrolment. The platform has adopted it (cogito2 feature 0262 and
cogito2 ADR-0513, implemented in cogitosystems/cogito2#262). An environment takes the behaviour of the supervisor whose
catalogue creates it. A later supervisor of the same kind that reports another behaviour is refused **at its
catalogue** with `409` `urn:cogito2:supervisor:kind`, and nothing is saved. `holds_one_harness` was the other behaviour.
ADR-0029 and cogito2 ADR-0523 removed it, so `machine_bound` is the only one left.

Today `ConnectionClient.ReportCatalogueAsync` (`src/Cogito.Supervisor.Connection/ConnectionClient.Catalogue.cs`) maps a
catalogue `409` to `MachineTaken` only for `urn:cogito2:supervisor:machine-taken`. Any other `409` is `Unreachable`.
`CatalogueService` (`src/Cogito.Supervisor.Host/Catalogue/CatalogueService.cs`) therefore retries a `kind` refusal with
backoff (1 second, doubling up to 30) for as long as it runs. Every attempt is refused again, and nothing is logged at
Error. This happens now: the platform already sends the refusal.

The protocol describes the same gap. `protocol/catalogue-and-preflight.md` lists `machine-taken` as a catalogue's only
`409` with a type. `protocol/refusals.md` lists `kind` as an enrolment refusal only, and only "once the platform adopts
ADR-0012", which it has now done.

## Approach

**A `WrongKind` catalogue outcome, handled as `MachineTaken` is** (decided in refinement, 2026-12-04). The supervisor logs
the `detail` at Error and doesn't send that catalogue again until what it composes changes. It mirrors
`EnrollOutcome.WrongKind`, and the log names the reason.

Rejected:

- **Fold both into one outcome** (`MachineTaken` becoming, for example, `Conflicted`). There would be fewer cases, but
  the log couldn't name the reason, and a public enum member would be renamed.
- **Exit `4`, as at enrolment.** That is loud, but it would stop the supervisor's work in environments it already serves,
  for a refusal that saved nothing.

No ADR is written. This applies an existing protocol rule (a final catalogue `409` is logged and not sent again) to one
more problem type, under ADR-0011's additive rule. It changes no direction.

## Acceptance Signals

- A supervisor whose catalogue is refused for its kind logs one Error that carries the platform's `detail` (which names
  both behaviours). It doesn't log that error again, or send the catalogue again, until its catalogue changes.
- Its heartbeat, work and preflight carry on. Any environments it already served stay as they were.
- `protocol/refusals.md` and `protocol/catalogue-and-preflight.md` list `kind` among a catalogue's answers, so someone
  writing a fork's supervisor knows to treat it as final.

## Architectural Fit

- **Client libraries**: `Cogito.Supervisor.Connection` gets the new `CatalogueOutcome` member and its mapping.
- **Host**: `Cogito.Supervisor.Host`'s `CatalogueService` handles it alongside `MachineTaken`.
- **Protocol**: the written protocol (ADR-0010) moves to version `1.3`, which adds a problem type to the catalogue's
  answers (ADR-0011).
- No provider changes. `ProviderRegistration.MachineBound` (ADR-0012) is what is reported, as it is today.

## Compatibility

- **The protocol**: additive. Version `1.3` lists `urn:cogito2:supervisor:kind` among a catalogue's `409` answers. The
  wire doesn't change, because the platform already sends it. An older supervisor reads it as any other `409` and keeps
  retrying, as it does today.
- **`CatalogueOutcome`** (public, in `Cogito.Supervisor.Connection`): a member is added, and none is renamed or
  renumbered. Nothing is published as a package (ADR-0006), but a fork that switches over the enum without a default
  branch sees a new case.
- **The store, command line, exit codes, provider kinds**: none. The exit-code table in `refusals.md` loses its stale
  "too many harnesses" (gone since `1.2`, ADR-0029). That is a correction to the text, and no code changes.

## Requirements

### Functional

- **R1 — Mapped.** `ReportCatalogueAsync` returns `CatalogueOutcome.WrongKind` with the problem's `detail` for a `409`
  whose `type` is `urn:cogito2:supervisor:kind`. A `409` of any other type keeps its current mapping.
- **R2 — Final for that catalogue.** `CatalogueService`, on `WrongKind`, logs
  `Supervisor {NodeId}'s catalogue was refused for its kind: {Detail}` at Error. It records the catalogue as sent, so it
  isn't sent again until what it composes changes, and it resets its backoff, as it does for `MachineTaken`.
- **R3 — Written down.** `protocol/catalogue-and-preflight.md` adds the answer's row.
  `protocol/refusals.md` lists `kind` among a catalogue's answers as well as an enrolment's, and drops "once the platform
  adopts ADR-0012". `protocol/README.md` becomes version `1.3` and says what it added.
  `src/Cogito.Supervisor.Local/README.md` says the same where it describes a catalogue refused as `machine-taken`.

### Non-functional

- **Reliability**: a `kind` refusal is no longer retried. Transport failures, `5xx` and an untyped `409` (not yet
  enrolled) are still retried with backoff. A `403` is handled as today.
- **Security**: unchanged. The refusal is answered to a signed request, and the supervisor acts only on its status and
  `type`.
- **Observability**: one Error with the platform's `detail` per refused catalogue. Today the logs show nothing above
  Debug while it retries.

## Acceptance Criteria

**R1**

> Given the platform answers a catalogue `409` `urn:cogito2:supervisor:kind` with a detail
> When the supervisor reports its catalogue
> Then the outcome is `WrongKind`, carrying that detail

> Given the platform answers a catalogue `409` `urn:cogito2:supervisor:machine-taken`
> When the supervisor reports its catalogue
> Then the outcome is still `MachineTaken`

> Given the platform answers a catalogue `409` with no problem type, or one the supervisor doesn't know
> When the supervisor reports its catalogue
> Then the outcome is still `Unreachable` (not enrolled yet)

> Given the platform answers a catalogue `409` `urn:cogito2:supervisor:kind` with no detail
> When the supervisor reports its catalogue
> Then the outcome is `WrongKind`, with no detail

**R2**

> Given a running supervisor whose catalogue the platform refuses `409` `urn:cogito2:supervisor:kind`
> When it reports its catalogue
> Then it logs the platform's detail at Error, once
> And it doesn't send that catalogue again over further preflight runs

> Given a supervisor whose catalogue was refused for its kind
> When what it composes changes
> Then it sends the new catalogue

> Given a supervisor whose catalogue is refused for its kind
> When its heartbeat and preflight run
> Then they carry on as before

**R3**

> Given `protocol/refusals.md` and `protocol/catalogue-and-preflight.md`
> When someone reads a catalogue's answers
> Then `409` `urn:cogito2:supervisor:kind` is listed, with what a supervisor does: log the detail, don't send it again
> until it changes

## Scope Boundaries

- **Not** a preflight check that reports the refusal. The preflight's `catalogue` check still checks the configured
  sizes against the provider's types only. Showing a refused catalogue on the platform is the platform's job: it refused
  it, and it logs and counts that (cogito2 feature 0262).
- **Not** an exit. The supervisor keeps running (see *Approach*).
- **Not** the enrolment refusal, which already exits `4` with the platform's words (`EnrollOutcome.WrongKind`, unchanged).
- **Not** cogito2. Its side is complete (cogitosystems/cogito2#262).
- **Not** handling the problem's `kind` property. The `detail` already says what is needed.

## Design

`src/Cogito.Supervisor.Connection/ConnectionClient.Catalogue.cs`:

```csharp
public enum CatalogueOutcome
{
    Reported,
    Refused,
    MachineTaken,
    // the environment holds another behaviour for its kind (409 kind, ADR-0012): the variant reports machine_bound
    // otherwise than the supervisor that created it
    WrongKind,
    Invalid,
    Unreachable,
}

// in ReportCatalogueAsync's switch, beside machine-taken:
HttpStatusCode.Conflict when type is KindProblemType => new CatalogueResult(CatalogueOutcome.WrongKind, detail),
```

`KindProblemType` already exists in `ConnectionClient.cs`. The new member goes after `MachineTaken`. The values aren't
stored or sent, so their order doesn't matter beyond reading.

`src/Cogito.Supervisor.Host/Catalogue/CatalogueService.cs`, in the outcome switch:

```csharp
case CatalogueOutcome.WrongKind:
    logger.LogError("Supervisor {NodeId}'s catalogue was refused for its kind: {Detail}", nodeId, result.Detail);
    break;
```

`break` falls through to `sent = composed; backoff = InitialBackoff;`, as `MachineTaken` does. The class comment lists
the kind refusal beside the machine-bound one.

## Cross-Repository Work

| What cogito2 (or another repository) must do | Issue | Status |
|---|---|---|
| Refuse a catalogue `409` `urn:cogito2:supervisor:kind` when the reported behaviour differs from the environment's | cogitosystems/cogito2#262 | Implemented (cogito2 feature 0262 Complete; the issue is still open) |

Nothing else is needed. cogito2 feature 0262 lists this issue as its supervisor-side follow-up. Once this is done, its
*Non-development tasks* row can be marked done.

## Implementation Plan

1. **Client**: in `ConnectionClient.Catalogue.cs`, add `CatalogueOutcome.WrongKind` and the `KindProblemType` arm in
   `ReportCatalogueAsync`. In `ConnectionClientTests`, extend `ACatalogueRefusedWithAConflictIsMachineTakenOnlyForThatType`
   (renamed `ACatalogueRefusedWithAConflictIsFinalOnlyForItsTypes`) with `KindProblemType → WrongKind`, and assert the
   detail.
2. **Host**: in `CatalogueService.ExecuteAsync`, add the `WrongKind` case and update the class comment. In
   `CatalogueServiceTests`, add `ACatalogueRefusedForItsKindIsLoggedAndNotSentAgain`: the fake platform refuses with the
   `kind` problem, the test signals several preflight runs, and asserts one request, one Error with the detail, then a
   changed catalogue sent.
3. **End to end**: add `RefuseCatalogue(status, type, detail)` to the stand-in (`StandIn/SupervisorRoutes.cs`, beside
   `RefuseEnrolment`). In `RefusalTests`, add `RefusedAtItsCatalogueForItsKindItSaysWhyOnceAndKeepsRunning`: the
   supervisor stays up, says the detail, sends the catalogue once, and keeps beating.
4. **Protocol and docs**: `refusals.md`, `catalogue-and-preflight.md`, `README.md` (`1.3`), and
   `src/Cogito.Supervisor.Local/README.md`, as in R3. Run `Protocol.Tests` to confirm the pages and schemas still agree.

## Testing Strategy

| Requirement | Layer | How |
|---|---|---|
| R1 | Unit | `ConnectionClientTests`, against a `RecordingHandler` |
| R2 | Integration | `CatalogueServiceTests`, the service against a `FakePlatform` over a signed client |
| R1, R2 | End to end | `RefusalTests`, a supervisor process against the stand-in platform (Linux) |
| R3 | Unit, and reading | `Protocol.Tests` for page–schema agreement; the wording is reviewed in the pull request |

All automated.

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Mark the supervisors' row done in cogito2 feature 0262's *Non-development tasks*, and close cogitosystems/cogito2#262 if nothing else holds it | Cameron | Open |

## Open Questions

None.

## Definition of Ready

| Item | Status | Where |
|---|---|---|
| Narrative | Met | Narrative |
| Independent | Met | Its one dependency, cogitosystems/cogito2#262, is implemented (cogito2 feature 0262 Complete) |
| Single session | Met | Implementation Plan: four steps, one enum member, one switch arm, tests and protocol pages |
| Negotiable | Met | Requirements state outcomes; Design and the plan are means |
| Testable | Met | Testing Strategy: all automated |
| Gherkin scenarios | Met | Acceptance Criteria: happy (`kind` is `WrongKind`, logged once), sad (other `409`s unchanged), edge (no detail, a changed catalogue sent, heartbeat and preflight carry on) |
| Acceptance signals | Met | Acceptance Signals |
| Test layers | Met | Testing Strategy: unit, integration, end to end |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design: `CatalogueOutcome.WrongKind`, its mapping, `CatalogueService`'s case |
| Cross-repository work | Met | cogitosystems/cogito2#262, implemented |
| Compatibility surfaces | Met | Compatibility: protocol `1.3`, additive; `CatalogueOutcome` gains a member; no store, command-line or exit-code change |
| Nothing unpublishable | Met | No secret, private hostname or private code |
| Private dependencies | Met | None added or kept |
| ADRs | Met | None new: it applies ADR-0011's additive rule and the existing handling of a final catalogue `409` (Approach) |
| Secrets | Met | None involved |
| Access | Met | Unchanged: the refusal answers a signed request |
| Observability | Met | One Error with the platform's detail per refused catalogue |
| Failure modes | Met | Requirements, Reliability: a `kind` refusal is final; unreachable, `5xx` and untyped `409` still retried |
| Non-development tasks | Met | One, owned: cogito2 feature 0262's row and issue |
| DoR walked | Met | 2026-12-04, with the developer |

## References

- #16; epic #11
- ADR-0010, ADR-0011, ADR-0012, ADR-0029
- cogito2 feature 0262, cogito2 ADR-0513, cogito2 ADR-0523; cogitosystems/cogito2#262
