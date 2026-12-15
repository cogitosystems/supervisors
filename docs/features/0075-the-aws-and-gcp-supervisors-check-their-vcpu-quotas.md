# Feature 0075: The aws and gcp supervisors check their vCPU quotas before a deploy

| Field  | Value    |
|--------|----------|
| Status | Complete |
| Issue  | #75      |
| ADRs   | ADR-0088 |

## Narrative

> As an operator deploying an `aws` or `gcp` supervisor to a new account or project
> In order to learn before the first harness fails that it has no room to make a VM
> I want a preflight check that names the sizes the account's vCPU quotas leave no room for, and how to ask for more

## Problem

A new account or project has little vCPU quota, and sometimes none. An instance or VM that doesn't fit is refused when
it is made, with the cloud's own error: `VcpuLimitExceeded` on AWS, `QUOTA_EXCEEDED` on GCP. The operator only finds
out when the first harness's deploy fails. `azure` checks this before anything is made (`azure-quota`, added under #44):
for each listed size, it checks there is room for one more VM under the family's quota and the region's total. `aws`
and `gcp` have no such check. Their runbooks only tell the operator to look (`deploy/aws/README.md` step 4,
`deploy/gcp/README.md` step 3).

### Grounding (2026-12-14, `wip` at 1e2f163)

- **`azure-quota`** (`AzurePreflight.QuotaAsync`). For each environment, it reads the region's quotas
  (`IAzureCloud.QuotasAsync`: name, used, limit). For each listed size it finds the offered size and its family
  (`AzureSizes.FindAsync`). A size the region doesn't offer is skipped, because `azure-sizes` reports it. The size must
  fit in its family's quota and in `cores`, the region's total; a quota Azure doesn't name isn't checked. A size that
  doesn't fit fails the check with *{size} in {region} ({vcpu} vCPUs; {quota}: {used} of {limit} used)*, joined, and
  says how to ask for more. Feature 0009 R13 records it as added after the feature.
- **`aws`** (`AwsPreflight`): `aws-identity`, `aws-permissions` (simulates `Probes`), `aws-regions`, `aws-sizes`.
  `AwsSizes.TypeAsync` gives a listed type's `AwsType`, whose `ProviderType.Specification.Vcpu` comes from
  `DescribeInstanceTypes`. The template's `Read` statement already allows `ec2:Describe*` on `*`. The project references
  no Service Quotas or CloudWatch package.
- **`gcp`** (`GcpPreflight`): `gcp-identity`, `gcp-permissions` (`Needed`, tested with `testIamPermissions`),
  `gcp-regions`, `gcp-sizes`, `gcp-oslogin`. `GcpSizes.TypeAsync` gives the `GcpType` with its vCPUs. `Needed` already
  includes `compute.regions.list`. The template grants `roles/compute.instanceAdmin.v1`, `networkAdmin`,
  `osAdminLogin`, `secretmanager.admin` and `browser`. `Google.Cloud.Compute.V1` is referenced, and it has
  `RegionsClient.Get` (`Region.Quotas`) and `ProjectsClient.Get` (`Project.Quotas`).
- `PreflightStatus` has `Passed`, `Warning` and `Failed`. Each provider's `CheckAsync` gives a check 10 seconds and
  turns a `WorkFailedException` into its failure.

### Grounding of the quotas (2026-12-15)

- **EC2's on-demand vCPU quotas** (AWS's *EC2 instance quotas* page): Standard (A, C, D, H, I, M, R, T, Z) `L-1216C47A`,
  default 5; G and VT `L-DB2E81BA`; P `L-417A185B`; X `L-7295265B`; F `L-74FC7D96`; Inf `L-1945791B`; DL `L-6E869C2A`;
  Trn `L-2C3B7624`; HPC `L-F7808C92`; High Memory `L-43DA4232`. Every quota but Standard defaults to 0. Mac instances
  have Dedicated Host quotas only, which count hosts, not vCPUs.
- **`roles/compute.instanceAdmin.v1`** includes `compute.regions.*` and `compute.projects.get`, according to Google's
  role reference (read in summary, not verbatim). `gcp-permissions` tests both anyway, so a role without them is named
  at preflight.

### Approach

