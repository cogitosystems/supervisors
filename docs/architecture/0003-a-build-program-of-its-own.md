# ADR-0003: The repository has a build program of its own

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-02 |
| Issue         | #4         |
| Supersedes    | cogito2 ADR-0049, for the supervisors |
| Superseded by | —          |

## Context

In cogito2, the supervisor is built by cogito2's one build program (cogito2 ADR-0049): Bullseye targets that select
parts by changed path, over the private `Cogito.Extensions.Build`. This repository stands alone
([Principle 7](../product/Principles.md)), so it can use neither. Its build covers more than `dotnet build` and
`dotnet test`: an arm64 smoke run now, and single-file archives per runtime identifier for #12.

## Decision

A small build program at `build/Build.csproj`, using Bullseye and SimpleExec from nuget.org, run by `build.sh` and
`build.cmd` at the root. Developers and CI run the same targets. CI's workflow calls targets and holds no build logic
of its own.

It has no path-based selection: the repository is one part.

## Consequences

- Local and CI runs are the same commands, so a CI failure reproduces locally.
- The build is code to own and test. It stays small: targets call `dotnet`.
- Nothing in it depends on another repository or a private package.

## Alternatives Considered

- **Plain `dotnet` commands in the workflow**, mirrored by shell scripts — nothing to maintain, but the arm64 smoke
  run and the archives would live as workflow YAML, and local and CI drift.
- **cogito2's build program, or `Cogito.Extensions.Build`** — ruled out by Principle 7.
