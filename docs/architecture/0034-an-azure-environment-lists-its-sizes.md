# ADR-0034: An Azure environment lists its sizes; Azure says what each is

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-04 |
| Issue         | #9         |
| Supersedes    | —          |
| Superseded by | —          |

## Context

The supervisor's settings (`Catalogue:Environments`) name its environments and, for each, the sizes it offers, each
naming a provider type; an environment with none offers every type the provider has there, the smallest the default
(cogito2#244's rule, `CatalogueComposer`). For `azure` an environment is a region and a type a VM size. A region has
hundreds of sizes, more than the protocol's 200 per environment (`catalogue.schema.json`), and the smallest can't run
a harness.

## Decision

- **`azure` refuses an environment that lists no sizes**: `AzureRegistration.Validate` fails (exit 1), naming the
  environment and saying to list the VM sizes it offers, each with its `Type`.
- **Azure says what each size is**: `TypesAsync(region)` answers the sizes the subscription may use there (Resource
  SKUs: `virtualMachines`, not restricted for it, x64 or Arm64), with vCPUs, memory and architecture; the catalogue
  reports the listed ones with that specification.
- **Preflight fails `azure-sizes`** for a listed size the region doesn't offer the subscription, naming the size and
  the region.

## Consequences

- The owner chooses every size a harness can be, and names it; nothing in this repository curates Azure's sizes.
- A supervisor with an incomplete catalogue stops at start with a message, rather than declaring hundreds of sizes.
- The general rule (no sizes, every type) is unchanged for every other kind.

## Alternatives Considered

- **A built-in default list** — works unconfigured, but this repository then curates Azure's price list, which ages.
- **Every size, cut to the 200 smallest** — no configuration, but a catalogue nobody can choose from, and a default
  that can't run a harness.
