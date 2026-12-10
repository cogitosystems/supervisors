# ADR-0074: A bare token connects to the variant's configured platform, and an address a key names always wins

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-10 |
| Issue         | #59        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

cogito2 ADR-0572 (cogitosystems/cogito2#312) makes a supervisor's id a function of its enrolment token, so a connection
key may be the token alone (`c2s_…`), meaning "the supervisor's default platform". Something in the supervisor has to
name that platform. The epic decided (#11, E11) that nothing in a supervisor's code names a platform host: the key
carries the address, so a staging key reaches staging.

A supervisor already has `Connection:PlatformBaseUrl`, empty in every variant's `appsettings.json` and set by no deploy
template. Today, when it is set, it overrides the address in the key. Only tests use it that way.

A key is read in six places (the host's `--key`, `Connection:InitialKey`, the console, `ApplyKey`, the key source
`cogito2`, and `local`'s `install`), and `install` runs before any configuration is read.

## Decision

- **`Connection:PlatformBaseUrl` is the address for a key that names none.** A bare `c2s_` token resolves to that
  address, the id derived from the token (protocol `1.11`), and the token. With no address configured, a bare token is
  refused, and the refusal says why.
- **An address a key names always wins.** A JSON key's `url`, and the address of a connection already saved, are used
  whatever `PlatformBaseUrl` says. The setting no longer overrides a key.
- **Each official variant's `appsettings.json` sets it** to `https://api.cogito2.ai/`. It is configuration, not code: a
  fork's variant names its own platform in its own `appsettings.json`, and `Connection__PlatformBaseUrl` changes it
  without a rebuild.
- **A key is resolved once, where it is read,** to the same `ConnectionKey(url, id, token)` as today. What is saved
  (`SavedConnection`, a weak host's `IdentityFile`) is unchanged and always carries the address and id.
  `ConnectionKey.TryParse` takes the address to resolve a bare token to, and every reader passes it. `local`'s
  `Program.cs` reads its configuration before `install` so that the installer can do the same.

## Consequences

- A supervisor holding a connection can't be redirected by configuration; it is given a new key. `check` with no
  connection held still uses the setting.
- The official address is one value in two places: this repository's `appsettings.json` files, and the platform's
  `Server:Supervisors:DefaultAddress` (cogito2 ADR-0572). The platform issues a bare token only when its own address
  is that one, so a mismatch costs a longer key, never a supervisor sent elsewhere.
- A fork that leaves the setting empty refuses bare tokens, and its owners paste JSON keys, as today.

## Alternatives Considered

- **A separate `Connection:DefaultPlatformUrl`, keeping the override** (as #59 first proposed). Two settings holding
  the same value in every official build.
- **Reuse `PlatformBaseUrl` and keep the override.** The official setting would send every JSON key, staging's
  included, to production.
- **An address compiled in** (an MSBuild property read as assembly metadata). Nothing would need passing around, but it
  could not be changed without a rebuild, and it puts a host into code, against E11.
- **A key whose address stays unresolved until the options are settled.** Every consumer of `ConnectionKey` would
  change, to save one parameter.
