# ADR-0064: An environment is named by a location its supervisor derives from where it acts; a cloud's region stays configured

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-09 |
| Issue         | #48        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

The platform identifies an environment by `(account, kind, key)`, and the key is a label the supervisor's configuration
declares (`Catalogue:Environment`, `default` unless set; `Catalogue:Environments[].Key`). Nothing ties the label to a
place, so a supervisor on the wrong machine, or with credentials for another scope, joins an environment whose machines
it cannot reach (cogitosystems/cogito2#299). The platform is to identify an environment by `(account, kind, location)`
instead, a location the supervisor reports and never shows.

On a cloud kind the key is more than a label: it is the region. `aws` and `azure` call their clouds in it, preflight it
as a region's name, and write it into what they make (`cogito-environment=<region>`, the network names and tags). And a
cloud supervisor's reach is narrower than its account: `azure` acts in one resource group (ADR-0031), `aws` only on what
carries its group's tag (ADR-0050).

## Decision

- **Every environment in the catalogue carries a `location`**, 32 lower-case hexadecimal digits, derived by its
  supervisor and never configured. **`key` leaves the protocol**: the catalogue, a work assignment, a machine
  assignment, a machine report and a machine work report name an environment by its `location`. **The property is
  renamed `location` everywhere** (a work assignment's `environment` is its `location`; a machine message carries
  exactly one of `location` and `harness`), so a peer of another version fails on a missing property rather than read a
  location as a key.
- **A location is the scope the supervisor acts in**, the narrowest one its provider is confined to, never its
  credentials, so rotating a secret keeps it:
  - `local` (machine-bound): the OS installation's machine id, app-specific to us (ADR-0065).
  - `azure`: the subscription, the resource group and the region.
  - `aws`: the account (from `GetCallerIdentity`), the group and the region.
  - a provider whose cloud exposes no id for its scope writes a marker there and reads it back (ADR-0065).
- **A cloud's region stays configured, as `Catalogue:Environments[].Region`**, replacing `Key`. The provider keeps each
  environment's location and region together and turns a location it is given back into its region; one it does not
  declare is a failed action, as an unknown key is today. What a provider writes into its cloud keeps the region and
  does not change.
- **One location is one environment.** A supervisor declares a location at most once; a machine-bound one declares
  exactly one. `Catalogue:Environment` goes: a machine-bound supervisor has no `Catalogue` settings
  (its owner names the environment in the web app), and a cloud one configures only its regions and what is shown.

## Consequences

- A `local` supervisor on another machine, or a cloud supervisor of another group or resource group, reports another
  location and makes another environment; it can no longer take over one it cannot reach.
- A replacement machine is a new environment (its harnesses went with the old one); a reinstalled supervisor on the
  same OS installation finds its environment again without being told a key.
- Two supervisors of one group in one region, as ADR-0050 and ADR-0031 intend for sharing an environment, report one
  location and share it.
- Every supervisor's configuration changes (`Key` to `Region`, `Environment` removed), and the protocol takes a
  required field and removes one within version 1 (ADR-0066).
- cogito2 matches environments by location, keeps the location from its users, and re-keys a legacy environment on
  first contact (cogitosystems/cogito2#299).

## Alternatives Considered

- **The scope is the account or subscription alone**, as the issue first worded it. Two groups or resource groups in one
  account would join one environment, and one supervisor would be given work for machines it cannot see: the failure
  this sets out to end.
- **`key` stays on the wire beside `location`**, as a cloud's region. Fewer messages change, but the platform keeps a
  second identifier it must not rely on, and the region is the supervisor's business.
- **The messages keep the property `environment`**, holding the location: fewer renames, but its meaning changes
  silently, and a cloud supervisor of `1.8` would take a location for a region.
- **The region is derived** rather than configured. Nothing in an account says which regions its owner wants to run
  harnesses in.
