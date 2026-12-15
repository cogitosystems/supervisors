# Feature 0080: The `gcp` supervisor bootstraps its VMs through the startup script

| Field  | Value    |
|--------|----------|
| Status | Complete |
| Issue  | #80      |
| ADRs   | ADR-0089 |

## Narrative

> As an operator running a `gcp` supervisor
> In order that a harness placed in a GCP environment is deployed at all
> I want the supervisor to bootstrap its Debian 13 VMs in a way that Google's Debian images actually run

## Problem

Google's Debian 13 images (`debian-cloud`, families `debian-13` and `debian-13-arm64`) carry no cloud-init. They boot
through Google's guest agent, which runs the metadata key `startup-script` as root at **every** boot and ignores
`user-data`. `gcp` assumes cloud-init in three places:

- `GoogleGcpCloud.CreateAsync` puts `CloudInit.Render`'s script in `user-data`, which is never run;
- `GcpProvider.ReadyScript` is `cloud-init status --wait --long`, which exits 127 (`cloud-init: command not found`);
- `MachineOutput.BootstrapLogScript` tails `/var/log/cloud-init-output.log`, which doesn't exist.

So every VM fails its ready check and is deleted, and the platform provisions it again every two minutes (seen on
2026-12-15, supervisor `gcp-01`, `europe-west6`: 13 attempts until the harness was removed). Feature 0051 step 9
assumed Debian's GCP images run cloud-init; ADR-0057 decided Debian 13 for `aws` and `azure`, whose images do.

## Approach

Decided: **every provider records its bootstrap the same way** (ADR-0089). The shared script writes a status file and
its own log, and runs once to `done`; every ready check reads the file. `aws` and `azure` keep delivering it through
cloud-init; `gcp` delivers it as `startup-script`.

Weighed and rejected: a `gcp`-only wrapper (two readiness paths), and installing cloud-init from a small startup script
(a package fetch at every first boot, two boot systems on one VM).

## Acceptance Signals

- A harness deployed to a `gcp` environment reaches *running*: the supervisor's log shows the VM made, "can be logged in
  to; waiting up to 15 minutes for its bootstrap", then "is made and bootstrapped", with no `cloud-init` anywhere.
- On any of the three clouds, `cat /var/lib/cogito/bootstrap` on a harness machine says `done`, and
  `/var/log/cogito/bootstrap.log` holds the bootstrap's output.
- A `gcp` machine stopped and started again, or rebooted, keeps its harnesses: the bootstrap's second boot leaves the
  log as it was and fetches nothing.
- A bootstrap that fails says why in the work's failure, e.g. *"…'s bootstrap failed (failed: 6: curl: (6) Could not resolve host:
  releases.example), so it was deleted: the next attempt makes it again. It ended: …"*.

## Architectural Fit

The shared bootstrap in `Cogito.Supervisor.Providers` (`Setup/`), and the three cloud providers' provision paths and
fakes. No host, protocol or store change. ADR-0089.

## Compatibility

- **Protocol, store, command line, exit codes, provider kinds:** none touched.
- **On a harness machine:** two new paths, `/var/lib/cogito/bootstrap` and `/var/log/cogito/bootstrap.log`, which the
  supervisor now relies on. Setup does not read them, and cogito2 is unaffected.
