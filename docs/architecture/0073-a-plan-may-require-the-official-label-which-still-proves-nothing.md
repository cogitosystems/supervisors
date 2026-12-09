# ADR-0073: A plan may require the Official label, judged at enrolment, and the label still proves nothing

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-09 |
| Issue         | #52        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

ADR-0018 made the Official label something shown to people that nothing else depends on, because nothing a supervisor
sends can prove what it runs (Principle 3). cogitosystems/cogito2#305 makes a plan depend on it: some plans admit only
Official supervisors, and only the kinds they name, checked once, at enrolment. The label is judged from the kind,
`version` and `build`; enrolment carries the kind and `build` but not `version`, which only the heartbeat's host report
carries.

## Decision

- **A plan may require Official, and a kind.** It is a statement of what the account's plan supports, checked against
  what an honest supervisor says it is. It is **not authorization**: the platform still authorizes by the signed
  identity alone (Principle 3), and a supervisor that lies about its kind, `version` or `build` gets past the check,
  as a dishonest fork could show as Official under ADR-0018. What it gains is running unsupported code on a plan that
  doesn't support it, at its owner's own risk.
- **Enrolment carries the host report**: `os`, `architecture` and `version` join `build`, with the heartbeat's meaning
  and rules, all optional. The platform keeps them as the supervisor's host from enrolment.
- **Two refusals at enrolment**, `403`, exit `3` (refused until allowed), each with its own reason and remedy in the
  supervisor's log:
  - `urn:cogito2:supervisor:kind-not-offered`: the plan doesn't offer this kind. Undone by changing the plan.
  - `urn:cogito2:supervisor:not-official`: the plan admits only Official supervisors and this one isn't, or sent no
    `version` or `build`. Undone by running an official release, or changing the plan.
- **Protocol `1.10`**, additive (ADR-0011): a platform before it ignores the new fields and never sends the types; a
  supervisor before it reads them as `disabled`.

## Consequences

- *The build* in `enrolment-and-presence.md` no longer says nothing depends on the label; it says a plan may require it,
  and that it proves nothing.
- A fork's variant, a local build, or an official version rebuilt from source is refused `not-official` on such a plan,
  as intended. So is every official cloud variant until the supervisor index lists it (cogitosystems/releases#26).
- The check is at enrolment only: a supervisor upgraded to a custom build afterwards is not refused. That is cogito2's
  choice (cogitosystems/cogito2#305), and it doesn't change this protocol.

## Alternatives Considered

- **Leave ADR-0018 as it stands**: the protocol would say nothing depends on the label while the platform refuses on it.
- **Make the label prove something** (attestation): ADR-0018's reasons hold; no `local` machine could meet it.
- **Read both refusals as `disabled`**: no code, but the log would tell the owner to wait to be enabled, which nothing
  will do.
