# Supervisor

`cogito-supervisor`, the supervisor's `local` variant: a .NET Generic Host that runs as a **supervisor**: it enrols
with the control plane, then heartbeats to stay present.

Structurally this mirrors the harness's gateway, and both hold a copy of the same client library (cogito2
ADR-0261; here `Cogito.Supervisor.Connection`) for identity, enrollment and heartbeat. The difference is not cosmetic: on the control-plane side a supervisor is a
**separate principal over its own id space**, with its own records, repository and endpoints. A harness credential
cannot act on a supervisor.

See cogito2 feature 0006, cogito2 ADR-0008 and cogito2 ADR-0014 before changing how either enrols.

Source is under `src/`, its tests under `tests/`: this executable, `Cogito.Supervisor.Local`, is a `Main` that runs the
host library `Cogito.Supervisor.Host` with the provider `local` from `Cogito.Supervisor.Providers.Local`, and dispatches
`install` and `uninstall` to it (feature 0003); the providers' shared abstractions, their registration and the decisions
Setup is driven by are in `Cogito.Supervisor.Providers` (cogito2 ADR-0471, cogito2 ADR-0474).

```bash
dotnet run --project src/Cogito.Supervisor.Local -- --data <folder>
```

Outside Development it also needs `--key-source <source>`: see [The store key](#the-store-key).

On its first run it asks for a connection key, which an owner of an organization, or a person for themselves,
gets by adding a supervisor on the account's Supervisors page, in a new environment or one the account has; `--key <key>` gives it one without asking, and replaces one it already holds.
`Connection:InitialKey` (`Connection__InitialKey` in the environment) gives it one only while it holds none, and is
ignored once it does: for a runtime that starts it with the same settings every time, as a container's does (ADR-0023,
[deploy/container/](../../deploy/container/README.md)). `--key` wins over it.
The key, the supervisor's private key and its logs (`logs/supervisor-YYYYMMDD.log`, kept for 14 days, and
`logs/recent/`, the same lines as JSON, at most 10 MiB, which it sends when the platform asks for its log, ADR-0099)
stay in the data folder, so later runs need nothing but `--data` and the key source, and each supervisor on one machine needs a
folder of its own. Its connection settings bind from the configuration section `Connection` (it was `Platform` before cogito2 ADR-0261): the heartbeat interval,
and `Connection:Key`, which `--key` sets.

## Its work: deploying harnesses

The platform decides what each harness should be, and gives each harness's work to one supervisor of its
environment (cogito2 feature 0008, cogito2 ADR-0300):
the supervisor holds a signed event stream (`GET /supervisors/{id}/events`), reads its assignments on `ready` and on
each `work`, carries out each one through its **provider**, and reports each phase and how it ended. It decides
nothing of its own: an assignment it loses (`409`, `urn:cogito2:supervisor:assignment-lost`) it stops acting on.

Its provider is its variant's (ADR-0009): this one's is `local`, harnesses on this machine, a gateway each, installed
and run under systemd by Setup from the released bundle of its version, through the launcher (below). The provider is the kind it
reports when it enrols, which its environment adopts (cogito2 ADR-0305). A variant takes no `--provider`.

### The provider `local`

