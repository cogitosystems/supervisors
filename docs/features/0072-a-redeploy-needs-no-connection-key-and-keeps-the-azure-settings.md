# Feature 0072: A redeploy at a new version needs no connection key, keeps the Azure settings, and loses no resource

| Field  | Value              |
|--------|--------------------|
| Status | Ready              |
| Issue  | #72                |
| ADRs   | ADR-0085, ADR-0086 |

## Narrative

> As the owner of an `azure`, `gcp` or `aws` supervisor
> In order to move it to a new release with the commands cogito2's upgrade wizard gives me
> I want its template applied again at the release's tag with only the version and where it is deployed, keeping its
> connection, its resources and (on Azure) its settings

## Problem

cogitosystems/cogito2#324 (cogito2 feature 0324) gives an owner one-line upgrade commands that re-apply a supervisor's
template at the release's tag, from a fresh clone (Azure, AWS) or from this repository's git source (Google Cloud,
cogito2 ADR-0595). Upgrade stays disabled for Azure and Google Cloud behind cogito2's `AZURE_UPGRADE_READY` and
`GCP_UPGRADE_READY` until this ships, because:

- **The connection key is required.** `deploy/azure/main.bicep` (`connectionKey`) and `deploy/gcp/variables.tf`
  (`connection_key`) have no default, though the key is read only while the store holds no connection (ADR-0023).
  `deploy/aws/supervisor.yaml` is fine: `aws cloudformation deploy` keeps a parameter's previous value.
- **Azure's redeploy replaces the owner's settings.** `param settings string = loadTextContent('appsettings.json')`
  reads the clone's file: a fresh clone puts the example's `Azure:Subscription`, `Azure:ResourceGroup` and environments
  in place of the owner's.
- **Nothing keeps a template change safe as an upgrade.** A redeploy applies the new tag's template over the state the
  previous one left; a renamed or re-keyed resource is deleted and made again (Terraform, CloudFormation) or made beside
  the old one (ARM), and a re-made vault, identity, secret or app loses the supervisor's store or connection. A changed
  description has already tried to replace the `cogito` network in `deploy/gcp`.

## Acceptance Signals

- An owner runs cogito2's Azure upgrade command (clone at the tag, `az deployment group create … -p name harnessGroup
  version`): the app's new revision runs the new image, the web app shows the same supervisor at the new version, and
  its catalogue is the regions and sizes it had.
- An owner runs cogito2's Google Cloud `deployments apply` without `connection_key`: it applies, and the supervisor
  comes back at the new version.
- A pull request that renames a template's resource without a `moved` block or an *Upgrading* line fails CI, naming
  the resource and the tag it was in.

## Architectural Fit

Templates (`deploy/`) and the build program (`build/`, ADR-0003). No supervisor code changes: an empty
`Connection:InitialKey` is already none (`SupervisorProgram.InitialKey`, `src/Cogito.Supervisor.Host/SupervisorProgram.cs`).
ADR-0085 (no key, Azure's settings read back), ADR-0086 (the rule and the `templates` check). Google Cloud's settings
stay the tag's file: a `gcp` supervisor offers its release's standard regions (cogito2 ADR-0596).

## Compatibility

- **Templates' inputs.** `connectionKey` and `connection_key` become optional: every existing command still works.
  Azure's `settings` changes from a string defaulting to the file to an object defaulting to `{}`: a command that
  passed `settings` as a string breaks, and must give `-p settings=@<file>`. The README never showed passing it; the
  first deploy now must.
- **Deployed supervisors.** No resource's identity changes; Azure gains a nested deployment (`<name>-kept-settings`)
  when settings are not given. A supervisor deployed before this upgrades with cogito2's command and no manual step.
- **Store, protocol, command line, exit codes, provider kinds:** none.

## Requirements

### Functional

- **R1 — Azure key optional.** `deploy/azure/main.bicep`: `param connectionKey string = ''` (still `@secure()`); its
  description says it's needed only for the first deploy (or a new key). `Connection__InitialKey` is set from it, empty
  or not.
- **R2 — Google Cloud key optional.** `deploy/gcp/variables.tf`: `connection_key` gains `default = ""`, description
  as R1.
- **R3 — Azure settings given or kept.** `param settings object = {}`. Given, the app's `settings` secret is
  `string(settings)`. Empty, a module `deploy/azure/kept-settings.bicep` (`params: name`), deployed only then as
  `<name>-kept-settings`, reads the existing app `name` in the template's group with `listSecrets()` and outputs the
  `settings` secret's value as `@secure() output settings string`; the app's secret is that. Empty with no app (a first
  deploy without settings) fails with ARM's not-found error for the app.
- **R4 — READMEs.**
  - `deploy/azure/README.md`: *Deploying it* gives `-p settings=@deploy/azure/appsettings.json` and no longer says the
    file is read beside the template; *A new version* is `az deployment group create -g <group> -f
    deploy/azure/main.bicep -p name=<name> harnessGroup=<harnessGroup> version=<version>` from a clone at the tag, and
    says the running settings and connection are kept; *Changed settings* is the same with `settings=@…`. *Giving it a
    new key* gives `connectionKey` (and keeps settings as a redeploy does). `main.bicep`'s header comment matches.
  - `deploy/gcp/README.md`: *A new version* is `deployments apply` with `--input-values` of `project`, `region`,
    `supervisor_version` (and `supervisor_name` if it was given), without `connection_key`, and says the settings become
    the tag's `appsettings.json` (cogito2 ADR-0596).
  - `deploy/aws/README.md`: unchanged commands.
- **R5 — The rule, in each template's README.** `deploy/{azure,gcp,aws}/README.md` gain *Upgrading*: an upgrade applies
  the tag's template over the last one; a change keeps every resource's identity (ADR-0086), and one that can't is
  listed here under `### <version>` naming the resource in backticks (its identity as the check prints it) and the
  owner's step. It starts with no entries.
