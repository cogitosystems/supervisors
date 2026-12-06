# Feature 0041: `IMachineScripts` describes any provider's channel and rights

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #41   |
| ADRs   | ADR-0063 |

## Narrative

> As the maintainer of a fork whose provider reaches its machines without a cloud's command channel
> In order to fetch bundles with `Setup.VmBundles` as upstream's cloud providers do
> I want `IMachineScripts` to describe running a fixed script with the rights the provider's scripts need, not "as root
> through the cloud's command channel"

## Problem

`IMachineScripts` says its scripts run as root through a cloud's command channel, so a fork whose provider reaches its
machines another way (SSH as an unprivileged user, say) would break its contract by using `VmBundles`, though
`VmBundles` works for it once its folder is the runner's. And if that folder isn't, the fetch fails with an error that
doesn't say why.

## Acceptance Signals

- A fork's provider running `VmBundles` over SSH as a user owning `/var/lib/cogito/bundles` deploys a harness, and
  nothing in upstream's comments says it shouldn't.
- The same fork, having forgotten to give its user the folder, sees the action fail with
  `/var/lib/cogito/bundles is not writable by deploy: …`.

## Architectural Fit

`Cogito.Supervisor.Providers` (`Setup/`): the interface every machine provider runs scripts through, and the bundle
source over it. ADR-0063.

## Compatibility

- **`IMachineScripts`, `ScriptResult`, `VmBundles`**: signatures unchanged; their documented contract widens. A fork
  implementing `IMachineScripts` keeps working.
- **The fetch script**: one line added; for a root runner (azure, aws) its behaviour and output are unchanged.
- The protocol, the store, the command line, provider kinds: none.

## Requirements

### Functional

- **R1 The contract.** `IMachineScripts`' comment: any provider's way of running a fixed script on a harness's machine,
  through its own channel, with the rights its scripts need; its environment never a secret; azure's and aws's channels
  named as examples (ADR-0030, ADR-0048). `ScriptResult`'s: "a fixed script run on a harness's machine", without "as
  root".
- **R2 What `VmBundles` needs**, in its comment: `/var/lib/cogito/bundles` writable by the script's runner (made
  theirs at set-up unless root), and `curl` and `sha256sum`.
- **R3 The refusal.** In `VmBundles.Script`'s `fetch`, after the reuse check and before downloading:
  `mkdir -p "$dir" 2>/dev/null || true; if [ ! -d "$dir" ] || [ ! -w "$dir" ]; then echo "$dir is not writable by $(id -un): the provider makes it its runner's when it sets the machine up."; exit 2; fi`,
  then `chmod 0700 "$dir"` as today. `VmBundles.GetAsync` reports it as any failed fetch (exit code and last line).

### Non-functional

- **Reliability** — unchanged for a writable folder; a non-writable one fails before any download.
- **Security** — unchanged: the bundle is verified by the launcher before anything in it runs, whoever fetched it. The
  folder stays `0700`, its runner's.
- **Observability** — the action's `failed` report names the folder and the user.

## Acceptance Criteria

> **R3: a runner that can't write the folder**
> Given the folder is root's and the script runs as an unprivileged user
> When `VmBundles` fetches a bundle
> Then the script exits `2` before downloading, and the action fails with
> `… could not fetch the bundle for linux-x64 (exit code 2): /var/lib/cogito/bundles is not writable by deploy: …`

> **R3: a runner that owns the folder**
> Given the folder is the unprivileged runner's
> When `VmBundles` fetches a bundle
> Then it is downloaded, checked and kept as today

> **R3: root, with no folder yet** (azure, aws)
> Given no `/var/lib/cogito/bundles`
> When the script runs as root
> Then the folder is made `0700` and the bundle fetched, as today

> **R3: a bundle already fetched**
> Given a whole bundle already in the folder
> When the script runs
> Then it is reused, before the folder is checked, as today

## Scope Boundaries

- No new provider, and no SSH channel upstream: that is a fork's.
- `RunCommandLauncher`'s scripts (azure, aws) are not `IMachineScripts` and are unchanged.
- ADR-0030 and ADR-0048 are not amended.

## Design

- `src/Cogito.Supervisor.Providers/Setup/IMachineScripts.cs`: the two comments (R1).
- `src/Cogito.Supervisor.Providers/Setup/VmBundles.cs`: the class comment (R2) and `Script`'s `fetch` (R3).

## Cross-Repository Work

None.