With `local` (cogito2 feature 0171), the machine holds **a gateway per harness**
([ADR-0028](../../docs/architecture/0028-setup-holds-a-gateway-per-harness.md)), each set up by Setup, the program
released with every harness version (cogito2's `gateway/README.md`, *Setting up a machine*), with its own service
(`cogito-gateway-<harness>`), user, data folder (`/var/lib/cogito/gateway/<harness>`), sealed credential and loopback
ports. The supervisor reaches root only by running its **launcher**, `/usr/local/sbin/cogito-launcher`, with
`sudo -n`, through the one sudoers rule its install writes, and names the assignment's harness to every target
(`--harness <id>`, 32 hexadecimal digits; [launcher contract `2.8`](../../protocol/launcher.md)). The launcher is the
supervisor's own, not a gateway's Setup
([ADR-0061](../../docs/architecture/0061-local-runs-bundles-through-a-launcher-of-its-own.md)): given a bundle, it
verifies its signature against the supervisor's bundle keys and runs that bundle's own Setup, and it keeps the newest
Setup it has so run to run the targets given no bundle. On a machine where no bundle has been run yet, it answers
`status` (nothing installed) and refuses the rest. Every action
first runs `status --harness`, which says what Setup holds of that harness (the version installed, whether its data
folder holds a connection, whether its gateway runs; cogito2 ADR-0343), and decides each step from that, so each is
safe to repeat:

| Action | The harness's gateway | What it runs, each with `--harness <id>` |
|---|---|---|
| deploy | runs at the version | nothing |
| deploy | is connected (its kept data, or an older version) | the bundle; `install --bundle` or `upgrade --bundle` |
| deploy | is not connected | the bundle; the harness's connection key; `install --bundle <b> --key -`, the key on standard input |
| update | is installed | the bundle unless it is at the version; `upgrade --bundle`; `start` or `stop` |
| restart, stop, start | is installed | that target |
| remove | is installed, or its data kept | `uninstall` (keeping its data) or `purge`, as the removal's *keep data* says |
| remove | is nothing | nothing |

No action touches another harness's gateway: a deploy never purges another's kept data to make room. A disabled
harness is installed and then stopped. An action for a harness with no gateway installed fails, saying so. A harness
whose id is not a GUID fails before the launcher runs. The connection key is fetched only for a gateway that is not
connected (a fetch is a new key, cogito2 ADR-0298), and reaches the launcher's standard input alone. One action runs at a
time on the machine, whichever harness it is for, so a long install of one harness delays work on another.

**Kept data.** A harness removed keeping its data leaves its folder, `/var/lib/cogito/gateway/<harness>`, on the
machine; deployed again, it comes back with its data and its connection, and needs no new key. It stays until the
harness is removed without keeping its data. Removed without it, nothing of the harness is left.

**Bundles** ([ADR-0019](../../docs/architecture/0019-local-takes-the-assignments-bundle.md)).
The version is the one the platform's owner made current (cogito2 spec 0007): with none, a deploy fails saying so. Its
release's bundles come with the assignment, each with its runtime identifier, address and SHA-256 (cogito2 ADR-0454);
the supervisor takes the one for this machine (`linux-x64` or `linux-arm64`), downloads it to
`<data>/bundles/<sha256>.tar.gz.part`, checks its SHA-256 and renames it to `<sha256>.tar.gz`. The work fails, naming
the release, when there is no bundle for this machine (`echo 1.0.0 has no bundle for linux-arm64`), the download fails
(its address and status), or the SHA-256 differs (both digests), and Setup is given nothing. It then reads the bundle's
`manifest.json`, nothing extracted or run, and fails the work when its Setup states no launcher contract this supervisor
speaks ([ADR-0062](../../docs/architecture/0062-a-bundle-states-the-launcher-contracts-its-setup-speaks.md): `Harness
release echo 1.4.0's Setup speaks launcher contract 3.0, and this supervisor speaks 2.6: a supervisor release that speaks
3 installs it.`); the harness keeps the version it has. A bundle stating none is driven as before. Once Setup has
installed or upgraded from it, whether it succeeded or not, `<data>/bundles/` is emptied, so a redeploy downloads it
again. The launcher checks its signature before anything in it runs, and Setup checks it again (cogito2 ADR-0282).

Its preflight has one check of its own: `setup` (`sudo -n` runs the launcher's `check`, which passes; on a machine where
no bundle has been run, that `sudo` runs the launcher, whose Setup checks the machine once a harness is deployed).

An environment of kind `local` is **one machine** (cogito2 ADR-0339):
the first supervisor to enrol with that kind holds it, a second supervisor is refused when it is added and when it
enrols (`409`, problem type `urn:cogito2:supervisor:machine-taken`; it prints the platform's words and exits **4**).
Each Pi, VM or desktop is its own environment, holding as many harnesses as its **`Capacity`** says
([ADR-0029](../../docs/architecture/0029-no-kind-holds-one-harness.md)): its owner sets it on the platform, which
refuses a harness beyond it, and it is unlimited until set. Set it to what the machine's CPU, memory and disk can run;
the supervisor checks neither. Deleting the supervisor frees the machine, and one added in its place deploys its
harnesses afresh.

**From local 0.1.x.** A machine set up by local 0.1.x, whose launcher was a gateway's Setup at
`/usr/local/sbin/cogito-gateway-setup`, is reinstalled ([ADR-0061](../../docs/architecture/0061-local-runs-bundles-through-a-launcher-of-its-own.md)):
`install` refuses it (exit 2, nothing changed), naming its harnesses, while any `/etc/cogito/gateway/<harness>/setup.json`
exists and `/var/lib/cogito/launcher/launcher.json` doesn't. Remove each harness from the machine without keeping its
data, uninstall the old supervisor, and install again. A machine set up by a Setup that speaks launcher contract `1.0`
(one gateway, its state at `/etc/cogito/gateway/setup.json`) is reinstalled the same way.


## The store key

The supervisor keeps its secrets (its private key and its saved connection) in an encrypted file, `secrets.dat` in
its data folder. The file is opened with a **store key**, 32 random bytes, and the supervisor must be told where
that key comes from: `--key-source <source>` (or the configuration value `KeySource`, so a container can set it as
an environment variable). There is no default and nothing is detected
(cogito2 ADR-0263): a supervisor that
guessed, and found nothing, would make a new, empty store.

| `--key-source` | The key is | For |
|---|---|---|
| `systemd` | the systemd credential `store-key` (`$CREDENTIALS_DIRECTORY/store-key`), which the unit loads with `LoadCredentialEncrypted=` | Linux, as a service: [Installing on Linux](#installing-on-linux) sets it up |
| `dpapi` | made on the first start and kept as `secrets.key` in the data folder, protected by DPAPI for the current Windows user | Windows, for development |
| `configuration` | the configuration value `StoreKey`, the base64 of 32 bytes | development (user secrets), and orchestrators that inject secrets as environment variables |
| `cogito2` | held by Cogito² and released to the supervisor at every start | a host with nothing to seal a key with: [A weak host](#a-weak-host) |

No source keeps the key in plaintext on disk, and it is never logged or printed. With no source named, no key, or a
key that does not open the store, the supervisor does not start: it says why, naming the source, and exits with
code **2**. It logs the source it used at each start.

A supervisor is throwaway: if its store key is lost, delete the supervisor on the Supervisors page and add it again.

`EncryptionKey`, which held the key before, is no longer read; a supervisor that still has it set says so in its log.

### A weak host

A Raspberry Pi without a TPM, a bare container or a VM with no cloud identity has nothing to seal a key with. The
platform makes a store key for every supervisor when it is added, and holds it
(cogito2 ADR-0276); on such a host
the supervisor asks for it at **every start**, exactly as a gateway does, so disabling or deleting the supervisor
stops its next start. Nobody reads or sets a supervisor's key.

```bash
cogito-supervisor --data <folder> --key-source cogito2 --key <connection key>     # the first start
cogito-supervisor --data <folder> --key-source cogito2                            # every start after
```

- The request is signed with the supervisor's identity key, and the answer is sealed to a key made for that request
  (cogito2 ADR-0270).
  Because the key must be asked for before the store can open, the identity key and the connection live **beside**
  the store, not in it. Installed, they are sealed to the machine as the systemd credential `identity`, which its unit
  decrypts into `$CREDENTIALS_DIRECTORY` and the supervisor reads first
  ([ADR-0045](../../docs/architecture/0045-a-weak-hosts-identity-is-sealed-and-cogito2-is-the-default.md)). Run by
  hand, they are in `<data>/identity.json` (`0600`), the one exception to *no plaintext secrets at rest*: an identity
  key protected only by file permissions (cogito2 ADR-0266). The supervisor logs which it read at every start, and
  warns of `identity.json`.
- A sealed identity takes no new connection key at start: `--key` (or `Connection:InitialKey`) naming another
  connection is refused (exit 2) before the platform is asked, since the supervisor can't seal and a plaintext identity
  beside the sealed one would undo it. Reinstall it with the new key (`sudo ./supervisor.sh uninstall`, then install).
- It cannot start while the platform is unreachable: it tries for a minute, then stops with exit code 2, and its
  service manager starts it again. A refusal stops it with the heartbeat's exit codes: 3 refused until allowed, 4 another
  kind, 5 refused for good (see [Kind, and being refused](#kind-and-being-refused)).
- `supervisor.sh install` installs a weak host on every machine unless told otherwise, connecting it as it installs
  and sealing its identity ([Weak hosts, the default](#weak-hosts-the-default)). With `--key-source systemd` it seals a
  key the supervisor makes instead, and the key the platform holds for it goes unused.

### Development

`appsettings.Development.json` names the source `configuration`, so `dotnet run` needs only a key in the user-secrets
store `cogito-supervisor-host`:

```powershell
$key = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
dotnet user-secrets set StoreKey $key --id cogito-supervisor-host
```

On Windows there is also nothing to set up at all with DPAPI:

```powershell
cogito-supervisor --data .\sv --key-source dpapi
```

The first start writes `.\sv\secrets.key`, which only the Windows account that made it, on that machine, can open:
the folder copied to another account or machine opens nothing (exit code 2). It will not make a new key for a folder
that already holds a `secrets.dat` and no `secrets.key`. On any other system `dpapi` is refused.

### Archives

`./build.sh archive`, at the root of this repository, writes a **supervisor archive** for `linux-x64` and `linux-arm64`,
`artifacts/archives/supervisor-local-<version>-<rid>.tar.gz`: the supervisor as one self-contained file (the machine needs no
.NET), its `appsettings.json` and `supervisor.sh`, both programs executable, and its `inputs.json` (what it is, for the releases repository). Official archives, signed and
carrying Setup, are published to `https://downloads.cogito2.ai/supervisor/` and installed in one line ([Installing](../../README.md#installing)).
An archive built here carries no Setup, so installing from it needs a launcher placed by hand first
([Setup](#the-store-key)); extract it where a service can read it:

```bash
sudo mkdir -p /opt/cogito/supervisor
sudo tar -xzf supervisor-local-<version>-<rid>.tar.gz -C /opt/cogito/supervisor --no-same-owner
```

### Installing on Linux

On a Linux machine with systemd 250 or later, the supervisor installs itself as a service
(cogito2 ADR-0264). Put its folder where a service can
read it (not under `/home` or `/root`; `/opt/cogito/supervisor`, say), add a supervisor in the web app, and run:

```bash
cd /opt/cogito/supervisor
sudo ./supervisor.sh install --data /var/lib/cogito/supervisor --key <connection key>
```

A folder built by hand rather than extracted from a supervisor archive needs `chmod +x supervisor.sh cogito-supervisor`
first.

Without `--key` it asks for the connection key. It first refuses (exit 2, nothing written) a machine without `sudo`,
`visudo` or `/etc/sudoers.d`, a folder without `cogito-launcher` beside `cogito-supervisor`, and a machine set up by
local 0.1.x ([above](#the-provider-local)).

**A machine that can't sandbox an agent is refused too**
([ADR-0101](../../docs/architecture/0101-the-local-installer-refuses-a-machine-without-the-sandboxs-controllers.md)):
one without cgroups v2, or whose `/sys/fs/cgroup/cgroup.controllers` lacks `cpu`, `memory` or `pids`, which a harness's
sandbox needs to limit each agent ([launcher contract](../../protocol/launcher.md#the-sandboxs-controllers)). It says
why, from `/proc/cmdline` and `/proc/device-tree/model`: a controller the kernel doesn't offer, or one the kernel
command line disables (`cgroup_disable=<c>`), with the fix. On a **Raspberry Pi**, whose firmware disables the memory
controller, it offers at the terminal (`/dev/tty`, even under `curl … | sh`) to add `cgroup_enable=<c>` to the one line
of `/boot/firmware/cmdline.txt`, copying the file first to `cmdline.txt.before-cogito`
([ADR-0102](../../docs/architecture/0102-on-a-raspberry-pi-the-installer-offers-to-enable-the-controller-and-then-to-reboot.md)).
Accepted, it makes the change, installs, and at the end asks whether to reboot now; a harness can be deployed only
after the reboot. With no terminal, or declined, it is refused with the line to add by hand. Setup holds the same rule,
and refuses a deployment on such a machine (cogito2 ADR-0695).

**The key source is `cogito2` unless you name `systemd`**
([ADR-0045](../../docs/architecture/0045-a-weak-hosts-identity-is-sealed-and-cogito2-is-the-default.md), superseding
[ADR-0040](../../docs/architecture/0040-a-supervisor-without-a-tpm-installs-as-a-weak-host.md)'s choice by the
machine). By default the supervisor is installed as a [weak host](#weak-hosts-the-default), whose key Cogito² releases
at every start, so that disabling it in the web app stops it, and whose identity is sealed to the machine. `--key-source
systemd` seals the store key to the machine instead, for a machine that must start while the platform is unreachable.
Install asks `systemd-creds has-tpm2` whether systemd has a TPM, and seals with it where it has, whichever it seals. Any
other `--key-source` is refused (exit 2) before anything is made.

**The launcher.** Every `local` archive, official or built here (`./build.sh archive`), carries `cogito-launcher` beside
`cogito-supervisor` ([ADR-0061](../../docs/architecture/0061-local-runs-bundles-through-a-launcher-of-its-own.md)); no
archive carries a gateway's Setup, and no supervisor release names a gateway. As root it:

1. with `systemd`, makes a store key, opens the store in the data folder with it and saves the connection there, and
   seals the key with `systemd-creds` to `/etc/credstore.encrypted/cogito-supervisor-store-key`: with
   `--with-key=host+tpm2` where systemd has a TPM, with `--with-key=host` where it hasn't (named with
   `--key-source systemd`). A TPM systemd says it has and can't seal with fails the install, before any unit is
   written;
   with `cogito2`, connects the supervisor instead and seals its identity to
   `/etc/credstore.encrypted/cogito-supervisor-identity` the same way ([Weak hosts, the default](#weak-hosts-the-default));
2. creates the system user `cogito-supervisor`;
3. places the launcher `/usr/local/sbin/cogito-launcher` (root's, `0755`) from beside the supervisor, every time,
   replacing one an older supervisor placed; and writes `/etc/sudoers.d/cogito-supervisor` (`0440`), checked with
   `visudo -cf` before it is moved into place, holding the one rule
   `cogito-supervisor ALL=(root) NOPASSWD: /usr/local/sbin/cogito-launcher`: the supervisor's user may run that one
   root-owned program, which runs only a Setup from a bundle it has verified, or the one it kept from one, and nothing
   else;
4. writes `/etc/systemd/system/cogito-supervisor.service`, which runs the supervisor as that user with
   `--key-source systemd --key-protection hardware` (or `disk`, [below](#weak-hosts-the-default)) and the credential
   `store-key`, or with `--key-source cogito2` and the credential `identity`, confined to its data folder, and not
   restarted on the exit codes that
   need a person (`RestartPreventExitStatus=2 3 4 5`; a weak host's `3 4 5`, so that one that couldn't reach the
   platform is started again). It leaves out `NoNewPrivileges` and
   `ProtectSystem`, which would stop `sudo` and Setup
   (cogito2 ADR-0341); it keeps
   its own user, `ProtectHome`, `PrivateTmp` and `ReadWritePaths`. `systemd-analyze security` scores it lower than
   a unit with them, deliberately;
5. gives the data folder to that user alone;
6. runs its [preflight](#its-preflight) as the service would (`systemd-run` as that user, with the sealed key, or a
   weak host's `--key-source cogito2` and its sealed identity) and
   prints it, before the service starts and takes the store's lock (cogitosystems/cogito2#169): a failed check is printed and
   does not fail the install. Its `setup` line says whether sudo runs the launcher;
7. enables and starts the service.

It then says how the key, and a weak host's identity, are protected: whether the TPM was used, or that it is a weak
host. Neither the key nor the identity is in any file, argument, unit or environment variable in plaintext.

It exits **0** once the service is started, **2** when it refused before making anything (or a weak host's platform
couldn't be reached), **1** when a step failed part-way, and, for a weak host only, **3**, **4** or **5** when the
platform refused it ([Kind, and being refused](#kind-and-being-refused)).

**How the key is protected.** `--key-protection` (the setting `KeyProtection`) records in the unit how the key was
sealed: `hardware` with the TPM, `disk` without. The supervisor can't tell from the credential, so it reports what
the unit says, with enrolment and its heartbeat, for its owner to see on the platform
([ADR-0039](../../docs/architecture/0039-the-installer-records-how-it-sealed-the-store-key.md)); it is read only with
`--key-source systemd`. Every other source says what protects it itself: `cogito2` the platform,
`dpapi` the account, `configuration` the configuration
([ADR-0038](../../docs/architecture/0038-a-supervisor-reports-its-key-source-and-what-it-means.md)). Any other value
is a warning, not a stop. A unit installed before the switch reports `systemd` and no protection: reinstall it, or add
the switch to its `ExecStart` by hand, as it was sealed (`systemctl edit --full cogito-supervisor`, then
`systemctl restart cogito-supervisor`):

```ini
ExecStart=/opt/cogito/supervisor/cogito-supervisor --data /var/lib/cogito/supervisor --key-source systemd --key-protection disk
```

An older install sealed with the TPM wherever systemd found one, so `systemd-creds has-tpm2` says which: `hardware`
where it succeeds, `disk` where it fails.

- **Your own store key.** `--store-key -` reads the key (the base64 of 32 bytes) from standard input, so that it is
  in no shell history and no process list: `… | sudo ./supervisor.sh install --data … --key … --store-key -`. It is
  how you install over a data folder you kept: an existing `secrets.dat` is opened only by the key it was made
  with, and install refuses any other. With `cogito2`, the default or named, it is refused (exit 2): the platform's
  key is the store's; pass `--key-source systemd` to give your own.
- **Its name.** `--name <name>` is what the supervisor is called in the web app (1 to 64 characters), written into its
  unit and sent once, when it enrols; without it, the machine's host name. Rename it in the web app afterwards
  ([ADR-0067](../../docs/architecture/0067-a-supervisor-names-itself-at-enrolment-and-stops-on-the-plan-limit.md)).
- **Several on one machine.** Give each a `--unit` (lower-case letters, digits and hyphens) and a folder of its own:
  `--unit edge-2` makes `cogito-edge-2.service`, the user `cogito-edge-2` and its own credential. (`--name` once
  named the unit; it names the supervisor now.)
- **Where it is deployed.** The unit tells the supervisor its `--unit`, `Environment=Deployment__unit=<unit>`, which it
  reports to the web app, so that upgrading or removing it there needn't ask (protocol `1.13`,
  [ADR-0090](../../docs/architecture/0090-a-supervisor-reports-its-deployment-setting-whole.md)). A unit installed
  before it reports it once installed again.
- **Already installed.** Install refuses a unit that has a unit or either credential; uninstall it first.

```bash
sudo ./supervisor.sh uninstall [--unit <unit>] [--delete-data]
```

stops and disables the service and deletes its unit and its sealed key, or a weak host's sealed identity. The data
folder is kept unless `--delete-data` is given; without the key it opens nothing, so keep it only if you hold the key
yourself. A weak host's folder opens again only through a new install with a connection key for the same supervisor,
whose key the platform holds. A `local`
supervisor's sudoers rule goes too, and the launcher and what it keeps (`/var/lib/cogito/launcher/`) with it unless any
gateway is installed (`/etc/cogito/gateway/<harness>/setup.json`), which its kept Setup answers for. No gateway is
touched: `sudo cogito-launcher uninstall --harness <id>` or `purge --harness <id>` removes one. A
`/usr/local/sbin/cogito-gateway-setup` that a gateway's Setup placed is Setup's, and is never touched.

#### Weak hosts, the default

On every machine the supervisor is installed as a **weak host** unless `--key-source systemd` is given
([ADR-0045](../../docs/architecture/0045-a-weak-hosts-identity-is-sealed-and-cogito2-is-the-default.md),
[ADR-0040](../../docs/architecture/0040-a-supervisor-without-a-tpm-installs-as-a-weak-host.md); cogito2 ADR-0266):
the platform holds its store key and releases it at every start ([A weak host](#a-weak-host)), so disabling or
deleting the supervisor in the web app stops it, and its identity, which asks for the key, is sealed to the machine.
The one-line installer does this unasked:

```bash
curl -fsSL https://downloads.cogito2.ai/supervisor/install.sh | sudo sh -s -- --key <connection key>
```

Install connects it there and then, as a gateway's `connect` does (cogito2 ADR-0271), before it makes the user, the
rule or the unit: a new identity is enrolled with the connection key, the platform releases the store key to it once,
and the store is opened or made with the key, which is then zeroed. The identity and the connection are never written
in the clear (a deleted file's blocks can be read back): install seals them with `systemd-creds encrypt
--name=identity`, on standard input, to `/etc/credstore.encrypted/cogito-supervisor-identity` (root's, `0600`), with
`--with-key=host+tpm2` where systemd has a TPM and `--with-key=host` where it hasn't. A seal that fails ends the install
before the unit is written; the connection key is spent by then, so reissue it in the web app, uninstall, and install
again. The unit loads the credential with `LoadCredentialEncrypted=identity:…`, and systemd decrypts it for the service
alone, into memory that is never swapped. A refusal ends the install with the platform's words and its exit code (3, 4
or 5); a platform it can't reach is tried for a minute, then the install exits 2; either way, nothing but the data
folder is made, and installing again into the same folder works. A `secrets.dat` in the folder that the platform's key
doesn't open, made by an install that sealed its own, is refused (exit 2): uninstall with `--delete-data`, or install
into an empty folder.

What it covers, which install states as it ends: with a TPM, a copied disk opens nothing, and a stolen machine is cut
off once the supervisor is disabled. Without one, the identity is sealed with the secret on the same disk, so whoever
has the disk can still ask for the key until the supervisor is disabled. Either way it can't start while the platform
is unreachable: its unit restarts it every 10 seconds until it can, and not after a refusal.

A machine that must start offline seals its store key instead, `--key-source systemd`: with the TPM where there is one,
and otherwise with the secret on its disk (`--with-key=host`), when install says whoever has the disk has the key, for
good. Its unit carries `--key-protection hardware` or `disk`, so its owner sees it on the platform too.

**Rekeying.** A supervisor whose connection key is reissued is reinstalled, not given `--key` at start, which a sealed
identity refuses:

```bash
sudo ./supervisor.sh uninstall
# reissue its connection key in the web app, then
sudo ./supervisor.sh install --data /var/lib/cogito/supervisor --key <new connection key>
```

**A weak host installed before.** One installed before its identity was sealed keeps its unit and
`<data>/identity.json`, which it reads (and warns of) while there is no credential. Reinstall it as above to seal it;
the reinstall removes the `identity.json` it leaves behind.

**Moving an installed supervisor across.** A supervisor installed with `systemd`, before this, keeps its sealed key: its `secrets.dat` was made under a key of its own, which the platform's doesn't open, and
a key source can't change in place. Reinstall it:

```bash
sudo ./supervisor.sh uninstall --delete-data
# reissue its connection key in the web app, then
sudo ./supervisor.sh install --data /var/lib/cogito/supervisor --key <new connection key>
```

Its data folder holds only its identity, its saved connection, logs and a bundle cache, so nothing is lost: it is the
same supervisor on the platform, with a new identity, and the harnesses' gateways on the machine are untouched.

### `keyvault`, removed

The key source `keyvault`, a store key in an Azure Key Vault secret, is gone
([ADR-0055](../../docs/architecture/0055-a-variant-gives-the-host-its-stores-and-the-host-carries-no-cloud.md)): no
executable carries a cloud's code but its own provider's. A supervisor started with `--key-source keyvault` stops with
exit code **2**, saying so. Reinstall it with `--key-source systemd` (or `cogito2` where nothing can seal a key) and a
new connection key from the web app. For a supervisor in Azure, run the `azure` variant, whose store is the vault
itself ([deploy/azure](../../deploy/azure/README.md)).

## Its preflight

Before it is given work, a supervisor checks it has what it needs (cogito2 feature 0169,
cogito2 ADR-0329).
Each check reads, or writes a probe it deletes at once, and changes nothing:

| Check | Passed | Warning | Failed |
|---|---|---|---|
| `platform` | `GET {platform}/health` answers `200` within 10 s | | unreachable, timed out or another answer |
| `secret-store` | the store reads back the identity key (or holds none before its first connection) | | the read throws, or no key once it has connected |
| `disk` | 5 GiB or more free on the data folder's volume | under 5 GiB | under 1 GiB |
| `data-folder` | `<data>/harnesses` exists or is made, and a probe file is made and deleted there | | either fails |
| `setup` (`local`) | `sudo -n` runs the launcher's `check`, which passes | | not Linux x64 or arm64, no launcher, sudo refuses it, or its `check` fails (its failing lines are in the message) |
| `catalogue` | every size its configuration lists is one of the provider's types in its environment | | a configured size's type is not the provider's there (each is named) |

Each check is bounded at 10 s; one that hangs or throws is failed with why. It runs **when it starts**, before it
connects, and prints every check that did not pass (`  failed  setup: …`); it starts regardless. Once
connected it runs and reports them to the platform every 15 minutes (`Preflight:Every`), when an owner presses
*Check now*, and after an action it reports failed. The platform gives no work to a connected supervisor whose latest
preflight has a failed check, and shows it **not ready** with its checks; a warning is shown and excludes nothing.

`check` runs the preflight alone, with the settings it runs with, and starts nothing:

```bash
cogito-supervisor check --data <folder> --key-source <source>
```

It prints every check and exits **0** when none failed, **6** when one did, or **2** when the store does not open. It
neither enrols nor reports. A running supervisor holds its store, so stop it first, or press *Check now* in the web app.

## Its machines

A provider that has machines keeps the platform told what each is, so that its owner sees whether it is up to date
(feature 0029, [ADR-0043](../../docs/architecture/0043-a-provider-that-has-machines-reports-them-daily.md)): `local`'s
one machine is its environment, named by the machine's location, and `azure`'s are its harnesses' VMs.
The supervisor reads each with Setup's `machine-status` ([launcher contract `2.2`](../../protocol/launcher.md#machine-status)),
which changes nothing, and reports it, `POST /supervisors/{id}/machines/report` (signed for `cogito2-machine-report`,
[machines.md](../../protocol/machines.md)): its operating system, the updates pending and how many are security updates,
whether a reboot is required, when it was last updated and booted, and the maintenance level Setup last configured. It
reads them **at every start**, once it has enrolled, **once a day** after that, and **after any harness action** on the
machine ends. Each read is logged:

```text
Machine environment default: ubuntu 24.04, 12 pending (3 security), no reboot needed.
```

A read never runs beside an action or machine work on the same machine: on `local` it waits for the one under way, and
none starts until it ends. A machine that can't be read now (a stopped harness's deallocated VM), or whose Setup refuses
`machine-status` (one older than launcher contract `2.2`, which is too old to report the machine, or a machine with
neither `apt` nor `dnf`), is logged and not reported, and is read again at its next read. A platform that doesn't know
the route answers `404`, which is logged as a warning; the machine is reported again at its next read.

### Its machines' logs

When the platform asks for a machine's latest logs, or a harness's on it (feature 0088, protocol `1.15`,
[logs.md](../../protocol/logs.md)), it says `logs` on the supervisor's stream; the supervisor takes the asks,
`POST /supervisors/{id}/logs/take` (signed for `cogito2-logs-take`), and also takes any at each `ready`. Each ask is
answered once, `POST /supervisors/{id}/logs` (signed for `cogito2-logs`), with what Setup's `logs --latest`
([launcher contract `2.8`](../../protocol/launcher.md#logs)) read: the newest entries of the gateway's, runtime's and
sandbox's journals and the machine's own, each with its time, level, source and log. A read is not work: it holds no
slot, sends no step and no report, and runs **beside** an action or machine work on the same machine, so a stuck install
can still be diagnosed; one read runs at a time a machine. Each entry is redacted of the supervisor's own keys and of a
password in an address before it leaves, and the oldest are left out until the answer is at most 256 KiB. Each answer is
logged, never its entries:

```text
Logs 5d4c3b2a19084f7e8d6c5b4a39281706 of harness a1b2c3d4e5f64a5b9c8d7e6f5a4b3c2d on machine 3f8e7d6c5b4a49388271605f4e3d2c1b: done in 412 ms, 87 entries, 1 missing.
```

A machine it doesn't hold, or ids not of the protocol's form, is answered `failed` with nothing run; a scope it doesn't
know, `unknown`; a machine that can't be reached (a stopped VM), `unreachable`; a Setup older than launcher contract
`2.8`, `too_old`. `local` reads its own machine; `azure` reads on a second run command, `cogito-logs`, so a read never
waits for or cancels `cogito-setup`, and with 4,000 bytes of the output it allows; `aws` and `gcp` read through SSM and
SSH with 23,000.

### Its machines' work

The platform keeps each machine up to date at the level its environment's owner chose, and gives the supervisor
**machine work** to do it, read with its harnesses' assignments (`GET work`'s `machines`, protocol `1.6`,
[machines.md](../../protocol/machines.md#machine-work), [ADR-0044](../../docs/architecture/0044-machine-work-is-carried-out-through-the-machine-provider.md)).
The supervisor carries out each piece with Setup's machine targets ([launcher contract `2.3`](../../protocol/launcher.md#the-machines-work)),
under the same one-at-a-time as its actions, and reports it, `POST /supervisors/{id}/machines/work/report` (signed for
`cogito2-machine-work-report`):

- **`configure`** runs `machine-configure --maintenance off|security|managed`, which writes Setup's own files for the
  level; then the machine is read and reported, with the level as its `maintenance`, and the work ends `done`.
- **`update`** runs `machine-update`, which installs the pending updates with every harness left running; then the
  machine is read and reported, and the work ends `done`. An update that would leave a dependency below what an
  installed version needs fails, with Setup's line naming the package.
- **`reboot`** reports `rebooting` and reboots the machine; no `done` follows, since the platform ends the work once the
  machine reports a later boot and its harnesses beat again. On `local`, `machine-reboot` reboots the machine the
  supervisor runs on, which goes down with it and reports the machine when it starts again; it remembers the reboot in
  its data folder (`machine-reboot`), so that the same work, still live then, isn't run again. On `azure`, the VM is
  restarted through Azure, and the machine read and reported once its agent is back.

A Setup older than launcher contract `2.3` refuses each target as unknown, and the work fails, saying Setup is too old
for it. A provider without machines (`process`) fails each piece at once, saying so.

## Its catalogue: the environments and sizes it deploys into

A supervisor is added to its account alone, and **its configuration declares the environments it deploys into**
(cogito2 feature 0244, cogito2 ADR-0459 to cogito2 ADR-0462). Once it has enrolled it reports its **catalogue**, `POST /supervisors/{id}/catalogue`
(signed for `cogito2-catalogue`), at every start and again whenever what it composes changes (it compares at every
preflight run), retrying with the preflight's backoff. The platform joins it to the environment of its account, its
kind and each location it declares, making any there is not, and takes it out of any it no longer declares.

The section `Catalogue` says what it declares, and a configuration that is not a catalogue prints why and exits **2**:

| Provider | Configuration | Declares |
|---|---|---|
| `local` (machine-bound) | none: its environment is this machine | one environment, its machine, offering one size, `default`, the machine as it is: its logical processors, memory, the data folder's volume total and free, architecture and operating system |
| a cloud provider (cogitosystems/cogito2#173) | `Catalogue:Environments`: `[{ Region, DisplayName, Tier, Sizes: [{ Key, DisplayName, Tier, Type, Default }] }]` | each environment listed, offering the listed sizes whose provider `Type` it has there, or every type it has when none are listed |

Regions and size keys are slugs (`[a-z0-9][a-z0-9-]{0,62}`). A machine-bound provider given `Environments`, a cloud one
given none, a region repeated, `Catalogue:Environment` or an environment's `Key` (which named environments before
protocol `1.9`), or two sizes marked `Default` in one environment, is a configuration error. A size's specification is
the provider's, never typed. An environment's default size is the one marked `Default`, else the first listed, else
the smallest by vCPU, then memory, then disk. A harness made with no size named is made at it, and keeps the size it
was made at for good; an assignment names the environment's location and the harness's size.

**An environment is where it is, not a name it is given** (protocol `1.9`,
[ADR-0064](../../docs/architecture/0064-an-environment-is-named-by-a-location-its-supervisor-derives.md)): a `local`
supervisor's one environment is named by its location, this OS installation's machine id (`/etc/machine-id`) made
app-specific under a context every supervisor shares
([ADR-0065](../../docs/architecture/0065-a-location-is-an-app-specific-id-under-one-published-uuid.md)):
`systemd-id128 machine-id --app-specific=63a1b00a387e49ad8f61bc9fe700976f` prints it, and its log says it at start. A
second machine of one account is another environment by itself. A machine with no machine id exits **2** saying how to
make one; a machine cloned from an image that kept its machine id reports another machine's location and is refused
(`409` `urn:cogito2:supervisor:machine-taken`, logged as an error): make it a new one (`sudo rm /etc/machine-id && sudo
systemd-machine-id-setup`) and start it again. A catalogue declaring an environment that a
supervisor of kind `local` reporting another `machine_bound` created is refused the same way (`409`
`urn:cogito2:supervisor:kind`, the platform's words logged as an error): it isn't sent again until it changes, and the
supervisor keeps running. A supervisor installed again on the same OS installation finds its
environment again; a machine that replaces one, or an OS installed again, is a new environment.

## Kind, and being refused

When it enrols it reports the provider it runs harnesses on, `local`, which is the **kind** of every environment it
declares (cogito2 ADR-0254, cogito2 ADR-0459), and what the kind means (ADR-0012): it is machine-bound, so an environment of
it is the first supervisor's machine (cogito2 ADR-0339). How many harnesses it holds is the environment's `Capacity`,
not the kind's (ADR-0029). What it sends, and every refusal, is in
the [protocol](../../protocol/README.md).

The platform **refuses** a supervisor it no longer accepts, and says why (cogito2 feature 0170, cogito2 ADR-0333, cogito2 ADR-0334), in this
order: it was **deleted** (told so for a day, then unknown); its **tenant is not enabled**; its **account was removed**
(an organization deleted); or it is **disabled**, because its account's plan bounds how many of its supervisors are
enabled (cogito2 ADR-0255). By default the supervisor then **stops** rather than keep asking. Its saved connection and key
still work, so once it is let back in a person starts it again with the same `--data` folder.

| Exit code | Why it stopped | What to do |
|---|---|---|
| `2` | It has no store key, or the key does not open its store | See [The store key](#the-store-key): name the source, and give it the key the store was made with |
| `3` | Refused until allowed: it is disabled, its tenant is not enabled, or its account was removed | Enable it on the Supervisors page (the plan may need room), or have the tenant enabled or the organization restored, then start it again |
| `4` | Its environment is of another kind, or is another supervisor's machine (the platform's words are printed) | Add a supervisor to an environment of its own kind, or to a new one |
| `5` | Refused for good: it was deleted | Nothing lets it back in: remove it from the machine |

It logs the reason, the exit code and what to do, and prints them. Under a service manager, do not restart it on those
codes; the unit `install` writes has this, and for a unit of your own:

```ini
[Service]
Restart=on-failure
RestartPreventExitStatus=2 3 4 5
```

A weak host's unit holds `3 4 5`: its `2` is a platform it couldn't reach, and it is started again until it can
([Weak hosts, the default](#weak-hosts-the-default)). A unit installed before cogito2 feature 0170 holds `2 3 4`:
install it again, or add `5`.

**Run unattended**, under a runtime that starts it again whatever its exit code (a container under `always` or
`unless-stopped`), give it `--on-refusal wait` (or the configuration value `OnRefusal=wait`). It then stays up when it
is refused: it logs the refusal, takes no work and reports nothing, asks again an hour later, and carries on by itself
once it is let back in. Refused for good, it asks no more and says so in its log once a day. The default is
`--on-refusal exit`.

An id the platform does not know (a supervisor deleted over a day ago) is not a refusal: it asks again, waiting longer
each time, up to an hour.

See the [repository's README](../../README.md) for prerequisites and the full build.