- **R6 — The check.** Build target `templates`, in `default`:
  - The previous release is the highest `*.*.*` tag merged into `HEAD` and not pointing at it (`git tag --merged HEAD
    --no-contains HEAD`, sorted by version). None: it says so and passes.
  - For each of `deploy/azure/main.bicep`, `deploy/gcp/*.tf`, `deploy/aws/supervisor.yaml` that the tag had: read the
    tag's files with `git show <tag>:<path>` into a temporary folder, read the resources of both, and list each of the
    tag's resource identities missing from `HEAD`'s.
  - Identities: **Terraform** `<type>.<name>` of each `resource` block (`count`/`for_each` instances are the block),
    a missing one excused by a `moved { from = <it> to = <present> }` in `HEAD`'s files. **Bicep** each resource in
    `bicep build`'s ARM JSON as `<type> <name expression>`, nested deployments' resources prefixed with the deployment's
    `<name expression>/`. **CloudFormation** `<logical id> <Type>` of each entry under `Resources:`.
  - A missing identity is excused when the template's README *Upgrading* has a `### <version>` above the tag that names
    it in backticks.
  - Any left: it fails, writing one line per identity (`deploy/gcp: google_compute_network.cogito, in 0.2.9, is gone:
    add a moved block, or name it under Upgrading in deploy/gcp/README.md`). Otherwise it writes how many it compared
    against which tag.

### Non-functional

- **Reliability** — the check needs no network beyond the build's restore (the Bicep CLI from nuget.org), no cloud
  and no credentials; in a fork without the tags it passes, saying there's no release to compare with. CI already
  fetches every tag (`fetch-depth: 0`).
- **Security** — the connection key is still a plain environment variable, set empty on an upgrade (ADR-0023). Kept
  settings pass through a `@secure()` output, so no copy lands in deployment history. The deployer needs
  `Microsoft.App/containerApps/listSecrets/action` (*Contributor*).
- **Observability** — the check's output names each missing identity, its template and the tag; on success the count
  and the tag. The supervisor's log is unchanged.

## Acceptance Criteria

R1–R3 (Azure and Google Cloud templates):

> Given an azure supervisor deployed at 0.2.9 with its own settings
> When the owner runs `az deployment group create -g supervisor -f supervisors-<new>/deploy/azure/main.bicep -p name=eu-1 harnessGroup=harnesses version=<new>` from a fresh clone at the new tag
> Then the app's new revision runs `supervisor-azure:<new>` with the settings it had, and it reconnects as the same supervisor

> Given a resource group with no supervisor
> When the owner deploys `main.bicep` with `name`, `harnessGroup`, `version` and `connectionKey` but no `settings`
> Then the deployment fails, naming the container app `name` it could not find, and makes no app

> Given an azure supervisor running
> When the owner redeploys with `settings=@deploy/azure/appsettings.json` changed
> Then the new revision mounts the changed settings