**B: Service Quotas for the limit, and the use summed from `DescribeInstances`** (developer, 2026-12-15; ADR-0088).
`aws-quota` reads each quota's value from Service Quotas. It sums the vCPUs of the region's pending and running
on-demand instances in that quota's group, with each instance counting its type's vCPUs. The template already allows
`ec2:Describe*`, and the use is exact and current, including in a new account. `gcp-quota` reads `regions.get` and
`projects.get`, which carry each quota's use.

| Option | `aws`: the limit | `aws`: the use | New for `aws` | `gcp` |
|---|---|---|---|---|
| A. As the issue: Service Quotas and CloudWatch | Service Quotas per quota code | CloudWatch `AWS/Usage` `ResourceCount`, which can lag by minutes, and a new account has no data point yet | `AWSSDK.ServiceQuotas`, `AWSSDK.CloudWatch` | `regions.get` and `projects.get` |
| **B. Service Quotas, and the use from `DescribeInstances`** (chosen) | as A | the vCPUs of the region's pending and running on-demand instances, which is exact and current | `AWSSDK.ServiceQuotas` | as A |
| C. The limits alone | as A | not read: fails only where the limit is below a size's vCPUs, so it misses a full quota | `AWSSDK.ServiceQuotas` | limits alone |

**A size whose quota can't be read passes, named as not checked** (developer, 2026-12-15; ADR-0088). This covers an
AWS type in no known group, and a quota Service Quotas doesn't hold. `aws-sizes` names a type with no NitroTPM the same
way. Rejected: a warning, and passing without a word, as `azure-quota` does.

## Acceptance Signals

- A supervisor deployed to a new AWS account whose catalogue lists a `g5.xlarge` shows `aws-quota` failed in the web
  app's preflight. The message names *g5.xlarge in eu-west-1 (4 vCPUs; L-DB2E81BA: 0 of 0 used)* and gives the
  `aws service-quotas request-service-quota-increase` command. It shows this before any harness is deployed.
- Once the increase is granted, the next preflight passes `aws-quota`.
- On GCP, a project with `N2_CPUS` at 0 and `n2-standard-2` listed shows `gcp-quota` failed, naming the size and
  `N2_CPUS`, and saying where to ask for more.
- With a quota that is ample, both checks pass and say so in a line.

## Architectural Fit

This is within two providers: `Cogito.Supervisor.Providers.Aws` and `Cogito.Supervisor.Providers.Gcp`. Each gains a
check in its preflight class, a read on its cloud seam (`IAwsCloud`, `IGcpCloud`), and an implementation in its SDK
class. Nothing shared changes, and neither does the host, the protocol or `azure`. ADR-0088 records the design.
Feature 0010 R17 and feature 0051 R17 each gain the check, recorded as added after the feature, as feature 0009 R13
records `azure-quota`.

## Compatibility

- **Protocol:** none. A preflight check is a slug, a status and a message, and providers already add checks of their
  own (cogito2 ADR-0329). `aws-quota` and `gcp-quota` are new slugs.
- **Store, command line, exit codes, provider kinds:** none.
- **The `aws` template** (`deploy/aws/supervisor.yaml`) gains two read-only actions in its `Read` statement. A
  deployment updated to this version gets them with the stack update (ADR-0086). One that isn't updated fails
  `aws-permissions` and `aws-quota`, naming what's missing. It doesn't stop the supervisor from working.
- **The `gcp` template:** no change. `roles/compute.instanceAdmin.v1` already carries both permissions.
- **Packages:** `AWSSDK.ServiceQuotas` (nuget.org, the AWS SDK's 4.x line, as the other `AWSSDK.*` packages) is added to
  `Directory.Packages.props` and to the `aws` provider. It is in the `aws` variant's cloud packages only (ADR-0060).

## Requirements

### Functional

- **R1 — `aws-quota`.** Once `aws-identity` passes, and after `aws-sizes`, it checks each environment's listed types.
  A type the region doesn't offer (`AwsSizes.TypeAsync` null) is skipped. Otherwise:
  1. The type's group (R3) gives its quota code. A type in no group is *not checked*.
  2. The quota's value in the region is read from Service Quotas (R2). A quota it doesn't hold is *not checked*.
  3. The group's use in the region is the sum of the vCPUs of the region's instances in that group that are `pending`
     or `running` and not spot. Each instance counts its type's vCPUs, from `DescribeInstanceTypes`. Instances of every
     owner count, because the quota is the account's.
  4. The type has room when the value minus the use is at least its vCPUs.

  A region's quotas and use are read once per check, for all its types. With every checked type having room, it passes:
  *The account's vCPU quotas leave room for one more instance of every type listed.* Where some type was not checked,
  it passes with that sentence and then *{type} in {region} {is|are} in no quota the supervisor knows, and not checked.*
  Where some type has no room, it fails: *The account's vCPU quotas leave no room for {type} in {region} ({vcpu} vCPUs;
  {code}: {used} of {limit} used), …: ask AWS for more (aws service-quotas request-service-quota-increase
  --service-code ec2 --quota-code <code> --desired-value <vCPUs> --region <region>), as deploy/aws/README.md says.*
  Types not checked aren't named in a failure.
