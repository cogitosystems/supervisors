# Epic #11: grounding the issues

| Field | Value |
|---|---|
| Status | Draft — working notes for refining #1–#5, #7, #8 |
| Grounded against | `cogitosystems/cogito2` at branch `wip`, 2026-12-02 |

Each issue's claims checked against the code, what they get wrong or leave out, and the decisions refinement has to
make. There is no #6.

## Cross-cutting findings

1. **The private dependency is deeper than #1 says.** It isn't only `Supervisor.Host` that references
   `Cogito.Extensions.Secrets`: `Cogito2.Shared.Secrets` does (in `SecretStoreComposition.cs`, its only use), and
   `Cogito2.Shared.Connection` references `Secrets` (`IdentityFile.cs`, `ReleasedStoreKey.cs`). So even
   `Supervisor.Providers`, the abstractions #3 wants published, depends on the private package transitively. **#1's
   store decision gates #3, #4, #5 and #8.**
2. **The store holds very little.** A supervisor writes four entries to `secrets.dat`: `supervisor-private-key` (its
   identity key, `Program.cs:283`) and `supervisor-platform-url`, `-node-id` and `-enrollment-token` (its saved
   connection, `SavedConnection.LoadOrSave`). No provider, `hetzner` included, uses the store. That makes #1's option
   (c), no file store where the key source can hold the identity, cheaper than the issue suggests. It also makes (a),
   reimplementing the format, a lot of compatibility work for four strings.
3. **Reshape in place, or move first?** #1 and #3 could be done in cogito2 and then moved by #4 (one repository and one
   build while reshaping, with the existing suites as a net). Or they could be done after the move, with the
   packages consumed back from day one. The epic's order (#1, #2, #3, then #5 and #4) suggests the first. **This is the
   epic's first decision** because it changes the scope of every spec.
4. **#5 is ordered before #4, but its suite lives here.** An end-to-end suite in this repository needs the code here
   first. Either #4 goes first, or #5 is refined as "the stub" (it needs only #2's schemas) and its CI wiring waits for
   #4.
5. **ADR numbers collide.** Every issue cites cogito2's ADRs bare (`ADR-0014`). Once this repository writes its own
   ADR-0001, those become ambiguous. The convention adopted here is `cogito2 ADR-0014`. The issue bodies could be edited
   to match, or left alone with specs qualifying as they cite.
6. **Cross-repository specs.** Most issues need cogito2 work: the gateway consuming packages back, a private host,
   retiring `supervisor/`, `process` → `debug`. A spec here names that work and a cogito2 issue for it; it doesn't plan
   cogito2's code.
7. **Repository hygiene.** The repository is private, with no LICENSE, although the epic says MIT and its description
   says public. #4 lists hygiene; making the repository public should be an explicit step there, gated on nothing
   private having landed (history included).

## Per issue

### #1 The supervisors depend only on public libraries
- **Confirmed:** the dependency table; `BundleKeys` and `BundleSignature` live in
  `gateway/src/Cogito2.Gateway.Setup/Bundles/`.
- **Correct:** add finding 1 (`Shared.Secrets` → `Cogito.Extensions.Secrets`, `Connection` → `Secrets`).
- **Likely too big.** It holds three independent pieces: (i) the store (decision a/b/c); (ii) the client libraries'
  home, names and feed; (iii) the bundle-check library. (iii) is only needed by `debug` (cogito2#257) and by #7's
  signature work, so it can be split out.
- **Decisions:** the store; the libraries' home; package names; the feed (nuget.org needs no token to restore, which
  matters for "no access to Cogito's private feeds").

