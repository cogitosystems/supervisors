# ADR-0065: A location is an app-specific id under one published UUID: systemd's on a machine, an HMAC of the scope in a cloud

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-09 |
| Issue         | #48        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

ADR-0064 names an environment by a location its supervisor derives: on a machine, the OS installation's id; in a
cloud, the scope the supervisor acts in. The raw ids should not leave the supervisor (a machine id is meant to be kept
private, and a subscription or account id is the owner's), the result must be the same every time it is derived, by
every supervisor of the environment, and the platform accepts 32 lower-case hexadecimal digits.

## Decision

- **One constant, published here, is the context of every location**: `63a1b00a-387e-49ad-8f61-bc9fe700976f`
  (`Locations.Context` in `Cogito.Supervisor.Providers`, and in `protocol/catalogue-and-preflight.md`). It never
  changes: a new one moves every environment.
- **On a machine (`local`)** the location is systemd's app-specific machine id under that context, exactly as
  `systemd-id128 machine-id --app-specific=63a1b00a387e49ad8f61bc9fe700976f` prints it: HMAC-SHA256 keyed by the 16
  bytes of `/etc/machine-id` over the context's 16 bytes, the first 16 bytes kept and shaped as a version 4 UUID.
  Read on Linux only, where `local`'s harnesses run; a machine without a readable, non-empty `/etc/machine-id` cannot
  run `local` and exits saying so (exit 2, as a bad configuration).
- **In a cloud** the location is HMAC-SHA256 keyed by the context's 16 bytes over the UTF-8 of the scope, written
  `<kind>/<part>/…/<region>` in lower case (`azure/<subscription>/<resource group>/<region>`,
  `aws/<account>/<group>/<region>`), the first 16 bytes kept and shaped the same way.
- **A provider whose cloud has no id for its scope** writes a marker there, a label or tag holding a UUID it made when
  it found none, and every supervisor with access reads the same one; its location is derived from the marker as from
  any id. None of this repository's providers needs one; the shape is here for a fork's (Hetzner's is
  cogito2's to settle).
- **Formatted** as 32 lower-case hexadecimal digits, no hyphens.

## Consequences

- An operator can check what a `local` supervisor reports with one systemd command, and a gateway on the same machine
  could derive the same location later without asking.
- A location cannot be turned back into a machine id or an account; anyone holding both can confirm a guess, which a
  location is not meant to resist.
- A cloned image that kept its `/etc/machine-id` reports another machine's location and is refused `machine-taken`;
  `local`'s log says to regenerate the machine id (ADR-0064's consequences, cogitosystems/cogito2#299).
- A fork's machine-bound kind on Windows or macOS derives its own (`MachineGuid`, `IOPlatformUUID`) under the same
  context; nothing here reads them.

## Alternatives Considered

- **A context of each supervisor's own**, kept in its store: a reinstalled supervisor would report a new location and
  lose its environment, which ADR-0064 sets out to keep.
- **A plain SHA-256 of the id**, without a context: unlike systemd's convention, and anyone who knows a machine id
  computes its location.
- **Reading Windows's and macOS's ids too**: `local` runs harnesses only under systemd, so it would be code no
  supervisor here runs (Principle 8).