- **R2 — Reading a quota's value.** `GetServiceQuota` (service `ec2`, the code, in the region). Where it answers
  `NoSuchResourceException`, `GetAWSDefaultServiceQuota` is tried; where that also answers `NoSuchResourceException`,
  the quota is not held. A value is a whole number of vCPUs (Service Quotas gives a double; it is truncated). Any other
  refusal is a `WorkFailedException` with AWS's message, and the check fails with it.
- **R3 — A type's group.** It is the letters the type's name begins with, before its first digit or `-`, in lower
  case. `inf`, `dl`, `trn`, `hpc` and `vt` are matched whole. Otherwise the first letter decides: `a c d h i m r t z` is
  Standard, `g` is G and VT, `p` is P, `x` is X, `f` is F, and `u` is High Memory. Anything else, `mac` included, is in
  no group. Examples: `m7i.large` and `i4i.large` are Standard, `inf2.xlarge` is Inf, `g6.xlarge` and `gr6.4xlarge` are
  G and VT, `vt1.3xlarge` is G and VT, `u7i-12tb.224xlarge` is High Memory, and `mac2.metal` is none.
- **R4 — `gcp-quota`.** Once `gcp-identity` passes, and after `gcp-sizes`, it checks each environment's listed types.
  A type no zone of the region offers is skipped. For each region it reads the region's quotas (`regions.get`) and,
  once per check, the project's (`projects.get`). A type needs room, as limit minus usage of at least its vCPUs, in:
  its series' quota (`{SERIES}_CPUS`, where the series is the type's name up to its first `-`, upper-cased) if the
  region lists one, otherwise `CPUS`; and in `CPUS_ALL_REGIONS`. GCP's usage and limit are doubles, compared as they
  are. A region without `CPUS` or a project without `CPUS_ALL_REGIONS` leaves that quota unchecked, without a word,
  since every type is held to one of them and GCP always lists both. It passes with *The project's vCPU quotas leave
  room for one more VM of every type listed.* It fails with *The project's vCPU quotas leave no room for {type} in
  {region} ({vcpu} vCPUs; {metric}: {used} of {limit} used), …: ask Google Cloud for more (IAM & Admin → Quotas & System
  Limits in the console, or gcloud beta quotas preferences create), as deploy/gcp/README.md says.*
- **R5 — Permissions.** `AwsPreflight.Probes` gains `servicequotas:GetServiceQuota` and
  `servicequotas:GetAWSDefaultServiceQuota`, each on `*`, untagged. `deploy/aws/supervisor.yaml`'s `Read` statement
  grants both. `GcpPreflight.Needed` gains `compute.regions.get` and `compute.projects.get`.
- **R6 — Order and the identity.** `aws-quota` follows `aws-sizes` and `gcp-quota` follows `gcp-sizes` in each list.
  When the identity check fails, each is reported failed with the same *Not checked: …* message as its neighbours.
- **R7 — The runbooks.** `deploy/aws/README.md` step 4 and `deploy/gcp/README.md` step 3 each end by saying that
  preflight fails `aws-quota` or `gcp-quota` while a listed type has no room, as `deploy/azure/README.md` says of
  `azure-quota`. The GCP step names the metrics (`CPUS`, `{SERIES}_CPUS`, `CPUS_ALL_REGIONS`). Feature 0010 R17 and
  feature 0051 R17 name the new check, recorded as added after the feature.

### Non-functional

- **Reliability.** Each check reads only and is given the provider's 10 seconds. Silence fails it with *AWS (Google
  Cloud) did not answer within 10 seconds.*, and a refusal fails it with the cloud's message. A failed check changes
  nothing else: a deploy is still tried, and fails with the cloud's own refusal if the quota is still short. AWS's reads
  for a region are a handful of calls: one `DescribeInstances` paged, and one or two Service Quotas calls per group
  listed. The types' vCPUs are read from `AwsSizes`' day-long cache, warmed by `aws-sizes` just before. An instance of
  a type the cache doesn't hold (none offered now) counts the vCPUs `DescribeInstances` reports for it
  (`CpuOptions.CoreCount × ThreadsPerCore`).
