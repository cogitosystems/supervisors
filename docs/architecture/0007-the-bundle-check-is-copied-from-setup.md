# ADR-0007: The bundle check is copied in from Setup

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #1         |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A harness bundle is checked before anything in it runs: its files against `SHA256SUMS`, and that file's signature
against the bundle keys compiled into Setup (cogito2 ADR-0282). The code lives in Setup
(`Cogito2.Gateway.Setup/Bundles`), tied to Setup's `IHostCommands` and `SetupException`. Setup keeps its own
(ADR-0005). Two things here need a check of their own:

- **The launcher bootstrap** (#4 D6, epic notes E5): if `supervisor.sh install` takes Setup from a release's bundle
  and places it as the root launcher, it does so before any Setup has verified that bundle.
- **`debug`**, in Cogito's private host (a fork, ADR-0006), runs bundles without Setup (cogitosystems/cogito2#257).

## Decision

- **A library of its own, `Cogito.Supervisor.Bundles`**, copied from Setup's `Bundles/` with its origin (the cogito2
  commit) recorded: the bundle keys' public halves, the signature check, the checksums, and the manifest reader
  (`BundleLayout`).
- **Free of Setup's host abstraction.** It reads files through `System.IO` and refuses with a `BundleException` of its
  own. Setup's `Staging` (moving a verified bundle into place) stays behind: placing files is the caller's business.
- **Keys are public halves only**, compiled in as Setup has them. Anything about where the private half is held is
  left out of the copy.
- Its tests come with it, with test keys made for the tests.

## Consequences

- #7's bootstrap, and `debug` in a fork, verify a bundle exactly as Setup does.
- **A third copy of the trust root.** Setup (cogito2), and this library, each compile in the bundle keys. A key added
  or retired (cogito2 ADR-0282's rotation) has to reach both, or a bundle signed with a new key is refused here. The
  rotation procedure in cogito2 must name this repository.
- It's unused in this repository until #7.

## Alternatives Considered

- **Leave it to #7**, sized to the bootstrap — nothing unused lands, but #1's scope (kept as written) drops an item.
- **Leave it out of this repository** — the private host copies it for `debug`, but the bootstrap would place an
  unverified program as root.