> Given a gcp supervisor deployed with a connection key
> When `deployments apply` runs at a new tag with `project`, `region` and `supervisor_version` alone
> Then it applies, `Connection__InitialKey` is empty, and the supervisor reconnects from its store

> Given a first deploy (either cloud) with no connection key
> When the supervisor starts with an empty store
> Then it reports it has no connection key and waits, as today (no change)

R6 (the check):

> Given `HEAD` whose templates have every resource of tag 0.2.9
> When `./build.sh templates` runs
> Then it passes, saying how many resources it compared against 0.2.9

> Given `deploy/gcp/main.tf` with `google_compute_network.cogito` renamed `google_compute_network.vpc` and no `moved` block
> When `templates` runs
> Then it fails, naming `deploy/gcp: google_compute_network.cogito, in 0.2.9, is gone`

> Given the same rename with `moved { from = google_compute_network.cogito to = google_compute_network.vpc }`
> When `templates` runs
> Then it passes

> Given `deploy/azure/main.bicep`'s vault renamed in ARM (its name expression changed)
> When `templates` runs
> Then it fails naming `Microsoft.KeyVault/vaults <old expression>` unless `deploy/azure/README.md` *Upgrading* names it under a version above 0.2.9

> Given *Upgrading* names the resource under `### 0.2.9` (not above the tag)
> When `templates` runs
> Then it still fails

> Given `deploy/aws/supervisor.yaml`'s `Service` changes `Type`
> When `templates` runs
> Then it fails naming `Service AWS::ECS::Service`

> Given a new resource added to any template
> When `templates` runs
> Then it passes

> Given `HEAD` is the tag 0.3.0 itself
> When `templates` runs
> Then it compares against 0.2.9, not 0.3.0

> Given a clone with no release tags (a fork), or a template the tag didn't have
> When `templates` runs
> Then it passes for that template, saying there was nothing to compare

## Scope Boundaries

- **Out:** the live check against standing deployments (#77, `provisional`), which would see a replacement forced by
  a changed attribute; this check doesn't.
- **Out:** Google Cloud settings kept across an upgrade: they are the tag's by design (cogito2 ADR-0596).
- **Out:** AWS changes: its key and settings already survive a redeploy.
- **Out:** the upgrade wizard and its commands (cogito2 feature 0324), and flipping `AZURE_UPGRADE_READY` /
  `GCP_UPGRADE_READY` (cogito2's, on release).
- **Out:** `deploy/container/compose.yaml`: not a template that is re-applied over cloud state.
- **Out:** checking the first deploy is given a key: a deploy without one waits, as a refused supervisor does.

## Design

**`deploy/azure/kept-settings.bicep`**

```bicep
// The settings the app runs with, for a redeploy that gives none (ADR-0085).
@description('The supervisor\'s name: its container app\'s.')
param name string

resource app 'Microsoft.App/containerApps@2024-03-01' existing = {
  name: name
}

@secure()
output settings string = filter(app.listSecrets().value, secret => secret.name == 'settings')[0].value
```

**`deploy/azure/main.bicep`**

```bicep
@secure()
param connectionKey string = ''

param settings object = {}

module kept 'kept-settings.bicep' = if (empty(settings)) {
  name: '${name}-kept-settings'
  params: { name: name }
}

// app: secrets: [{ name: 'settings', value: kept.?outputs.settings ?? string(settings) }]
```

Settled in session: a secure output can't pass through a variable, or through `kept!` (Bicep's BCP426), so the
secret's value is the safe-access form, inline. Bicep compiles it to `coalesce(tryGet(if(empty(parameters('settings')),
listOutputsWithSecureValues('kept', …), null()), 'settings'), string(parameters('settings')))`: ARM reads the module's
outputs only in the branch where it is deployed.

**`build/Templates.cs`** (namespace `Build`)

```csharp
internal static class Templates
{
    // the templates checked, each with its README
    internal static readonly Template[] All = [
        new("deploy/azure", TemplateKind.Bicep, ["main.bicep"]),
        new("deploy/gcp", TemplateKind.Terraform, ["*.tf"]),
        new("deploy/aws", TemplateKind.CloudFormation, ["supervisor.yaml"]),
    ];

    internal static Task CheckAsync(string root, string artifacts);           // the target
    internal static string? PreviousRelease(string root);                       // git tag --merged HEAD --no-contains HEAD
    internal static IReadOnlyList<string> Missing(Resources before, Resources now, Upgrading excused);
}