- **Security.** Reads only. The new actions and permissions are read-only, on `*` for AWS, as the template's
  `ec2:Describe*` already is. No secret is read or written.
- **Observability.** The checks' messages are the record. Each is within cogito2's 500 characters (cogito2
  ADR-0329), and the client shortens a longer one, such as a long list of sizes. The
  supervisor logs nothing more.

## Acceptance Criteria

```gherkin
Feature: aws-quota

  # R1, R3 — Unit
  Scenario: A group whose quota is full fails, naming the type and its quota
    Given eu-west-1 lists m7i.large (2 vCPUs) and g6.xlarge (4 vCPUs)
    And L-1216C47A is 16 with 2 running t3.medium instances (4 vCPUs)
    And L-DB2E81BA is 0
    When preflight runs
    Then aws-quota fails naming "g6.xlarge in eu-west-1 (4 vCPUs; L-DB2E81BA: 0 of 0 used)"
    And it does not name m7i.large
    And it says to run aws service-quotas request-service-quota-increase

  # R1 — Unit
  Scenario: Room for every type passes
    Given eu-west-1 lists m7i.large and L-1216C47A is 16 with 4 vCPUs used
    When preflight runs
    Then aws-quota passes

  # R1 — Unit, edge
  Scenario: Exactly enough room passes
    Given L-1216C47A is 5 with 3 vCPUs used and m7i.large (2 vCPUs) listed
    When preflight runs
    Then aws-quota passes

  # R1 — End to end, manual (Procedure Q): the filter is SdkAwsCloud.RunningAsync's
  Scenario: Stopped and spot instances don't count
    Given L-1216C47A is 5, a stopped m7i.2xlarge and a running spot m7i.2xlarge
    And m7i.large is listed
    When preflight runs
    Then aws-quota passes

  # R1, R3 — Unit, edge
  Scenario: A type in no group passes, named as not checked
    Given eu-west-1 lists mac2.metal and m7i.large, with room for m7i.large
    When preflight runs
    Then aws-quota passes, naming mac2.metal in eu-west-1 as not checked

  # R2 — Unit, edge
  Scenario: A quota with no applied value is read from AWS's default
    Given L-1216C47A has no applied value in eu-west-1 and a default of 5
    And m7i.xlarge (4 vCPUs) is listed, with 2 vCPUs used
    When preflight runs
    Then aws-quota fails naming "L-1216C47A: 2 of 5 used"

  # R2 — Unit, edge
  Scenario: A quota Service Quotas doesn't hold is not checked
    Given Service Quotas holds neither a value nor a default for L-DB2E81BA in eu-west-1
    And g6.xlarge is listed
    When preflight runs
    Then aws-quota passes, naming g6.xlarge in eu-west-1 as not checked

  # R1 — Unit, sad
  Scenario: Service Quotas refuses
    Given Service Quotas answers AccessDenied
    When preflight runs
    Then aws-quota fails with AWS's message

  # R1 — Unit, edge
  Scenario: A type the region doesn't offer is aws-sizes' alone
    Given eu-west-1 lists a type it doesn't offer
    When preflight runs
    Then aws-sizes fails naming it, and aws-quota does not

  # R6 — Unit
  Scenario: No credentials
    Given STS refuses the supervisor's credentials
    When preflight runs
    Then aws-quota fails "Not checked: the supervisor has no AWS credentials (aws-identity)."

  # R5 — Unit
  Scenario: The template grants what aws-permissions asks
    Then deploy/aws/supervisor.yaml names servicequotas:GetServiceQuota and servicequotas:GetAWSDefaultServiceQuota

Feature: aws-quota's groups

  # R3 — Unit
  Scenario Outline: A type's group
    Then <type> is in <group>
    Examples:
      | type               | group       |
      | m7i.large          | Standard    |
      | i4i.large          | Standard    |
      | t3.micro           | Standard    |
      | inf2.xlarge        | Inf         |
      | g6.xlarge          | G and VT    |
      | gr6.4xlarge        | G and VT    |
      | vt1.3xlarge        | G and VT    |
      | p5.48xlarge        | P           |
      | trn1.2xlarge       | Trn         |
      | dl1.24xlarge       | DL          |
      | hpc7g.4xlarge      | HPC         |
      | h1.2xlarge         | Standard    |
      | x2idn.16xlarge     | X           |
      | f2.12xlarge        | F           |
      | u7i-12tb.224xlarge | High Memory |
      | mac2.metal         | none        |

Feature: gcp-quota

  # R4 — Unit
  Scenario: A series' own quota with no room fails
    Given europe-west6 lists n2-standard-2 (2 vCPUs) with N2_CPUS 0 of 0
    When preflight runs
    Then gcp-quota fails naming "n2-standard-2 in europe-west6 (2 vCPUs; N2_CPUS: 0 of 0 used)"

  # R4 — Unit
  Scenario: A series with no quota of its own is held to CPUS
    Given europe-west6 lists n1-standard-4 (4 vCPUs), lists no N1_CPUS, and has CPUS 22 of 24
    When preflight runs
    Then gcp-quota fails naming "CPUS: 22 of 24 used"

  # R4 — Unit, edge
  Scenario: A series' own quota is checked instead of CPUS
    Given e2-standard-2 listed, E2_CPUS 0 of 8, and CPUS 24 of 24
    When preflight runs
    Then gcp-quota passes

  # R4 — Unit
  Scenario: The project's total with no room fails, though the region has room
    Given CPUS_ALL_REGIONS 32 of 32 and e2-standard-2 listed with room in the region
    When preflight runs
    Then gcp-quota fails naming "CPUS_ALL_REGIONS: 32 of 32 used"

  # R4 — Unit
  Scenario: Room everywhere passes
    When preflight runs with room in every quota
    Then gcp-quota passes

  # R4 — Unit, sad
  Scenario: Compute Engine refuses
    Given regions.get answers PERMISSION_DENIED
    When preflight runs
    Then gcp-quota fails with GCP's message, and gcp-permissions names compute.regions.get

  # R6 — Unit
  Scenario: No credentials
    Given the metadata server names no service account
    When preflight runs
    Then gcp-quota fails "Not checked: the supervisor has no Google Cloud credentials (gcp-identity)."
```

