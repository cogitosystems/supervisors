# ADR-0090: A supervisor reports its `Deployment` setting whole, and its deployment sets it

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-15 |
| Issue         | #79        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

cogito2's supervisor wizard asks where a supervisor is deployed each time it upgrades or removes one. The platform
accepts a `deployment` in the host report, a flat map of short strings it keeps and answers without reading
(cogito2 ADR-0609, cogitosystems/cogito2#326), and the web app prefills from the keys of the kinds it knows. The keys
are this repository's protocol (`1.13`).

A supervisor's container knows only part of where it is deployed (feature 0079, *Grounding*): a template's own
coordinates (its resource group, its stack, its settings parameter, its region) are the template's, and `local`'s unit
is the installer's. Whatever reports them, the deployment has to tell the supervisor most of them.

## Decision

1. **The host reports the configuration section `Deployment` as `deployment`**: each child key as written, its value
   trimmed, empty values left out. No provider takes part, and the host knows no kind's keys.
2. **The deployment sets it**, as single values a runtime sets (`Deployment__project`, …), beside `Connection__Name`:
   each cloud template the keys of its kind (protocol, *enrolment and presence*), and `local`'s installer
   `Deployment__unit` in the unit it writes. A key the deployment can't know is left out.
3. **It reports it as it is.** Nothing checks a value against its kind: the platform keeps it unread, and the web app
   uses a value only where it passes the rule of the field it fills (cogito2 ADR-0609).
4. **A key that breaks the protocol's rules is left out, and the rest reported.** The platform drops a `deployment`
   whole when any key or value breaks them, so the supervisor never sends one that does: a key that isn't
   `^[a-z0-9]+(_[a-z0-9]+)*$` of at most 32 characters, a value over 256 characters, or a section rather than a value is
   left out, with a Warning at start naming the key and the rule, never the value; with more than 16 keys left, none is
   reported, with a Warning. It never stops a supervisor: nothing relies on the deployment, and a valid deployment
   can break a rule (an AWS settings parameter's name may be 2048 characters).

## Consequences

- A new key, or a fork's kind, is a template change and a web app change: no code here, and none on the platform.
- A setting written by hand (a settings file, `docker run -e`) is reported as written, so a supervisor can report
  coordinates that are wrong. Nothing relies on them; the wizard shows each before any command.
- `Deployment` is an ordinary configuration section, so a supervisor run by hand (`deploy/container`, a fork's own) can
  set it in its settings file. The templates set it in the environment because their values are the deployment's own
  (`resourceGroup().name`, `AWS::StackName`), not the owner's settings: `aws` copies its settings file from the owner's
  parameter as it is, `local`'s is the release's own file, and Azure keeps its settings across redeploys (ADR-0085),
  which would keep derived values among the owner's.
- A deployment made before `1.13` reports nothing until it is deployed again (the wizard's upgrade does), and the wizard
  keeps its guesses until then.

## Alternatives Considered

- **Each provider answers its own** (`ProviderRegistration.Deployment(IConfiguration)`): typed and checked per kind,
  but a setting per key per kind, some duplicating settings that exist (`Gcp:Project`), and a fork writes code to
  report.
- **The deployment in the settings file**: the templates would merge derived values into the owner's settings, which
  `aws` (a parameter copied byte for byte) and `local` (the release's file) can't, and Azure would keep them as the
  owner's.
- **A `Deployment` that breaks a rule stops the supervisor** (exit `2`, as a bad `Catalogue` does): it stops a
  supervisor over something nothing relies on, and a valid AWS deployment with a long parameter name would never start.
- **Any break drops the whole `deployment`**, as the platform does: one long value would lose every key.
- **Discovered from the cloud at start** (metadata servers, ARM, CloudFormation's tags): no template change, but more
  rights and calls and a failure mode per cloud, and an AWS settings parameter or a `local` unit can't be discovered.
