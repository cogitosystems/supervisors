# ADR-0040: A supervisor on a machine without a TPM installs as a weak host, connected at install as a gateway is

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-05 |
| Issue         | #25        |
| Supersedes    | —          |
| Superseded by | ADR-0045, in part: the choice of key source by the machine |

## Context

`supervisor.sh install` always seals a key it makes with `systemd-creds` and writes `--key-source systemd` into the
unit (cogito2 ADR-0264). Without a TPM the seal is a secret on the same disk: whoever has the disk has the key for good.
The key source `cogito2` (cogito2 ADR-0266, ADR-0276) is built: the platform holds every supervisor's store key and
releases it at every start, so disabling the supervisor refuses its next start. Only a person running the supervisor
by hand can use it.

The gateway already installs this way (cogito2 ADR-0271, ADR-0279): Setup's `install` runs the gateway's `connect`,
which with `cogito2` makes the identity, enrols, is released the key once, writes `identity.json`, creates the store
and exits with the beat's codes; the unit loads no credential and restarts on exit 2. This follows it.

## Decision

- **The machine decides the key source; `--key-source` overrides it.** `install` runs `systemd-creds has-tpm2` (as
  ADR-0039 has it do before sealing). Where it fails, the supervisor is a weak host, `cogito2`; where it succeeds,
  `systemd`, as today. `install --key-source systemd|cogito2` chooses either way. The unit always names the source, so
  a supervisor never guesses one (cogito2 ADR-0263).
- **With `cogito2`, `install` connects the supervisor as the gateway's `connect` does**, in process, as root, after the
  connection key is taken and before anything else is made:
  - `ReleasedStoreKey.Read(data)` with the given key: a new identity, enrolment, the store key released, and
    `identity.json` (`0600`) written; the key is used once to open or create `secrets.dat` and zeroed.
  - A refusal or an unreachable platform ends `install` with the release's exit code (2 unreachable, 3 refused until
    allowed, 4 wrong kind, 5 deleted) and its message, before a user, unit or rule is made.
  - `--store-key -` is refused with `cogito2`: the platform's key is the store's.
- **The unit** (`SystemdUnit.Render` takes the source): `--key-source cogito2`, no `LoadCredentialEncrypted=`, and
  `RestartPreventExitStatus=3 4 5`, so a weak host that couldn't reach the platform at boot is started again. No
  `--key-protection` (ADR-0039 is `systemd`'s); `cogito2` reports `platform` itself (ADR-0038).
- **The installer's preflight** runs `check --key-source cogito2` as the service's user, with no credential.
- **The closing message states the trade-off**: the key is released by Cogito² at every start and disabling the
  supervisor stops it; its identity key is in `identity.json`, protected only by the file's permissions; it can't
  start while the platform is unreachable, and is started again until it can; to seal it instead, install with
  `--key-source systemd`.
- **`uninstall`** is unchanged in what it removes (there is no credential to delete). With its data folder kept, it
  says that the folder opens again only with a connection key for the same supervisor.
- **The default differs from Setup's**, which is `cogito2` on every machine (cogito2 ADR-0279): a supervisor seals
  where it can, as cogito2 ADR-0276 says, and a gateway's sealing key is the platform's while a supervisor's is its own.

## Consequences

- The one-line installer on a machine without a TPM gives a supervisor that can be cut off, with no option to know
  about. A machine that must start offline passes `--key-source systemd`.
- `install` on such a machine needs the platform reachable; it already needs the network to download.
- A new compatibility surface: `install --key-source`. The unit a supervisor runs from changes only for new installs.
- The identity key in `identity.json` is the recorded exception to Principle 1 (cogito2 ADR-0266), now reached by the
  installer's default on machines without a TPM.

## Alternatives Considered

- **Opt in only** (`install --key-source cogito2`) — no new default, but the one-line installer's result stays as weak
  as its disk unless someone knows to ask.
- **Ask where there is no TPM** — the person chooses knowing the trade-off, but an unattended install still needs a
  default.
- **`cogito2` on every machine, as Setup** — one rule for both installers, but a machine with a TPM would keep its
  identity in plaintext by default, weaker than today.
- **`identity.json` written unconnected**, enrolled at first start — installs offline, but a wrong key is found only in
  the journal, and it breaks `IdentityFile`'s rule that the file names an identity the platform has released to.
- **A one-shot credential carrying the connection key to the first start** — a token on disk until then, and a second
  thing to clean up.
- **A separate `connect` verb, as the gateway's** — the gateway needs one because Setup is another program; the
  supervisor's `install` is already the supervisor's own program.
