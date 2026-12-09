# ADR-0067: A supervisor names itself at enrolment (`Connection:Name`, its host name unless set), and stops when the plan limit refuses it

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-09 |
| Issue         | #48        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

cogito2 is to create a supervisor when it enrols, from a short-lived single-use key, rather than when its owner names it
in a form (cogitosystems/cogito2#300). Nothing names it up front, so it must say what it is called; the owner may rename
it afterwards. The plan limit is checked again at enrolment, since the plan may have changed since the key was shown.

A container's host name is not a name: on ECS on Fargate and Azure Container Apps it is a generated id, and Fargate
cannot set it.

## Decision

- **`name` at `POST /supervisors/{id}/enroll`**, optional, 1 to 64 characters: from `Connection:Name` when set, else
  the machine's host name (`Dns.GetHostName()`), cut to 64 characters; left out when neither gives one. It is sent only
  at enrolment: changing the setting afterwards changes nothing, and the owner renames the supervisor in the web app.
- **`--name <name>` on the command line sets it**, for every variant, as `--key` sets `Connection:Key`.
- **`local`'s install takes it too**: `supervisor.sh install --name <name>` writes `--name <name>` into the unit's
  `ExecStart`, so the first start enrols with it; without it, the host name. The unit's own name, which `--name` gave
  until now, is given by **`--unit <slug>`** on `install` and `uninstall` (and the installer script), defaulting as
  before. Nothing is live, so the flag changes meaning outright; an install script that passed `--name edge-2` for the
  unit passes `--unit edge-2`.
- **The cloud deployments set it**: `deploy/aws/supervisor.yaml` and `deploy/azure/main.bicep` take a
  `SupervisorName` parameter, defaulting to the stack's or the app's name, as `Connection__Name`. `deploy/container`
  leaves it to the host name unless `Connection__Name` is set.
- **A new refusal, `urn:cogito2:supervisor:plan-limit`** (`403`, at enrolment): the account's plan holds no more
  supervisors. The supervisor treats it as `disabled`: it exits **3**, or, with `--on-refusal wait`, waits and asks
  again, logging *the account's plan allows no more supervisors* and *remove one, or change the plan, then give this
  supervisor a new connection key* (the key it has may have expired by then). `Refusal.PlanLimit` joins
  `Refusals.FromProblemType`, with its reason and remedy.
- **The connection key is unchanged** (address, id, token).

## Consequences

- A supervisor appears in the web app named, without its owner naming it first.
- Two machines with one host name enrol under one name; the owner renames one (cogitosystems/cogito2#300's question).
- An older supervisor already reads the type as `disabled` (an unknown `403`), with `disabled`'s words.

## Alternatives Considered

- **Always the host name, no setting**: every cloud supervisor would appear under a generated id.
- **A default per kind** (`aws <group>`): a rule nobody could change but by renaming afterwards, and no better than the
  deployment's own name.
- **`local`'s `--display-name` beside the unit's `--name`**: nothing breaks, but two name flags side by side, and the
  shorter one not the name the owner sees. **`--name` setting both** (the unit's slug derived from it): renaming the
  supervisor would mean a differently named unit.
- **An exit code of its own for the plan limit**: the remedy is an owner's, as for `disabled`, and a service manager
  should treat both alike.
