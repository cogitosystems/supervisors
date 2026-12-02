# ADR-0004: The secret store is copied in from `Cogito.Extensions.Secrets`

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #1         |
| Supersedes    | —          |
| Superseded by | —          |

## Context

After #4, the only private dependency left is `Cogito.Extensions.Secrets`, from Cogito's private feed. It holds the
supervisor's `secrets.dat`: its identity key and saved connection, four entries. The file's format is a compatibility
surface (Principle 2): a supervisor that has connected must still open its store. The epic said no
`cogitosystems/extensions` project becomes public, and #4 brought nothing from `extensions` into this repository.

## Decision

- **The store's source is copied in** from `cogitosystems/extensions` (`src/Cogito.Extensions.Secrets`: the store, its
  interface, its exception and its JSON context, with its tests), and becomes public with this repository under MIT.
  The owner has decided that this library, alone of `extensions`, may be public. The rest of `extensions` stays
  private.
- **The format is unchanged**: version `0x01`, AES-256-GCM, the version byte as associated data, a JSON map, `0600`,
  writes through a sibling `.tmp`, and a single writer through a sibling `.lock`.
- **The copy records its origin**: the `extensions` commit it was taken from, in the file headers and the commit
  message.
- **Compatibility is pinned by a fixture**: a `secrets.dat` and its key, written by the package at that commit and
  committed as test data. A test opens it and reads its entries.
- **The package reference and the private feed are removed** (the `cogitosystems` source in `NuGet.config`, CI's feed
  credentials, and the entry on `standalone`'s allow-list).

## Consequences

- No private package or feed is needed to build. #13's gate on dependencies is met.
- **Two copies drift.** `extensions` keeps its package for cogito2's gateway, and a fix made in one is not made in the
  other. The recorded commit says what to compare against; the fixture catches a format change made here. A format
  change made in `extensions` is caught by nothing here, so a change to either copy's format needs an ADR in both
  repositories.
- This relaxes the epic's "the `extensions` projects stay private" for this one library, and the "no private code
  copied in" rule of this repository's methodology. Both are updated to name it as the exception.

## Alternatives Considered

- **Write the same format afresh** — the same result, without the code's history of hardening (cogito2 ADR-0011 to
  ADR-0013) and with new bugs to find. Copying is the safer path to the same format.
- **A new format, with a one-time migration** — the migration needs a reader of the old format anyway, and the format
  has no known fault.
- **No file store, the identity held by the key source** — key sources can't be written by the unprivileged supervisor
  when it makes its identity at first connect, so the identity would be plaintext at rest (against Principle 1), or be
  made at install, which changes enrolment.
