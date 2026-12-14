# Contributing

Contributions are welcome: issues, and pull requests.

## Licence

This repository is MIT ([LICENSE](LICENSE)). A contribution is licensed under MIT too, as the repository is. There is
no contributor licence agreement and no sign-off to add (ADR-0081).

## How work is done

Work goes issue → refinement → Ready spec → implementation ([docs/methodology/](docs/methodology/README.md)).

- **Start with an issue.** Say what's wrong or missing, and for whom. A small fix (a typo, a broken link, a clear bug
  with its test) can go straight to a pull request that names the issue.
- **A change of substance is refined first** into a Ready spec in [docs/features/](docs/features/README.md), with an
  ADR in [docs/architecture/](docs/architecture/README.md) for each material decision. The
  [Definition of Ready](docs/methodology/DefinitionOfReady.md) is the bar.
- **Commits are prefixed with the issue number**: `#42 A supervisor retries a refused enrolment once`.
- **`./build.sh` passes** before a pull request (see [Building](README.md#building)). CI runs it on x64 and arm64, and
  `main` takes a pull request only when both pass.
- **The [principles](docs/product/Principles.md) hold**: no plaintext secret at rest, non-breaking evolution, nothing
  runs unverified, providers act only on what they own, and this repository stands alone, restoring from nuget.org
  alone.

## A provider of your own

A provider for your own infrastructure belongs in a fork, not here: supervisors are extended by forking
(ADR-0006), and a fork adds a provider without editing this repository's files (see
[Adding a provider](README.md#adding-a-provider)). A provider that would serve everyone is welcome as an issue first.

## Security

Never report a vulnerability as an issue. See [SECURITY.md](SECURITY.md).