## Scope Boundaries

- **Not `azure`.** `azure-quota` stays as it is, including passing without a word over a quota Azure doesn't name.
  Bringing it into line with R1's *not checked* is possible later and isn't asked for.
- **Not a deploy's own check.** The quota is checked at preflight, not before each `provision`. A deploy refused for
  quota still fails with the cloud's message, as today (feature 0010, feature 0051).
- **Not more than one of a size.** Each size is checked for one more instance alone, not the catalogue's sizes together,
  and not a count the platform plans.
- **Not spot, dedicated host or GPU-zone quotas, or GCP's per-GPU and disk quotas.** These are vCPU on-demand quotas
  only. The supervisor makes on-demand instances, and their disks are small.
- **Not asking for more.** The checks say how; they request nothing.
- **Not the CloudWatch metric** (ADR-0088).

## Design

### `aws`

```csharp
// IAwsCloud
// The value of an EC2 quota in the region by its code, from Service Quotas, or AWS's default where the account has none
// of its own; null: Service Quotas holds neither (R2).
Task<double?> QuotaAsync(string region, string code, CancellationToken ct);

// The region's pending and running instances that aren't spot, of every owner: each one's type, and its vCPUs as
// DescribeInstances gives them (R1).
Task<IReadOnlyList<RunningInstance>> RunningAsync(string region, CancellationToken ct);

internal sealed record RunningInstance(string Type, int Vcpu);
```

```csharp
// AwsQuotas.cs: the type-to-group table (R3), static.
internal static class AwsQuotas
{
    internal sealed record Group(string Name, string Code);

    public static readonly Group Standard = new("Standard (A, C, D, H, I, M, R, T, Z)", "L-1216C47A");
    // G and VT L-DB2E81BA, P L-417A185B, X L-7295265B, F L-74FC7D96, Inf L-1945791B, DL L-6E869C2A,
    // Trn L-2C3B7624, HPC L-F7808C92, High Memory L-43DA4232

    // null: in no group the supervisor knows.
    public static Group? Of(string type);
}
```

