# Principles

The fixed points a supervisor design is argued against. A spec that breaks one says so up front, with an ADR.

1. **No plaintext secrets at rest.** A supervisor's identity key and saved connection are held encrypted, under a store
   key from a key source (`systemd`, `dpapi`, `cogito2`, …), or in a cloud's vault (ADR-0035, ADR-0053), never in a
   readable file. A harness's key its supervisor holds reaches its machine only sealed to it (ADR-0056).
2. **Non-breaking evolution.** A supervisor that has connected keeps working across an upgrade: its stored data, its
   command line and exit codes, and the protocol it speaks. Breaking one is a versioned, stated change.
3. **The platform trusts nothing a supervisor reports for authorization.** What it reports (its host, its version, its
   catalogue) informs; its signed identity and the platform's own records decide.
4. **Nothing runs unverified.** A bundle is checked against its SHA-256 before it's used, and its signature before
   anything in it runs.
5. **Open source, with a private edge.** Everything a supervisor needs to build and run is public here, under MIT.
   Cogito's own providers (`hetzner`, `debug`), its signing key and its private libraries stay private (except the secret store, ADR-0004), and nothing
   public depends on them.
6. **Providers act only on what they own.** A provider never changes a machine, process or resource it didn't create
   and can't prove it created (a label, a unit name, a folder).
7. **This repository stands alone.** It builds, tests and releases without another repository's code, build tooling
   or test infrastructure. What it needs, it holds; the platform is reached only through the published protocol, and
   Setup only through a released bundle. Exceptions are temporary, named, and have an issue that removes them (today:
   `Cogito.Extensions.Secrets` from the private feed, removed by #1).
8. **As simple as it can be.** No argument, option, setting or abstraction unless it's strictly necessary. Nothing is
   kept only for compatibility when a reinstall will do, and a choice the variant or the environment already makes is
   not asked again.
