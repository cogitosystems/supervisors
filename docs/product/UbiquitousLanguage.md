# Ubiquitous Language

The words specs, ADRs and code use. A design that needs a word missing here adds it.

| Term | Meaning |
|---|---|
| **Platform** | Cogito², the hosted control plane a supervisor connects to. |
| **Harness** | A gateway and its runtime, deployed for an account to run its agents. |
| **Release** | A published version of a harness runtime, with a bundle per runtime identifier. |
| **Bundle** | A release's archive for one runtime identifier (`rid`), named in an assignment by `address` and `sha256`, and signed. |
| **Setup** | The program in a bundle that installs and runs a harness on a machine. Cogito's, in cogito2. |
| **Supervisor** | A long-running process that serves an environment: it takes work from the platform and carries it out through its provider. |
| **Provider** | How a supervisor carries out work: `local` (this machine, under systemd), `azure` (a VM per machine in Azure), `aws` (an EC2 instance per machine), `gcp` (a Compute Engine VM per machine); privately `hetzner` and `debug`. Its name is the environment's **kind**, which the platform stores. |
| **Host** | The supervisor's program around a provider: command line, key sources, connection, preflight, work loop, catalogue. |
| **Environment** | Where harnesses run, of one provider kind; served by one or more supervisors. |
| **Catalogue** | What an environment offers: its environments and sizes, reported by the supervisor. |
| **Assignment** | A unit of work the platform gives a supervisor (deploy, update, restart, stop, start, remove), with an epoch. |
| **Machine** | What a provider keeps up to date beneath its harnesses (feature 0029, ADR-0043), named by the id the platform gives it and held by one supervisor (feature 0061, ADR-0075, ADR-0076): where its kind is machine-bound (`local`), the supervisor's own host; otherwise a server the platform provisions, starts, stops and deprovisions (`azure`'s, `aws`'s and `gcp`'s `machine-<id>`), which several of an account's harnesses share, each with its own gateway. Read with Setup's `machine-status` and reported to the platform at start, daily and after work on it; its latest logs read with Setup's `logs --latest` when the platform asks (feature 0088). |
| **Machine work** | A unit of work the platform gives a supervisor on one of its machines (feature 0029, ADR-0044): `configure` its updates to a level, `update` it, or `reboot` it, with an epoch, beside the harnesses' assignments. |
| **Preflight** | The supervisor's own check of what it is short of, reported to the platform. |
| **Connection key** | What a person copies from the web app to connect a supervisor: platform address, node id and enrolment token. |
| **Store** | Where the supervisor keeps its identity key and saved connection (`Store`): an encrypted file, `secrets.dat` (`file`, the default), or a secret each in a cloud's vault (`keyvault`, ADR-0035; `secretsmanager`, `aws`'s, ADR-0053; `secretmanager`, `gcp`'s, feature 0051), which needs no store key. A vault store is its variant's: its provider's registration gives the host the stores it opens (ADR-0055). |
| **Store key / key source** | The key that opens the store, and where it comes from (`--key-source`). |
| **Sealed key** | A harness's key encrypted by its supervisor to the public half of a key pair Setup's `install-key` made for one install (launcher contract `2.4`, ADR-0056): HPKE, opened once, on that machine, for that harness and purpose. A store key its supervisor holds always travels so; a connection key does where the launcher can't carry standard input secretly (`aws`'s Run Command). Setup keeps the store key sealed by `systemd-creds`. |
| **Weak host** | A machine whose store key is sealed with a secret on its own disk, having no TPM (ADR-0040): a copied disk opens its store. Reported (`key_protection` `disk`), and named in the work's reference (`no TPM`) where a cloud provider made it (ADR-0058). |
| **Key protection** | What protects the store, as a supervisor reports it in `key_protection` (ADR-0038): `hardware` (sealed with the TPM), `vault`, `platform` (released by Cogito² at every start), `account` (DPAPI), `disk` (sealed with a secret on the same disk), `configuration`. Each key source says its own; `systemd` says what its unit's `--key-protection` says (ADR-0039). Reported, never relied on. |
| **Protocol** | Everything between a supervisor and the platform: enrolment, heartbeat, the work stream, reports. |
