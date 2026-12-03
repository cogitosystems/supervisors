# Feature 0017: A fork extends the supervisors without editing their files

| Field  | Value |
|--------|-------|
| Status | In Progress |
| Issue  | [#17](https://github.com/cogitosystems/supervisors/issues/17) |
| ADRs   | ADR-0024, ADR-0025, ADR-0026; ADR-0006, ADR-0009, ADR-0014, ADR-0021 |

## Narrative

> As someone maintaining a fork of the supervisors with providers of their own
> In order to merge from this repository without conflicts in files I don't own, and without ever publishing under its
> names
> I want to add a variant, my own rules and my own publishing without editing any file of this repository

## Problem

ADR-0006 extends the supervisors by forking, and ADR-0009 promises that "a fork adds a provider as a variant of its
own, with no edit to any file of this repository". Grounded at `99ab9cb`, four places break that promise:

1. **The build lists its variants in code.** `build/Archive.cs` holds
   `Variants = [new("local", "src/Cogito.Supervisor.Local")]`, which `Archive.BuildAsync`, `Inputs.GatherAsync` and
   `Smoke.RunAsync` iterate; `build/Image.cs` holds `ContainerVariants = []`, which `Image.Named` (the `image` target's
   `--variant`) and `Image.PushAsync` (`images-push`) read. A fork's variant edits one or both, and so will `azure` and
   `aws` (#9, #10): every one of those merges conflicts in C#.
2. **The README tells forks to edit them.** *Adding a provider* says a fork "lists … its variant in `build/Archive.cs`
   … or … in `ContainerVariants` in `build/Image.cs`".
3. **A fork's tag publishes.** `.github/workflows/build.yml`'s `inputs` job makes a release of the tag (meant only for
   the releases repository, ADR-0014), and its `images` job pushes `ghcr.io/<owner>/supervisor-<variant>:<tag>`
   (ADR-0021), `<owner>` from `GITHUB_REPOSITORY`. Cogito's private repository is in the same organisation (ADR-0006),
   so its tag would push to the public images' names.
4. **The agent's instructions can't be overridden.** `CLAUDE.md`, `docs/methodology/Refinement.md` and
   `.claude/skills/refine/SKILL.md` say "public by default" and name `cogitosystems/supervisors`. A private fork's rules
   contradict them, and Claude Code loads a fork's `.claude/rules/*.md` "with the same priority as `CLAUDE.md`", so
   nothing says which wins.

What stays: a fork adds its projects to `Supervisors.slnx`. That's a conflict in XML that keeping both sides resolves,
and isn't worth a seam (the issue's note).

## Decisions

Made with the developer on 2026-12-03; the alternatives are in the ADRs.

| Question | Decided | ADR |
|---|---|---|
| How the build finds variants without a list | A property on the variant's own project: `SupervisorVariant`, `SupervisorContainer` | ADR-0024 |
| How the build reads it | MSBuild checks and writes it during the build, to `artifacts/variants/`; the build program reads that folder | ADR-0024 |
| A project that should declare and doesn't | Fails the build | ADR-0024 |
| How a fork's tag is kept from publishing | `inputs` and `images` require `github.repository == 'cogitosystems/supervisors'` | ADR-0025 |
| What a fork's own workflow pushes | `images-push --variant <project>`, repeatable: only those | ADR-0025 |
| How a fork's own instructions win | `.claude/rules/` is the fork's; this repository's instructions say it overrides them | ADR-0026 |

## Acceptance Signals

- Adding a variant is two new projects, the executable's declaring `SupervisorVariant`, and a line in
  `Supervisors.slnx`; nothing in `build/`, `.github/` or the docs changes, and `./build.sh archive` writes its archives.
- Forgetting the declaration is caught by `./build.sh build`, naming the project and the property.
- A tag in a fork builds and tests, its `inputs` and `images` jobs show as skipped, and nothing is released or pushed.
- In a fork with `.claude/rules/` of its own, its agent follows those rules where they differ from `CLAUDE.md`.

## Architectural Fit

The build (ADR-0003) and the repository's process; nothing in the supervisor itself changes. ADR-0024 replaces the
build program's lists with a declaration in each variant's project (superseding ADR-0021 in part), ADR-0025 confines
publishing to this repository, and ADR-0026 gives a fork's agent instructions a place of their own. Together they make
ADR-0009's "no edit to any file of this repository" true, apart from `Supervisors.slnx`.

## Compatibility

- **The supervisor's surfaces** (the protocol, the store, its command line and exit codes, provider kinds): none.
- **What a release holds**: unchanged. `local` declares the name it was listed under, so its archives
  (`supervisor-local-<version>-<rid>.tar.gz`), their `inputs.json` and `SHA256SUMS` are as before.
- **The build program's command line**: `images-push` gains `--variant <project>` (repeatable); without it, it pushes
  every container variant, as before. `image` and `images-push` now build the solution first. CI's `images` job, which
  runs `./build.sh images-push`, therefore builds once more; it publishes nothing more.
- **The workflow**: `inputs` and `images` are skipped outside `cogitosystems/supervisors`. A rename or transfer of this
  repository edits the two `if`s.

## Requirements

### Functional

- **R1 — A variant declares itself.** A variant's executable project sets `<SupervisorVariant>name</SupervisorVariant>`,
  and a container variant also `<SupervisorContainer>true</SupervisorContainer>`. `src/Cogito.Supervisor.Local`
  declares `local`.
- **R2 — MSBuild checks every project under `src/`** after `Build`, failing the build with:
  - `SV0001` — an `Exe` whose `AssemblyName` is `cogito-supervisor` declares no `SupervisorVariant`;
  - `SV0002` — `SupervisorVariant` on a project whose `OutputType` isn't `Exe`;
  - `SV0003` — a `SupervisorVariant` not matching `^[a-z0-9]+(-[a-z0-9]+)*$`;
  - `SV0004` — `SupervisorContainer` set without `SupervisorVariant`, or to anything MSBuild doesn't read as a boolean
    (`true`, `yes`, `on`; `false`, `no`, `off`). What's written is always `true` or `false`.

  Each message names the project and what to write. Projects under `tests/`, the test variant included, aren't checked.
- **R3 — MSBuild writes what it found.** A project under `src/` with `SupervisorVariant` writes
  `artifacts/variants/<MSBuildProjectName>.json`: `{ "name": "<variant>", "project": "src/<folder>", "container":
  true|false }`.
- **R4 — The build program lists the variants from `artifacts/variants/`.** The `build` target empties the folder
  before `dotnet build`. Reading it refuses two variants of one name, naming both projects, and a missing folder
  (nothing built). `archive`, `inputs`, `smoke` list every variant; `image` and `images-push` list the container
  variants. `image` and `images-push` depend on `build`. The test variant is named in the build program, as now.
- **R5 — A fork pushes only its own images: `images-push --variant <project>`.** Optional, as `image`'s is, and
  repeatable. Given, only the named variants are pushed; each must be a container variant the build found (the test
  variant isn't one), and an unknown or non-container project fails before any image is built, naming the ones it knows,
  as `image` does. Without it, every container variant found is pushed, as before, and this repository's `images` job
  doesn't change. The image name is unchanged: `ghcr.io/<owner>/supervisor-<variant>:<version>`. Why: the guard of R6
  doesn't reach a fork's own workflow, and a fork under this repository's owner running plain `images-push` would push
  this repository's container variants (`azure`, `aws`) into this repository's packages, at versions from the fork's own
  tags, so it could overwrite an official tag such as `1.0.0`.
- **R6 — Only this repository's tags publish.** `build.yml`'s `inputs` and `images` jobs also require
  `github.repository == 'cogitosystems/supervisors'`; `x64` and `arm64` are unchanged.
- **R7 — A fork's rules win.** `CLAUDE.md`, `docs/methodology/Refinement.md` and `.claude/skills/refine/SKILL.md` each
  say: *a fork's own rules, in `.claude/rules/`, override these where they differ; this repository adds no file there.*
- **R8 — The docs say how a fork extends it.** README *Adding a provider* describes R1 and R5, the guard of R6 and
  R7, and no longer tells a fork to edit `build/`. `build/Image.cs`'s comments and the workflow's header follow.
  ADR-0021's *Superseded by* reads `ADR-0024, in part`.

### Non-functional

- **Reliability** — a stale variant can't be archived (R4 empties the folder each build); a forgotten declaration
  can't silently drop a variant from a release (R2). The supervisor's own behaviour is unchanged.
- **Security** — no secret is involved. A fork's tag can't make a release or push an image through this repository's
  workflow (R6); `GITHUB_TOKEN`'s `packages: write` is only used where it was.
- **Observability** — MSBuild's errors carry `SV000n` and the project; `archive` and `images-push` print the variants
  they found (`Variants: local (src/Cogito.Supervisor.Local)`); skipped jobs show as skipped in a fork's run.

## Acceptance Criteria

### R1–R4: variants are found, not listed

> **Happy — this repository's variant is found**
> Given `src/Cogito.Supervisor.Local` declares `<SupervisorVariant>local</SupervisorVariant>`
> When `./build.sh archive` runs
> Then `artifacts/variants/Cogito.Supervisor.Local.json` holds `{ "name": "local", "project":
> "src/Cogito.Supervisor.Local", "container": false }`
> And `supervisor-local-<version>-linux-x64.tar.gz` and `…-linux-arm64.tar.gz` are written, as before

> **Happy — a new variant needs no edit to `build/`**
> Given a new project `src/Fork.Supervisor.Example` (an `Exe`, `cogito-supervisor`) declaring
> `<SupervisorVariant>example</SupervisorVariant>`, listed in `Supervisors.slnx`
> When `./build.sh archive` runs
> Then archives are written for `local` and `example`, and nothing under `build/` was changed

> **Happy — a container variant is an image target**
> Given the new variant also declares `<SupervisorContainer>true</SupervisorContainer>`
> When `./build.sh image --variant src/Fork.Supervisor.Example` runs on Linux
> Then the solution is built and `supervisor-example:<version>` is loaded

> **Sad — the declaration is forgotten**
> Given a project under `src/`, an `Exe` named `cogito-supervisor`, with no `SupervisorVariant`
> When `./build.sh build` runs
> Then the build fails with `SV0001`, naming the project and `<SupervisorVariant>`

> **Sad — a malformed name**
> Given a project declaring `<SupervisorVariant>Example_1</SupervisorVariant>`
> When the solution builds
> Then it fails with `SV0003`, naming the project and the pattern

> **Sad — container without a variant**
> Given a library under `src/` declaring `<SupervisorContainer>true</SupervisorContainer>` and no `SupervisorVariant`
> When the solution builds
> Then it fails with `SV0004`

> **Sad — two variants of one name**
> Given two projects under `src/` both declaring `<SupervisorVariant>local</SupervisorVariant>`
> When `./build.sh archive` runs
> Then it fails before publishing anything, naming both projects

> **Edge — a removed variant leaves nothing behind**
> Given `example` was built once, and its project is then removed from `Supervisors.slnx`
> When `./build.sh archive` runs
> Then `artifacts/variants/` holds no `Fork.Supervisor.Example.json`, and no `example` archive is written

> **Edge — the test variant stays out**
> Given `tests/Cogito.Supervisor.EndToEnd.Variant`, an `Exe` named `cogito-supervisor`, declaring nothing
> When the solution builds
> Then the build succeeds, it isn't listed, and `./build.sh test` still builds its image on Linux

### R5: a fork pushes only its own

> **Happy — a fork pushes one variant by naming it**
> Given a fork whose build finds the container variants `azure` (`src/Cogito.Supervisor.Azure`, merged from here) and
> `hetzner` (`src/Cogito.Supervisor.Hetzner`, its own)
> When its workflow runs `./build.sh images-push --variant src/Cogito.Supervisor.Hetzner`
> Then only `ghcr.io/<owner>/supervisor-hetzner:<version>` is built and pushed, and `supervisor-azure` is untouched

> **Happy — this repository names none**
> Given this repository's `images` job, which runs `./build.sh images-push` with no `--variant`
> When a tag on `main` builds it
> Then every container variant found is pushed, as ADR-0021 says

> **Sad — not a container variant, or unknown**
> When `./build.sh images-push --variant src/Cogito.Supervisor.Local` runs, or `--variant
> tests/Cogito.Supervisor.EndToEnd.Variant`, or `--variant src/Nothing.Here`
> Then it fails before any image is built, naming the container variants it knows, as `image --variant` does, and
> nothing is pushed

> **Edge — no container variant, no option**
> Given no project declares `SupervisorContainer`
> When `./build.sh images-push` runs
> Then it pushes nothing and says there is no container variant, as today

### R6: a fork's tag publishes nothing

> **Happy — this repository's tag**
> Given a `*.*.*` tag on `main` in `cogitosystems/supervisors`
> When `build.yml` runs
> Then `inputs` and `images` run, as before

> **Sad — a fork's tag**
> Given the same tag in any other repository
> When `build.yml` runs
> Then `x64` and `arm64` build and test, and `inputs` and `images` are skipped: no release, no image

### R7: a fork's rules win

> **Happy**
> Given a fork with `.claude/rules/fork.md` saying its specs are private and its repository is `<owner>/<name>`
> When a refinement runs there
> Then the agent follows the fork's rule where it differs from `CLAUDE.md`, because `CLAUDE.md` says so

## Scope Boundaries

- **A workflow for forks.** A fork writes its own publishing workflow; nothing here is made reusable (ADR-0025).
- **`Supervisors.slnx`.** A fork still lists its projects there (above).
- **A fork's ADR and spec numbering, visibility and repository name.** Its rules' (ADR-0026); this repository's
  numbering is unchanged.
- **Cogito's private repository** (its `hetzner` and `debug` variants, its rules, its workflow). It doesn't exist yet;
  its creation is a non-development task, below.
- **Naming images by repository.** Rejected (ADR-0025); `ghcr.io/<owner>/supervisor-<variant>` stays.
- **The installer and the releases repository.** A fork's archives are Custom (ADR-0018) and its installer, if any, is
  its own; nothing changes here.

## Design

### `Directory.Build.targets` — the check and the declaration (R2, R3)

```xml
<PropertyGroup>
  <!-- the project's folder from the repository's root, with / : src/Cogito.Supervisor.Local -->
  <SupervisorProjectFolder>$([MSBuild]::MakeRelative('$(MSBuildThisFileDirectory)', '$(MSBuildProjectDirectory)').Replace('\', '/'))</SupervisorProjectFolder>
</PropertyGroup>

<Target Name="SupervisorVariant" AfterTargets="Build" Condition="$(SupervisorProjectFolder.StartsWith('src/'))">
  <Error Code="SV0001" Condition="'$(SupervisorVariant)' == '' and '$(OutputType)' == 'Exe' and '$(AssemblyName)' == 'cogito-supervisor'" Text="…" />
  <Error Code="SV0002" Condition="'$(SupervisorVariant)' != '' and '$(OutputType)' != 'Exe'" Text="…" />
  <Error Code="SV0003" Condition="'$(SupervisorVariant)' != '' and !$([System.Text.RegularExpressions.Regex]::IsMatch('$(SupervisorVariant)', '^[a-z0-9]+(-[a-z0-9]+)*$'))" Text="…" />
  <Error Code="SV0004" Condition="'$(SupervisorContainer)' != '' and '$(SupervisorVariant)' == ''" Text="…" />
  <!-- MSBuild compares true, yes and on equal to 'true', and false, no and off to 'false' -->
  <Error Code="SV0004" Condition="'$(SupervisorContainer)' != '' and '$(SupervisorContainer)' != 'true' and '$(SupervisorContainer)' != 'false'" Text="…" />
  <PropertyGroup>
    <SupervisorIsContainer>false</SupervisorIsContainer>
    <SupervisorIsContainer Condition="'$(SupervisorContainer)' == 'true'">true</SupervisorIsContainer>
  </PropertyGroup>
  <MakeDir Condition="'$(SupervisorVariant)' != ''" Directories="$(MSBuildThisFileDirectory)artifacts/variants" />
  <WriteLinesToFile Condition="'$(SupervisorVariant)' != ''"
                    File="$(MSBuildThisFileDirectory)artifacts/variants/$(MSBuildProjectName).json"
                    Lines="{ &quot;name&quot;: &quot;$(SupervisorVariant)&quot;, &quot;project&quot;: &quot;$(SupervisorProjectFolder)&quot;, &quot;container&quot;: $(SupervisorIsContainer) }"
                    Overwrite="true" WriteOnlyWhenDifferent="true" />
</Target>
```

The name is checked against the pattern before it's written, and a folder name holds no `"`, so the line needs no
escaping. A publish (`dotnet publish -r <rid>`) runs `Build`, and writes the same file again.

### The build program

| File | Change |
|---|---|
| `build/Variants.cs` (new) | `record Variant(string Name, string Project, bool Container)`, moved from `Archive.cs` with `Container` added. `static class Variants`: `Folder(artifacts)`, `Clear(artifacts)` (delete and recreate), `Read(artifacts)` → `IReadOnlyList<Variant>` ordered by name, throwing `BuildException` on a missing folder or a repeated name, and printing `Variants: …`. |
| `build/Program.cs` | `--variant` collected as a list (every pair removed from `args`). `build`: `Variants.Clear`, then `dotnet build`. `archive`, `smoke`, `inputs` pass `Variants.Read(artifacts)`. `image` and `images-push` depend on `build`; `image` requires exactly one `--variant`. |
| `build/Archive.cs` | `Variants` field and the `Variant` record go; `BuildAsync(root, artifacts, variants)`. |
| `build/Inputs.cs` | `GatherAsync(root, artifacts, variants)`. |
| `build/Smoke.cs` | `RunAsync(root, artifacts, variants)`. |
| `build/Image.cs` | `ContainerVariants` goes. `Named(project, variants)` over `variants.Where(Container)` plus `TestVariant`. `PushAsync(root, artifacts, variants, projects)`: the container variants, or those named (each via a lookup that excludes `TestVariant`), all resolved before any is built. `TestVariant` becomes `new("echo-test", "tests/Cogito.Supervisor.EndToEnd.Variant", Container: true)`. |
| `src/Cogito.Supervisor.Local/Cogito.Supervisor.Local.csproj` | `<SupervisorVariant>local</SupervisorVariant>`, with a comment naming ADR-0024. |

### The workflow (R6)

```yaml
inputs:
  if: github.repository == 'cogitosystems/supervisors' && github.event_name == 'push' && startsWith(github.ref, 'refs/tags/')
images:
  if: github.repository == 'cogitosystems/supervisors' && github.event_name == 'push' && startsWith(github.ref, 'refs/tags/')
```

The header comment says only this repository's tags publish, and a fork publishes from a workflow of its own.

### The instructions (R7)

- `CLAUDE.md`, after its first paragraph: *In a fork, the fork's own rules in `.claude/rules/` override this file and
  `docs/methodology/` where they differ (ADR-0026). This repository adds no file to `.claude/rules/`.*
- `docs/methodology/Refinement.md`, *Conventions*: the same, as a bullet.
- `.claude/skills/refine/SKILL.md`, *Guardrails*: *In a fork, its `.claude/rules/` override these.*

### The docs (R8)

README *Adding a provider* rewritten: the two projects, `SupervisorVariant` (and `SupervisorContainer`), a line in
`Supervisors.slnx`; publishing from a workflow of the fork's own with `images-push --variant`; rules in
`.claude/rules/`. Indexes: ADR-0024 to ADR-0026 in `docs/architecture/README.md`, ADR-0021's *Superseded by*.

## Cross-Repository Work

None. cogito2 doesn't build or publish the supervisors (ADR-0005).

## Implementation Plan

One session, in this order; each step leaves `./build.sh default` green.

1. **Declare and check (R1–R3).** `Directory.Build.targets`: `SupervisorProjectFolder` and the target
   `SupervisorVariant` as designed. `Cogito.Supervisor.Local.csproj`: `<SupervisorVariant>local</SupervisorVariant>`.
   Check by hand that `artifacts/variants/Cogito.Supervisor.Local.json` is written and a scratch project trips each
   `SV000n`.
2. **Read, not list (R4).** `build/Variants.cs`; `Archive`, `Inputs`, `Smoke`, `Image.Named` take the list;
   `Program.cs`'s `build` clears the folder, `image` and `images-push` depend on `build`. `./build.sh archive smoke`
   writes and runs `local`'s archives as before.
3. **Push only what's named (R5).** `--variant` as a list; `Image.PushAsync(root, artifacts, variants, projects)`.
4. **Guard publishing (R6).** `build.yml`'s two `if`s and its header.
5. **Instructions and docs (R7, R8).** `CLAUDE.md`, `Refinement.md`, `SKILL.md`; README *Adding a provider*;
   `Image.cs` comments; ADR-0021's header; the ADR index.
6. **Prove it** by procedures A–C (Testing Strategy), then the whole of `./build.sh default`.

## Testing Strategy

Decided with the developer: no test project; the MSBuild check is proven by hand, by the procedure below, and the rest
by CI as it is.

| Scenario | Layer | How |
|---|---|---|
| `local` is found and archived (R1, R3, R4) | Integration | CI as it is: `./build.sh default inputs` on x64 and `test smoke` on arm64 write and run `local`'s archives |
| The checks `SV0001`–`SV0004`, a new variant, a removed variant, two of one name (R2–R4) | Integration | Manual: procedure A |
| The test variant stays out (R2) | Integration | CI as it is: the solution builds and `test` builds its image on Linux |
| `images-push --variant` (R5) | Integration | Manual: procedure B. No automated test covers `image --variant` (feature 0008 proved it by hand, and the build program has no test project), so this is covered where that is: by hand |
| A fork's tag publishes nothing (R6) | CI | Read the two `if`s in review; confirmed at the first tag of Cogito's private repository (Non-Development Tasks) |
| A fork's rules win (R7) | Manual | Procedure C |

**Procedure A — the declaration** (on a branch, reverted after):

1. `./build.sh build`; `artifacts/variants/` holds only `Cogito.Supervisor.Local.json`, with `"name": "local"`,
   `"project": "src/Cogito.Supervisor.Local"`, `"container": false`.
2. Copy `src/Cogito.Supervisor.Local` to `src/Fork.Supervisor.Example`, rename its `.csproj`, add it to
   `Supervisors.slnx`, and delete its `SupervisorVariant`. `./build.sh build` fails with `SV0001` naming
   `Fork.Supervisor.Example`.
3. Set `<SupervisorVariant>Example_1</SupervisorVariant>`: `SV0003`. Set `local`: `./build.sh archive` fails naming
   both projects. Set `example`: `./build.sh archive` writes `supervisor-local-…` and `supervisor-example-…` for both
   runtime identifiers, and `git status` shows nothing changed under `build/`.
4. Add `<SupervisorContainer>yes</SupervisorContainer>`: `SV0004`. Set `true`: on Linux,
   `./build.sh image --variant src/Fork.Supervisor.Example` loads `supervisor-example:<version>`.
5. Put `<SupervisorVariant>lib</SupervisorVariant>` in `src/Cogito.Supervisor.Providers.Local`'s project: `SV0002`.
   Remove it. Put `<SupervisorContainer>true</SupervisorContainer>` there alone: `SV0004`. Remove it.
6. Remove `Fork.Supervisor.Example` from `Supervisors.slnx`; `./build.sh archive` leaves no
   `Fork.Supervisor.Example.json` and writes no `example` archive. Delete the folder.

**Procedure B — pushing only what's named** (with procedure A's `example` as a container variant, on Linux):

1. `./build.sh images-push --variant src/Cogito.Supervisor.Local` and `--variant tests/Cogito.Supervisor.EndToEnd.Variant`
   each fail naming the container variants, before any image is built.
2. With `--push` in `Image.PushAsync` replaced by `--output type=cacheonly` locally,
   `./build.sh images-push --variant src/Fork.Supervisor.Example` builds `supervisor-example` for both platforms and
   names no other variant. Revert.

**Procedure C — a fork's rules** (in a scratch clone): add `.claude/rules/fork.md` saying *specs here are private and
this repository is `example/fork`*; start Claude Code and ask what repository its specs are for and whether they must
be publishable. It answers with the fork's rule.

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Add #17 to the epic's order (#11), before #9 and #10, which add variants | Owner | Done |
| When Cogito's private repository is made: its `.claude/rules/`, and a publishing workflow pushing `hetzner` with `images-push --variant` | Owner | Later |

## Open Questions

None.

## Definition of Ready

| Item | Status | Where |
|---|---|---|
| Narrative | Met | Narrative |
| Independent | Met | Nothing here or in cogito2 it waits on; #9 and #10 come after it and add variants by R1 |
| Single session | Met | Implementation Plan: six steps, in the build, the workflow and the docs |
| Negotiable | Met | Requirements state outcomes; Design and the plan are means |
| Testable | Met | Testing Strategy: CI as it is, and procedures A–C |
| Gherkin scenarios | Met | Acceptance Criteria: happy (found, new variant, container, named push, this repository's tag), sad (forgotten, malformed, container alone, a repeated name, not a container variant, a fork's tag), edge (removed variant, the test variant, nothing to push) |
| Acceptance signals | Met | Acceptance Signals |
| Test layers | Met | Testing Strategy |
| Out of scope | Met | Scope Boundaries |
| Design committed | Met | Design: `Directory.Build.targets`, `build/Variants.cs`, the changed build files, the workflow's `if`s, the instructions' sentences |
| Cross-repository work | Met | None (ADR-0005) |
| Compatibility surfaces | Met | Compatibility: none of the supervisor's; a release's contents unchanged; the build's command line gains `--variant` on `images-push` |
| Nothing unpublishable | Met | No secret, private hostname or private code; Cogito's private repository is named only as ADR-0006 names it |
| Private dependencies | Met | None added or kept |
| ADRs | Met | ADR-0024, ADR-0025, ADR-0026 |
| Secrets | Met | None involved |
| Access | Met | Publishing runs only in this repository (R6), with the `GITHUB_TOKEN` scopes it had; in a fork the jobs show as skipped |
| Observability | Met | `SV000n` errors naming the project; `Variants: …` printed; skipped jobs |
| Failure modes | Met | A forgotten or malformed declaration, a repeated name, a stale variant, an unknown `--variant`: each fails the build before anything is published. The supervisor's runtime failures are untouched |
| Non-development tasks | Met | Non-Development Tasks |
| DoR walked | Met | 2026-12-03, with the developer |

## References

- Issue #17; epic #11; #9, #10, #13.
- ADR-0003, ADR-0006, ADR-0009, ADR-0014, ADR-0018, ADR-0021, ADR-0024, ADR-0025, ADR-0026.
- Claude Code memory: `.claude/rules/` (code.claude.com/docs/en/memory).
