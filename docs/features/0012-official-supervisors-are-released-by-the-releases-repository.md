# Feature 0012: Official supervisors are released by the releases repository

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #12, refined together with #14 |
| ADRs   | ADR-0014, ADR-0015, ADR-0016, ADR-0017, ADR-0018 |

## Narrative

> As someone running a supervisor
> In order to install and upgrade it from a release I can trust
> I want official supervisors published to `downloads.cogito2.ai`, signed, the way harness releases are

## What has changed since the issue was written

#12 asked for this repository to publish and sign its own releases. #14 (epic notes E13, decided in #5's refinement)
moved that: official supervisors are composed, signed and published by the private `cogitosystems/releases`, as
harnesses are, and this repository only builds them. #14 also asks for the platform to label supervisors **Official**
or **Custom**.

## Grounding (2026-12-02)

### How a harness is released today

- **cogito2 publishes inputs, unsigned** (cogito2 ADR-0458): each `*.*.*` tag on `main` makes a GitHub Release in
  `cogitosystems/cogito2` with `gateway-inputs-<v>-<rid>.tar.gz` (`gateway/`, `setup/`, `inputs.json`, `bundle.pem`)
  and `echo-<v>-<rid>.tar.gz`, and `SHA256SUMS`, for `linux-x64`, `linux-arm64`, `win-x64`. It signs nothing. It
  already puts `supervisor-<v>-<rid>.tar.gz` beside them, unsigned, "until the supervisors are open-sourced and released
  on their own".
- **releases pins** (releases ADR-0002): `runtimes/<name>/release.json` names the versions to fetch; `notes/<v>.md`
  per release. A release is a pull request raising the pins.
- **releases publishes by reconciling** (releases ADR-0003): on every push to `main`, each pinned version the index
  doesn't list is uploaded create-once to `harness/<name>/<version>/`, with `NOTES.md` and `bundle.pem`, then the
  index is rewritten with `If-Match`. Nothing is replaced.
- **Signing** (releases ADR-0004, cogito2 ADR-0282, ADR-0283): `SHA256SUMS` over every file, `SHA256SUMS.sig` by the
  bundle key (`bundle-1`, Bitwarden *Signing*), checked against `bundle.pem` from the gateway input. Setup checks a
  bundle against the keys compiled into it; a first install is checked by hand with `openssl`.
- **The platform** reads `harness/index.json` (cogito2 ADR-0454).

### The supervisor today

- `./build.sh archive` (#4, #3) makes `supervisor-local-<v>-<rid>.tar.gz` (`cogito-supervisor`, `appsettings.json`,
  `supervisor.sh`) for `linux-x64` and `linux-arm64`. MinVer versions it from this repository's tags.
