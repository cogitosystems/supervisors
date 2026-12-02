# ADR-0006: Nothing is published as a package; supervisors are extended by forking

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #1         |
| Supersedes    | ADR-0005, in part: private hosts consume this repository's source, not packages |
| Superseded by | —          |

## Context

ADR-0005 left private supervisor hosts as this repository's only consumers, by packages. With cogito2 out of the
picture, the packages would serve two audiences: Cogito's own private host (`hetzner`, `debug`), and anyone writing a
provider of their own. #1 had to choose a feed for them.

## Decision

- **No library here is published as a package**, to nuget.org or anywhere else. What this repository releases is the
  supervisor itself (#12).
- **A supervisor with providers of its own is built from a fork.** Anyone forks this repository and adds their provider.
- **Cogito's private host is a private repository tracking this one** as its `upstream` remote (for example
  `supervisors-private`), merging from it and adding `hetzner` and `debug`. GitHub doesn't allow a private fork of a
  public repository, so it's a clone with a remote, not a GitHub fork.
- **The extension point is designed for forks** (#3): one narrow place where providers are registered, so that a fork's
  changes to this repository's files stay few and its merges small.

## Consequences

- There's no package API to keep stable, no feed, no package signing and no publishing credentials. The protocol (#2)
  is the only contract between a supervisor and the platform, whoever built it.
- #3 shrinks: a registration seam inside one solution, not a published host library with a versioned API.
- Every fork, Cogito's included, merges upstream by hand and builds, signs and releases its own binaries. A change to
  the seam is a change every fork has to merge.
- A fork's provider still has to be a kind the platform accepts (epic notes E7), which is #2's or the platform's.

## Alternatives Considered

- **nuget.org** — anyone restores without a token, but it's a package API and release process to maintain for
  consumers who can as easily fork.
- **GitHub Packages** — the same, and restoring needs a GitHub token even for public packages.
- **Publish later, when #3 needs it** — defers the same question; forking answers it now.
