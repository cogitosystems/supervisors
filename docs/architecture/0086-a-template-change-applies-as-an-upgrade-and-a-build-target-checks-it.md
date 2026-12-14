# ADR-0086: A template change applies as an upgrade, and a build target checks that no resource goes

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-14 |
| Issue         | #72        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

An owner upgrades a cloud supervisor by applying its template again at the new release's tag over what the previous
release made (cogitosystems/cogito2#324, ADR-0085). A resource whose identity changes between the two is deleted and
made again, or (Azure, incremental) made beside the old one: a vault, an identity, a secret or the app re-made loses the
supervisor's store or connection. In `deploy/gcp`, a changed description has already tried to replace the `cogito`
network under a running supervisor.

## Decision

- **The rule.** A change to `deploy/azure`, `deploy/gcp` or `deploy/aws` keeps every resource's identity: Terraform's
  address, ARM's type, name and scope, CloudFormation's logical id and `Type`. A resource renamed in Terraform gets a
  `moved` block. One that can't be kept is named, with the step an owner takes, in its template README's
  *Upgrading* section under the version that changes it, and the release notes repeat that step.
- **The check.** A build target, `templates` (ADR-0003), part of `default`, so every push and pull request runs it.
  It finds the latest release tag reachable from `HEAD` and reads each template there with `git show`, and fails
  naming every resource of that tag missing now, unless a `moved` block carries it or the README's *Upgrading* names
  it (in backticks) under a version later than the tag. It compares every resource, not a list of stateful types.
  With no earlier tag, or a template the tag didn't have, there is nothing to compare.
- **How it reads them**, without a cloud or credentials: Terraform's `resource` and `moved` blocks from the `.tf`
  files' text; Bicep through `bicep build` (the Bicep CLI from nuget.org's `Azure.Bicep.CommandLine.<rid>`) to ARM
  JSON, modules' nested deployments included; CloudFormation's `Resources` entries from the YAML's text.

## Consequences

- A rename that would lose state fails the pull request that makes it, before any release.
- Renaming a harmless resource takes a `moved` block or a README line: the cost of a check with no list to keep.
- It doesn't see a replacement forced by a changed attribute (a description, a force-new property): the rule asks
  for it, review catches it, and #77's live check, when refined, would.
- The build program gains a Bicep CLI from nuget.org; no `az`, `terraform` or cloud login is needed to build.

## Alternatives Considered

- **Stateful types only**, from a list in the check: fewer lines for harmless renames, but a list that must grow
  with each type, and a type left off it passes silently.
- **A live plan, `what-if` and change set per release** against standing deployments: sees attribute-forced
  replacements, but needs three clouds' deployments and credentials in CI. Split to #77.
- **The rule alone**, in the READMEs: nothing catches the rename review misses.
