# supervisors

Supervisors for the Cogito² platform, used to manage harness deployments. A supervisor enrols with the platform, holds
its signed event stream, and carries out each harness's work through its **provider**; today the one provider is
`local`, which runs the machine's own harness under systemd. How the supervisor runs, installs and is configured is in
[src/Supervisor.Host/README.md](src/Supervisor.Host/README.md).

The code was imported from cogito2 (#4), and is being made ready to publish under MIT: the epic is
[#11](https://github.com/cogitosystems/supervisors/issues/11), and [docs/](docs/README.md) holds its specs and decisions.

## Layout

| Folder | What it holds |
|---|---|
| `src/Supervisor.Host` | the supervisor |
| `src/Supervisor.Providers` | what a provider implements, and the decisions Setup is driven by |
| `src/Cogito2.Shared.*` | the client libraries it builds against: connecting to the platform, sealing, and the secret store's key sources |
| `tests/` | their unit tests |
| `build/` | the build program |

## Building

You need the .NET SDK `global.json` names (10.0, a later feature band will do). One package,
`Cogito.Extensions.Secrets`, still comes from the private `cogitosystems` feed until #1 removes it, so restore needs a
token that can read it (`read:packages`), given to NuGet as:

```bash
export NuGetPackageSourceCredentials_cogitosystems="Username=<your GitHub user>;Password=<token>"
```

Without it, restore fails naming the `cogitosystems` source. Then:

```bash
./build.sh            # build.cmd on Windows: standalone, test and archive
./build.sh --list-targets
```

| Target | What it does |
|---|---|
| `build` | builds every project in Release |
| `test` | runs every test project; the reports go to `artifacts/test-results` |
| `archive` | writes `artifacts/archives/supervisor-<version>-<rid>.tar.gz` for `linux-x64` and `linux-arm64`, logging each one's SHA-256 |
| `smoke` | on Linux, runs this machine's archive with no key source, and expects it to refuse with exit code 2 |
| `standalone` | fails if a project references or imports anything outside the repository, or restores a package from a source other than nuget.org that is not on the allow-list in `build/Standalone.cs` |

The version comes from this repository's tags (MinVer, from `0.1`). Nothing built here is released yet (#12).

CI (`.github/workflows/build.yml`) runs `./build.sh` on x64 and `./build.sh test smoke` natively on arm64.