`AwsPreflight` gains `public const string Quota = "aws-quota";` and `QuotaAsync`. For each environment it reads
`RunningAsync(region)` once and finds each type's group. It sums, per group, the vCPUs from `AwsSizes.TypeAsync`, falling
back to the instance's own. It reads `QuotaAsync(region, code)` once per group listed, and builds R1's message.
`SdkAwsCloud` gains an `AmazonServiceQuotasClient` per region, held as `Ec2(region)` is. `QuotaAsync` catches
`NoSuchResourceException` from `GetServiceQuotaAsync` and tries `GetAWSDefaultServiceQuotaAsync`.
`RunningAsync` calls `DescribeInstancesAsync` with the filter `instance-state-name` = `pending,running`, paged, and
skips `InstanceLifecycle == spot`. Other refusals go through `AskAsync`, so they become a `WorkFailedException`.

### `gcp`

```csharp
// IGcpCloud
// R4: the region's quotas (regions.get), each by its metric, with its usage and limit; none for a region Compute
// Engine doesn't know.
Task<IReadOnlyList<GcpQuota>> RegionQuotasAsync(string region, CancellationToken ct);

// R4: the project's quotas (projects.get), CPUS_ALL_REGIONS among them.
Task<IReadOnlyList<GcpQuota>> ProjectQuotasAsync(CancellationToken ct);

internal sealed record GcpQuota(string Metric, double Usage, double Limit);
```

`GcpPreflight` gains `public const string Quota = "gcp-quota";`, `RegionalQuota = "CPUS"`, `ProjectQuota =
"CPUS_ALL_REGIONS"`, `SeriesOf(type)` (up to the first `-`, upper-cased, plus `_CPUS`) and `QuotaAsync`.
`GoogleGcpCloud` reads `Region.Quotas` from its existing `RegionsClient.Get`, and `Project.Quotas` from a lazily made
`ProjectsClient.Get`, through `Guard`.

### Messages

These are as in R1 and R4. Used and limit are written as whole numbers where they are whole, which GCP's always are for
vCPUs, and to one decimal otherwise.

## Cross-Repository Work

None. A preflight check is a provider's own, and cogito2 shows any slug it is given (`PreflightClientTests` already
carries a provider's own slug).

## Implementation Plan

One session. Each step is test-first, with a commit per bullet group.

1. **`aws` seam and table.** Add `AWSSDK.ServiceQuotas` (`dotnet add package`, CPM) to
   `Cogito.Supervisor.Providers.Aws`. Add `AwsQuotas.cs` (`Group`, the ten groups, `Of`). Add
   `IAwsCloud.QuotaAsync` and `RunningAsync`, and `RunningInstance`. In `SdkAwsCloud`, add `QuotaAsync` (a
   `ServiceQuotas(region)` client cache, and the `NoSuchResourceException` fallback) and `RunningAsync` (paged
   `DescribeInstancesAsync`). In tests, add `FakeAwsCloud` support for both (`Quotas[(region, code)]`, `Running[region]`)
   and `AwsQuotasTests` (R3's table).
2. **`aws-quota`.** Add `AwsPreflight.Quota`, `QuotaAsync`, its place in `RunAsync` and in the identity's *Not
   checked* list, and the two `Probes`. Add the two actions to `deploy/aws/supervisor.yaml`'s `Read` statement.
   Extend `AwsPreflightTests` with R1, R2 and R6's scenarios and the R22 template test's new actions (it already
   checks every probe).
3. **`gcp` seam.** Add `IGcpCloud.RegionQuotasAsync`, `ProjectQuotasAsync` and `GcpQuota`, and implement them in
   `GoogleGcpCloud` (the `RegionsClient` it has, and a `ProjectsClient`). In tests, add `FakeGcpCloud` support.
4. **`gcp-quota`.** Add `GcpPreflight.Quota`, `QuotaAsync`, its place and its *Not checked* entry, and the two
   `Needed` permissions. Extend `GcpPreflightTests` with R4 and R6's scenarios.
5. **Docs.** Update the runbooks' steps (R7); feature 0010 R17 and feature 0051 R17; and each test list that pins
   preflight's slugs.
6. **Verify.** `dotnet build` and `dotnet test` for both providers' test projects, then the build target that checks
   templates (`dotnet run --project build -- templates`, ADR-0086) for `supervisor.yaml`.

## Testing Strategy

| Requirement | Layer | How |
|---|---|---|
| R1, R2, R6 | Unit | `AwsPreflightTests` against `FakeAwsCloud` |
| R3 | Unit | `AwsQuotasTests`, R3's examples |
| R4, R6 | Unit | `GcpPreflightTests` against `FakeGcpCloud` |
| R5 | Unit | `AwsPreflightTests`' R22 template test (every probe's action is in the policy); `GcpPreflight.Needed` is pinned by `gcp-permissions`' tests |
| `SdkAwsCloud.QuotaAsync`, `RunningAsync` (stopped and spot instances not counted); `GoogleGcpCloud`'s two reads | End to end, manual | Procedure Q |
| R7 | Review | the diff |

