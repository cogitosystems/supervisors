# Feature 0008: A public supervisor image runs unattended

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #8 |
| ADRs   | ADR-0021, ADR-0022, ADR-0023 |

## Narrative

> As Cogito, and as a customer bringing their own cloud
> In order that a supervisor in Azure, AWS or on my own hardware is set up and kept running without a person at a console
> I want a public image that runs it unattended, and a stated way to deploy it

## What has changed since the issue was written

- **A variant per provider** (ADR-0009, epic notes E9, E10): container variants (`azure`, `aws`) are images, with no
  install; machine variants (`local`) are archives. An image runs one variant.
- **`hetzner` stays private** (ADR-0001), so Cogito's private image is cogito2's (or a private repository's) to build,
  from its own host (ADR-0006): "built on the public one" doesn't arise; it's a fork's image.
- **Official releases go through `cogitosystems/releases`** (#12, ADR-0014 to ADR-0016), and downloads always come from
  `downloads.cogito2.ai` (E11). Whether images follow is open (E11's note for #8).
- **`--provider` is gone** (#3); an image is a variant's executable.

## Grounding (cogito2 `wip`, 2026-12-02)

- **The private image** (`supervisor/src/Supervisor.Host/Dockerfile`): `runtime:10.0-noble-chiseled`, cross-built on
  the build platform for `amd64` and `arm64`, restoring from the private feed with a build secret, `IncludeHetzner=true`.
- **Unattended** (cogito2 ADR-0333): `--on-refusal wait` (`OnRefusal`), which "a supervisor's container image will
  set": refused, it stops working and beating and asks again hourly, so a container runtime restarts nothing.
- **Key sources** here (#1): `systemd`, `dpapi`, `configuration`, `keyvault` (Azure Key Vault), `cogito2` (the platform
  releases it, sealed to the supervisor's ephemeral key; identity in `identity.json` in the data folder).
- **No container variant exists.** `local` needs systemd, root and Setup: it can't run in a container. `azure` and
  `aws` are #9 and #10, unrefined.

## Problem-space pass

An image runs a variant, and today there is no variant that runs in a container. So what #8 can deliver alone is the
**shape every container variant shares**: how its image is built and published, how it runs unattended, where its
data and store key live, and how it's deployed. The provider-specific parts (what an Azure or AWS supervisor creates,
its permissions, its deployment template) are #9's and #10's.

## Decisions

### D1 — What #8 delivers *(decided: (a), the shared container shape, proven by a test variant)*

**Leaning on `hetzner`'s image** (owner, 2026-12-02): Cogito's private supervisors will be a fork of this repository
(ADR-0006) whose `hetzner` variant is built with this repository's container shape. So the shape is `hetzner`'s, made
general, and a fork adds a variant without changing it.

What `hetzner`'s image already settles (cogito2 feature 0173 R11, `supervisor/deploy/hetzner/compose.yaml`):

| | `hetzner` today | Here |
|---|---|---|
| Base | `runtime:10.0-noble-chiseled`, framework-dependent | the same |
| Build | multi-stage, `--platform=$BUILDPLATFORM`, `TARGETARCH` → rid, no emulation | the same; no private feed after #1, so no build secret |
| Architectures | linux/amd64, linux/arm64 | the same |
| User | non-root `1654`; `/data` owned by it, a volume | the same |
| Entry point | `dotnet Supervisor.Host.dll --data /data --provider hetzner --on-refusal wait` | the variant's `cogito-supervisor --data /data --on-refusal wait` (no `--provider`, #3) |
| First connect | `docker compose run --rm <svc> --key <key>` once, saved in the volume | the same |
| Store key | `keyvault`, a service principal's certificate as a Docker secret | the variant's choice; `cogito2` needs nothing provisioned |
| Configuration | environment (`KeySource`, `Catalogue__…`, provider options) | the same |
| Deployment | `compose.yaml`, a worked example | a worked example per variant |
| Publishing | a tag pushes both architectures to GHCR (private) | D2 |

**One Dockerfile for every variant**: `build/container/Dockerfile`, taking the variant's project as a build argument
(`VARIANT=src/Cogito.Supervisor.Azure`, or #5's `tests/Cogito.Supervisor.EndToEnd.Variant`). A fork's `hetzner`
builds with its own project and nothing else changed.

### D2 — Where images are published, and which are official *(decided: [ADR-0021](../architecture/0021-container-variants-images-are-pushed-to-ghcr-per-tag.md))*

GHCR per tag, per container variant; official when the supervisor index lists them. **The test variant is never
published** (owner), and there's no container variant yet, so **this repository publishes no image until #9 or #10**.
The image is proven in CI only.

### D3 — What the image runs *(decided: [ADR-0022](../architecture/0022-an-image-runs-the-archives-executable.md))*

The archive's self-contained single-file `cogito-supervisor`, on `runtime-deps:10.0-noble-chiseled`; its `build`
matches the index's `executable_sha256`.

### D4 — The first connect, unattended *(decided: [ADR-0023](../architecture/0023-an-initial-key-is-used-only-when-none-is-held.md))*

`Connection:InitialKey`, read only when the store holds no connection; `--key` still replaces.

### D5 — The image's key source *(decided: (a), `cogito2` by default)*

The image sets `KeySource=cogito2`; a template may override it (`keyvault`). The platform releases the store's key only
to the supervisor whose identity it verifies (cogito2 ADR-0276).

## Problem

A supervisor runs unattended only in `hetzner`'s private image, built from cogito2 with the provider compiled in, and
started by a person once. Nothing here says how a container variant is built, published, configured, connected and
kept running without a person, so #9 and #10, and the private fork's `hetzner`, would each work it out again.

## Acceptance Signals

- `./build.sh image` builds a container variant's image for this machine's architecture; CI builds it for both, with
  no emulation, and runs the test variant's image against #5's stand-in.
- A container started once with `Connection__InitialKey` enrols, and restarts any number of times without enrolling
  again or being refused.
- Refused, the container keeps running and waiting; nothing restarts it.
- The image's reported `build` equals the digest of the single-file executable for its rid.
- A fork adds a container variant by adding its project to the build program's list, and changes nothing else.

## Architectural Fit

[ADR-0021](../architecture/0021-container-variants-images-are-pushed-to-ghcr-per-tag.md) (GHCR per tag, never the
test variant), [ADR-0022](../architecture/0022-an-image-runs-the-archives-executable.md) (the archive's executable),
[ADR-0023](../architecture/0023-an-initial-key-is-used-only-when-none-is-held.md) (the initial key), over
[ADR-0009](../architecture/0009-each-provider-is-a-variant-with-its-own-executable.md)'s variants and cogito2
ADR-0333's unattended refusal. The shape is `hetzner`'s (cogito2 feature 0173 R11), made general.

## Compatibility

- **Configuration:** `Connection:InitialKey` is new; nothing else changes. `local` and its `install` are untouched.
- **Images:** none published yet (ADR-0021).
- **For the private fork's `hetzner`:** it moves from `dotnet Supervisor.Host.dll --provider hetzner` on `runtime` to
  this Dockerfile's single-file entry point on `runtime-deps`, and from the run-once step to `Connection__InitialKey`
  (both optional for it: `--key` still works).

## Requirements

### Functional

- **R1 — The Dockerfile.** `build/container/Dockerfile`, multi-stage:
  - build, on `mcr.microsoft.com/dotnet/sdk:10.0` at `--platform=$BUILDPLATFORM`: `ARG VARIANT` (the variant's project
    folder), `ARG VERSION`, `TARGETARCH` → `linux-x64`/`linux-arm64`; restores and publishes `VARIANT` for that rid with
    the variants' publish settings (self-contained, single file, #3), as `cogito-supervisor`;
  - final, on `mcr.microsoft.com/dotnet/runtime-deps:10.0-noble-chiseled`: `/app/cogito-supervisor`; `/data` owned by
    `1654`, a volume; `USER 1654`; `ENV KeySource=cogito2 OnRefusal=wait`;
    `ENTRYPOINT ["/app/cogito-supervisor", "--data", "/data"]`;
  - labels: `org.opencontainers.image.source`, `.version`, `.revision`.
- **R2 — The initial key** (ADR-0023). The host reads `Connection:InitialKey` only when its store holds no
  connection, enrols with it and saves the connection as with `--key`; once a connection is held it's ignored; `--key`
  wins over it; it's never logged.
- **R3 — Build targets.** `./build.sh image --variant <project>` builds and loads the image for this machine's
  architecture as `supervisor-<kind>:<version>`. `ContainerVariants` in the build program lists the container
  variants (empty today). `./build.sh images-push` builds every listed variant for `linux/amd64` and `linux/arm64`
  (`docker buildx`, no QEMU: the SDK cross-publishes) and pushes `ghcr.io/cogitosystems/supervisor-<kind>:<version>`.
- **R4 — CI.** `build.yml`: each Linux job builds the test variant's image (`./build.sh image --variant
  tests/Cogito.Supervisor.EndToEnd.Variant`) and runs the image tests. The tag workflow (#12's `inputs`) gains
  `images-push` with `packages: write`; it pushes nothing while `ContainerVariants` is empty.
- **R5 — The worked example.** `deploy/container/compose.yaml`: one supervisor of a container variant, its own
  volume, `Connection__InitialKey` from a Docker secret file, `restart: unless-stopped`, provider settings in the
  environment; and `deploy/container/README.md`: starting it, giving a new key (`docker compose run --rm <svc> --key
  <key>`), and what a refusal looks like. Written for `${VARIANT}`; #9 and #10 add their own.

### Non-functional

- **Security** — non-root; no shell or package manager in the image (chiseled); the initial key from a secret, never
  logged; nothing private in the build (no feed secret after #1).
- **Size** — the image is the single file plus `runtime-deps`; the build reports it.

## Acceptance Criteria

> **R1, R4 — enrols unattended**
> Given the test variant's image, a fresh volume, and #5's stand-in with a connection key K
> When the container starts with `Connection__InitialKey=K` and no other setting
> Then it enrols, with key source `cogito2` (the stand-in releases its store key), and beats

> **R2 — restarts without enrolling** (edge)
> Given that container, enrolled
> When it's restarted three times with `Connection__InitialKey=K` still set
> Then the stand-in receives one enrolment, and heartbeats after each restart

> **R2 — `--key` wins** (edge)
> Given an enrolled container
> When it's started with `--key K2` and `Connection__InitialKey=K`
> Then it enrols with K2

> **R2 — a lost volume** (sad)
> Given K has been used, and a new, empty volume
> When the container starts with `Connection__InitialKey=K`
> Then the stand-in refuses the enrolment, and the container keeps running, waiting, and doesn't exit

> **R1 — refused, it waits** (sad)
> Given an enrolled container whose supervisor the stand-in starts refusing
> Then the container stops beating and keeps running; once the stand-in accepts it again, it beats again

> **R1 — non-root, data kept** (edge)
> Given the container enrolled on volume V
> When it's removed and a new container started on V with no key
> Then it beats as the same supervisor, and its process runs as `1654`

> **R1 — no key source** (sad)
> Given the container started with `KeySource=` (empty)
> Then it exits 2, saying a key source is required

> **ADR-0022 — the build matches**
> Given the test variant published single-file for this machine's rid
> When its image enrols
> Then the `build` it reports is that file's SHA-256

> **R3 — nothing to push**
> Given `ContainerVariants` is empty
> When `images-push` runs
> Then it pushes nothing and succeeds, saying so

## Scope Boundaries

Not in scope:

- `azure` and `aws`: their providers, images, permissions and templates (#9, #10).
- Listing official images in the supervisor index (ADR-0021: with the first container variant).
- The private fork's `hetzner` image: the fork's.
- Kubernetes manifests, Helm charts.
- Image signing (ADR-0021).

## Design

```
build/
  container/Dockerfile          R1
  Image.cs                      ./build.sh image, images-push; ContainerVariants (R3)
src/Cogito.Supervisor.Host/
  SupervisorProgram.cs          Connection:InitialKey (R2)
deploy/container/
  compose.yaml, README.md       R5
tests/
  Cogito.Supervisor.Host.Tests/InitialKeyTests.cs        R2, in-process
  Cogito.Supervisor.Image.Tests/                         TUnit, Linux with Docker: the test variant's image
                                                         (Testcontainers) against #5's StandInPlatform, reached at
                                                         host.docker.internal
.github/workflows/build.yml     R4
```

## Cross-Repository Work

None now. Listing official images in the supervisor index is an addition to cogitosystems/releases#6, made with #9 or
#10.

## Implementation Plan

1. `Connection:InitialKey` in the host; `InitialKeyTests` (R2).
2. `build/container/Dockerfile`; `Image.cs` with `image`, `images-push` and the empty `ContainerVariants` (R1, R3).
3. `Cogito.Supervisor.Image.Tests` over the test variant's image and #5's stand-in (R1, R2, ADR-0022).
4. `build.yml`: image tests on both Linux jobs; `images-push` on tags (R4).
5. `deploy/container/` (R5).

## Testing Strategy

| Scenario | Layer | How |
|---|---|---|
| The initial key's rules | Unit | `InitialKeyTests` |
| Unattended, restarts, refusal, volume, user, build | Integration | `Cogito.Supervisor.Image.Tests`, CI's x64 and arm64 jobs |
| Both architectures, no emulation | CI | `images-push` dry run on a branch (`--push=false`) once |
| The worked example | Manual | `docker compose up` with the test variant's image and a staging key; it enrols and survives `docker compose restart` |

## Non-Development Tasks

None.

## Open Questions

None.

## Definition of Ready

Walked 2026-12-02 with the owner.

| Item | | Where |
|---|---|---|
| Narrative | Met | Narrative (the issue's), narrowed by the problem-space pass to the shape every container variant shares |
| Independent | Met | Depends on #3 (variants), #5 (the test variant, the stand-in) and #12 (the tag workflow, `build`), all Ready and earlier in the order |
| Single session | Met | Implementation Plan: five steps |
| Negotiable | Met | Requirements state outcomes |
| Testable | Met | Testing Strategy |
| Gherkin scenarios | Met | Acceptance Criteria: happy (enrols unattended, the build matches), sad (a lost volume, refused, no key source), edge (restarts, `--key` wins, data kept, nothing to push) |
| Acceptance signals | Met | Acceptance Signals |
| Test layers | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design |
| Cross-repository work | Met | None now; the index's images come with #9 or #10 |
| Compatibility surfaces | Met | Compatibility: a new setting; what the fork's `hetzner` moves to |
| Nothing unpublishable | Met | The shape is `hetzner`'s, described, not copied; no private feed |
| Private dependencies named | Met | None |
| ADRs | Met | ADR-0021, ADR-0022, ADR-0023; D5 recorded here |
| Secrets | Met | The initial key from a secret, used once, never logged; the store key released by the platform (`cogito2`) |
| Access | Met | Non-root, chiseled |
| Observability | Met | Refusals logged and waited on (cogito2 ADR-0333); a missing key source exits 2, saying so |
| Failure modes | Met | A lost volume, a refusal, no key source |
| Non-development tasks | Met | None |

## Implementation Notes

- **The layout** is the Design's, with two additions under `tests/Cogito.Supervisor.Image.Tests/`:
  `SupervisorContainer.cs` (the image's tag and executable, and one container driven through the `docker` CLI) and
  `ImageTest.cs` (the stand-in, names, clean-up). The stand-in is #5's, linked in from `Cogito.Supervisor.EndToEnd`
  with its schemas.
- **Not in R1: the image is assembled, not compiled.** The Dockerfile has no SDK stage.
  - `./build.sh image` and `images-push` publish the variant per rid with `Archive.PublishAsync`, the step that makes an
    archive's executable.
  - They copy `cogito-supervisor` and `appsettings.json` into `artifacts/image/<variant>/<os>/<arch>/`, with an empty
    `data/`. The Dockerfile copies `$TARGETPLATFORM/…` onto `runtime-deps:10.0-noble-chiseled`.
  - Why: ADR-0022 needs the image's `build` to be the archive's `executable_sha256`. A compile in the SDK image would use
    another SDK, other paths and no `.git` (MinVer, SourceLink). Its bytes would differ, and the label would fail.
  - Also: nothing runs for the target platform (no `RUN`), so both architectures build anywhere without emulation. Docker
    needs no `.dockerignore`, restore or version override.
  - The settings beside the executable come too, with `WORKDIR /app`. The host reads `appsettings.json` from its working
    folder, and the test variant declares its environment there.
  - The labels are `source`, `version` and `revision`. `source` and the registry's owner come from `GITHUB_REPOSITORY`
    (a fork's own), or `cogitosystems/supervisors` outside CI.
- **The build program:**
  - `Variant.Project` is now the project's folder from the root (`src/Cogito.Supervisor.Local`), so a test variant can be
    one.
  - `--variant <project>` is taken out of the arguments before Bullseye's. It must name a project in
    `Image.ContainerVariants` (empty) or `Image.TestVariant` (`echo-test`); the variant's name makes the tag.
  - `image` reports the image's size. The test variant's (chiseled `runtime-deps` and one file) was 93 MB on x64 under Docker Desktop. In CI it was 41 MB on x64 and 99 MB on arm64: engines report sizes differently.
- **The test variant is named as variants are.** It's `cogito-supervisor`, self-contained and single-file when published
  for a rid, as `local`'s project is, so a fork's container variant needs nothing else. The end-to-end suite's path to it
  changed with its name.
- **R4:**
  - On Linux the `test` target builds the test variant's image before it runs the tests. It calls `Image.BuildAsync`, as
    `image --variant tests/Cogito.Supervisor.EndToEnd.Variant` does. So the x64 job's `default` and the arm64 job's
    `test` build and test the image natively, with no step of their own.
  - The tag's images go in a job of their own, `images` (`needs: [x64, arm64]`, `packages: write`). The tag must be on
    `main`. The job then runs `docker/setup-buildx-action`, `docker/login-action` with `GITHUB_TOKEN`, and
    `./build.sh images-push`.
  - Checked with actionlint (and its shellcheck), not run: no tag was pushed.
- **R2:** `Connection:InitialKey` is read only where a connection would otherwise be asked for.
  - With key source `cogito2`, `ReleasedStoreKey`'s `ask` reads it, which is called only when there's no identity
    beside the store.
  - Otherwise, it's read after the store is found to hold no connection.
  - `--key` is taken first, so it wins.
  - An initial key that isn't a connection key exits 2 ("Connection:InitialKey is not a connection key"), without
    repeating it, and only when it's read.
  - The two "no connection key" messages now name it too.
- **Not in the spec: a lost volume is refused before enrolment, and waits.**
  - The criterion has the stand-in refuse the spent key's enrolment. But the new volume's new identity first asks for
    its store key, signed. The platform holds another identity and can't tell a new one from a bad signature, so it
    answers `401` (`signing.md`; cogito2's `SignedRequestFilter`). The supervisor read that as `Rejected` and exited 2,
    which `restart: unless-stopped` starts again and again.
  - Under `--on-refusal wait`, `ReleasedStoreKey` now logs a rejected request for its key and asks again after the
    refusal retry. It does the same for a connection key refused at enrolment (`EnrollmentException`), as
    `enrolment-and-presence.md` already says. Under `exit`, both still exit 2.
  - `store-key.md`'s `400`/`401` row now says so. That's the supervisor's behaviour, not a wire change, so the protocol
    stays 1.1.
  - `Connection:RefusedRetry` now also reaches the key source's waits at start; it was always an hour there.
  - The stand-in gains `Disabled`, which answers every supervisor request `403` `…:disabled`.
  - It also gains `Strangers`: a request whose signature doesn't verify is answered `401` and not counted a failure.
    Only the lost-volume scenario sets it.
- **Tests:**
  - `InitialKeyTests` (5) starts the host whole against `FakePlatformServer`, whose `403` to the first beat stops it.
    They cover `cogito2` and a configured store key:
    - enrolled and saved;
    - ignored once a connection is held (a key for another token, then nonsense);
    - `--key` winning;
    - a malformed key;
    - never said, in output or logs.
  - `ReleasedStoreKeyTests` gains two cases under `wait`: a refused key, and a rejected request for the key.
  - `UnattendedTests` (8, `[RunOn(OS.Linux)]`) cover every criterion but R3's.
    - Each container is `docker run --network host` on a named volume, and reaches the stand-in on the loopback, as the
      installer's tests do. That replaces `host.docker.internal`, which Docker Desktop resolves to the Windows host, not
      the VM the tests share a network with.
    - They drive the `docker` CLI rather than Testcontainers: one package fewer, and the installer's tests already do.
    - "No other setting" is read as no other supervisor setting. Each container also gets the test variant's own
      `Echo__Folder`, `Connection__HeartbeatInterval` 2 s and `Connection__RefusedRetry` 3 s, so no test waits an hour.
    - The build test hashes `artifacts/publish/echo-test/<rid>/cogito-supervisor` and the file copied out of the
      container. It compares both with the `build` the supervisor sends at enrolment and in the host beat.
    - The user is read with `docker top -o pid,uid`.
    - Each test removes its containers and volumes.
  - R3's criterion was run, not tested: `./build.cmd images-push` succeeded, saying "There is no container variant
    (build/Image.cs, ContainerVariants), so no image is pushed."
- **Verified:**
  - `./build.cmd`: 593 tests, 557 passed, 36 Linux-only skipped.
  - The image tests alone, 3 times on Linux: all 8 passed each time, in about 16 s, and no container or volume was left.
  - From a fresh clone of the commit: `./build.sh default inputs smoke` passed three times: 593 tests, 587 passed and the 6 Windows-only skipped, and the image built each time. This ran in the .NET 10 SDK image with the
    Docker CLI and buildx, sharing the Docker socket and the host's network.
  - Both architectures, no emulation (the Testing Strategy's dry run), done locally rather than on a branch:
    - The test variant was listed for the run alone, with `--output type=oci` in place of `--push`. `images-push` then
      built `linux/amd64` and `linux/arm64` in one manifest on a `docker-container` builder.
    - Each platform's steps were `WORKDIR` and three `COPY`s.
    - The arm64 image was built alone and run under Docker Desktop's emulation, only to see it start. It exited 2 with no
      key source.
    - Nothing was pushed anywhere.
  - The worked example, without a platform: `compose.yaml` with the test variant's image tagged locally, an override
    adding `Echo__Folder`, and an `initial-key.env` naming an address nothing answers on. It started as `1654` with
    `restart: unless-stopped` and the key in its environment, survived `docker compose restart`, and logged the
    platform unreachable to `/data/logs`, which `docker compose cp` read out.
- **Not done (the owner):**
  - The manual check against a platform (Testing Strategy): `docker compose up` with the test variant's image and a
    staging key, then `docker compose restart`. It needs a staging supervisor of kind `echo-test`.
  - The first real tag runs `images`, which pushes nothing until #9 or #10 lists a container variant. Before that
    variant's first tag:
    - the organization lets `GITHUB_TOKEN` create packages;
    - it allows `docker/setup-buildx-action` and `docker/login-action`, if actions are restricted;
    - the package's visibility is set (private until #13);
    - `releases` lists the image in the index (ADR-0021).
  - **Logs.** A supervisor logs only to `/data/logs`, so `docker logs` shows only the lines it prints as it starts, while
    container runtimes (Container Apps, ECS) read the console. That's for #9 and #10, or an issue of its own.

## References

- #8, #3, #5, #9, #10, #11, #12, #14; cogito2 feature 0173 (R11), ADR-0263, ADR-0276, ADR-0333;
  cogitosystems/cogito2#138, #192 (moved), #176
