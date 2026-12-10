# Feature 0059: A connection key may be a token alone, its supervisor's id derived from it

| Field  | Value    |
|--------|----------|
| Status | Complete |
| Issue  | #59      |
| ADRs   | ADR-0074 |

## Narrative

> As an owner adding a supervisor
> In order to connect it by pasting one short value
> I want a supervisor to accept its enrolment token alone as its connection key, finding its id from the token and its
> platform from its own configuration

## Problem

A supervisor's connection key is base64url JSON of `{ url, id, token }`, about 167 characters. cogito2 ADR-0572
(cogitosystems/cogito2#312) makes a pending enrolment's id a function of its token, so a key needs no `id`, and lets
the platform issue the token alone (`c2s_…`) where its flag `Server:Supervisors:TokenOnlyKeys` says its address is the
supervisors' default. Today a
supervisor refuses anything but the JSON key, wherever it reads one, so the platform can't issue the short key until a
supervisor release reads it.

### Grounding (2026-12-10)

The issue said that only `ConnectionKey.TryParse` and `ApplyKey` change. In fact the code parses a key in six places,
and one of them runs before any configuration is read:

| Where | Reads a key from | Configuration at hand |
|---|---|---|
| `ConnectionServiceCollectionExtensions.ApplyKey` | `Connection:Key` | `ConnectionOptions` |
| `SupervisorProgram.Connection` | `Connection:Key` (`--key`) | `builder.Configuration` |
| `SupervisorProgram.GivenKey` | `Connection:Key`, for `--key-source cogito2` | `builder.Configuration` |
| `SupervisorProgram.InitialKey` | `Connection:InitialKey` (ADR-0023) | `builder.Configuration` |
| `SupervisorProgram.Ask` | the console | none passed today |
| `Installer.AcceptConnectionKey` (`local`'s `install`) | `--key`, or the console | **none**: `InstallCommand` runs "before any host is built" |

`IdentityFile` (a weak host's sealed identity) also reads a key, but always one it wrote itself with
`ConnectionKey.Encode()`, so it is the full JSON key. `SavedConnection` saves the url, id and token separately. Nothing
stored changes: a bare token is resolved to `(url, id, token)` at the moment it is read.

Each variant's `appsettings.json` ships beside its executable (`build/Archive.cs`, `build/Image.cs`). It already has
`Connection:PlatformBaseUrl`, which is empty everywhere and set by no deploy template. Today, when set, it overrides the
key's address; only tests rely on that.

## Acceptance Signals

- `sudo ./supervisor.sh install --key c2s_…` on a machine, and `Connection__InitialKey=c2s_…` in any deploy template,
  connect an official supervisor to production. The log's first line names its id and `https://api.cogito2.ai/`.
- A JSON key issued by staging (or any platform not the default) still connects to that platform.
- A supervisor that connected before this release carries on as it was, with nothing to do.

## Architectural Fit

The client library (`Cogito.Supervisor.Connection`) reads keys, the host (`Cogito.Supervisor.Host`) and `local`'s
installer pass it the address to resolve a bare token to, and each official variant's `appsettings.json` names that
address. The protocol gains `1.11`, additively, under ADR-0011's rules. ADR-0074 records the address and its
precedence.

## Compatibility

- **The protocol:** `1.11`, additive. A key may be a bare `c2s_` token, and a JSON key's `id` is optional. A platform
  that issues only JSON keys with `id` (every platform before cogito2 #312) works with this supervisor unchanged.
- **The command line:** `--key`, `Connection:InitialKey` and `install --key` accept both forms. No new argument, no
  new exit code: a bare token that can't be resolved is refused as an unreadable key is today (`install`'s refusal; the
  host's `NoStoreKey` for `cogito2`, and its existing failure otherwise).
- **Configuration:** `Connection:PlatformBaseUrl` changes meaning, from "overrides the key's address" to "the address
  for a key that names none" (ADR-0074). No deploy template or official setting used the old meaning.
- **The store and its key names:** unchanged. `SavedConnection`'s `…-platform-url`, `…-node-id` and `…-token` hold the
  resolved values; `IdentityFile` holds the encoded JSON key, with `id`.
- **Supervisors already connected:** they read their saved connection, as now. A supervisor of an earlier release given
  a bare token refuses it as not a key; the platform issues bare tokens only once this release is Official (cogito2
  ADR-0572, R5 of its spec 0312).

## Requirements

### Functional

- **R1. A bare token.** A connection key that is `c2s_` followed by exactly 43 base64url characters (after trimming
  whitespace) is read as the address configured in `Connection:PlatformBaseUrl`, the id `SupervisorIdOf(token)`, and the
  token. With no address configured, or one that is not an absolute `http(s)` URI, it is refused, saying a token alone
  needs the supervisor's platform configured.
- **R2. The derivation.** `ConnectionKey.SupervisorIdOf(token)` is the first 16 bytes of
  `SHA-256(UTF-8("cogito2-supervisor-id|" + token))` as 32 lower-case hexadecimal digits. The token
  `c2s_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA` derives `21e6e02dbfc35cf80ba91775613bdd16`.
- **R3. A JSON key.** `{ url, token, id? }`: `url` and `token` are required; `id` is used when present, and derived from
  the token when absent. A JSON key never takes the configured address.
- **R4. Precedence (ADR-0074).** The address of the key, or of the saved connection, is the address the supervisor
  uses, whatever `Connection:PlatformBaseUrl` says. `check` with no connection held uses the setting, as now.
- **R5. Everywhere a key is read.** `--key`, `Connection:InitialKey`, the console prompt, the key source `cogito2`, and
  `local`'s `install` (`--key` and its prompt) all accept both forms. `local`'s `install` reads its `appsettings.json`
  and the environment to find the address.
- **R6. The official address.** `Connection:PlatformBaseUrl` is `https://api.cogito2.ai/` in the `appsettings.json` of
  `Cogito.Supervisor.Local`, `.Aws`, `.Azure` and `.Gcp`. The end-to-end test variant leaves it empty.
- **R7. The protocol.** `protocol/enrolment-and-presence.md` describes both forms, the derivation, and the vector
  (also in `protocol/vectors/supervisor-id.json`). Its heartbeat table says a `409` may be for an id whose enrolment is
  pending (cogito2 #312's fix), which the supervisor already handles by enrolling. `versions.json` and `README.md` move
  to `1.11`, with a paragraph in *Versioning*.

### Non-functional

- **Reliability.** A key is resolved once, when read, and saved resolved: changing `PlatformBaseUrl` later never moves
  a connected supervisor. An expired pending enrolment answers the beat `409` and the enrolment `401`, which the
  supervisor already logs as "its owner must reissue the connection key".
- **Security.** A bare token is as secret as the JSON key, and is handled by the same code: never logged, never
  repeated in a refusal, and not saved beyond what `SavedConnection` and `IdentityFile` already save. The derived id
  reveals nothing of the token. A bare token can only be sent to the address the supervisor's own configuration names.
- **Observability.** Unchanged lines: "Supervisor {id} is connecting to {url}." (host) and "Installed …: supervisor {id},
  connecting to {url} …" (installer) show the derived id and the address. A bare token refused for lack of an address
  says so, without the token.

## Acceptance Criteria

R1, R2: a bare token

> Given a supervisor whose `Connection:PlatformBaseUrl` is `https://api.cogito2.ai/`
> When it is given the key `c2s_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA`
> Then it connects to `https://api.cogito2.ai/` as `21e6e02dbfc35cf80ba91775613bdd16`, enrolling with that token

> Given a supervisor with no `Connection:PlatformBaseUrl`
> When it is given a bare `c2s_` token
> Then it refuses the key, saying a token alone needs its platform configured
> And the token appears nowhere in its output or log

> Given a key that begins `c2s_` but has 42 or 44 characters after it, or a character outside base64url
> When the supervisor reads it
> Then it is not a key

> Given a bare token with surrounding whitespace, as pasted
> When the supervisor reads it
> Then it is read as the token without it

R3: a JSON key

> Given a JSON key `{ url, id, token }`
> Then the supervisor uses its `url` and its `id`, whatever `Connection:PlatformBaseUrl` says

> Given a JSON key `{ url, token }` without `id`
> Then the supervisor uses its `url` and the id derived from its token

> Given a JSON key without `url`, or without `token`
> Then it is not a key

R4: precedence

> Given a supervisor that has saved a connection to `https://staging.example/`
> And whose `Connection:PlatformBaseUrl` is `https://api.cogito2.ai/`
> When it starts
> Then it connects to `https://staging.example/`

> Given `check` with no connection held and `--Connection:PlatformBaseUrl` set
> Then it checks against that address

R5: every reader

> Given no connection is held and `Connection__InitialKey` is a bare token
> When the supervisor starts with the key source `cogito2`
> Then it enrols with the derived id at its configured address, and saves that connection

> Given `local`'s official `appsettings.json`
> When `sudo ./supervisor.sh install --key c2s_…` runs
> Then it installs the supervisor connected to `https://api.cogito2.ai/` as the derived id

> Given `install` is asked for a key at the console, and pasted a bare token
> Then it accepts it as it accepts a JSON key

R6, end to end

> Given the stand-in platform issues its supervisor a JSON key without `id`, its id derived from its `c2s_` token
> When the supervisor runs against it
> Then it enrols, beats and carries out its work as before

> Given the stand-in issues a key again for the same supervisor (cogito2 ADR-0260)
> Then the key carries `id`, since the new token does not derive it, and the supervisor uses it

R7: the protocol

> Given `protocol/vectors/supervisor-id.json`
> Then `ConnectionKey.SupervisorIdOf` derives each id it lists

> Given `protocol/versions.json` says `1.11`
> Then `README.md` states version `1.11`

## Scope Boundaries

- **Harness keys are unchanged.** A harness's key is Setup's, sealed to it by the platform, and keeps `{ url, id, token }`
  (cogito2 ADR-0572).
- **`Connection:NodeId` and `Connection:EnrollmentToken` keep their precedence.** Only the address's precedence flips.
- **No enrolment without an id**, and the supervisor still does not enrol on `404`: cogito2 #312's `409` is the fix.
- **Deploy templates, `install.sh` and the image** pass the key on unchanged; their README text ("the connection key the
  web app showed") already covers both forms.
- **The web app, the platform's `Server:Supervisors:TokenOnlyKeys`, and refreshing cogito2's protocol copy** are cogito2's
  (cogitosystems/cogito2#312).
- **No `DefaultPlatformUrl`** (ADR-0074), contrary to the issue's first wording.

## Design

### Decisions

- **D1. The address is configuration** in each variant's `appsettings.json`, not compiled in, and not left unresolved in
  the key (ADR-0074, *Alternatives*).
- **D2. One setting:** `Connection:PlatformBaseUrl` becomes the address for a key that names none, and a key's address
  always wins (ADR-0074). A separate `DefaultPlatformUrl` would be a second setting holding the same value; keeping the
  override would send every JSON key, staging's included, to production.

### `Cogito.Supervisor.Connection`

```csharp
public sealed record ConnectionKey(Uri PlatformBaseUrl, string NodeId, string EnrollmentToken)
{
    public const string TokenPrefix = "c2s_";

    // a bare token resolves to defaultAddress; a JSON key ignores it
    public static bool TryParse(string? key, Uri? defaultAddress, [NotNullWhen(true)] out ConnectionKey? connectionKey);
    public static bool TryParse(string? key, Uri? defaultAddress, [NotNullWhen(true)] out ConnectionKey? connectionKey, out string? refusal);
    public static ConnectionKey Parse(string key, Uri? defaultAddress);

    public static bool IsToken(string? key);                 // c2s_ + 43 base64url characters
    public static string SupervisorIdOf(string token);       // R2
    public static Uri? AddressOf(string? configured);        // an absolute http(s) URI, or none

    public string Encode();                                   // unchanged: always { url, id, token }
}
```

- `TryParse(key, defaultAddress, out key, out refusal)` answers a `refusal` (never containing the key) for a bare token
  with no address: "A connection key that is a token alone needs the supervisor's platform: set
  Connection:PlatformBaseUrl, or use the key with its address." Otherwise `refusal` is `null` and the result is as the
  key reads. Callers that already say "That is not a connection key" print `refusal` when there is one.
- `Content.Id` becomes optional: absent or empty, it is `SupervisorIdOf(content.Token)`.
- `ConnectionServiceCollectionExtensions.ApplyKey`: parses with `AddressOf(options.PlatformBaseUrl)`, then sets
  `options.PlatformBaseUrl = key.PlatformBaseUrl` always (R4); `NodeId` and `EnrollmentToken` as now.
- `ConnectionOptions.PlatformBaseUrl`'s and `Key`'s summaries say the new meaning.

### `Cogito.Supervisor.Host`

- `SupervisorProgram`: `var address = ConnectionKey.AddressOf(builder.Configuration["Connection:PlatformBaseUrl"])`,
  passed to `Connection`, `GivenKey`, `InitialKey` and `Ask`/`AskIfThereIsAConsole`. The `PostConfigure` sets
  `options.PlatformBaseUrl = connection.PlatformBaseUrl` always (R4); `NodeId` and `EnrollmentToken` as now.
- `Preflight/CheckCommand`: the saved (or released) connection's address first, the configured one when none is held.

### `Cogito.Supervisor.Providers.Local` and `Cogito.Supervisor.Local`

- `InstallCommand.RunAsync(string[] args, TextWriter output, Uri? platform)`; `Installer(…, Uri? platformAddress = null)`
  passes it to `AcceptConnectionKey`'s two `TryParse` calls.
- `Cogito.Supervisor.Local/Program.cs`: before `InstallCommand`, reads
  `new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json", optional: true).AddEnvironmentVariables().Build()["Connection:PlatformBaseUrl"]`.
  (`install` reads no command-line configuration, as now.)

### Variants

`"PlatformBaseUrl": "https://api.cogito2.ai/"` in `src/Cogito.Supervisor.{Local,Aws,Azure,Gcp}/appsettings.json`.
The end-to-end test variant's `appsettings.json` names none, and `Local`'s `appsettings.Development.json` adds none.

### The protocol (`1.11`)

- `enrolment-and-presence.md`, *The connection key*: two forms. A bare `c2s_` token, meaning the supervisor's configured
  platform and the derived id; the JSON key `{ url, token, id? }`, `id` derived when absent. *How the id is derived*,
  with the vector. The heartbeat's `409` row: "It hasn't enrolled this key, or its enrolment is pending (since `1.11`)."
- `vectors/supervisor-id.json`: `{ "description", "prefix": "cogito2-supervisor-id|", "tokens": [ { "token", "id" } ] }`
  with the vector above and two more tokens of 32 random bytes.
- `versions.json`: `"protocol": "1.11"`. `README.md`: the title, *Versioning* (`1.11`: the key's two forms and the
  derivation; a platform before it issues only JSON keys with `id`, and a supervisor before it refuses a bare token,
  so the platform issues one only to supervisors that read it), and *Conventions* (`{id}` "as the connection key gives
  it or derives it").

### The stand-in (`tests/Cogito.Supervisor.EndToEnd/StandIn`)

`StandInPlatform` makes its supervisor's first token first (`c2s_` and 32 random bytes) and its id
`ConnectionKey.SupervisorIdOf(token)`. `StandInNode.IssueKey` writes the key without `id` while the token is the one
the id was derived from, and with `id` for a key issued again (`UnattendedTests`). Harness keys are unchanged.

## Cross-Repository Work

| What cogito2 must do | Issue | Status |
|---|---|---|
| Answer a beat or signed request for a pending enrolment's id `409`; derive a pending enrolment's id from its `c2s_` token; issue a bare token where `Server:Supervisors:TokenOnlyKeys` is on; refresh its protocol copy to `1.11` from this repository's `main` | cogitosystems/cogito2#312 | Ready (its spec 0312); this feature is its phase 2 |

cogito2's spec 0312 (R6, phase 2) describes this repository's side as `ConnectionOptions.DefaultPlatformUrl`, with
`PlatformBaseUrl` overriding it. ADR-0074 uses `PlatformBaseUrl` alone instead. What cogito2 relies on (both forms read,
the derivation, the official address `https://api.cogito2.ai/`) is unchanged, so cogito2 need do nothing about the
difference. A comment on cogitosystems/cogito2#312 notes it.

Nothing here waits on cogito2: this release works against today's platform, which issues JSON keys with `id`.

## Implementation Plan

One session, in this order:

1. **Protocol.** `vectors/supervisor-id.json`; `enrolment-and-presence.md`; `versions.json`, `README.md`.
   `Cogito.Supervisor.Protocol.Tests/SupervisorIdVectorTests.cs`.
2. **`ConnectionKey`.** `TokenPrefix`, `IsToken`, `SupervisorIdOf`, `AddressOf`, the two `TryParse` overloads and
   `Parse` with `defaultAddress` (the old ones go; every caller changes), optional `id`. `ApplyKey`'s precedence.
   `ConnectionKeyTests`: both forms, optional `id`, the vector, malformed tokens, no address, whitespace; replace
   `ASettingOfItsOwnWinsOverTheKey` with `TheKeysAddressWinsOverTheSetting` and `ABareTokenTakesTheSetting`.
3. **Host.** `SupervisorProgram` (`Connection`, `GivenKey`, `InitialKey`, `Ask`, `AskIfThereIsAConsole`, the
   `PostConfigure`), `CheckCommand`. `InitialKeyTests`: a bare token through `Connection:InitialKey` and through `--key`,
   with `--Connection:PlatformBaseUrl` at the fake platform; a bare token with no address is refused without saying it;
   a saved connection's address wins over the setting.
4. **Installer.** `InstallCommand`, `Installer`, `Cogito.Supervisor.Local/Program.cs`.
   `Providers.Local.Tests/Installation/InstallTests` and `InstallCommandTests`: `--key` with a bare token, and a bare token at the prompt; refused without an address.
5. **Variants.** The four `appsettings.json`. A test in `Cogito.Supervisor.Host.Tests` (beside `SettingsFileTests`)
   that each official variant's `appsettings.json` names `https://api.cogito2.ai/`, and the test variant's names none.
6. **Stand-in.** `StandInPlatform`, `StandInNode.IssueKey`. The end-to-end and image suites run as they are.
7. **Docs.** None of `README.md` or `deploy/*/README.md` describes the key's shape, so only the spec's status changes.

## Testing Strategy

| Requirement | Layer | How |
|---|---|---|
| R1, R2, R3 | Unit | `ConnectionKeyTests` |
| R2, R7 | Unit | `SupervisorIdVectorTests` against `protocol/vectors/supervisor-id.json`; `VersionsTests` (exists) for `1.11` |
| R4 | Unit, Integration | `ConnectionKeyTests` (`ApplyKey`); `InitialKeyTests` (a saved connection wins, the host started whole against `FakePlatformServer`); `RegistrationTests`/`LocalCheckTests` (exist) for `check` |
| R5 | Integration | `InitialKeyTests` (host), the installer's tests in `Providers.Local.Tests` |
| R6 | Unit | the `appsettings.json` test |
| R6 end to end | End to end | the stand-in's JSON key without `id`; `UnattendedTests`' reissued key with `id` |
| Production | Manual | After the release is Official and cogito2 turns on `TokenOnlyKeys`: add a supervisor in the web app, run `install.sh --key c2s_…` on a Debian machine, see it listed connected within seconds. (cogito2 spec 0312's acceptance signal.) |

## Non-Development Tasks

| Task | Owner | Status |
|------|-------|--------|
| Release a supervisor version with protocol `1.11`, and label it Official | Owner | After merge |
| Tell cogito2 the release is Official, so it turns on `Server:Supervisors:TokenOnlyKeys` in production (cogito2 spec 0312, R5) | Owner | After the release |
| Comment on cogitosystems/cogito2#312: the setting here is `Connection:PlatformBaseUrl` (ADR-0074), not `DefaultPlatformUrl` | Owner, at refinement's end | To do |

## Open Questions

None.

## Definition of Ready

| Item | | |
|---|---|---|
| Narrative | Met | |
| Independent | Met | Waits on nothing: works against today's platform, which issues JSON keys with `id`. cogitosystems/cogito2#312 consumes it |
| Single session | Met | Seven steps, one commit |
| Negotiable | Met | |
| Testable | Met | Unit, integration and end to end, automated; production by a written manual check |
| Gherkin | Met | |
| Acceptance signals | Met | |
| Test layers | Met | |
| Out of scope | Met | |
| Design committed | Met | |
| Cross-repository work | Met | cogitosystems/cogito2#312 (this is its phase 2); no new issue |
| Compatibility | Met | Protocol `1.11`, additive; `Connection:PlatformBaseUrl`'s meaning changes (ADR-0074); command line, exit codes and stored data unchanged |
| Nothing unpublishable | Met | The only address named is the public platform's |
| Private dependencies | Met | None added |
| ADRs | Met | ADR-0074 |
| Secrets | Met | A bare token is handled as the JSON key is: never logged or repeated, saved only where the key is today |
| Access | Met | Unchanged; a bare token goes only to the address the supervisor's own configuration names |
| Observability | Met | |
| Failure modes | Met | No address: refused, saying why. Expired enrolment: `409` then `401`, logged as today |
| Non-development tasks | Met | Release, tell cogito2 it is Official, comment on cogito2#312 |

## References

- #59; epic #11
- ADR-0074; ADR-0011 (the protocol is versioned by its rules), ADR-0023 (an initial key), ADR-0024 (a variant is
  declared by its own project), ADR-0045 (a weak host's identity)
- cogitosystems/cogito2#312, its spec 0312, cogito2 ADR-0572, cogito2 ADR-0560, cogito2 ADR-0260
- `docs/features/drafts/0011-epic-grounding.md`, E11 (the key carries the platform's address)
