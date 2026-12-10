# ADR-0078: Launcher contract `2.6`: a stopped gateway stays stopped across boots

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-10 |
| Issue         | #61        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

Setup's `stop` runs `systemctl stop`; the gateway's units stay enabled and start at the next boot. While a cloud server
held one harness and was stopped with it (ADR-0036), starting the server was starting that harness. A shared server is
started or rebooted by machine work (ADR-0075), which would bring back every gateway on it, a disabled harness's too.
`local` has the same flaw at every reboot.

## Decision

**Launcher contract `2.6`: `stop` disables the harness's gateway's units as well as stopping them, and `start` and
`restart` enable them. `install` and `upgrade` leave a gateway enabled when they start it, and disabled when they leave
it stopped.**

- It is additive: a Setup before `2.6` stops as before. A supervisor of `2.6` speaks to it unchanged, and a machine
  holding one is upgraded by its next harness `update`.
- `status`'s `active` is unchanged; the contract gains no field.

## Consequences

- The machine itself keeps which of its harnesses run: a machine's `start` or `reboot` brings back only those.
- The change is Setup's, cogito2's (cogitosystems/cogito2#314); this repository's copy of the contract moves
  to `2.6`.

## Alternatives Considered

- **The platform follows a machine's `start` or `reboot` with a harness `stop`** for each harness meant to be stopped:
  no change to Setup, but a disabled harness runs, and reaches the platform, until its `stop` lands.
