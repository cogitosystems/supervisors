# ADR-0061: `local` runs bundles through a launcher of its own, which keeps the newest Setup it has verified

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-06 |
| Issue         | #40        |
| Supersedes    | ADR-0020; cogito2 ADR-0340 and the part of cogito2 ADR-0278 and ADR-0521 that make a gateway's Setup the launcher, for `local` |
| Superseded by | —          |

## Context

`local` reaches root through one sudoers rule naming `/usr/local/sbin/cogito-gateway-setup`, a gateway's Setup:
`install` places the one the official archive carries (ADR-0020, cogito2 ADR-0340), and each newer Setup installed
replaces it (cogito2 ADR-0521). That ties every supervisor release to a gateway pin, and paired them wrongly once (local
0.1.0's Setup spoke launcher contract `1.0`, its supervisor `2.0`). cogitosystems/releases ADR-0008 decided that the
official archive carries a launcher of the supervisor's own instead, and that no supervisor release names a gateway;
how it works is decided here.

Setup decides what to do by where it runs (cogito2 ADR-0278): beside no bundle it is a launcher, staging a bundle it is
given and running that version's Setup, running the harness's installed version's Setup otherwise, and answering
`status`, `install-key` and the machine targets itself; in an extracted bundle it stages that bundle; in
`/opt/cogito/gateway/<version>/` it runs the target. Every deploy reads `status` first, and its `connected` (which
depends on the key source the gateway was installed with) decides whether a connection key is fetched, which retires
the identity a kept data folder holds (cogito2 ADR-0298). A harness removed keeping its data, with no other harness on
the machine, leaves no version under `/opt` (cogito2 ADR-0521), but its connection is still there.

## Decision

**`local`'s launcher is `cogito-launcher`, built here and carried in every `local` archive, placed by `install` at
`/usr/local/sbin/cogito-launcher` and named by the sudoers rule. Given a bundle it verifies it with
`Cogito.Supervisor.Bundles` and runs the bundle's own Setup; it keeps the newest Setup it has so verified, and without a
bundle runs that one.**

- **With `--bundle <path>`**: it extracts the archive into `/var/lib/cogito/launcher/staging/<guid>/` (root, `0700`),
  verifies its signature and checksums against `BundleKeys` (the list `supervisor.pem` is written from), reads its
  manifest, refuses a runtime identifier that isn't the machine's and a manifest stating no launcher contract the
  supervisor speaks (ADR-0062), then runs `<extracted>/setup/Cogito2.Gateway.Setup` with the target and every option
  but `--bundle`, standard input passed through. That Setup, in an extracted bundle, stages itself into `/opt` and runs
  the staged version's (cogito2 ADR-0278, unchanged). Its output and exit code are the launcher's.
- **The resident Setup**: after a run with a bundle, whatever its exit code, the launcher keeps that bundle's Setup at
  `/var/lib/cogito/launcher/setup/Cogito2.Gateway.Setup` (root, `0755`, in a `0700` folder holding no `manifest.json`)
  when there is none or the bundle's version is higher in SemVer order than `/var/lib/cogito/launcher/launcher.json`'s
  `version`, written to a temporary name and renamed. Only forward, as cogito2 ADR-0521 had the launcher: an older
  Setup may not know a newer bundle's signer or targets. Then it deletes its staging folder.
- **Without a bundle**: it runs the resident Setup with the target, which is a Setup beside no bundle and so behaves as
  today's launcher does. With no resident (no bundle has been run through this launcher): `status --harness <id>`
  prints `{"installed":null,"key_source":null,"connected":false,"active":false,"runtime":null,"sandbox":null}`, and
  every other target is refused (`2`) saying no harness bundle has been run on this machine yet.
- **It refuses to run** (`2`) unless it is root, and its own file and the resident's, and every folder above them, are
  root's and writable by no one else (as Setup refuses, cogito2 ADR-0278). No option, variable or build makes it trust
  another key or another Setup.
- **`install`** places `cogito-launcher` from beside the supervisor (root, `0755`, a temporary name renamed) every
  time, replacing any it placed before: unlike a gateway's Setup, it is the supervisor's, and moves with it. It refuses
  an archive without it. The sudoers rule names `/usr/local/sbin/cogito-launcher`.
- **A machine set up by local 0.1.x is reinstalled.** Its gateways were installed through a gateway's Setup as
  launcher, and this launcher holds no resident to answer for them, so `install` refuses while any
  `/etc/cogito/gateway/*/setup.json` exists and `/var/lib/cogito/launcher/launcher.json` doesn't, naming the harnesses
  and saying to remove them (purging) and the old supervisor first. Principle 8: no migration is kept for a version
  barely in use.
- **`uninstall`** removes the rule; and the launcher and `/var/lib/cogito/launcher/` only when no
  `/etc/cogito/gateway/*/setup.json` remains, as today.
- `/usr/local/sbin/cogito-gateway-setup`, which Setup's `install` and `upgrade` still converge (cogito2 ADR-0521), is
  Setup's, and `local` neither reads, runs nor removes it. No rule names it. cogitosystems/cogito2#289 is asked to stop
  placing it when the supervisor's launcher runs Setup; nothing here waits for that.

## Consequences

- A supervisor release names no gateway, and a new gateway is a harness release alone. `install` needs no download.
- The trust root on a machine is the supervisor archive the person installed: its `BundleKeys` decide which bundles
  run. Rotating the bundle key is a supervisor release first (releases ADR-0008); Setup's own check of the same bundle
  stays (cogito2 ADR-0282), so its key list must hold the key too.
- `status` and the machine targets are answered by the newest Setup run on the machine, as before. A kept connection is
  seen after its last version goes, because the resident stays.
- `azure` and `aws` are unchanged: their machines' launcher is a gateway's Setup at
  `/usr/local/sbin/cogito-gateway-setup` (`SetupActions.LauncherPath`), placed by the bundle they run first.
- A harmless second root program, `/usr/local/sbin/cogito-gateway-setup`, lingers on `local` machines until cogito2#289.
- The launcher is a second executable in every `local` archive, self-contained, of tens of megabytes.

## Alternatives Considered

- **A launcher keeping no state, falling back to the newest Setup under `/opt`**: smaller, but a removed harness's kept
  connection is invisible once its last version goes, so its next deploy retires its identity.
- **The launcher stages and dispatches itself**, answering `status` and the machine targets: no gateway program on
  root's path at all, but Setup's layout and readings re-implemented here, and every change to them a launcher change.
- **Keeping the path `/usr/local/sbin/cogito-gateway-setup`**: Setup's `install` overwrites it until cogito2#289
  ships, and any Setup already released still would.
- **Using Setup's own converged `/usr/local/sbin/cogito-gateway-setup` as the resident**: less code, but cogito2 would
  have to keep placing it, and the resident would be a file this launcher never verified.
- **Falling back to `/opt` on a 0.1.x machine, or copying its old launcher in as the resident**: no reinstall, but a
  rule or a copy kept only for 0.1.x.