internal sealed record Resources(IReadOnlySet<string> Identities, IReadOnlyDictionary<string, string> Moved);

internal static class TerraformResources   { internal static Resources Read(IEnumerable<string> tfTexts); }
internal static class ArmResources         { internal static Resources Read(string armJson); }   // after bicep build
internal static class CloudFormationResources { internal static Resources Read(string yaml); }
internal sealed record Upgrading(IReadOnlyDictionary<SemVersion, IReadOnlySet<string>> Named)  // README's ### sections
{
    internal static Upgrading Read(string readme);
    internal bool Excuses(string identity, string tag);
}
```

Readers are text-based, for these templates' own style: Terraform `^resource "(\S+)" "(\S+)"` and `moved` blocks'
`from`/`to`; CloudFormation the two-space keys under the top-level `Resources:` with their `Type:`. Bicep runs the
Bicep CLI from `Azure.Bicep.CommandLine.<rid>` (nuget.org, the build program's package, `<rid>` the SDK's), `bicep
build <file> --stdout` for each side, and walks `resources` (an object or array, by language version), recursing into
`Microsoft.Resources/deployments`' `properties.template.resources`.

**`build/Program.cs`**: `Target("templates", "Fails if a template has lost a resource the previous release made
(ADR-0086).", () => Templates.CheckAsync(root, artifacts));` and `default` depends on it.

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| Set `AZURE_UPGRADE_READY` and `GCP_UPGRADE_READY` once a release carries this, and drop `settings` / `connectionKey` / `connection_key` from the commands (already so in feature 0324 R5) | cogitosystems/cogito2#324 | Planned there; nothing new to open |

## Implementation Plan

One session, in order:

1. **Azure template.** `deploy/azure/kept-settings.bicep` (new); `main.bicep`: `connectionKey` default, `settings`
   object, the `kept` module, `settingsJson` into the `settings` secret, header comment. `bicep build` both.
2. **Google Cloud template.** `deploy/gcp/variables.tf`: `connection_key` default and description; `terraform
   validate`.
3. **READMEs.** `deploy/azure/README.md` (*Deploying it*, *A new version*, *Changed settings*, *Giving it a new key*,
   the file table gains `kept-settings.bicep`, *Upgrading*); `deploy/gcp/README.md` (*A new version*, *Upgrading*);
   `deploy/aws/README.md` (*Upgrading*).
4. **The check.** `build/Build.csproj` gains `Azure.Bicep.CommandLine.$(NETCoreSdkPortableRuntimeIdentifier)` (and its
   version in `Directory.Packages.props`); `build/Templates.cs` with `TerraformResources`, `ArmResources`,
   `CloudFormationResources`, `Upgrading`, `PreviousRelease`, `Missing`, `CheckAsync`; `build/Program.cs` target and
   `default`.
5. **Tests.** `tests/Cogito.Supervisor.Build.Tests` (TUnit as the others, referencing `build/Build.csproj`, in
   `Supervisors.slnx`): readers over fixture texts and the real templates; `Missing` over the R6 scenarios;
   `Upgrading` parsing; `PreviousRelease` in a temporary git repository with tags. `build/Build.csproj` joins
   `Supervisors.slnx` too, so that the solution's Release build doesn't rebuild the running build program's Debug
   output through the tests' reference.
6. **Run** `./build.sh templates` against 0.2.9 (passes), and once with a scratch rename (fails), then revert.
7. **Manual procedure A** (below) in an Azure subscription; **Procedure G** in a Google Cloud project if one is to
   hand, else recorded as pending with feature 0051's Procedure G.

## Testing Strategy

| Requirement | Layer | How |
|---|---|---|
| R1, R3 | Integration (manual) | Procedure A |
| R2 | Integration (manual) | `terraform validate`; Procedure G |
| R4, R5 | Review | The READMEs' commands match cogito2 feature 0324 R5 |
| R6 readers, `Missing`, `Upgrading` | Unit | `Cogito.Supervisor.Build.Tests`, fixtures per scenario |
| R6 `PreviousRelease` | Integration | a temporary git repository with tags, `HEAD` on and off a tag |
| R6 end to end | Integration | `./build.sh templates` in CI on every push |

**Procedure A (Azure).** In a test subscription: (1) deploy at the previous release with `connectionKey` and its
settings (the old command); (2) wait for it present in the web app; (3) from a fresh clone of this branch, `what-if`
then `create` with `name`, `harnessGroup` and `version` alone; (4) check the new revision's `settings` secret equals
the old, the web app shows the same supervisor and catalogue at the new version; (5) redeploy with `settings=@…`
changed and check the catalogue changes; (6) in an empty group, deploy without `settings` and check it fails naming
the app. Record the results in the spec.

**Procedure G (Google Cloud).** In a test project deployed with a key, `deployments apply` at this branch without
`connection_key`; check the worker pool's new revision has `Connection__InitialKey` empty and the supervisor reconnects.

**Results, 2026-12-14 (implementation session).** Steps 1 to 6 done: `bicep build` of `main.bicep` is clean; the
build tests pass (23); `./build.sh templates` passes against 0.2.9 (39 resources), and with
`google_compute_network.cogito` renamed `vpc` fails with `deploy/gcp: google_compute_network.cogito, in 0.2.9, is gone:
add a moved block, or name it under Upgrading in deploy/gcp/README.md`; `standalone`, `build` and every test pass.
Pending: `terraform validate` (no Terraform on the session's machine; CI doesn't run it), Procedure A and Procedure G.

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Release notes of the release carrying this: Azure's first deploy now gives `settings=@…`; upgrades need no key | Cameron | Pending |
| Tell cogito2 #324 the release that carries it, to set the readiness constants | Cameron | Pending |
| Procedure A in an Azure subscription, Procedure G in a Google Cloud project, results recorded above | Cameron | Pending |

## Open Questions

- ~~Does ARM evaluate the conditional `kept` module's output only when it's deployed?~~ Settled in session: the
  safe-access form, which Bicep guards with `if()` (see *Design*). Procedure A confirms it in Azure.

## Decisions

1. **Scope: all five asks, the release check static (option A).** Developer, 2026-12-14. A live check (option C) is
   #77, `provisional`.
2. **Azure reads its settings back from the running app.** Developer, 2026-12-14. ADR-0085. Weighed: a vault secret
   `<name>-settings` (an existing supervisor's first upgrade would need the settings given, which cogito2's one-line
   command can't do; the vault holds non-secret values already, but only the supervisor's own store), and the owner
   passing the file every time.
3. **The check compares every resource, not a list of stateful types.** Developer, 2026-12-14. ADR-0086.

## Definition of Ready

| Item | |
|---|---|
| Narrative | Met |
| Independent | Met: needs nothing of cogito2; cogito2#324 waits on this, not the reverse |
| Single session | Met: seven steps (*Implementation Plan*), the developer agreed its shape |
| Negotiable | Met: the outcome is in the requirements; the plan is a means |
| Testable | Met: unit and integration tests for the check, Procedures A and G for the templates |
| Gherkin scenarios | Met: happy, sad and edge for R1–R3 and R6 |
| Acceptance signals | Met |
| Test layers named | Met: *Testing Strategy* |
| Out of scope listed | Met: the live check (#77), Google Cloud settings, AWS, cogito2's wizard |
| Design committed | Met: files, Bicep, the check's types and identities |
| Cross-repository work named | Met: cogitosystems/cogito2#324, nothing new to open |
| Compatibility surfaces | Met: templates' inputs (Azure `settings` becomes an object, stated), deployed resources unchanged; no store, protocol, command line or kind change |
| Nothing unpublishable | Met: no secret, private host or customer named |
| No private dependency | Met: the Bicep CLI is on nuget.org |
| ADRs | Met: ADR-0085, ADR-0086 |
| Secrets | Met: key still single-use and empty on upgrade (ADR-0023); kept settings through a `@secure()` output |
| Access | Met: the deployer needs `listSecrets` on the app (*Contributor*) |
| Observability | Met: the check names each missing resource; the supervisor's log is unchanged |
| Open questions | Deferred: ARM's evaluation of the conditional module output, settled in session with a fallback |

## References

- #72; #77; epic #11.
- ADR-0023, ADR-0033, ADR-0046, ADR-0085, ADR-0086.
- cogitosystems/cogito2#324 (cogito2 feature 0324 R5), cogito2 ADR-0595, cogito2 ADR-0596.
- `deploy/azure/main.bicep`, `deploy/gcp/variables.tf`, `deploy/aws/supervisor.yaml`, `build/Program.cs`,
  `src/Cogito.Supervisor.Host/SupervisorProgram.cs` (`InitialKey`).
