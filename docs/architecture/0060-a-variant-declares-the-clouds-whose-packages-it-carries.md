# ADR-0060: A variant declares the clouds whose packages it carries

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-06 |
| Issue         | #38        |
| Supersedes    | ADR-0055 in part (a cloud's packages belonging to the variant of that cloud's name) |
| Superseded by | —          |

## Context

ADR-0055 split the clouds' code out of the host: each variant carries only its own cloud's SDK, and a registration
names the stores its variant opens, "a fork's provider names its own". The build enforces the split in
`build/CloudSdks.cs`, which gives each cloud's packages (`Azure.*`, `AWSSDK.*`) to the variant **of that cloud's name**
(`azure`, `aws`) and fails `archive`, `smoke` and `image` for any other variant carrying them. So a fork's variant that
opens `keyvault`, or reads a cloud's secrets of its own, can't be built without editing `build/`, which ADR-0024
promises a fork never does.

## Decision

- **A variant's project declares the clouds whose packages it carries**: `<SupervisorClouds>azure</SupervisorClouds>`,
  a `;`-separated list of cloud names, beside `<SupervisorVariant>` (ADR-0024). Declaring none means carrying none.
  There is no default from the variant's name: `azure` declares `azure`, `aws` declares `aws`, and `local` declares
  nothing.
- **MSBuild checks its form and writes it.** `Directory.Build.targets` fails the build (`SV0005`) when
  `SupervisorClouds` is on a project without `SupervisorVariant`, or an entry isn't lower-case letters and digits in words
  joined by `-`. It adds `"clouds": [ … ]` to `artifacts/variants/<project>.json`, each name once, in order.
- **The build program knows the clouds.** `CloudSdks.Clouds` names each cloud and the prefix of its packages:
  `azure` (`Azure.`) and `aws` (`AWSSDK.`). `Variants.Read` refuses a variant that declares a cloud not on that list,
  naming the clouds it knows. So every target that lists variants refuses it, not only `archive`.
- **`CloudSdks.Check` allows a variant the clouds it declares**, and fails on any restored package of a known cloud it
  doesn't declare, naming the packages and the property to add.

## Consequences

- A fork's variant that carries Azure or AWS packages declares it in its own project, and nothing in `build/` changes.
- The rule ADR-0055 meant still holds for this repository: `local` declares none, `azure` only `azure`, `aws` only
  `aws`. Declaring a cloud is now visible in the project that carries it, where a reviewer sees it.
- A variant can no longer carry its cloud by being named after it. `azure` and `aws` gain one line each.
- A cloud the build doesn't know (a fork using another cloud's SDK) isn't checked at all, as today: such a fork declares
  nothing for it. Teaching the build a third cloud is an edit to `CloudSdks.Clouds`, here, by a decision of its own.
- The declaration is part of `artifacts/variants/<project>.json`, which only the build program reads: no compatibility
  surface changes.

## Alternatives Considered

- **Declared, defaulting to the variant's name** (as the issue proposed). `azure` and `aws` don't change, but there are
  two ways to reach the answer, a rule and an exception based on the name, and the coupling to the name that caused this
  problem stays.
- **Inferred from project references** (a variant referencing `Cogito.Supervisor.Secrets.Azure` may carry Azure).
  Nothing to declare, but a fork using a cloud's SDK directly still fails, and the check would allow whatever is
  referenced, which is what it guards against.
- **The cloud list checked in MSBuild.** The refusal comes a step earlier, but the clouds would then be listed in
  `Directory.Build.targets` as well as `build/CloudSdks.cs`, two places to keep in step.
- **Removing the check.** Simplest, but nothing would stop `local` carrying a cloud's SDK again.
