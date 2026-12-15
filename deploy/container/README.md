# A supervisor in a container

A container variant (ADR-0009) is an image, `ghcr.io/cogitosystems/supervisor-<variant>:<version>`, for `linux/amd64`
and `linux/arm64` (ADR-0021). It runs the variant's single-file `cogito-supervisor`, the one its archive would carry
(ADR-0022), as the non-root user `1654`, on `mcr.microsoft.com/dotnet/runtime-deps:10.0-noble-chiseled`, which has no
shell or package manager. Its data folder, `/data`, is a volume: its secret store and its identity. Its settings come
from the environment, as any .NET setting does (`Section__Key`), or from a settings file mounted at `/settings`.

What the image sets (`build/container/Dockerfile`):

| Setting | Value | |
|---|---|---|
| `KeySource` | `cogito2` | The platform releases the store's key to the supervisor at each start, to the identity it enrolled (cogito2 ADR-0276), so nothing is provisioned for it. A deployment may name another source, as `keyvault`. |
| `OnRefusal` | `wait` | Refused, it stays up, does no work and asks again every hour, rather than exit and be started again by its runtime (cogito2 ADR-0333). |
| `Log` | `console` | Its log is its standard output, which its runtime collects (ADR-0037). `Log=file` writes it to `/data/logs` instead, a file a day kept for two weeks. |
| `SettingsFile` | `/settings/appsettings.json` | A settings file read when it is there, after the image's own and before the environment and command line (ADR-0033): mount a folder holding one at `/settings`. |
| entry point | `/app/cogito-supervisor --data /data` | Arguments after the image's name are added: `--key <key>`, for one. |

[`compose.yaml`](compose.yaml) is a worked example for any container variant: one supervisor, its own volume, restarted
unless stopped. Each variant's README says what its provider needs besides.

A supervisor reports where it is deployed from the setting `Deployment` (protocol `1.13`,
[ADR-0090](../../docs/architecture/0090-a-supervisor-reports-its-deployment-setting-whole.md)): each key its kind
reports, such as `Deployment__region=europe-west6`, in the environment or the settings file. It is optional, and the
web app asks for what it isn't told.

## Starting it

Add a supervisor in the web app, in an environment of the variant's kind, and put the connection key it shows in
`initial-key.env` beside `compose.yaml`:

```
Connection__InitialKey=<connection key>
```

Then:

```bash
VARIANT=<variant> VERSION=<version> docker compose up -d
```

`Connection__InitialKey` is read only while the volume holds no connection (ADR-0023): the supervisor enrols with it once
and keeps its connection in the volume, so it may stay set, and the container restarts, or is replaced, any number of
times without enrolling again. It's never logged. A connection key is used once, so once the supervisor has connected
the one in `initial-key.env` is spent; `docker inspect` shows it, as it shows any of a container's environment.

Its log is the container's:

```bash
docker compose logs -f supervisor
```

## Giving it a new key

A new connection key replaces the one it holds, and with it its identity, as `--key` always does:

```bash
docker compose stop supervisor
VARIANT=<variant> VERSION=<version> docker compose run --rm supervisor --key <new connection key>
# once it says it's connecting and the web app shows it present, Ctrl+C
VARIANT=<variant> VERSION=<version> docker compose up -d
```

`--key` wins over `Connection__InitialKey`, whatever that holds.

## When it's refused

A refused supervisor keeps running: `docker compose ps` shows it up, and nothing restarts it. It does no work and holds
no event stream, and its log says why and what would undo it:

- **Disabled** (or its tenant or account): it asks again every hour, and carries on by itself once it's let back in.
- **Deleted**: it asks no more and says so once a day. Remove it: `docker compose down --volumes`.
- **Its volume was lost**: the supervisor makes a new identity, which the platform doesn't know, and its spent initial
  key can't enrol one, so it's refused its store's key. It asks again every hour; give it a new key, as above.

It exits, and its runtime starts it again, only with `1`, a setting it doesn't take; `2`, no key source, a store key
that doesn't open its store, or a platform it couldn't reach for a minute as it started; or `4`, an environment of
another kind than its own. `docker compose logs` says which ([refusals](../../protocol/refusals.md#exit-codes)).
