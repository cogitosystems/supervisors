# ADR-0084: Vulnerabilities are reported privately through GitHub

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-14 |
| Issue         | #13        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

A supervisor holds an identity key and a saved connection, and drives a cloud's machines with the rights its operator
gave it. Public (ADR-0080), a vulnerability reported as an issue is public before it's fixed, to everyone running one.
GitHub's secret scanning, push protection and Dependabot are off, and the first two are free only for a public
repository.

## Decision

- **`SECURITY.md` asks for vulnerabilities to be reported privately**, through the repository's *Report a vulnerability*
  (GitHub private vulnerability reporting), never as an issue. It says which versions are supported (the latest
  release) and what a reporter can expect.
- **Private vulnerability reporting is turned on.** A report is a draft security advisory, fixed in its temporary
  private fork and published with the release that fixes it.
- **Secret scanning, push protection, Dependabot alerts and Dependabot security updates are turned on** when the
  repository goes public.

## Consequences

- A report reaches the maintainer privately, with no mailbox to run and its fix tracked with it.
- A reporter needs a GitHub account.
- Push protection blocks a recognised secret before it's pushed, here and in a contributor's pull request: the check the
  audit (ADR-0080) does once, kept from then on.
- Dependabot security updates open pull requests against `Directory.Packages.props`, which CI gates like any other
  (ADR-0083).

## Alternatives Considered

- **An email address in `SECURITY.md`** — open to a reporter without a GitHub account, but a mailbox to watch, and
  nothing tracks the report or its fix.
- **No policy** — reports would arrive as public issues.
