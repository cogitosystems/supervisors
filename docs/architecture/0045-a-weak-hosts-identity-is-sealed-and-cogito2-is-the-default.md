# ADR-0045: A weak host's identity is sealed with `systemd-creds`, and `cogito2` is `install`'s default on every machine

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #30        |
| Supersedes    | ADR-0040's choice of key source by the machine |
| Superseded by | —          |

## Context

A weak host (key source `cogito2`, cogito2 ADR-0266, ADR-0276) is released its store key at every start, so disabling
it cuts off a stolen machine; but its identity, which asks for the key, sits in `<data>/identity.json`, protected only
by the file's permissions, so a copied disk can ask until the supervisor is disabled. A sealing host (`systemd`) is the
reverse: a copied disk opens nothing, but a whole stolen machine unseals its key at boot and can't be cut off. ADR-0040
therefore chose by the machine: `systemd` with a TPM, `cogito2` without. Setup chooses `cogito2` everywhere for
gateways (cogito2 ADR-0279). The gateway's side of this change is cogitosystems/cogito2#279, which adopts this shape.

## Decision

- **`install` seals a weak host's identity, never writing it in the clear.** It connects the supervisor as ADR-0040's
  `ConnectWeakHost` does, but `ReleasedStoreKey` hands the accepted connection and identity to the installer instead of
  writing `identity.json` (a deleted file's blocks can be read back from a copied disk). It seals their content with `systemd-creds encrypt --with-key=host+tpm2` where `has-tpm2`
  succeeds and `--with-key=host` where it doesn't, `--name=identity`, the content on standard input, to
  `/etc/credstore.encrypted/cogito-<name>-identity` (root, `0600`). Without a TPM this
  gains nothing against a copied disk (the host secret is on it), and is done anyway: one shape of weak host.
- **The unit loads it**: `LoadCredentialEncrypted=identity:/etc/credstore.encrypted/cogito-<name>-identity`, and the
  installer's preflight passes the same property.
- **`IdentityFile.Read` reads `$CREDENTIALS_DIRECTORY/identity` first**, the same JSON, then `identity.json`. A
  supervisor run by hand, with no credential, is unchanged.
- **A new connection key at start is refused while the identity is sealed**: `--key` (or `Connection:InitialKey`)
  with an identity read from the credential stops the start (exit 2), saying to reinstall with the new key. The process
  can't seal, and a plaintext identity beside a sealed one would undo this.
- **`cogito2` is `install`'s default on every machine.** `--key-source systemd` remains, for a machine that must start
  while the platform is unreachable. This supersedes ADR-0040's choice by the machine; the rest of ADR-0040 stands.
- **`uninstall` removes the identity's credential** with the unit. Its kept data folder then holds no identity: it
  opens again only through a new install with a connection key for the same supervisor, as ADR-0040 already says.
- **What is reported is unchanged**: `key_source: cogito2`, `key_protection: platform` (ADR-0038). It describes the
  store key, which is still the platform's.
- **Installed weak hosts** keep `identity.json` until reinstalled (Principle 8).

## Consequences

- On a machine with a TPM, a copied disk gives nothing, and a stolen machine is cut off once the supervisor is disabled.
- No supervisor installed by `install` keeps an identity in plaintext; `identity.json` remains only for runs by hand.
- A new install can't start while the platform is unreachable, unless installed with `--key-source systemd`.
- The two installers follow one rule, once cogitosystems/cogito2#279 adopts this.
- A supervisor whose connection key is reissued is reinstalled, not given `--key` at start.

## Alternatives Considered

- **Seal only with a TPM**, keeping `identity.json` without one — honest about host-only sealing, but two shapes of
  weak host, two units and two read paths.
- **Keep the choice by machine** — a TPM machine keeps starting offline, but isn't cut off when stolen whole, and the
  installers keep differing.
- **Accept `--key` at start and write `identity.json`** — keeps a way to rekey by hand, but puts a plaintext identity
  beside the sealed one, or shadows it.
- **Report the identity's sealing** (a new `key_protection` value, or a field) — more for the owner to see, but it
  describes the identity, not the store key, and nothing on the platform would act on it.
- **Follow cogitosystems/cogito2#279** — one design made where the gateway is, but this would wait for a refinement not
  yet begun.