### #2 The supervisor protocol is published and versioned
- Mostly documentation and JSON Schemas; it needs no code to move, so it can start whenever.
- **Missing:** where the protocol lives if the libraries stay in cogito2 (#1 option b), and who owns the compatibility
  policy. "How long the platform serves older supervisors" is a platform commitment, so cogito2 must agree it.
- **Scope check:** the Setup launcher contract (`status` JSON, connection key on stdin) is a second contract. Same spec,
  or its own issue?
- Problem types to cover are already constants in `ConnectionClient*.cs` (`urn:cogito2:supervisor:kind`,
  `machine-taken`, `too-many-harnesses`, `assignment-lost`, …). Note that the `urn:cogito2:` names are themselves wire
  surface.

### #3 The supervisor host is a library that providers plug into
- **Confirmed:** `IncludeHetzner` in `Supervisor.Host.csproj`, false in `pipelines/Build/Distribution/SupervisorArchive.cs`,
  true in the Dockerfile.
- **Grounding for the plug-in point:** `Program.cs` (486 lines) has **seven** `#if HETZNER` blocks (lines 11, 59, 120,
  143, 189, 291, 408). Each is a seam the provider registration has to cover: options, configuration validation,
  catalogue, command line, DI.
- **`process`** lives in `Supervisor.Host/Providers/Process` and `local` in `Supervisor.Host/Providers/Local`. Both have
  to leave the host for the host to become a library. #4 mentions extracting `process`; it belongs here.
- **Decision:** the registration shape: a provider module interface vs DI extension methods by convention vs a
  `SupervisorBuilder`.

### #4 The supervisors are built, tested and released here
- **Split (E3).** It covered moving code and building it, CI with arm64, releasing to `downloads.cogito2.ai` (layout,
  signing, publish credentials from a public workflow), retiring cogito2's `supervisor/`, and hygiene. Natural split:
  (a) code, build and CI here; (b) releases to the download host; (c) the public cut-over (LICENSE, CODEOWNERS,
  branch protection, going public).
- **Security note for (b):** a public repository's workflow holding publish credentials for the download host needs
  OIDC or environment-protected secrets, with no secrets reachable from fork PRs.

### #5 The supervisors are tested end to end without cogito2's source
- **Confirmed:** `Supervisor.Tests.Docker.csproj` references `Cogito2.Tests.Sdk`, `Shared.Connection`,
  `Gateway.Host` and `Gateway.EchoRuntime`.
- **Decision:** (a) a public platform test image, (b) a protocol stub here, or (c) both. (b) depends only on #2. (a)
  needs cogito2 to publish an image with a seeded Ironclad, which is a public-surface commitment of its own.
- **Missing:** which provider the public suite deploys through (`local` in a systemd container, or a test provider),
  and whether the real gateway or the echo runtime is fetched from a public release bundle (needs #7).

### #7 Supervisors take their bundle from the assignment
- **Confirmed:** `Providers/Local/Bundles.cs` derives `{releases}/download/{v}/gateway-{v}-{rid}.tar.gz` (cogito2
  ADR-0342).
- **Closest to Ready.** Approach A is decided in cogito2's draft ADR-0500 (uncommitted, on `wip`), and the issue has
  acceptance signals.
- **Not dependent on the split.** `IBundleSource` is already in `Supervisor.Providers`, so this can land in cogito2 now
  and move with #4. Or it can wait. That's a sequencing decision. Note too that ADR-0500 is a cogito2 ADR, so either
  it's committed there or the decision is re-recorded here.
- **Open questions** in the issue (no bundle for this rid, `--releases` offline layout, cache) are refinement
  decisions, not blockers.

### #8 A public supervisor image runs unattended
- Mostly product and operations questions (who deploys, where the key comes from, which registry, public vs private
  base image). It depends on #3 (thin public host) and #4 (build).
- **Overlap:** the key-source question overlaps #9 and #10 (AWS Secrets Manager moves with the key-source library) and
  #1 option (c).
- **Not yet refinable.** It needs a problem-space pass to answer "who deploys" first.

## Refinement order (after E1)

1. **#4**: move the code here, building and testing in CI, restoring `Cogito.Extensions.Secrets` from the private feed.
2. **#1**: the client libraries (names, feed, cogito2 consuming back), the store's future, the bundle check.
3. **#2**, in parallel: no code dependency.
4. **#3**: the host becomes a library; `hetzner` and `debug` leave for cogito2's private host.
5. **#5**, as the stub, once #2 has schemas.
6. **#12** (releases to the download host), then **#13** (going public), which waits on #1.
7. **#7**, here, once the code is.
8. **#8**, after a problem-space pass.
9. **#9**, refined 2026-12-04 ([feature 0009](../0009-the-azure-provider.md)): two implementation sessions; its operator-given
   subnet split out as #28.

## Decisions log

| # | Decision | Answer |
|---|---|---|
| E1 | Reshape in cogito2 then move, or move then reshape | **Move first** (2026-12-02). |
| E2 | How the moved code gets `Cogito.Extensions.Secrets` while it's still needed | **From the private package feed** (2026-12-02), as cogito2 does today. Not copied: nothing from `extensions` enters this repository's history, so #1's constraint holds. **Removing the dependency gates going public** (#13). #1 delivers that. |
| E4 | Dependencies on other repositories | **None where possible** (2026-12-02): [Principle 7](../../product/Principles.md). It also settles questions in other issues: the bundle-check library (#1) is held here rather than consumed from cogito2's Setup; #5 leans to the protocol stub; the build owes nothing to cogito2's build program or `Cogito.Extensions.Build`. See also ADR-0001 (no dependency on cogito2 either way until settled) and ADR-0002 (fresh import). |
| E5 | Where `local`'s launcher (Setup) comes from, now that archives here can't carry cogito2's Setup (#4 D6) | **Settled in #7** (ADR-0020): the official `local` archive carries Setup, added by `releases` from a pinned gateway version; other archives place the launcher by hand. |
| E6 | Does cogito2 consume this repository? | **Never, for the platform and gateway** (ADR-0005): they keep their own copies. Only private supervisor hosts (cogito2, or a separate `supervisors-private`) consume this repository's host library and providers. **For #2:** the client side of the wire, `Sealing` included, now exists twice, so the protocol's schemas and test vectors are what keep the copies in step. |
| E7 | Can a supervisor with a provider kind the platform doesn't know connect at all? | **Open, for #2 or the platform.** Environments store their provider kind, and a supervisor of another kind is refused (`urn:cogito2:supervisor:kind`). If kinds come from a fixed list, a provider written outside Cogito can't be used, whether by fork or package. |
| E8 | How supervisors are extended | **By forking** (ADR-0006): nothing is published as a package. **For #3:** it shrinks from a published host library to one narrow registration seam that keeps forks' merges small; Cogito's private host is a private repository tracking this one as `upstream`. |
| E9 | What a user downloads | **A variant per provider** (ADR-0009): a thin executable over the host library, one provider each. **For #12:** an archive per variant per runtime identifier, each signed; the layout under `downloads.cogito2.ai` names the variant. **For #8:** an image per variant. **For #4:** its archive becomes `local`'s once #3 lands. |
| E10 | How a variant reaches a machine | **Machine variants** (`local`): a downloaded archive and `sudo ./supervisor.sh install`, or a one-line installer script (`curl … | sudo sh`) that downloads, verifies and installs it. **For #12:** the installer script per machine variant. **Container variants** (`azure`, `aws`, `hetzner`): no install; the image is the installed form. **For #8:** a deployment template per cloud, or compose. |
| E11 | Choosing a platform environment (production `cogito2.ai`, staging `cogito2.dev`) | **No argument** (owner, 2026-12-02). The connection key carries the platform's address (`ConnectionKey.PlatformBaseUrl`), so a staging key connects to staging; nothing in the supervisor compiles in a platform host. **Downloads always come from `https://downloads.cogito2.ai`**, for every environment: there is no staging download host. **For #12:** one installer and archive set, whatever the platform. **For #8:** to settle whether images likewise come from one registry. |
| E12 | Order of #2 and #3 | **#3 before #2** (owner, 2026-12-02): #2's enrolment fields (ADR-0012) extend #3's `ProviderRegistration`. Order: #4, #1, #3, #2, then the rest. |
| E13 | Official and custom supervisors (owner, 2026-12-02) | Official supervisors are composed, signed and published by `cogitosystems/releases`, as harnesses are (cogito2 ADR-0452, ADR-0454); this repository only builds them (reshapes #12). The platform labels a supervisor **Official** or **Custom**. **Signing doesn't prove it to the platform**: a signature proves a download is ours to whoever checks it on the machine, but the platform only hears what the running program says, and a fork can repeat an official version or digest. Proof of what runs needs remote attestation (TPM, Nitro, confidential VMs). So the label is what the supervisor reports, matched against the index, and grants nothing (Principle 3). Tracked by #14. |
| E14 | Images (#8) | **One registry: GHCR, per tag, container variants only** (ADR-0021); the test variant is never published, so none yet. An image runs the archive's single-file executable (ADR-0022), deployed in one step with `Connection:InitialKey` (ADR-0023), key source `cogito2` by default. The shape is `hetzner`'s, made general for the private fork. Settles E11's note for #8. |
| E3 | Split #4 | **Split** (2026-12-02): #4 keeps the move, build and CI. #12 takes releases to the download host and #13 takes going public. The epic order is revised to match. |

### Consequences of E1

- **#4 goes first, not fifth.** The order becomes #4 (the move), then #1, #3 and the rest reshaped here. #4 was split (E3) into the move, #12 (releases) and #13 (going public).
- **#1 changes shape.** The store no longer blocks the move (E2): the moved code keeps consuming the private
  package, so existing stores open unchanged. #1 still decides the store's future (a public implementation of the same
  format, a new format with migration, or no file store), and it must be done before the repository goes public.
  For scale, `Cogito.Extensions.Secrets` is 467 lines in 5 files, and the supervisor stores four entries in it.
- **Private access during the move (E2).** Restoring needs the private GitHub Packages feed: a `NuGet.config` entry
  here, a `read:packages` token for developers, and a secret for CI. These are non-development tasks for #4, and all
  of them are removed with the dependency.
- **The client libraries move too.** `Cogito2.Shared.Connection`, `Sealing`, `Secrets` and `Secrets.Azure` come with
  the move (they're what the supervisor builds against), which in effect settles #1's library-home question as
  option (a), "they move here". Whether cogito2 then consumes them back as packages or keeps its own copy for now is
  cross-repository work for #1.
- **Copies drift.** Each moved client library exists twice until cogito2 consumes it back, and a fix to one is not a
  fix to the other. Each records the cogito2 commit it was moved from.
- **The public gate.** Before going public (#13): no reference to a private package or feed, and nothing private in
  the history. Copying nothing from `extensions` (E2) keeps the history clean. The moved cogito2 code still needs a
  look for anything unpublishable, comments included.
