# supervisors

Supervisors for the Cogito² platform, used to manage harness deployments. A supervisor enrols with the platform, holds
its signed event stream, and carries out each harness's work through its **provider**: `local`, which runs the
machine's own harnesses under systemd, `azure`, which runs each harness on a VM of its own in Azure, `aws`, which
runs each harness on an EC2 instance of its own in AWS, and `gcp`, which runs each harness on a Compute Engine VM of
its own in Google Cloud. How the
supervisor runs, installs and is configured is in [src/Cogito.Supervisor.Local/README.md](src/Cogito.Supervisor.Local/README.md);
how an `azure` supervisor is stood up in Azure, in [deploy/azure/](deploy/azure/README.md), an `aws` one in AWS, in
[deploy/aws/](deploy/aws/README.md), and a `gcp` one in Google Cloud, in [deploy/gcp/](deploy/gcp/README.md). What a supervisor and the
platform say to each other, and what it expects of the Setup it drives, is the [protocol](protocol/README.md), version
1.3.

The supervisors are open source under MIT (epic [#11](https://github.com/cogitosystems/supervisors/issues/11)), and
[docs/](docs/README.md) holds their specs and decisions.

## Installing

An official `local` supervisor installs on a Linux machine running systemd (x86_64 or aarch64) in one line, with the
connection key you're shown when you add a supervisor in the web app:

```bash
curl -fsSL https://downloads.cogito2.ai/supervisor/install.sh | sudo sh -s -- --key <connection key>
```

The installer ([install/install.sh](install/install.sh)) reads `https://downloads.cogito2.ai/supervisor/index.json`,
downloads the latest release for this machine, or the one `--version <v>` names, and checks it before anything in it
runs: its SHA-256 against the index, its `SHA256SUMS.sig` against the bundle keys written into the installer (never a key
served beside the archive), and every file against `SHA256SUMS`. It then puts it in `/opt/cogito-supervisor/<version>/`
and runs its `supervisor.sh install`, with `--data` (by default `/var/lib/cogito/supervisor`) and any other argument you
gave it, such as `--name`. It needs `curl`, `tar`, `openssl` and `sha256sum`, and refuses, having changed nothing, if a
check fails or anything it needs is missing. Installing a newer version is an upgrade.

A machine whose kernel doesn't give a harness's sandbox the cgroup controllers it needs is refused, with why and the
fix. On a Raspberry Pi, whose firmware disables the memory controller, the installer offers at the terminal to make
the fix in `/boot/firmware/cmdline.txt`, then to reboot
([Installing on Linux](src/Cogito.Supervisor.Local/README.md#installing-on-linux)).

### Checking an archive by hand

An official archive is signed as a harness bundle is (ADR-0015), and checked with the same `openssl` steps. Take the
public key from this repository, [`BundleKeys`](src/Cogito.Supervisor.Bundles/BundleKeys.cs), into `bundle.pem`, not only
from the `bundle.pem` published beside the archive, which comes from the same host. Then:

```bash
curl -fsSLO https://downloads.cogito2.ai/supervisor/local/<version>/supervisor-local-<version>-linux-x64.tar.gz
sha256sum supervisor-local-<version>-linux-x64.tar.gz      # as supervisor/index.json lists it
mkdir supervisor && tar -xzf supervisor-local-<version>-linux-x64.tar.gz -C supervisor && cd supervisor
openssl dgst -sha256 -verify ../bundle.pem -signature SHA256SUMS.sig SHA256SUMS   # Verified OK
sha256sum -c --strict SHA256SUMS                                                    # every file OK
```

`sudo ./supervisor.sh install --data <folder> --key <connection key>` then installs it, as
[src/Cogito.Supervisor.Local/README.md](src/Cogito.Supervisor.Local/README.md) describes.

### Official or Custom

A supervisor reports its version and its build, the SHA-256 of its executable ([protocol](protocol/enrolment-and-presence.md#the-build-build)).
The platform shows it as **Official** when they match a release in the index for its kind and machine, and **Custom**
otherwise, as a fork's or a local build's is. The label is for people: it grants nothing (ADR-0018).

## Layout

| Folder | What it holds |
|---|---|
| `src/Cogito.Supervisor.Host` | the supervisor, as a library a variant runs with its one provider |
| `src/Cogito.Supervisor.Providers` | what a provider implements and registers, and the decisions Setup is driven by |
| `src/Cogito.Supervisor.Providers.Local` | the provider `local`, and its install as a systemd service |
| `src/Cogito.Supervisor.Local` | `local`'s variant: its `Main`, settings and `supervisor.sh`; its program is `cogito-supervisor` |
| `src/Cogito.Supervisor.Providers.Azure` | the provider `azure`: a VM per machine (`machine-<id>`, shared by its harnesses) in one resource group, driven by Setup through managed Run Command |
| `src/Cogito.Supervisor.Azure` | `azure`'s variant, a container variant: its image is `ghcr.io/cogitosystems/supervisor-azure` |
| `src/Cogito.Supervisor.Providers.Aws` | the provider `aws`: an EC2 instance per machine, scoped by its group's tag, driven by Setup through SSM Run Command |
| `src/Cogito.Supervisor.Aws` | `aws`'s variant, a container variant: its image is `ghcr.io/cogitosystems/supervisor-aws` |
| `src/Cogito.Supervisor.Providers.Gcp` | the provider `gcp`: a Compute Engine VM per machine in the group's project, private behind Cloud NAT, driven by Setup over SSH through OS Login |
| `src/Cogito.Supervisor.Gcp` | `gcp`'s variant, a container variant: its image is `ghcr.io/cogitosystems/supervisor-gcp` |
| `src/Cogito.Supervisor.Connection`, `src/Cogito.Supervisor.Sealing` | connecting to the platform, and sealing what it sends |
| `src/Cogito.Supervisor.Secrets`, `src/Cogito.Supervisor.Secrets.Azure`, `src/Cogito.Supervisor.Secrets.Aws`, `src/Cogito.Supervisor.Secrets.Gcp` | the secret store (a file, a Key Vault, Secrets Manager or Secret Manager: `Store`) and its key sources |
| `src/Cogito.Supervisor.Bundles` | checking a harness bundle's signature and checksums, as Setup does |
| `protocol/` | the supervisor protocol: its pages, JSON Schemas, samples and test vectors |
| `install/` | the installer, `install.sh`, which the build writes the bundle keys and the download host into |
| `deploy/container/` | a worked example of a container variant's supervisor, run unattended with Docker Compose |
| `deploy/azure/` | a template that stands an `azure` supervisor up in Azure Container Apps, its store in a Key Vault of its own |
| `deploy/aws/` | a CloudFormation template that stands an `aws` supervisor up on ECS Fargate, its store in Secrets Manager |
| `deploy/gcp/` | a Terraform template, run by Infrastructure Manager, that stands a `gcp` supervisor up as a Cloud Run worker pool in its VPC, its store in Secret Manager |
| `tests/` | their unit tests; `Cogito.Supervisor.Protocol.Tests` checks the client against `protocol/`; `Cogito.Supervisor.EndToEnd` runs the supervisor end to end against a stand-in platform (below); `Cogito.Supervisor.Install.Tests` runs the installer in a container against a stand-in download host; `Cogito.Supervisor.Image.Tests` runs the test variant's image against the stand-in platform |
| `build/` | the build program, and `container/Dockerfile`, every container variant's image |

## Building

You need the .NET SDK `global.json` names (10.0, a later feature band will do). Every package
comes from nuget.org, so restore needs no token. Then:

```bash
./build.sh            # build.cmd on Windows: standalone, test and archive
./build.sh --list-targets
```

| Target | What it does |
|---|---|
| `build` | builds every project in Release, writing `artifacts/variants/`: the variants the projects under `src/` declare (`SupervisorVariant`, ADR-0024) |
| `test` | runs every test project; the reports go to `artifacts/test-results`. On Linux this includes the end-to-end suite, which downloads the published echo harness once into `artifacts/echo/`, and the image tests, for which it first builds the test variant's image |
| `archive` | writes `artifacts/archives/supervisor-<variant>-<version>-<rid>.tar.gz` for each variant declared (`aws`, `azure`, `gcp`, `local`) on `linux-x64` and `linux-arm64`, logging each one's SHA-256, and fails a variant whose packages hold another cloud's SDK (`local` none, each cloud's variant no other cloud's) |
| `inputs` | gathers what a tag publishes into `artifacts/inputs/`: the archives (each with an `inputs.json` naming its variant, version, runtime identifier and commit), `install-<version>.sh` with the bundle keys and `https://downloads.cogito2.ai` written in, `supervisor.pem` holding those keys (the releases repository signs only with one of them), and `SHA256SUMS` over them |
| `smoke` | on Linux, runs each variant's archive for this machine with no key source, and expects it to refuse, saying why, with exit code 2, or 1 when its provider refuses its options (`azure`, `aws` and `gcp`, given none) |
| `image` | builds a container variant's image for this machine's architecture and loads it as `supervisor-<variant>:<version>`, reporting its size: `--variant <project>`, the project folder of a container variant (`<SupervisorContainer>true</SupervisorContainer>`) or of the test variant, `tests/Cogito.Supervisor.EndToEnd.Variant` |
| `images-push` | builds each container variant's image for `linux/amd64` and `linux/arm64` and pushes it to `ghcr.io/<owner>/supervisor-<variant>:<version>`, or with `--variant <project>` (repeatable) only those; with none declared, as today, it pushes nothing and says so |
| `standalone` | fails if a project references or imports anything outside the repository, or restores a package from a source other than nuget.org |

The version comes from this repository's tags (MinVer, from `0.1`). On Linux, `test` includes the installer's and the image's tests,
which need Docker.

CI (`.github/workflows/build.yml`) runs `./build.sh default inputs` on x64 and `./build.sh test smoke` natively on arm64.

## Releasing

A `*.*.*` tag on `main` is a release's input (ADR-0014): once both jobs pass, CI's `inputs` job publishes the x64 job's
`artifacts/inputs/` as a GitHub Release of the tag's name, unsigned, and fails if one exists. The private
`cogitosystems/releases` composes it (adding Setup to `local`'s archive), signs it with the bundle key and publishes it
to `https://downloads.cogito2.ai/supervisor/` with its index; releasing a version is a pull request there raising the
pinned version (ADR-0016, ADR-0017).

The same tag pushes each container variant's image, both architectures in one manifest, to
`ghcr.io/cogitosystems/supervisor-<variant>:<version>` (CI's `images` job, `./build.sh images-push`; ADR-0021): today
`azure`'s and `aws`'s; the test variant's never is.

## Testing end to end

`tests/Cogito.Supervisor.EndToEnd` (ADR-0013) runs the supervisor as a process against a stand-in platform: an
in-process server speaking `protocol/`, which checks every body against its schema and every signature, and which the
tests drive. The supervisor is `tests/Cogito.Supervisor.EndToEnd.Variant`, a variant whose provider `echo-test` runs the
published echo harness (cogito2's gateway and echo runtime) as processes of its own, so the gateways it deploys connect
to the stand-in too. It needs no login and no secret, only one download of the echo bundle, and runs on Linux; on
Windows its tests are skipped. The test variant is never archived or pushed.

`tests/Cogito.Supervisor.Image.Tests` runs the test variant's image the way a container runtime would, unattended,
against the same stand-in: enrolling once with `Connection__InitialKey`, restarting, refused, on a new volume, and
reporting the digest of the executable it carries. The containers share the test's network, to reach the stand-in
on the loopback. How a container variant's supervisor is deployed is [deploy/container/](deploy/container/README.md).

## Adding a provider

Each provider is a **variant** (ADR-0009): a library holding its `IHarnessProvider` and a `ProviderRegistration`
(its kind, its command-line switches, whether it is bound to this machine and holds one harness, checking its options,
building it), and a
thin executable whose `Main` calls `SupervisorProgram.Run(args, <registration>, Console.Out)`. The host names no
provider and asks the registration for everything (ADR-0008), so a fork adds a provider as two projects of its own and
edits no file here but `Supervisors.slnx`, where it lists them to be built and tested. `local` is the example:
`src/Cogito.Supervisor.Providers.Local` and `src/Cogito.Supervisor.Local`; a variant's project names its program
`cogito-supervisor` and publishes it self-contained, as one file, as `local`'s does.

The variant's executable project declares itself (ADR-0024): `<SupervisorVariant>name</SupervisorVariant>`, the name
its archives and image carry (lower-case letters and digits, words joined by `-`), and, for a variant run as an image,
`<SupervisorContainer>true</SupervisorContainer>`. The build finds it there; nothing in `build/` lists variants. An
executable under `src/` named `cogito-supervisor` that declares nothing fails the build (`SV0001`), as does a malformed
declaration (`SV0002` to `SV0005`).

A variant carries a cloud's packages only if its project declares that cloud (ADR-0060):
`<SupervisorClouds>azure</SupervisorClouds>`, a `;`-separated list of the clouds the build knows, `azure` (`Azure.*`),
`aws` (`AWSSDK.*`) and `gcp` (`Google.Cloud.*`). A variant that opens `keyvault` through `Cogito.Supervisor.Secrets.Azure`, for example,
declares `azure`. Its name counts for nothing: `azure`, `aws` and `gcp` declare theirs, and `local` none. Publishing a variant
that carries a cloud it doesn't declare fails, naming the packages and the line to add. A cloud the build doesn't know
is refused, and a malformed entry, or the property on a project that isn't a variant, fails the build (`SV0005`).

Its archive holds `supervisor.sh` only if its project writes one: a machine variant's install script, as `local`'s is;
a container-only variant needs none. `./build.sh smoke` runs each archive with no settings and passes a supervisor
that refuses, saying why, with exit code 2 (no key source) or 1 (its provider refused its options, as a provider that
requires one does), either of which proves it starts (feature 0004 R5).

Only this repository's tags publish (ADR-0025): in a fork, the build workflow builds and tests, and skips releasing and
pushing. A fork publishes from a workflow file of its own, and pushes only its own images by naming them:
`./build.sh images-push --variant src/<its project>`, repeated for each. Without `--variant`, `images-push` pushes every
container variant it finds, this repository's included, to `ghcr.io/<owner>/supervisor-<variant>`.

A fork's own instructions for Claude Code go in `.claude/rules/`, which this repository leaves empty; `CLAUDE.md` says
they win where they differ (ADR-0026).

## Licence

MIT: see [LICENSE](LICENSE). Contributions are welcome under the same licence ([CONTRIBUTING.md](CONTRIBUTING.md)), and
a vulnerability is reported privately ([SECURITY.md](SECURITY.md)).