- Installed by `sudo ./supervisor.sh install`, which writes the systemd unit, the sudoers rule and the launcher.
- Container variants (`azure`, `aws`) are images (#8), not archives.
- The heartbeat reports the program's version (`HostReport.Version`), shown to people only.

## Decisions

### D1 — How #12 and #14 divide *(decided: (b), one spec, other repositories' work as their own issues)*

One spec for both issues, here. It holds this repository's work, implemented in one session; the work in
`cogitosystems/releases` and `cogitosystems/cogito2` is written here as what each must do, and opened as independent
issues in those repositories (Cross-Repository Work), each refined and implemented there.

### D2 — What this repository publishes for `releases` *(decided: [ADR-0014](../architecture/0014-each-tag-publishes-the-supervisors-builds-as-unsigned-inputs.md))*

A GitHub Release per tag, of unsigned inputs: `supervisor-<variant>-<v>-<rid>.tar.gz` with `inputs.json`, and
`SHA256SUMS`. `releases` fetches by tag.

### D3 — How an official supervisor is signed and checked *(decided: [ADR-0015](../architecture/0015-official-supervisors-are-signed-as-bundles-are.md))*

As a bundle is, with `bundle-1`: `SHA256SUMS` and `SHA256SUMS.sig` in the archive, `bundle.pem` beside it. Checked by
the installer or by hand.

### D4 — A supervisor release's version *(decided: [ADR-0016](../architecture/0016-a-supervisor-release-is-the-supervisors-version.md))*

The supervisor's own version, pinned per variant in `releases`; published under `supervisor/` with an index.

### D5 — The installer *(decided: [ADR-0017](../architecture/0017-the-installer-is-written-here-and-published-by-releases.md))*

`install/install.sh`, written and tested here, the bundle keys written into it; shipped in the inputs, published by
`releases` at `supervisor/install.sh` and per version.

### D6 — What identifies an official build (#14) *(decided: [ADR-0018](../architecture/0018-a-supervisor-reports-its-build-digest.md))*

Kind, version and build digest: the host report gains `build`, the index lists `executable_sha256`, and the platform
labels Official or Custom. The label grants nothing.

**Can signing stop a fork claiming to be official?** (owner's question, 2026-12-02) No. A signature proves an archive
is ours to whoever holds the archive. The platform never holds it: it hears only what the running program sends. A
signature is public, so a fork can send an official one, or an official digest, as easily as its own. For the program
to prove it's official it would have to hold a secret, and any secret in a public download is anyone's. Only hardware
can vouch for what's running (a TPM's measured boot, AWS Nitro, confidential VMs), which `local` on an ordinary Linux
machine doesn't have. What signing does do is stop a fork's archive passing the installer's or a person's check as
ours.

## Problem

The supervisor has no release of its own: its archives ride on cogito2's inputs, unsigned, and nothing installs them
from a public address (cogito2 ADR-0458). Nobody can install an official supervisor in one step and check it's ours,
and the platform can't tell people whether a supervisor is one we released.

## Acceptance Signals

- `curl -fsSL https://downloads.cogito2.ai/supervisor/install.sh | sudo sh -s -- --key <key>` on a fresh Ubuntu machine
  installs the latest official `local` supervisor, checked, and it enrols.
- A person can check an official archive by hand with the same `openssl` steps as a harness bundle.
- The platform shows an official supervisor as Official, and a fork's as Custom.
- Tagging this repository publishes its inputs with nothing else to do; a release is a pull request in `releases`.

## Architectural Fit

[ADR-0014](../architecture/0014-each-tag-publishes-the-supervisors-builds-as-unsigned-inputs.md) (inputs per tag),
[ADR-0015](../architecture/0015-official-supervisors-are-signed-as-bundles-are.md) (signed as bundles are),
[ADR-0016](../architecture/0016-a-supervisor-release-is-the-supervisors-version.md) (the release is the
supervisor's version, under `supervisor/`), [ADR-0017](../architecture/0017-the-installer-is-written-here-and-published-by-releases.md)
(the installer), [ADR-0018](../architecture/0018-a-supervisor-reports-its-build-digest.md) (the build digest and
the label). The pattern is the harness's (cogito2 ADR-0452 to ADR-0458).

## Compatibility

- **The protocol:** the host report gains optional `build` (ADR-0011): a platform that doesn't know it ignores it.
- **The archive:** gains `inputs.json`; otherwise as `archive` makes it. `releases` adds `SHA256SUMS` and
  `SHA256SUMS.sig`.
- **Installs:** an archive installed by hand still installs with `supervisor.sh install`.

## Requirements

### Functional

- **R1 — Inputs.** `build/Archive.cs` writes `inputs.json` (`{ "kind": "supervisor", "variant", "version", "rid",
  "commit" }`) into each machine variant's archive.
- **R2 — The release job.** `.github/workflows/build.yml` gains `inputs`, on `*.*.*` tags on `main` after `build`
  and `arm64` pass: it creates a GitHub Release of the tag's name holding every `supervisor-<variant>-<v>-<rid>.tar.gz`,
  `install-<v>.sh`, and `SHA256SUMS` over them, with `GITHUB_TOKEN` (`contents: write`), and fails if the release
  exists. A `./build.sh inputs` target gathers the files into `artifacts/inputs/`.
- **R3 — The installer.** `install/install.sh` (POSIX `sh`), as ADR-0017: `--key`, `--version`, `--data`, and any other
  argument passed on to `supervisor.sh install`; reads `supervisor/index.json` from `https://downloads.cogito2.ai`;
  picks the release; checks the archive's SHA-256 against the index, the signature against its keys, and every file
  against `SHA256SUMS`; extracts to `/opt/cogito-supervisor/<version>/`; runs `supervisor.sh install`. Refuses, before
  changing anything, if: not root, not Linux, no `systemd`, a rid it doesn't know, no release for it, a check fails, or
  a tool is missing; each naming what's wrong.
- **R4 — The installer's keys and address.** `./build.sh inputs` writes `install-<v>.sh` from `install/install.sh` with the bundle
  keys from `Cogito.Supervisor.Bundles`' `BundleKeys` and `https://downloads.cogito2.ai` in place of its markers, so the two key
  lists are one.
- **R5 — The build digest.** `HostReport` gains `Build`, the SHA-256 of `Environment.ProcessPath`, computed once;
  reported at enrolment and in heartbeats as `build`. `protocol/enrolment-and-presence.md` and the
  `enroll-request` and `signed-beat` schemas say what it is and that it's optional.
- **R6 — The README.** The repository's README says how to install with the one line, and how to check an archive by
  hand.

### Non-functional

- **Security** — the installer checks before it installs, against keys it carries, never against what the host serves
  beside the archive. The connection key goes only to `supervisor.sh install`, never to a file or log.
- **Portability** — the installer needs `sh`, `curl`, `tar`, `openssl` and `sha256sum`: present on Ubuntu, Debian,
  Fedora and Amazon Linux.

## Acceptance Criteria

> **R2 — a tag publishes inputs**
> Given a tag `1.2.0` on `main`, and `build` and `arm64` pass
> When `inputs` runs
> Then a release `1.2.0` holds `supervisor-local-1.2.0-linux-x64.tar.gz`, `…-linux-arm64.tar.gz`, `install-1.2.0.sh` and
> `SHA256SUMS`, and each archive's `inputs.json` names `supervisor`, `local`, `1.2.0`, its rid and the commit

> **R2 — a release that exists**
> Given a release `1.2.0` already
> When `inputs` runs for `1.2.0`
> Then it fails, naming it, and changes nothing

> **R3 — installs the latest**
> Given a stand-in host with an index listing `local` 1.1.0 and 1.2.0, signed with a test key the test's installer
> carries
> When the installer runs as root with `--key K`
> Then it installs 1.2.0 to `/opt/cogito-supervisor/1.2.0/` and runs its `supervisor.sh install --key K`

> **R3 — a version named**
> Given the same host
> When it runs with `--version 1.1.0`
> Then it installs 1.1.0

> **R3 — a tampered archive** (sad)
> Given an archive whose `SHA256SUMS.sig` doesn't verify with the installer's keys, though the index's SHA-256 matches
> When the installer runs
> Then it refuses, saying the signature doesn't verify, and nothing is extracted or installed

> **R3 — a key served beside the archive** (sad)
> Given an archive signed by a key that isn't the installer's, with that key in the `bundle.pem` beside it
> When the installer runs
> Then it refuses

> **R3 — a digest that differs** (sad)
> Given an archive whose SHA-256 isn't the index's
> When the installer runs
> Then it refuses before extracting

> **R3 — preconditions** (sad)
> Given the installer is run without root, or on a rid with no release, or without `openssl`
> Then it refuses, naming which, and changes nothing

> **R4 — one key list**
> Given `BundleKeys` with two keys
> When `./build.sh inputs` runs
> Then `install-<v>.sh` carries both, and the marker is gone

> **R5 — the build reported**
> Given the supervisor started from an executable whose SHA-256 is D
> When it enrols and beats
> Then each body carries `build: D`, and validates against its schema

> **R5 — no build** (edge)
> Given the executable can't be read
> Then enrolment and heartbeats carry no `build`, and the supervisor runs

## Scope Boundaries

Not in scope:

- `releases`' composing, signing, publishing, index and notes (cogitosystems/releases issue, below).
- The platform reading the supervisor index and showing the label; cogito2 no longer publishing supervisor archives
  (cogito2 issues, below).
- Images for container variants (#8).
- Upgrading an installed supervisor in place (the installer installs; an upgrade is installing a newer version).
- Making the repository public (#13): until then `releases` fetches inputs with a read token.

## Design

```
install/
  install.sh                 the installer; @BUNDLE_KEYS@ and @DOWNLOADS@ replaced at build
build/
  Archive.cs                 + inputs.json (R1)
  Inputs.cs                  ./build.sh inputs: archives, install-<v>.sh with the keys, SHA256SUMS (R2, R4)
.github/workflows/build.yml  + inputs job, on *.*.* tags (R2)
src/Cogito.Supervisor.Connection/HostReport.cs   + Build (R5)
protocol/enrolment-and-presence.md, schemas/enroll-request, signed-beat   + build (R5)
tests/
  Cogito.Supervisor.Install.Tests/   TUnit, Linux with Docker: a stand-in host (index, archives signed with a test key),
                                     install.sh built with the test key and address, run as root in a container; a fake
                                     supervisor.sh recording its arguments
  Cogito.Supervisor.Connection.Tests/HostReportTests.cs   + build
README.md                    + installing, checking by hand (R6)
```

The installer has no settings for its tests (Principle 8; E11: downloads always come from `downloads.cogito2.ai`).
`install.sh` carries two markers, `@BUNDLE_KEYS@` and `@DOWNLOADS@`; `./build.sh inputs` writes the bundle keys and
`https://downloads.cogito2.ai`, and the tests write a test key and the stand-in's address. The tests run that copy as
root in an `ubuntu:24.04` container (Docker, on CI's x64 and arm64 runners), so it installs to a real `/opt`; the
archives they serve hold a `supervisor.sh` that records its arguments.

## Cross-Repository Work

| What must be done | Issue | Status |
|---|---|---|
| **releases**: pin supervisors (`supervisors/<variant>/release.json`, `notes/`); fetch this repository's inputs by tag; add `SHA256SUMS` and `SHA256SUMS.sig` (bundle key) to each archive; publish under `supervisor/` create-once with `NOTES.md`, `bundle.pem`, `install.sh` (stable and per version) and `index.json` with `commit`, `sha256` and `executable_sha256` (ADR-0015 to ADR-0017); for `local`, a pinned gateway version's `setup/Cogito2.Gateway.Setup` added to the archive (ADR-0020, from #7) | cogitosystems/releases#6 | Open |
| **cogito2**: read `supervisor/index.json`; label each supervisor Official when its kind, `version` and `build` match a release for its runtime identifier, Custom otherwise; show it, and depend on it for nothing (ADR-0018) | cogitosystems/cogito2#264 | Open |
| **cogito2**: stop publishing `supervisor-<v>-<rid>.tar.gz` in its release inputs once the first official supervisor is published (ADR-0014; amends cogito2 ADR-0458) | cogitosystems/cogito2#265 | Open |

## Implementation Plan

1. `HostReport.Build`; the protocol page and schemas; `HostReportTests` (R5).
2. `inputs.json` in `Archive.cs` (R1).
3. `install/install.sh` (R3).
4. `Inputs.cs`: `./build.sh inputs`, the keys written in (R2, R4).
5. `Cogito.Supervisor.Install.Tests`: the stand-in host and the installer scenarios.
6. The `inputs` job in `build.yml`; the README (R2, R6).

## Testing Strategy

| Scenario | Layer | How |
|---|---|---|
| Inputs, keys written in | Unit | `build` program tests over `artifacts/inputs/` |
| The installer | Integration | `Cogito.Supervisor.Install.Tests`, on CI's Linux jobs |
| The build reported | Unit | `HostReportTests`, and #5's suite validates bodies |
| The release job | Manual, once | Push a pre-release tag (`0.0.1-test.1`) to a scratch branch's workflow run; see the release's files; delete it |
| The one line, for real | Manual, once `releases` publishes | On a fresh Ubuntu machine, run the one line with a staging connection key; it installs and enrols |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Open the three cross-repository issues above | Owner, at link-back | Done (cogitosystems/releases#6, cogitosystems/cogito2#264, #265) |
| Give `releases` a read token for this repository's releases, until #13 | Owner | Pending |

## Open Questions

None.

## Definition of Ready

Walked 2026-12-02 with the owner.

| Item | | Where |
|---|---|---|
| Narrative | Met | Narrative (#12's, with #14's label) |
| Independent | Met | Depends on #4, #1, #3, #2 (the archive, the bundle keys, the variant, `protocol/`), all Ready and earlier in the epic's order. The other repositories' work follows it, in their own issues; nothing here waits for them. |
| Single session | Met | Implementation Plan: six steps, this repository's work only (D1) |
| Negotiable | Met | Requirements state outcomes |
| Testable | Met | Testing Strategy |
| Gherkin scenarios | Met | Acceptance Criteria: happy (a tag publishes, installs the latest, a version named, the build reported), sad (a release that exists, tampered, a key beside it, a digest that differs, preconditions), edge (no build) |
| Acceptance signals | Met | Acceptance Signals |
| Test layers | Met | Testing Strategy, with two manual checks |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design: the installer, the inputs target and job, the build digest |
| Cross-repository work | Met | Three issues, in `releases` and cogito2, to open at link-back |
| Compatibility surfaces | Met | Compatibility: an optional `build` field; `inputs.json` in the archive |
| Nothing unpublishable | Met | The installer carries public keys only; inputs are unsigned builds |
| Private dependencies named | Met | None |
| ADRs | Met | ADR-0014 to ADR-0018 |
| Secrets | Met | No secret here: the release job uses `GITHUB_TOKEN`; signing is `releases`' (ADR-0015); the connection key goes only to `supervisor.sh install` |
| Access | Met | The installer needs root, and checks before it changes anything |
| Observability | Met | Every refusal names its cause; the label shows what the supervisor reported |
| Failure modes | Met | Tampered, wrong key, wrong digest, missing release, missing tools, an existing release |
| Non-development tasks | Met | Non-Development Tasks |

## Implementation Notes

Implemented for #12 and #14 together, as D1 has it.

- **The layout** is the Design's, plus `build/InstallScript.cs`, the one writer of the installer's markers. The build
  program uses it with `BundleKeys.All` (`Build.csproj` references `Cogito.Supervisor.Bundles`, which is
  `InternalsVisibleTo` `Build`), and `Cogito.Supervisor.Install.Tests` links it in with a test key and the stand-in's
  address. The writer refuses an empty key list, a template without both markers, and any value holding a `'` or `@`.
  Each key is written after a `# <id>` comment.
- **`inputs.json`** is `{ kind, variant, version, rid, commit }`, indented, with the commit from `git rev-parse HEAD`.
  `./build.sh inputs` depends on `archive` and writes `install-<v>.sh` (mode 0755) and `SHA256SUMS` in `sha256sum`'s
  format. It refuses variants built at different versions.
- **The release job.** The spec names the jobs `build` and `arm64`; they're `x64` and `arm64`. The x64 job runs
  `./build.sh default inputs` and uploads `artifacts/inputs/` as the artifact `inputs`, which replaces `archives`. The
  `inputs` job (tags only, `needs: [x64, arm64]`, `contents: write`) publishes that artifact, the files built and tested,
  instead of building again. Before it creates the release it fails in three cases: the tag isn't an ancestor of
  `origin/main`, there's no `install-<tag>.sh` (the build's version isn't the tag), or a release of the tag exists.
  Tags with a `-` are marked pre-release. Checked with actionlint (and its shellcheck), not run for real: no tag was
  pushed.
- **The protocol is 1.1.** Its own rules say a minor version names what it added, so `README.md` and the two schemas
  say `1.1` added `build` (`^[0-9a-f]{64}$`, optional). `build` goes in enrolment only with a `provider`, as
  `machine_bound` does, so the gateway's connector sends none. In beats it goes wherever the host report does: the
  first beat after a start or a failed beat. `HostReport.DigestOf` answers null when there's no path or the file
  can't be read (`IOException`, `UnauthorizedAccessException`).
- **The installer, beyond R3:**
  - It requires `--key`, since a piped script can't be asked for one. `--data` defaults to
    `/var/lib/cogito/supervisor`, the local README's. Every other argument goes on to `supervisor.sh install` unchanged.
  - "The latest" is the highest `x.y.z` without a pre-release part. A pre-release installs only when `--version` names
    it.
  - systemd is detected by `/run/systemd/system`.
  - There's no `jq`: the index is split at its braces, and an archive is the object whose `path` is
    `local/<v>/supervisor-local-<v>-<rid>.tar.gz`.
  - Once the digest matches, it extracts the archive into its own temporary folder and checks it there. "Nothing
    extracted" means nothing outside that folder, which is removed on exit. It refuses entries other than files and
    folders, files `SHA256SUMS` doesn't list, and a missing `supervisor.sh`.
  - A checked archive replaces any `/opt/cogito-supervisor/<v>/`.
  - Everything runs from `main` at the end, so piping is safe. A refusal exits 1; otherwise the exit code is
    `supervisor.sh install`'s. Shellcheck is clean.
- **What the installer needs of `releases`** (cogitosystems/releases#6):
  - `SHA256SUMS` and `SHA256SUMS.sig` at the archive's root.
  - `SHA256SUMS` lists every other file, `setup/Cogito2.Gateway.Setup` included, as `sha256sum` writes it.
  - The archive holds files and folders alone.
  - The index's `path` is relative to `supervisor/` and named as ADR-0016 has it, and `sha256` is hex.
- **Tests.**
  - `Cogito.Supervisor.Install.Tests` has 4 writer tests (R4, on every OS) and 13 Linux scenarios, about 12 s: the R3
    criteria, plus a file not matching `SHA256SUMS`, an unlisted file, no systemd, no `--key`, and a version not
    released.
  - Each scenario runs the one line, `curl … | sh -s --`, in a fresh container from an image built once a run:
    `ubuntu:24.04` plus `curl` and `openssl`, with `/run/systemd/system` made. The build uses `--pull --platform` so
    the image is native whatever `ubuntu:24.04` the machine holds.
  - The containers share the host's network to reach the stand-in on the loopback.
  - The installer carries an unrelated key first and the signing key second. The connection key appears in no output,
    and a `bundle.pem` served beside the archive is never fetched.
  - The end-to-end suite checks that `build` is the SHA-256 of the `dotnet` running the variant, at enrolment and in
    the host beat. `HostReportTests` covers R5's edge.
  - Testing Strategy's "build program tests over `artifacts/inputs/`" are the writer tests: the target itself was run
    and its output read, on Windows and Linux.
- **Verified:**
  - `./build.cmd`: 537 passed, 28 Linux-only skipped.
  - On Linux in the .NET 10 SDK image from a fresh clone, with the Docker socket and the host's network shared:
    `./build.sh default inputs smoke` three times, 559 passed and the 6 Windows-only skipped each time. The installer
    project was also run alone, 17 passed.
- **Before the first real tag** (the owner):
  - cogitosystems/releases#6 composes, signs and publishes. Until #13, `releases` needs the read token (Non-Development
    Tasks).
  - The release job runs once on a pre-release tag on `main`, as Testing Strategy says. Because the job refuses a
    tag not on `main`, a scratch branch won't do. The release and tag are deleted after.
  - Then the one line is run for real.

## References

- #12, #14, #2, #4, #5, #7, #8, #11, #13; cogito2 ADR-0282, ADR-0283, ADR-0452, ADR-0453, ADR-0454, ADR-0455,
  ADR-0458; releases ADR-0002, ADR-0003, ADR-0004