- **A machine made before this change** (`aws`, `azure`) has no status file. Its harnesses keep working: the ready check
  runs only during `provision`. A `provision` repeated over it waits out 15 minutes and fails, the machine kept; the
  platform deprovisions it and provisions it again (ADR-0089; no fallback to cloud-init's status, Principle 8).
- **`gcp`:** no machine was ever bootstrapped, so there is nothing to keep.

## Requirements

### Functional

- **R1 — The script.** `MachineBootstrap.Render(bundle, before)` (renamed from `CloudInit.Render`, same arguments and
  checks) renders a POSIX `sh` script that:
  1. exits 0 at once when `/var/lib/cogito/bootstrap` holds `done`;
  2. makes `/var/lib/cogito` and `/var/log/cogito`, and removes any status file left by an earlier run;
  3. runs the provider's steps and the bundle's steps, as today, in a subshell under `set -eu`, its standard output and
     error to `/var/log/cogito/bootstrap.log` (replaced each run);
  4. writes the status file in one rename: `done`, or `failed: <exit code>: <the log's last line>` (just
     `failed: <exit code>` when the log is empty);
  5. prints `cogito bootstrap: <status>`, and exits with the steps' exit code.
  Both files are 0644 (`umask 022`). The script holds no credential.
- **R2 — Delivery.** `aws` and `azure` hand the script to cloud-init as user data, as today. `gcp` puts it in the
  metadata key `startup-script`, and sets no `user-data`.
- **R3 — Ready.** Each provider's ready check runs `MachineBootstrap.ReadyScript` through its own channel within its
  `BootstrapTimeout` (15 minutes), where it ran `cloud-init status --wait --long`. The script waits for the status file
  (every 5 seconds), prints it, and exits 0 for `done`, 1 otherwise. Only exit 0 is ready; a timeout is handled as
  today. The failure names the status (`said`) as today.
- **R4 — The log on failure.** A bootstrap that failed or ran out of time runs `MachineBootstrap.LogScript`
  (`tail -n 200 /var/log/cogito/bootstrap.log`) through the provider's channel, as it ran `BootstrapLogScript`. The
  Warning reads *"{machine}'s bootstrap did not succeed. Its status said:\n{status}\nThe end of
  /var/log/cogito/bootstrap.log:\n{log}"*, and the failure ends with the log's last lines (#44), as today.
- **R5 — Later boots.** A boot after the bootstrap is `done` (reboot, `start` after `stop`) runs nothing of it. A boot
  after it failed, or was cut off, runs it again from the start.
- **R6 — Wording.** Nothing in `src/` says the bootstrap's status or log is cloud-init's: comments, log lines and the
  `gcp` project's description. `aws`'s and `azure`'s descriptions keep "bootstrapped by cloud-init", which still runs
  their script.

### Non-functional

- **Reliability** — a stop or reboot during the bootstrap leaves no status file, so the next boot runs it again; the
  status file is written by rename, so the ready check never reads half of it. A download cut short is retried by
  `curl` as today, then fails the bootstrap with `failed: …`.
- **Security** — no secret in the script, the status file or the log (the script holds none). The script runs as root,
  by cloud-init or the guest agent; nothing new can invoke it. `gcp`'s ready check and log read need no `sudo`.
- **Observability** — the status line is in the supervisor's failure and log, in the guest agent's journal and serial
  console on `gcp`, and in cloud-init's output on `aws` and `azure`.

## Acceptance Criteria

```gherkin
Feature: A harness machine records its own bootstrap

  # R1, R5 — Manual (Procedure S)
  Scenario: A first boot bootstraps the machine and records it
    Given a fresh Debian 13 machine and the script rendered for a bundle that is served
    When the script runs as root
    Then it exits 0
    And /var/lib/cogito/bootstrap holds "done"
    And Setup is at /usr/local/sbin/cogito-gateway-setup
    And /var/log/cogito/bootstrap.log holds the bootstrap's output

  Scenario: A later boot runs nothing
    Given the status file holds "done"
    When the script runs again
    Then it exits 0 without fetching the bundle
    And the log is as it was

  Scenario: A bundle whose SHA-256 is wrong fails the bootstrap
    Given the script rendered with a SHA-256 the bundle doesn't have
    When the script runs as root
    Then it exits non-zero
    And the status file holds "failed: 1" (sha256sum -c --status writes nothing to the log)
    And Setup is not placed

  Scenario: A bootstrap that failed or was cut off runs again
    Given the status file holds "failed: …", or there is none
    When the script runs as root and the bundle is served as asked
    Then the status file holds "done"

  # R3 — Unit (each provider's tests) and Manual (Procedure S)
  Scenario: The ready check waits for the status file
    Given a machine whose bootstrap is still running
    When the ready script runs
    Then it waits, and prints "done" and exits 0 once the status file says so

  Scenario: The ready check fails on a failed bootstrap
    Given a VM made now whose status file holds "failed: 1: curl: (6) Could not resolve host: github.com"
    When the machine is provisioned
    Then the log script is run and its output logged at Warning, "Its status said:"
    And the VM is deleted
    And the work fails "…'s bootstrap failed (failed: 1: curl: (6) Could not resolve host: github.com), so it was deleted: the next attempt makes it again. It ended: …"

  Scenario: A machine there already whose bootstrap failed is kept
    Given a VM found there already whose status file holds "failed: …"
    When the machine is provisioned
    Then the VM is kept and the work fails, as today

  Scenario: A bootstrap that never ends runs out of time
    Given a VM whose status file never appears
    When 15 minutes pass
    Then the log script is run, and the work fails "…'s bootstrap did not finish within 15 minutes."

  # R2 — Unit
  Scenario: gcp hands the script to the guest agent
    Given a VM request carrying the rendered script
    When GoogleGcpCloud builds the instance's metadata
    Then it holds "startup-script" with the script, "enable-oslogin" and "enable-guest-attributes"
    And it holds no "user-data"

  # R2, R3, R5 — End to end, manual (Procedure G of feature 0051, Procedures A and B of feature 0010)
  Scenario: A harness is deployed in each cloud
    Given a supervisor of each of gcp, aws and azure, released with this change
    When a harness is deployed to each
    Then each machine is made and bootstrapped, and its harness runs
    And on gcp, the machine stopped and started again keeps its harness, and its log is unchanged
```

## Scope Boundaries

- **No new preflight check** (decided). Only a boot shows how an image starts up; a `gcp-image` check would not have
  caught #80, and a family that can't be read already fails the VM's making by name.
- **No automated run of the script.** Its behaviour is proven by Procedure S by hand (decided); an automated run in a
  container or a local VM is #74's.
- **The image stays Debian 13** (ADR-0057). No image of our own, and cloud-init is not installed on `gcp`.
- **The platform's retries.** cogito2 retrying a failing `provision` every two minutes, and showing it as *pending*,
  is cogito2's to change, asked separately; this fix doesn't depend on it.
- **Machines already made** are not migrated (Compatibility).

## Design

### `MachineBootstrap` (`src/Cogito.Supervisor.Providers/Setup/MachineBootstrap.cs`, was `CloudInit.cs`)

```csharp
public static partial class MachineBootstrap
{
    public const string SetupInBundle = "setup/Cogito2.Gateway.Setup";
    public const string StatusPath = "/var/lib/cogito/bootstrap";
    public const string LogPath = "/var/log/cogito/bootstrap.log";
    public const string Done = "done";

    // R3: waits for the status file, prints it; 0 for done, 1 otherwise
    public const string ReadyScript =
        "while [ ! -s /var/lib/cogito/bootstrap ]; do sleep 5; done; cat /var/lib/cogito/bootstrap; [ \"$(cat /var/lib/cogito/bootstrap)\" = done ]";

    // R4
    public const string LogScript = "tail -n 200 /var/log/cogito/bootstrap.log";

    public static string Render(WorkBundle bundle, string? before = null);
}
```

The rendered script (the bundle's lines as today; `{{steps}}` the provider's):

```sh
#!/bin/sh
# cogito: the harness's bootstrap (ADR-0030, ADR-0089); it holds no credential
umask 022
status=/var/lib/cogito/bootstrap
log=/var/log/cogito/bootstrap.log
if [ -f "$status" ] && [ "$(cat "$status")" = done ]; then exit 0; fi
mkdir -p /var/lib/cogito /var/log/cogito
rm -f "$status"
(
set -eu
{{steps}}url='…'
sha256=…
work=$(mktemp -d -p /var/tmp)
trap 'rm -rf "$work"' EXIT
curl -fsSL --retry 10 --retry-all-errors --retry-delay 5 -o "$work/bundle.tar.gz" "$url"
echo "$sha256  $work/bundle.tar.gz" | sha256sum -c --status
mkdir "$work/bundle"
tar -xzf "$work/bundle.tar.gz" -C "$work/bundle"
install -o root -g root -m 0755 "$work/bundle/setup/Cogito2.Gateway.Setup" /usr/local/sbin/cogito-gateway-setup
) >"$log" 2>&1
ended=$?
if [ "$ended" -eq 0 ]; then said=done
elif last=$(tail -n 1 "$log") && [ -n "$last" ]; then said="failed: $ended: $last"
else said="failed: $ended"; fi
printf '%s\n' "$said" >"$status.new"
mv "$status.new" "$status"
echo "cogito bootstrap: $said"
exit "$ended"
```

The outer shell runs **without** `set -e`, and the subshell stands alone as a command: a subshell on the left of `&&`
or `||`, or inside `if`, has `set -e` ignored throughout (POSIX), so the steps would not stop at their first failure.

### Providers

- `AwsCloudInit.Render` calls `MachineBootstrap.Render` (its name stays: it is still cloud-init's user data).
- `AwsProvider`, `AzureProvider`, `GcpProvider`: the `ReadyScript` constants go; the ready check runs
  `MachineBootstrap.ReadyScript`; `ExitCode is 0 or 2` becomes `ExitCode is 0`; `BootstrapLogAsync` runs
  `MachineBootstrap.LogScript` and logs R4's wording; comments say "the bootstrap", not cloud-init.
- `MachineOutput.BootstrapLogScript` goes; its summaries name the bootstrap's log.
- `GcpProvider.MakeAsync`: `MachineBootstrap.Render(...)` into `VmRequest.Startup` (renamed from `UserData`).
- `GoogleGcpCloud`: a static `MetadataOf(VmRequest request)` builds the instance's `Metadata` (`enable-oslogin`,
  `enable-guest-attributes`, `startup-script`), used by `CreateAsync`, so that R2 is unit-tested.
- `gcp`'s `.csproj` description: "bootstrapped by its startup script".

## Cross-Repository Work

None. The platform's backoff on a failing `provision` (Scope Boundaries) is asked of cogito2 separately and isn't
needed here.

## Implementation Plan

One session.

1. **The script.** Rename `Setup/CloudInit.cs` to `MachineBootstrap.cs` and its class; add `StatusPath`, `LogPath`,
   `Done`, `ReadyScript`, `LogScript`; rewrite `Render`'s template as Design shows. Remove
   `MachineOutput.BootstrapLogScript`. Rename `CloudInitTests` to `MachineBootstrapTests`: keep its three, and add that
   the guard is the first command after `umask`, that the steps run inside `(`…`) >"$log" 2>&1` with `set -eu` as the
   subshell's first line, and that no `&&`/`||`/`if` takes the subshell.
2. **`aws`.** `AwsCloudInit.Render` → `MachineBootstrap.Render`; `AwsProvider.ReadyScript` removed, `ReadyAsync` and
   `BootstrapLogAsync` as Design. `FakeInstances`: key on `MachineBootstrap.ReadyScript` / `LogScript`,
   `CloudInitLog` → `BootstrapLog`, a status of `failed: …` exits 1. Update `AwsProviderTests` (the log wording,
   `ABootstrapThatFailedReadsTheBootstrapLogBeforeTerminating`, the `Commands()` mapping).
3. **`azure`.** The same in `AzureProvider`, `FakeVms`, `AzureProviderTests`, `AzureProviderTests.Machines`.
4. **`gcp`.** The same in `GcpProvider`, `FakeSsh`, `GcpProviderTests`; `VmRequest.UserData` → `Startup`;
   `GoogleGcpCloud.MetadataOf` and its test (`startup-script` present, `user-data` absent); the `.csproj` description.
5. **Docs.** Feature 0051 step 9, R8, R9 and its #44 note; features 0009 and 0010's ready-check and log wording; 0061's
   R line and 0073's table row: each says the bootstrap's status file (ADR-0089) where it said cloud-init's, with a
   dated note. `deploy/gcp/README.md` says nothing of cloud-init today; leave it.
6. `dotnet build` and `dotnet test` clean; then Procedure S, and the cloud procedures (Non-Development Tasks).

## Testing Strategy

| What | Layer | How |
|---|---|---|
| R1's script text (the guard first, the subshell, the files) | Unit | `MachineBootstrapTests` |
| R1, R3, R5: the script's behaviour, and the ready script | Integration | Manual: Procedure S |
| R2: `gcp`'s metadata | Unit | `GoogleGcpCloud.MetadataOf` |
| R3, R4: each provider's ready check and failure log | Unit | each provider's tests, against its fake |
| R2–R5 in each cloud | End to end | Manual: feature 0051's Procedure G; feature 0010's Procedures A (`aws`) and B (`azure`) |

**Procedure S — the bootstrap on Debian 13** (before the cloud procedures). On a fresh Debian 13 machine: a local VM
from Debian's genericcloud image, or `docker run --rm -it --network host debian:trixie` with `curl` and
`ca-certificates` installed. Render the script for a published bundle (e.g. a unit test's output, or a small console
call to `MachineBootstrap.Render`), copy it to the machine as `bootstrap.sh`, then as root:

1. `sh bootstrap.sh; echo $?` → `cogito bootstrap: done`, `0`; `cat /var/lib/cogito/bootstrap` → `done`;
   `/usr/local/sbin/cogito-gateway-setup` exists; the log holds curl's and tar's output, if any.
2. `sh bootstrap.sh; echo $?` again → `0` at once, nothing printed; the log's modification time unchanged.
3. Run `MachineBootstrap.ReadyScript` → `done`, exit `0`.
4. Render it again with a wrong SHA-256; `rm /var/lib/cogito/bootstrap`; run it → non-zero;
   the status file holds `failed: 1`; `ReadyScript` prints it and exits `1`; `LogScript` shows the end of the log.
5. Run the good script again → `done` (a failed bootstrap runs again).
6. `rm /var/lib/cogito/bootstrap`; `timeout 12 sh -c '<ReadyScript>'; echo $?` → `124` (it waits for the file).
7. In a VM from the genericcloud image only: give the script as cloud-init user data at first boot; once booted, the
   status file says `done`; reboot; the log is unchanged.

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Procedure S on Debian 13 | Owner | Steps 1–6 done in a `debian:trixie` container, the bundle served locally (2026-12-15); step 7 (a genericcloud VM, cloud-init, a reboot) to do |
| Feature 0051's Procedure G in a test project, including a stop and start, with a pre-release of this change | Owner | To do |
| Feature 0010's Procedures A (`aws`) and B (`azure`) again, the bootstrap part | Owner | To do |

## Open Questions

None.

## Definition of Ready

| Item | Status | Note |
|---|---|---|
| Narrative | Met | |
| Independent | Met | No cogito2 dependency; the platform's backoff is separate |
| Single session | Met | Implementation Plan, six steps |
| Negotiable | Met | The outcome is R1–R6; the script's text is a means |
| Testable | Met | Unit tests; Procedure S; the cloud procedures |
| Gherkin scenarios | Met | Happy, sad and edge per requirement; R6 is wording, checked in review |
| Acceptance signals | Met | |
| Test layers named | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design |
| Cross-repository work | Met | None |
| Compatibility surfaces | Met | Compatibility: new machine-side paths; machines made before are provisioned again |
| Nothing unpublishable | Met | |
| No private dependency | Met | |
| ADRs | Met | ADR-0089 |
| Secrets | Met | None in the script, status or log |
| Access | Met | Runs as root by the boot system alone |
| Observability | Met | R4, Non-functional |
| Failure modes | Met | Reliability: a reboot mid-bootstrap, a download cut short, a bad checksum |
| Non-development tasks | Met | Listed with owners |
| DoR walked | Met | 2026-12-15 |

## References

- Issue #80; #74 (a bootstrap run in a local Debian 13 VM); #44 (what a machine wrote).
- ADR-0089; ADR-0030, ADR-0057, ADR-0068.
- Feature 0051 (the `gcp` provider) step 9, R8, R9; features 0009, 0010.
