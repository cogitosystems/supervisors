# ADR-0085: A redeploy takes no connection key, and Azure reads its settings back from the running app

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-14 |
| Issue         | #72        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

cogito2's upgrade wizard (cogitosystems/cogito2#324) upgrades a cloud supervisor by applying its template again at the
release's tag, from a fresh clone (Azure) or this repository's git source (Google Cloud), with only the version and
where it is deployed. Two templates stop it:

- `deploy/azure/main.bicep`'s `connectionKey` and `deploy/gcp/variables.tf`'s `connection_key` are required, though
  the key is read only while the store holds no connection (ADR-0023). AWS's `ConnectionKey` keeps its previous value.
- `deploy/azure/main.bicep`'s `settings` defaults to `loadTextContent('appsettings.json')`, the clone's example, which
  a redeploy puts in place of the owner's. Google Cloud's `settings_file` reads the tag's file too, but there that is
  wanted: a `gcp` supervisor offers the standard regions its release lists (cogito2 ADR-0596).

## Decision

- **The key defaults to empty** in both templates (`param connectionKey string = ''`, `connection_key` with
  `default = ""`). `Connection__InitialKey` is still set, empty: the supervisor reads an empty key as none
  (`SupervisorProgram.InitialKey`). A first deploy still gives it; nothing checks that it does.
- **Azure's settings are an object, given on a first deploy and read back on a redeploy.** `param settings object =
  {}`, given as `-p settings=@deploy/azure/appsettings.json`. Given, `string(settings)` is the app's `settings` secret,
  as today. Empty, a module `kept-settings.bicep` (scoped to the template's group) reads the existing app's secrets
  with `listSecrets()` and outputs the one named `settings` (`@secure()`), which the app is given back. The app, its secret and its
  mount are unchanged, so a supervisor deployed before this reads back what it runs with.
- **Changed settings** on Azure are a redeploy with `settings`; Google Cloud's stay the tag's file.

## Consequences

- An upgrade on Azure or Google Cloud is one command of version and place, as cogito2 feature 0324 R5 has it, and
  needs no step for a supervisor deployed before it.
- A first Azure deploy without `settings` fails, naming the app it couldn't find. The README's first command gives it.
- The deployer needs `Microsoft.App/containerApps/listSecrets/action`: *Contributor* has it, and the README already
  asks for more.
- The module's output is `@secure()`, so the settings aren't written into the group's deployment history; they are
  not secret (ADR-0033), but neither is there a reason to copy them there.
- A redeploy without the key sets `Connection__InitialKey` empty, a new revision as any version change makes.

## Alternatives Considered

- **A vault secret `<name>-settings`**, written when given, the app's secret a Key Vault reference. Editable in place,
  as AWS's SSM parameter is, but a supervisor deployed before it has none: its first upgrade needs the settings given,
  a manual step that cogito2's one-line command can't take. The vault holds values that aren't secret already
  (`<name>-supervisor-platform-url`, `<name>-supervisor-node-id`), but only ones the supervisor writes to its own store;
  this would be the first the template or the owner writes there.
- **The owner passes the settings file every time.** No template change, but no one-line upgrade.
- **Omitting `Connection__InitialKey` when the key is empty.** Cleaner configuration, but a conditional entry in the
  container's `env` for no behaviour the supervisor doesn't already have.