## Implementation Plan

1. `IMachineScripts.cs` and `VmBundles.cs` as above.
2. `tests/Cogito.Supervisor.Providers.Azure.Tests/VmBundlesTests.cs`: the script holds the check before `curl`; a fetch
   ending `2` with the line fails the action naming it.
3. `tests/Cogito.Supervisor.Providers.Tests/VmBundlesScriptTests.cs` (new): on Linux (skipped elsewhere), runs
   `VmBundles.Script` with `sh`, the folder replaced by a temporary one, as the test's user: one made read-only exits
   `2` with the line and calls no `curl` (a `curl` on `PATH` that records being run); a writable one gets past the check
   (the recording `curl` fails it, exit `1`); a whole bundle already there is reused.
4. `./build.sh`.

## Testing Strategy

| Requirement | Layer | How |
|---|---|---|
| R1, R2 | Review | Comments |
| R3 | Unit | `VmBundlesTests`: the line is in the script, before `curl`; the failure is reported |
| R3 | Integration | `VmBundlesScriptTests`: the script run by `sh` against a real folder, on Linux CI (as non-root) |

## Non-Development Tasks

None.

## Open Questions

None.

## Definition of Ready

| Item | | |
|---|---|---|
| Narrative | Met | |
| Independent | Met | Nothing in another repository |
| Single session | Met | Two files and their tests |
| Negotiable | Met | |
| Testable | Met | Unit and integration |
| Gherkin | Met | |
| Acceptance signals | Met | |
| Test layers | Met | |
| Out of scope | Met | |
| Design committed | Met | |
| Cross-repository work | Met | None |
| Compatibility | Met | Signatures unchanged; script unchanged for root |
| Nothing unpublishable | Met | |
| Private dependencies | Met | None |
| ADRs | Met | ADR-0063 |
| Secrets | Met | The script's variables are never secrets, as before |
| Access | Met | Whoever the provider's channel runs as; the bundle reaches root only verified |
| Observability | Met | |
| Failure modes | Met | Folder not writable; reuse; download failures as today |
| Non-development tasks | Met | None |

## References

- #41; ADR-0030, ADR-0048, ADR-0061, ADR-0063; cogito2 ADR-0282

## Grounding (2026-12-06)

- `src/Cogito.Supervisor.Providers/Setup/IMachineScripts.cs`: `ScriptResult`'s comment says "a fixed script run as
  root", and `IMachineScripts`'s says "a cloud provider … as root, through the cloud's own command channel (azure's
  managed Run Command, ADR-0030; aws's SSM Run Command, ADR-0048), with no network path to it".
- Its implementations: `AzureScripts` (Run Command parameters) and `AwsScripts` (exported variables), both root.
- Its only user: `VmBundles` (`Setup/VmBundles.cs`), whose comment says "a fixed script run by the cloud's command
  channel". Its script needs `curl` and `sha256sum`, and runs `mkdir -p /var/lib/cogito/bundles; chmod 0700` and writes
  `<sha256>.tar.gz.part` there, then renames it. As a user who owns that folder already, every step works unchanged;
  as one who doesn't, `mkdir` or `curl -o` fails, and the script reports it as a failed download
  (`The bundle could not be downloaded from …`), which misleads.
- Whoever runs the script, the bundle reaches root only through the launcher, which verifies its signature before
  anything in it runs (cogito2 ADR-0282; ADR-0061 for `local`): a runner able to write the folder gains nothing.
- ADR-0030 and ADR-0048 describe azure's and aws's own channel; both stay true. Neither defines the interface's
  contract for other providers.

## Approach (decision 1: B, 2026-12-06)

**A. Comments only.** `IMachineScripts`, `ScriptResult` and `VmBundles` say what any provider can keep, and what
`VmBundles` needs. No behaviour change; azure's and aws's scripts are byte for byte the same.

**B. Comments, and the script says when its folder isn't writable (recommended).** As A, and the fetch refuses (exit
`2`) before downloading when `/var/lib/cogito/bundles` can't be made or written by the runner:
`/var/lib/cogito/bundles is not writable by <user>: the provider makes it theirs when it sets the machine up.` A fork
that forgets its bootstrap step learns why at once. One line in a fixed script, which azure and aws run unchanged in
effect (as root it always passes).

**C. `VmBundles` takes its folder.** A fork can point it at the runner's home. More flexible, but an option nothing
upstream needs (Principle 8), and the folder is already the fork's to create.
