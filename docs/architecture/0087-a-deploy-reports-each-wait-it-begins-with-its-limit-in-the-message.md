# ADR-0087: A deploy reports each wait it begins, with its limit, in the report's message

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-14 |
| Issue         | #73        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A deploy to a cloud supervisor is a machine's `provision` and then a harness's `deploy` (feature 0061). Between the
messages providers report today are long silent waits: `aws`'s copy of an image (up to 20 minutes), an agent or login
coming online (10), cloud-init (15), and Setup's `install` or `upgrade` (15). A deploy that fails in one of them showed
*pending* and then *failed*; since #44 the failure ends with what the machine wrote, but nothing showed which wait a
deploy was in while it waited.

Both reports already carry an optional free-text `message`, "what is happening, for people", and every accepted report
renews the work. The supervisor's channels to a machine (SSM and Azure Run Command, and `gcp`'s SSH as it is used)
return a command's output only when it ends, so what the machine does inside a wait is not visible to it.

## Decision

- **Before each wait, a report says what is waited for and for how long at most**, in its phase's `message`:
  *{name} is made, with NitroTPM; waiting up to 10 minutes for its agent.* The limit is the provider's own constant
  (`AgentTimeout`, `LoginTimeout`, `BootstrapTimeout`, `AwsImages.Timeout`, `SetupActions.ChangeTimeout`), so the
  message and the failure can't disagree.
- **A wait that ends begins the next, in one report**: *{name}'s agent is online; waiting up to 15 minutes for its
  bootstrap.* The end of the last wait is the report the work already makes (*… is made and bootstrapped*, *The
  gateway is started …*).
- **The waits reported**, on every provider whose work has them: `aws`'s image while its group's copy is being made;
  the agent (`aws`, `azure`) or login (`gcp`) on `provision` and `start`; the bootstrap; Setup's `install` or `upgrade`
  in `SetupActions`, so `local` too. `gcp` also reports each zone that refused for capacity and the zone tried next.
  Steps that take seconds (a network, an install key, the connection key's release) are not reported: a failure in
  one says so already.
- **One report per wait, not a repeat during it.** No timer, and no more reports than waits.
- **No protocol change.** The messages are for people; no one parses them, and their wording is not a compatibility
  surface.

## Consequences

- The platform shows which wait a deploy is in, and its last message before a failure names the wait that failed.
- A slow wait and a supervisor that stopped look alike until the wait's limit passes or the work lapses; the limit in
  the message says how long to give it.
- A report that isn't accepted is logged and the work carries on, as for any report; one that says the work was lost
  stops it, as now.
- Tests that pin today's messages change with them.

## Alternatives Considered

- **Polling the machine during a wait** to report the bootstrap's own stages (bundle fetched, checksum checked, Setup
  placed): a second channel call per poll on three clouds and a bootstrap that records its stages, for little more
  than the end of the log #44 already gives on failure.
- **Stages as structured data** (a stage name, a step count): a protocol minor version and cogito2's display, when the
  message already says where a deploy is.
- **Repeating a wait's report every few minutes**, with the time spent: shows liveness and renews the work, but adds a
  timer around every wait and more signed reports, which the limit in the one message makes unnecessary.