**Procedure Q (manual, on the next AWS and GCP deployment, or a redeploy of one).**

1. With the catalogue listing a type the account's quota has no room for (on AWS, a `g` type in a new account; on
   GCP, an `n2` type with `N2_CPUS` at 0, or any type with the quota lowered), run preflight from the web app.
   `aws-quota` or `gcp-quota` fails naming the type, the code or metric, and its use.
2. List only types with room. The check passes.
3. On AWS, list `mac2.metal` too, in a region that offers it. `aws-quota` passes and names it as not checked.
4. On AWS, with a stopped instance and a spot instance of the listed type's group in the region, `aws-quota`'s use
   counts neither.

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Run Procedure Q on an AWS deployment | Developer | To do |
| Run Procedure Q on a GCP deployment | Developer | To do |
| Update existing AWS stacks to the new template (the new read actions) at their next upgrade | Operators | With the release |

## Open Questions

- **Whether `roles/compute.instanceAdmin.v1` includes `compute.regions.get` and `compute.projects.get`** was read from
  a summary of Google's role reference, not verbatim. If it doesn't, `gcp-permissions` names the missing permission in
  Procedure Q, and the template grants `roles/compute.viewer` as well. This is deferred to Procedure Q.

## References

- #75, split from #44; ADR-0088.
- Feature 0009 R13 (`azure-quota`), feature 0010 R17 and R22 (`aws`), feature 0051 R17 (`gcp`).
- ADR-0034 (an environment lists its sizes), ADR-0050 (the `aws` group's tag), ADR-0060 (a variant's cloud packages),
  ADR-0069 (a `gcp` project per group), ADR-0086 (a template change applies as an upgrade).
- AWS's *EC2 instance quotas* page (the on-demand quota codes); Google's Compute Engine IAM roles reference.

## Definition of Ready

| Item | |
|---|---|
| Narrative | Met |
| Independent | Met: needs nothing of cogito2, which shows any provider's check; builds on features 0010 and 0051 and `azure-quota` (#44, on `wip`) |
| Single session | Met: six steps (*Implementation Plan*), the developer agreed its shape |
| Negotiable | Met: the outcome is in the requirements; the type-to-group table and the messages' wording are means |
| Testable | Met: unit tests per provider against their fakes, and Procedure Q for the SDK calls |
| Gherkin scenarios | Met: happy, sad and edge for R1–R6; R7 is documentation, checked in review |
| Acceptance signals | Met |
| Test layers named | Met: *Testing Strategy* |
| Out of scope listed | Met: `azure`, a deploy's own check, several of a size, spot, host, GPU and disk quotas, requesting more, CloudWatch |
| Design committed | Met: the seams, records, `AwsQuotas` and the checks in *Design* |
| Cross-repository work named | Met: none |
| Compatibility surfaces | Met: no protocol, store, command line or kind change; the `aws` template gains two read actions applied at the stack's update; `AWSSDK.ServiceQuotas` added (*Compatibility*) |
| Nothing unpublishable | Met: AWS's public quota codes and Google's public role names only |
| No private dependency | Met: `AWSSDK.ServiceQuotas` is on nuget.org |
| ADRs | Met: ADR-0088 |
| Secrets | Met: reads quotas and instances only; no secret read or written |
| Access | Met: read-only actions and permissions, tested by `aws-permissions` and `gcp-permissions`; a refusal fails the check with the cloud's message |
| Observability | Met: the checks' messages, within cogito2 ADR-0329's 500 characters |
| Failure modes | Met: silence or a refusal fails the check alone and changes nothing; a deploy still fails with the cloud's own refusal |
| Non-development tasks | Met: Procedure Q on AWS and GCP, owned by the developer; stacks updated at their next upgrade |
| Open questions | Deferred: whether `roles/compute.instanceAdmin.v1` covers the two GCP permissions, settled by Procedure Q, with `roles/compute.viewer` as the fix |
