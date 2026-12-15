# ADR-0088: aws and gcp check their vCPU quotas as azure does, and name a size they can't check

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-15 |
| Issue         | #75        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A new AWS account or GCP project has little vCPU quota, and sometimes none. Every on-demand vCPU quota of EC2's but
the standard families' (5 vCPUs) starts at 0. An instance or VM that doesn't fit is refused when it is made
(`VcpuLimitExceeded`, `QUOTA_EXCEEDED`), so the operator finds out at the first harness's deploy. `azure-quota` (#44)
checks for room at preflight, before anything is made: one more VM of each listed size, under its family's quota and
the region's total.

GCP gives each quota with its use: a region's in `regions.get` (`CPUS`, and a series' own such as `N2_CPUS`) and the
project's in `projects.get` (`CPUS_ALL_REGIONS`). AWS doesn't. Service Quotas gives the limit, but the use is in
CloudWatch's `AWS/Usage`, which lags and has no data point in a new account. The other source of the use is the
region's own instances, which the template already allows the supervisor to describe.

## Decision

- **`aws-quota` and `gcp-quota` join each provider's preflight**, after its `-sizes` check. Each works as
  `azure-quota` does. Each listed size is checked alone, for room for one more. A size the region doesn't offer is
  skipped, because `-sizes` reports it. A size with no room fails the check, naming the size, its region, its vCPUs
  and the quota's use, and saying how to ask for more. Each check reads only and is given the shared 10 seconds.
- **`aws-quota`'s limit comes from Service Quotas** (`GetServiceQuota`, or `GetAWSDefaultServiceQuota` where the
  account has no value of its own). The quota code is the one for the type's group: Standard, G and VT, P, X, F, Inf,
  DL, Trn, HPC or High Memory. The group is found from the type's name.
- **`aws-quota`'s use is summed from `DescribeInstances`.** It counts the region's pending and running instances
  that aren't spot, of every owner in the account, because the quota is the account's. Each counts its type's vCPUs,
  in its type's group. Reading what the group doesn't own changes nothing (Principle 6).
- **`gcp-quota` holds a size to its series' own quota where the region has one, otherwise to `CPUS`, and always to
  `CPUS_ALL_REGIONS`.** The series is the type's name up to its first `-`, so `n2` checks `N2_CPUS`.
- **A size whose quota can't be read is passed and named as not checked.** This covers an AWS type in no known group
  (Mac, or a family AWS adds later), and a quota Service Quotas doesn't hold. The check's message says so, as
  `aws-sizes` names a type with no NitroTPM. A size with no room still fails.
- **The read permissions are tested at preflight.** `aws-permissions` gains `servicequotas:GetServiceQuota` and
  `servicequotas:GetAWSDefaultServiceQuota`, and the template's policy grants both. `gcp-permissions` gains
  `compute.regions.get` and `compute.projects.get`, which `roles/compute.instanceAdmin.v1` includes.

## Consequences

- An operator sees at start that a quota leaves no room, and which quota code or metric to raise, before a harness is
  made.
- `aws` takes `AWSSDK.ServiceQuotas` from nuget.org. An existing deployment's role lacks the two new actions until
  its stack is updated, and both `aws-permissions` and `aws-quota` fail until then and name what's missing.
- The type-to-group table is held in code. A family AWS adds later passes, named as not checked, until the table
  learns it.
- The check is a snapshot. A harness made by another supervisor of the account between preflight and a deploy can
  still use up the room, and the deploy then fails with AWS's or GCP's message, as it does today.

## Alternatives Considered

- **CloudWatch's `AWS/Usage` for AWS's use**: this is the number AWS counts, but it lags by minutes and has no data
  point in a new account, which is the case the check is for. It also needs `AWSSDK.CloudWatch` and a second action.
- **The limits alone**: this catches a quota of 0, but not a quota that is full.
- **Warning on a size that can't be checked**: this is more visible, but it raises an alarm over what may well be
  fine. **Passing without a word, as `azure-quota` does**: then the message "room for every size listed" would be
  false.
