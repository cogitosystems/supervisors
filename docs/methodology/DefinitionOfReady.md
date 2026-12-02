# Definition of Ready

A spec is **Ready** when every item below is **Met** or **Deferred** with a stated reason. Anything **Blocked** keeps
it in `drafts/`. Brevity is fine; hand-waving isn't.

## The feature

- **Narrative.** *As a … / In order to … / I want …*
- **Independent.** Not blocked by an incomplete feature, here or in cogito2. A dependency on cogito2 is named with the
  cogito2 issue that delivers it, and that issue is done or the item is Blocked. A dependency on a feature here that
  is **Ready** and earlier in the epic's order is Met, provided the spec names it and is written against that Ready
  spec; it's implemented after it.
- **Single session.** The implementation plan is deliverable in one Claude Code session. If not, split.
- **Negotiable.** The spec states the outcome; the plan is a means to it.
- **Testable.** Automatically, or by a written manual procedure.

## Acceptance

- **Gherkin scenarios** for each functional requirement: happy, sad and edge.
- **Acceptance signals**: what working looks like to someone running a supervisor, not only a green suite.
- **Test layers named** per requirement: *Unit* (one class), *Integration* (a real dependency: a file system, a process,
  a container), or *End to end* (a supervisor against a platform, real or stubbed, at its real boundaries: command line,
  exit codes, the protocol).

## Scope and design

- **Out of scope** listed, including the adjacent work someone might assume is included.
- **Design committed**: projects, types, files, message and data shapes.
- **Cross-repository work** named: what cogito2 must do, and its issue.

## Compatibility

- **Compatibility surfaces** touched are named — the protocol, the store and its key names, the command line and exit
  codes, provider kinds, package names and versions — with how an existing supervisor keeps working.

## Public boundary

- **Nothing unpublishable.** The spec, its ADRs and its plan can be published as they are, and no private code is
  copied into this repository unless an ADR records the owner making it public (ADR-0004: the secret store).
- **Private dependencies named.** While the repository is private, it may consume a private package or feed (as it
  does `Cogito.Extensions.Secrets`). A spec that adds or keeps one names the issue that removes it, and that removal
  gates going public.

## Decisions

- **ADRs** written for each material choice, and referenced from the spec.

## Safety and operability

- **Secrets.** No plaintext secret at rest; where the store key comes from is stated.
- **Access.** Who can invoke it, and what an unauthorised attempt looks like.
- **Observability.** What the supervisor's log shows when it works and when it doesn't.
- **Failure modes.** Platform unreachable, host reboot, a download cut short, a refusal.

## Non-development tasks

- **Listed with owners**: feeds, registries, signing keys, repository settings, DNS, manual verification.

## Sign-off

- **DoR walked** at the end of the session, each item Met or Deferred, nothing Blocked.
