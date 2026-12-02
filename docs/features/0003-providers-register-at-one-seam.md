# Feature 0003: Providers register at one seam a fork can extend

| Field  | Value |
|--------|-------|
| Status | Complete |
| Issue  | #3 |
| ADRs   | ADR-0008, ADR-0009 |

## Narrative

> As Cogito, and as anyone with a provider of their own
> In order to build a supervisor with providers this repository doesn't ship, from a fork that stays easy to merge
> I want a provider to be added in one place, without touching the host

## What has changed since the issue was written

- **No published host library** ([ADR-0006](../architecture/0006-nothing-is-published-as-a-package-supervisors-are-extended-by-forking.md)):
  forks add providers, and Cogito's private host is a private repository tracking this one. The goal is a seam that
  keeps a fork's edits to this repository's files few and its merges small.
- **`hetzner` and `process` aren't here** ([ADR-0001](../architecture/0001-the-supervisors-start-here-standalone-without-hetzner-or-process.md)):
  `local` is the only provider. #4's import strips the `#if HETZNER` blocks and the `IncludeHetzner` switch, so neither
  is ever in this repository.
- **Names** are `Cogito.Supervisor.*` (#1).

## Grounding (cogito2 `wip`, 2026-12-02; after #4 and #1 the code is here, renamed)

Every place a provider reaches into the host, found in **cogito2's** host: its seven `#if HETZNER` blocks, and `local` and
`process`. They are evidence of where the seams are, nothing more: none of that code comes here (#4 strips it).

| # | What a provider contributes | Where today |
|---|---|---|
| S1 | Its name, and the list of names in the "no such provider" message | `Program.Providers` (line 62), `LocalProvider.Name`, `ProcessProvider.Name` |
| S2 | Command-line switches mapped to configuration | `AddCommandLine` mappings (lines 100–110): `--releases` is `local`'s, `--gateway`, `--gateways`, `--runtime` were `process`'s |
| S3 | Its configuration read and validated, with an exit code of its own when invalid | lines 124–157: `HetznerOptions.Read`, `BadHetzner = 2`; `process`'s `GatewayBuilds.From`, `RuntimeIn` (`BadArgument`) |
| S4 | Whether it's machine-bound (its catalogue is this machine) | `CatalogueOptions.Read(…, machineBound: provider is local or process)` (line 177) |
| S5 | What it needs of the catalogue | `HetznerCatalogueOf(catalogue)` (line 408) |
| S6 | Building it, twice: for `check` before the host exists, and into DI for a run | `Provide` (line 187) and `AddSingleton(sp => ProviderOf(…))` (line 299), with the data folder, `IProcesses`, loggers |
| S7 | Install: prerequisites to refuse on, arguments carried into the systemd unit, and steps of its own | `Installer.ProviderAsync` (lines 204–256: `local` needs `sudo`, `visudo`, `/etc/sudoers.d`, Setup beside the binary), lines 167 and 193 (the sudoers rule and launcher); `InstallCommand` parses `--provider`, `--releases`, `--gateway` |
| S8 | What it does: the six actions, preflight, its types | `IHarnessProvider` in `Supervisor.Providers` (already a seam) |

S8 is already clean. S1–S7 are spread across `Program.cs`, `CatalogueOptions`, `Installer` and `InstallCommand`. A
fork adding a provider today would edit all four, as cogito2's `#if HETZNER` blocks did.

## Decisions

### D1 — The shape of the seam *(decided: [ADR-0008](../architecture/0008-providers-register-through-a-descriptor-in-one-list.md))*

A registration per provider, in `Cogito.Supervisor.Providers`, answering S1–S7; one list the host asks everywhere.
`IHarnessProvider` (S8) unchanged. Rejected: DI by convention, branches per provider, run-time loading.

### D2 — Where the list lives *(decided: [ADR-0009](../architecture/0009-each-provider-is-a-variant-with-its-own-executable.md), a variant per provider)*

Each provider is a **variant**: its own thin executable over a host library, carrying exactly that provider. Users
download the variant that fits them. Considered: a list in a host file (a fork edits one line), and one executable over
a library with a list of every provider (a fork adds its own executable). Per-variant executables go further: a fork
adds a variant and edits nothing here, and each variant carries only its own provider's dependencies.

Projects:

| Project | Kind | Holds |
|---|---|---|
| `Cogito.Supervisor.Host` | library | Everything in `Program.cs` today, as `SupervisorProgram.RunAsync(args, ProviderRegistration)`: command line, key sources, store, connection, catalogue, preflight, work loop, `check`, install |
| `Cogito.Supervisor.Providers` | library | `IHarnessProvider`, `ProviderRegistration` and what it needs |
| `Cogito.Supervisor.Providers.Local` | library | `local`: `LocalProvider`, `Launcher`, `Bundles`, its registration, its install steps (sudoers rule, launcher) |
| `Cogito.Supervisor.Local` | executable | `Main` calling `SupervisorProgram.RunAsync(args, LocalRegistration.Instance)` |

Later: `Cogito.Supervisor.Providers.Azure` + `Cogito.Supervisor.Azure`, and the same for `aws` (#9, #10). Privately:
`hetzner` and `debug` the same way, in Cogito's private repository.

Consequences to settle next: `--provider` (D3), the binary's name (D4), install's place (D5). #12's layout and #8's
images follow (one per variant).

### D3 — `--provider` *(decided: removed)*

A variant has one provider, so `--provider` and the configuration key `Provider` are gone: no code reads them, and
installs stop writing `--provider` into the unit. Given anyway, it's treated as any unknown argument is: the run path
reads arguments through .NET's command-line configuration, which accepts any `--name value` and leaves it unread, and
`install` refuses it as it refuses any argument it doesn't know.

**Compatibility:** a unit written by a cogito2-built `supervisor.sh install` passes `--provider local` to
`Supervisor.Host`. The argument alone wouldn't stop it, but the binary is renamed (D4), so moving such a machine to a
variant is a reinstall (`uninstall`, then `install` from the variant's archive), not a binary swap. The data folder,
and so the store and identity, carry over. Nothing from this repository has been released yet (#12), so no install
made from here is affected.

Rejected: accepting and checking it (an argument kept only for compatibility), accepting and ignoring it (a
mismatched binary runs silently).

### D4 — The binary's name *(decided: `cogito-supervisor`, in every variant)*

Every variant's binary is `cogito-supervisor` (each executable project's `AssemblyName`), whatever its runtime
identifier; the variant is told apart by its archive or image. `supervisor.sh` is `local`'s alone (only machine variants
install, D5), so it lives in `local`'s executable project and runs `cogito-supervisor`. Rejected: `Supervisor.Host`
everywhere (a .NET-ism on a Linux machine), a name per variant (`supervisor.sh` would differ per variant for nothing,
since only `local` has one).

**How each kind of variant reaches a machine:**

- **Machine variants** (`local`; privately `debug`) run under systemd. Either the user downloads
  `supervisor-local-<version>-<rid>.tar.gz`, extracts it and runs `sudo ./supervisor.sh install --key <key>`; or a
  one-line installer (`curl -fsSL …/supervisor/local/install.sh | sudo sh -s -- --key <key>`) picks the runtime
  identifier, downloads and verifies the current archive, extracts it and runs the same install. The installer is a
  release artifact: #12's.
- **Container variants** (`azure`, `aws`; privately `hetzner`) have no install. The image is the installed form, its
  entrypoint runs `cogito-supervisor` unattended, the store key comes from the platform's key source and the connection
  key from a secret or environment variable. Deploying one is a template per cloud or a compose file: #8's.

### D5 — Where install lives *(decided: in `local`'s library)*

`install` and `uninstall` (`Installer`, `InstallCommand`, `SystemdUnit`, `HostCommands`, `IHostCommands`) move into
`Cogito.Supervisor.Providers.Local`, and only `local`'s executable dispatches them. The host library has no install,
and the registration no install part (S7 leaves the seam). A second machine variant copies it, or it's extracted when
one appears here. Rejected: a generic install in the host with steps per provider (nothing here needs the generic part).

## Problem

A provider reaches into the host in seven places besides `IHarnessProvider` (S1–S7), each a branch by provider name.
In cogito2, the `#if HETZNER` blocks show the result: a provider kept outside the host's project still had to be written into the
host. A fork adding a provider today would edit `Program.cs`, `CatalogueOptions`, `Installer` and `InstallCommand`,
and merge against every upstream change to them.

## Acceptance Signals

- `local` is built from `Cogito.Supervisor.Local`, a `Main` and a `supervisor.sh`; the host library names no provider.
- A fork adds a provider as a library and an executable project of its own, changing no file of this repository. The
  test of that is the test variant in `tests/` (R6).
- `supervisor-local-<version>-<rid>.tar.gz` installs and runs as today's archive does, with the binary
  `cogito-supervisor`.

## Architectural Fit

The host becomes a library ([ADR-0009](../architecture/0009-each-provider-is-a-variant-with-its-own-executable.md)),
given one provider through its registration
([ADR-0008](../architecture/0008-providers-register-through-a-descriptor-in-one-list.md)). Each provider is a library
and a variant. Install belongs to the machine variant (D5). `IHarnessProvider` is unchanged.

## Compatibility

- **Binary:** `Supervisor.Host` becomes `cogito-supervisor`; an install made from a cogito2 archive moves to `local` by
  reinstalling (D3, D4). The data folder carries over.
- **Archive:** `supervisor-<version>-<rid>.tar.gz` (#4) becomes `supervisor-local-<version>-<rid>.tar.gz`. Unreleased.
- **`--provider` and `Provider`:** no longer read (D3).
- **Exit codes:** `NoProvider` goes with `--provider`. A provider's invalid options exit 1 (`BadArgument`), as any bad
  argument does. The rest are unchanged.
- **Provider kind:** `local`, reported as before.
- **Protocol, store:** unchanged.

## Requirements

### Functional

- **R1 — The registration.** In `Cogito.Supervisor.Providers`:
  - `ProviderRegistration`: `Kind`; `Switches` (command-line switches mapped to configuration keys, none by default);
    `MachineBound` (false by default); `Validate(IConfiguration)`, throwing `ProviderOptionsException` with a message
    for a person (nothing by default); `Create(ProviderContext)`, building the `IHarnessProvider`.
  - `ProviderContext(IConfiguration Configuration, string DataDirectory, ILoggerFactory Loggers)`.
  - `ProviderOptionsException`.
- **R2 — The host library.** `Cogito.Supervisor.Host` is a library. `SupervisorProgram.Run(string[] args,
  ProviderRegistration provider, TextWriter output)` does what `Program.Run` does today, less install, asking the
  registration at S1–S6: its switches join the command-line mappings; `Validate` runs where options were read, and its
  exception exits 1 with the message; `MachineBound` is passed to `CatalogueOptions.Read`; `Create` builds the provider
  for `check` and for the run. Nothing in the library names a provider.
- **R3 — `local`'s library.** `Cogito.Supervisor.Providers.Local` holds `LocalProvider`, `Launcher`, `Bundles`,
  `HostSpecification`, `IProcesses`, `Processes`, everything in `Installation/`, and `LocalRegistration` (`Kind`
  `local`; `Switches` `--releases`; `MachineBound` true).
- **R4 — `local`'s variant.** `Cogito.Supervisor.Local`, an executable with `AssemblyName` `cogito-supervisor`: `Main`
  dispatches `install`/`uninstall` to `InstallCommand`, and everything else to `SupervisorProgram.Run(args,
  LocalRegistration.Instance, Console.Out)`. It holds `appsettings.json` and `supervisor.sh`, which runs
  `cogito-supervisor`. `install` no longer takes `--provider` and no longer writes it into the unit.
- **R5 — The build.** The build program knows its variants (`local`). `archive` writes
  `supervisor-local-<version>-<rid>.tar.gz` holding `cogito-supervisor`, `appsettings.json` and `supervisor.sh`;
  `smoke` runs `cogito-supervisor`.
- **R6 — A test variant.** `tests/Cogito.Supervisor.Host.Tests` gains a fake provider with a registration of its own
  (a switch, `Validate` that can refuse, `MachineBound` false), and drives `SupervisorProgram.Run` with it. It's the
  proof that a provider outside the host's assembly plugs in through the registration alone.

### Non-functional

- **Reliability, security, observability** — unchanged. The startup log line names the provider kind, as now.

## Acceptance Criteria

> **R1, R6 — a provider from another assembly**
> Given the test provider's registration, with a switch `--fake-target` mapped to `Fake:Target`
> When `SupervisorProgram.Run` is started with `--fake-target x` and `check`
> Then the test provider is built with `Fake:Target` = `x`, and its preflight checks are run and printed

> **R1, R6 — invalid provider options**
> Given the test provider's `Validate` refuses a missing `Fake:Target`
> When `SupervisorProgram.Run` is started without it
> Then it exits 1, printing the registration's message, and opens no store

> **R2 — machine-bound or not**
> Given a registration with `MachineBound` false, and `Catalogue:Environments` configured
> When the supervisor starts
> Then the catalogue is read as a provider's environments, not as this machine

> **R4 — `local` runs**
> Given `cogito-supervisor` from the local archive
> When it is run with `--data <folder>` and no key source
> Then it exits 2, as the supervisor does today without a key source

> **R4 — install**
> Given the local archive extracted on a Linux machine with systemd, sudo and visudo
> When `sudo ./supervisor.sh install --data <folder> --key <key>` runs
> Then the unit runs `cogito-supervisor` without `--provider`, and the sudoers rule and launcher are in place

> **R4 — `install` refuses `--provider`**
> When `sudo ./supervisor.sh install --provider local …` runs
> Then it refuses: "install does not take '--provider'."

> **R2 — the host names no provider**
> Given the tree
> When `src/Cogito.Supervisor.Host` is searched for `local`, `Local` and `LocalProvider` as identifiers
> Then nothing is found

> **R5 — the archive**
> Given `./build.sh archive`
> When `supervisor-local-<version>-linux-x64.tar.gz` is listed
> Then it holds exactly `cogito-supervisor`, `appsettings.json` and `supervisor.sh`, the first and last executable

## Scope Boundaries

Not in scope:

- `azure`, `aws` (#9, #10), and the catalogue view a provider of environments needs (S5): added with the first
  provider that needs it.
- Images (#8), the one-line installer and releases (#12).
- Setup in the archive (#7, #4 D6).
- Cogito's private variants (`hetzner`, `debug`), in its private repository.
- Any change to `IHarnessProvider`, the protocol or the store.

## Design

```
src/
  Cogito.Supervisor.Providers/          + ProviderRegistration.cs, ProviderContext.cs, ProviderOptionsException.cs
  Cogito.Supervisor.Host/               library; Program.cs becomes SupervisorProgram.cs; Providers/ and Installation/ leave
  Cogito.Supervisor.Providers.Local/    Providers/Local/*, Catalogue/HostSpecification.cs, Providers/Process/IProcesses.cs
                                        and Processes.cs, Installation/*, LocalRegistration.cs
  Cogito.Supervisor.Local/              executable: Program.cs (Main), appsettings.json, supervisor.sh
tests/
  Cogito.Supervisor.Host.Tests/         + Fakes/FakeRegistration.cs, RegistrationTests.cs
  Cogito.Supervisor.Providers.Local.Tests/   LocalProviderTests, the install tests, Catalogue/HostSpecification tests
```

```csharp
public abstract class ProviderRegistration
{
    public abstract string Kind { get; }
    public virtual IReadOnlyDictionary<string, string> Switches { get; } = new Dictionary<string, string>();
    public virtual bool MachineBound => false;
    public virtual void Validate(IConfiguration configuration) { }
    public abstract IHarnessProvider Create(ProviderContext context);
}
```

S5 (a view of the catalogue for a provider of environments) leaves the seam until a provider here needs it. S7
(install) is `local`'s own (D5).

## Cross-Repository Work

None. Cogito's private variants are built the same way in its private repository, later.

## Implementation Plan

1. **The seam**: `ProviderRegistration`, `ProviderContext`, `ProviderOptionsException` in `Cogito.Supervisor.Providers`.
2. **`local`'s library**: create `Cogito.Supervisor.Providers.Local`; `git mv` `Providers/Local/*`,
   `HostSpecification.cs`, `IProcesses.cs`, `Processes.cs` and `Installation/*` into it; namespaces follow; write
   `LocalRegistration` from today's `ProviderOf`, the `--releases` mapping and `machineBound`. Drop `--provider` from
   `InstallCommand`, `Installer.ProviderAsync` and `SystemdUnit.Render`.
3. **The host library**: `Program.cs` → `SupervisorProgram.cs`; `Run` takes the registration; replace each S1–S6 branch
   with the registration; drop `ProviderKey`, `NoProvider`, `Providers`, `ProviderOf`; `OutputType` becomes a library.
4. **`local`'s variant**: `Cogito.Supervisor.Local` with `Main`, `appsettings.json`, `supervisor.sh`, `AssemblyName`
   `cogito-supervisor`, and the publish settings (self-contained single file) moved from the host.
5. **Tests**: split `Host.Tests` (install and `local` tests to `Providers.Local.Tests`); add the fake registration and
   R6's tests.
6. **Build**: variants in the build program; `archive` and `smoke` per variant; `Supervisors.slnx`.
7. `./build.sh`, and R2's search, pass.

## Testing Strategy

| Scenario | Layer | How |
|---|---|---|
| A provider from another assembly; invalid options; machine-bound or not | Unit | `Cogito.Supervisor.Host.Tests/RegistrationTests.cs` |
| `local` runs | Integration | `smoke` (#4), with the new binary |
| `install` refuses `--provider`; the unit has no `--provider` | Unit | `Cogito.Supervisor.Providers.Local.Tests`, over `IHostCommands` fakes |
| Install end to end | Manual | On a Linux machine: install from the local archive; `systemctl cat` shows `cogito-supervisor` and no `--provider`; the sudoers rule and launcher exist |
| The host names no provider | Manual | The search in R2 |
| The archive | Integration | CI |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Retitle #3 to "Providers register at one seam a fork can extend" | At link-back | Pending |
| Tell anyone running a cogito2-built supervisor that moving to `local` is a reinstall | Owner | With #12's first release |

## Open Questions

None.

## Definition of Ready

Walked 2026-12-02 with the owner.

| Item | | Where |
|---|---|---|
| Narrative | Met | Narrative, rewritten for ADR-0006 |
| Independent | Met | Depends on #4 and #1, both Ready and earlier in the epic's order; written against their specs (names from #1) |
| Single session | Met | Implementation Plan: seven steps, mostly moves; the new code is three small types and a `Main` |
| Negotiable | Met | Requirements state outcomes |
| Testable | Met | Testing Strategy |
| Gherkin scenarios | Met | Acceptance Criteria: happy (another assembly's provider, `local` runs, install), sad (invalid options, `install --provider`), edge (machine-bound or not, the host naming no provider) |
| Acceptance signals | Met | Acceptance Signals |
| Test layers | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design: projects, files, `ProviderRegistration` |
| Cross-repository work | Met | None |
| Compatibility surfaces | Met | Compatibility: the binary, the archive, `--provider`, exit codes; existing installs move by reinstalling (D3, D4) |
| Nothing unpublishable | Met | Moves code already here |
| Private dependencies named | Met | None |
| ADRs | Met | ADR-0008, ADR-0009; D3–D5 recorded here, under Principle 8 |
| Secrets | Met | Unchanged |
| Access | Met | Unchanged; install still needs root, and refuses what it doesn't know |
| Observability | Met | Unchanged; the startup line names the provider kind |
| Failure modes | Met | Invalid provider options exit 1 with the registration's message, before any store opens |
| Non-development tasks | Met | Non-Development Tasks |

## Implementation Notes

- **`Run`, not `RunAsync`.** The entry point is `SupervisorProgram.Run(args, registration, output)` as R2 has it
  (ADR-0009's text says `RunAsync`); `local`'s `Main` awaits `InstallCommand.RunAsync` for `install` and `uninstall`.
- **`local`'s library references the host library.** Its install runs `check` (`CheckCommand.Verb`, `Passed`,
  `Failed`) and saves the connection under `SupervisorProgram.ConnectionPrefix`, and `LocalProvider` names its one size
  `CatalogueOptions.DefaultKey`, so `Cogito.Supervisor.Providers.Local` references `Cogito.Supervisor.Host`; the host
  references no provider. Those members are public; the rest of the host stays internal.
- **The unit has no kinds.** With install `local`'s alone (D5), `SystemdUnit.Render` takes no provider: the unit always
  leaves out `NoNewPrivileges` and `ProtectSystem` (ADR-0341), and the test of "any other kind keeps both" went. Install's
  refusals say "install needs sudo and visudo", not "install with --provider local needs …".
- **`IProcesses` is no longer in the container.** `LocalRegistration.Create` makes its own `Processes`; nothing else
  used it.
- **A registration's switch that repeats one of the host's** fails at start (it's added to the host's mappings with
  `Dictionary.Add`): a programming error, not a user's.
- **Tests.** `Host.Tests` runs the host with `FakeRegistration` (`--fake-target` → `Fake:Target`, refusing to run without it; not
  machine-bound unless told), in `RegistrationTests` for R1/R2/R6, and machine-bound with a target
  (`FakeRegistration.Run`) wherever a test is about the host rather than the provider (store keys, weak hosts, check,
  the catalogue). `Providers.Local.Tests` holds `LocalProviderTests`, the install tests (now refusing `--provider`, and
  asserting the unit has none), `HostSpecificationTests` and `LocalCheckTests` (`check` through `LocalRegistration`).
- **The README** of the supervisor moved with its program, to `src/Cogito.Supervisor.Local/README.md`; the root README
  says how a provider is added.
- **What a fork edits.** No code of this repository: it lists its two projects in `Supervisors.slnx`, to be built and
  tested, and its variant in `build/Archive.cs` (`Variants`), to be archived. One line each.
- **Verified** with `./build.cmd` (473 tests), and on Linux in the .NET 10 SDK image from a fresh clone
  (`./build.sh default smoke`: 467 passed, the 6 Windows-only skipped; the archive lists exactly `cogito-supervisor`,
  `appsettings.json` and `supervisor.sh`, the first and last `0755`). In an Ubuntu 24.04 container under systemd 255,
  `supervisor.sh install --provider local …` was refused with "install does not take '--provider'."; `install` wrote a
  unit whose `ExecStart` is `cogito-supervisor --data … --key-source systemd`, placed the launcher and the sudoers rule,
  and `uninstall --delete-data` removed them. The service could not load its sealed credential inside the container
  (`/run/credentials` stays empty there), so the manual test on a real machine (Testing Strategy) is still to be done.
- R2's search (`local`, `Local`, `LocalProvider` in `src/Cogito.Supervisor.Host`) finds nothing.

## References

- #3, #4, #7, #8, #9, #10, #11, #12; cogito2 ADR-0305, ADR-0329, ADR-0332, ADR-0459, ADR-0474
