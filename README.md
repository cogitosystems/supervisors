# supervisors

Supervisors for the Cogito² platform, used to manage harness deployments. A supervisor enrols with the platform, holds
its signed event stream, and carries out each harness's work through its **provider**; today the one provider is
`local`, which runs the machine's own harness under systemd. How the supervisor runs, installs and is configured is in
[src/Cogito.Supervisor.Local/README.md](src/Cogito.Supervisor.Local/README.md). What a supervisor and the platform say
to each other, and what it expects of the Setup it drives, is the [protocol](protocol/README.md), version 1.0.

The code was imported from cogito2 (#4), and is being made ready to publish under MIT: the epic is
[#11](https://github.com/cogitosystems/supervisors/issues/11), and [docs/](docs/README.md) holds its specs and decisions.

## Layout

| Folder | What it holds |
|---|---|
| `src/Cogito.Supervisor.Host` | the supervisor, as a library a variant runs with its one provider |
| `src/Cogito.Supervisor.Providers` | what a provider implements and registers, and the decisions Setup is driven by |
| `src/Cogito.Supervisor.Providers.Local` | the provider `local`, and its install as a systemd service |
| `src/Cogito.Supervisor.Local` | `local`'s variant: its `Main`, settings and `supervisor.sh`; its program is `cogito-supervisor` |
| `src/Cogito.Supervisor.Connection`, `src/Cogito.Supervisor.Sealing` | connecting to the platform, and sealing what it sends |
| `src/Cogito.Supervisor.Secrets`, `src/Cogito.Supervisor.Secrets.Azure` | the secret store and its key sources |
| `src/Cogito.Supervisor.Bundles` | checking a harness bundle's signature and checksums, as Setup does |
| `protocol/` | the supervisor protocol: its pages, JSON Schemas, samples and test vectors |
| `tests/` | their unit tests; `Cogito.Supervisor.Protocol.Tests` checks the client against `protocol/`; `Cogito.Supervisor.EndToEnd` runs the supervisor end to end against a stand-in platform (below) |
| `build/` | the build program |

## Building

You need the .NET SDK `global.json` names (10.0, a later feature band will do). Every package
comes from nuget.org, so restore needs no token. Then:

```bash
./build.sh            # build.cmd on Windows: standalone, test and archive
./build.sh --list-targets
```

| Target | What it does |
|---|---|
| `build` | builds every project in Release |
| `test` | runs every test project; the reports go to `artifacts/test-results`. On Linux this includes the end-to-end suite, which downloads the published echo harness once into `artifacts/echo/` |
| `archive` | writes `artifacts/archives/supervisor-<variant>-<version>-<rid>.tar.gz` for each variant (`local`) on `linux-x64` and `linux-arm64`, logging each one's SHA-256 |
| `smoke` | on Linux, runs each variant's archive for this machine with no key source, and expects it to refuse with exit code 2 |
| `standalone` | fails if a project references or imports anything outside the repository, or restores a package from a source other than nuget.org |

The version comes from this repository's tags (MinVer, from `0.1`). Nothing built here is released yet (#12).

CI (`.github/workflows/build.yml`) runs `./build.sh` on x64 and `./build.sh test smoke` natively on arm64.

## Testing end to end

`tests/Cogito.Supervisor.EndToEnd` (ADR-0013) runs the supervisor as a process against a stand-in platform: an
in-process server speaking `protocol/`, which checks every body against its schema and every signature, and which the
tests drive. The supervisor is `tests/Cogito.Supervisor.EndToEnd.Variant`, a variant whose provider `echo-test` runs the
published echo harness (cogito2's gateway and echo runtime) as processes of its own, so the gateways it deploys connect
to the stand-in too. It needs no login and no secret, only one download of the echo bundle, and runs on Linux; on
Windows its tests are skipped. The test variant is never archived.

## Adding a provider

Each provider is a **variant** (ADR-0009): a library holding its `IHarnessProvider` and a `ProviderRegistration`
(its kind, its command-line switches, whether it is bound to this machine and holds one harness, checking its options,
building it), and a
thin executable whose `Main` calls `SupervisorProgram.Run(args, <registration>, Console.Out)`. The host names no
provider and asks the registration for everything (ADR-0008), so a fork adds a provider as two projects of its own and
edits no code here: it lists them in `Supervisors.slnx`, to be built and tested, and its variant in `build/Archive.cs`,
to be archived. `local` is the example: `src/Cogito.Supervisor.Providers.Local` and `src/Cogito.Supervisor.Local`.
