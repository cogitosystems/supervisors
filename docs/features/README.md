# Feature Specifications

Specs that pass the [Definition of Ready](../methodology/DefinitionOfReady.md) live here, numbered by their issue.
Drafts still being refined live in [`drafts/`](drafts/).

The work in progress is the epic [#11, the supervisors are open source](https://github.com/cogitosystems/supervisors/issues/11).
[`drafts/0011-epic-grounding.md`](drafts/0011-epic-grounding.md) checks its issues against the code and records the
order they're refined in.

## Index

| # | Feature | Status | Issue |
|---|---------|--------|-------|
| [0001](0001-the-supervisors-depend-only-on-public-libraries.md) | The supervisors depend only on public libraries | Complete | [#1](https://github.com/cogitosystems/supervisors/issues/1) |
| [0002](0002-the-supervisor-protocol-is-published-and-versioned.md) | The supervisor protocol is published and versioned | Complete | [#2](https://github.com/cogitosystems/supervisors/issues/2) |
| [0003](0003-providers-register-at-one-seam.md) | Providers register at one seam a fork can extend | Complete | [#3](https://github.com/cogitosystems/supervisors/issues/3) |
| [0004](0004-the-supervisors-are-built-and-tested-here.md) | The supervisors are built and tested here (the move) | Complete | [#4](https://github.com/cogitosystems/supervisors/issues/4) |
| [0005](0005-the-supervisors-are-tested-end-to-end-without-cogito2s-source.md) | The supervisors are tested end to end without cogito2's source | Complete | [#5](https://github.com/cogitosystems/supervisors/issues/5) |
| [0007](0007-supervisors-take-their-bundle-from-the-assignment.md) | Supervisors take their bundle from the assignment | Complete | [#7](https://github.com/cogitosystems/supervisors/issues/7) |
| [0008](0008-a-public-supervisor-image-runs-unattended.md) | A public supervisor image runs unattended | Complete | [#8](https://github.com/cogitosystems/supervisors/issues/8) |
| [0009](0009-the-azure-provider.md) | The azure provider | Ready | [#9](https://github.com/cogitosystems/supervisors/issues/9) |
| [0010](0010-the-aws-provider.md) | The aws provider (keys sealed to the machine, launcher contract 2.4 rewritten; Debian 13 with a TPM; the store seam; `azure` to the same state) | Ready | [#10](https://github.com/cogitosystems/supervisors/issues/10) |
| [0012](0012-official-supervisors-are-released-by-the-releases-repository.md) | Official supervisors are released by the releases repository (with #14's label) | Complete | [#12](https://github.com/cogitosystems/supervisors/issues/12), [#14](https://github.com/cogitosystems/supervisors/issues/14) |
| [0013](0013-the-supervisors-repository-is-made-public.md) | The supervisors repository is made public | Complete | [#13](https://github.com/cogitosystems/supervisors/issues/13) |
| [0016](0016-a-catalogue-refused-for-its-kind-is-not-retried.md) | A catalogue refused for its kind's behaviour is not retried | Complete | [#16](https://github.com/cogitosystems/supervisors/issues/16) |
| [0017](0017-a-fork-extends-the-supervisors-without-editing-their-files.md) | A fork extends the supervisors without editing their files | In Progress | [#17](https://github.com/cogitosystems/supervisors/issues/17) |
| [0018](0018-a-provider-is-given-the-catalogue.md) | A provider is given the catalogue the supervisor declares | In Progress | [#18](https://github.com/cogitosystems/supervisors/issues/18) |
| [0020](0020-a-local-supervisor-runs-several-harnesses.md) | A local supervisor runs several harnesses on its machine | Complete | [#20](https://github.com/cogitosystems/supervisors/issues/20) |
| [0024](0024-a-supervisor-reports-how-its-store-key-is-protected.md) | A supervisor reports how its store key is protected | Complete | [#24](https://github.com/cogitosystems/supervisors/issues/24) |
| [0025](0025-a-supervisor-without-a-tpm-installs-as-a-weak-host.md) | A supervisor on a machine without a TPM installs as a weak host | Complete | [#25](https://github.com/cogitosystems/supervisors/issues/25) |
| [0027](0027-setups-status-reports-the-harnesss-runtime-and-sandbox.md) | Setup's status reports the harness's runtime and sandbox (launcher contract 2.1, `versions.json`) | Complete | [#27](https://github.com/cogitosystems/supervisors/issues/27) |
| [0029](0029-a-supervisor-reports-its-machines-and-carries-out-machine-work.md) | A supervisor reports its machines and carries out machine work (two phases) | Complete | [#29](https://github.com/cogitosystems/supervisors/issues/29) |
| [0030](0030-a-weak-hosts-identity-is-sealed-where-it-can-be.md) | A weak host's identity is sealed where it can be | Complete | [#30](https://github.com/cogitosystems/supervisors/issues/30) |
| [0031](0031-a-supervisor-with-a-vault-holds-a-harnesss-store-key.md) | A supervisor with a vault holds a harness's store key when its owner chooses (protocol 1.7, launcher contract 2.4) | Complete | [#31](https://github.com/cogitosystems/supervisors/issues/31) |
| [0036](0036-a-supervisor-keeps-a-harnesss-key-while-its-archives-need-it.md) | A supervisor keeps a harness's key while its archives need it, and deploys a restore reading it (protocol 1.8) | Ready | [#36](https://github.com/cogitosystems/supervisors/issues/36) |
| [0038](0038-a-forks-variant-declares-the-cloud-packages-it-carries.md) | A fork's variant declares the cloud packages it carries (`<SupervisorClouds>`) | Complete | [#38](https://github.com/cogitosystems/supervisors/issues/38) |
| [0040](0040-the-local-supervisor-carries-its-own-launcher.md) | The local supervisor carries its own launcher, which runs the Setup of the bundle it is given (launcher contract 2.5) | Complete | [#40](https://github.com/cogitosystems/supervisors/issues/40) |
| [0041](0041-imachinescripts-describes-any-providers-channel-and-rights.md) | `IMachineScripts` describes any provider's channel and rights | Complete | [#41](https://github.com/cogitosystems/supervisors/issues/41) |
| [0048](0048-a-supervisor-reports-its-environments-locations-and-its-own-name.md) | A supervisor reports its environments' locations and its own name (protocol 1.9, two phases) | Complete | [#48](https://github.com/cogitosystems/supervisors/issues/48) |
| [0051](0051-the-gcp-provider.md) | The gcp provider (a VM per harness reached over SSH through OS Login from a Cloud Run worker pool in the VPC; a project per group; zones in turn, never another region) | Ready | [#51](https://github.com/cogitosystems/supervisors/issues/51) |
| [0052](0052-enrolment-carries-the-host-report-and-the-plan-refusals.md) | Enrolment carries the host report, and a supervisor understands the plan's refusals `kind-not-offered` and `not-official` (protocol 1.10) | Complete | [#52](https://github.com/cogitosystems/supervisors/issues/52) |
| [0059](0059-a-connection-key-may-be-a-token-alone.md) | A connection key may be a token alone, its supervisor's id derived from it (protocol 1.11) | Complete | [#59](https://github.com/cogitosystems/supervisors/issues/59) |
| [0061](0061-a-cloud-supervisor-makes-one-server-per-machine.md) | A cloud supervisor makes one server per machine, not per harness (protocol 1.12, launcher contract 2.6, two phases) | Complete | [#61](https://github.com/cogitosystems/supervisors/issues/61) |
| [0072](0072-a-redeploy-needs-no-connection-key-and-keeps-the-azure-settings.md) | A redeploy at a new version needs no connection key, keeps the Azure settings, and loses no resource (a `templates` check) | Ready | [#72](https://github.com/cogitosystems/supervisors/issues/72) |
| [0073](0073-a-cloud-supervisor-reports-each-stage-of-a-deploy.md) | A cloud supervisor reports each stage of a deploy (each wait it begins, with its limit) | Complete | [#73](https://github.com/cogitosystems/supervisors/issues/73) |
| [0075](0075-the-aws-and-gcp-supervisors-check-their-vcpu-quotas.md) | The aws and gcp supervisors check their vCPU quotas before a deploy (`aws-quota`, `gcp-quota`) | Complete | [#75](https://github.com/cogitosystems/supervisors/issues/75) |
| [0079](0079-a-supervisor-reports-where-it-is-deployed.md) | A supervisor reports where it is deployed (protocol 1.13, a `Deployment` setting) | Complete | [#79](https://github.com/cogitosystems/supervisors/issues/79) |
| [0080](0080-the-gcp-supervisor-bootstraps-its-vms-through-the-startup-script.md) | The gcp supervisor bootstraps its VMs through the startup script, and every cloud records its bootstrap in a status file | Complete | [#80](https://github.com/cogitosystems/supervisors/issues/80) |
| [0086](0086-the-local-installer-says-when-the-machine-cannot-sandbox-an-agent.md) | The local supervisor's installer says when the machine cannot sandbox an agent, and offers a Raspberry Pi the fix | Complete | [#86](https://github.com/cogitosystems/supervisors/issues/86) |
| [0087](0087-a-supervisor-reports-each-step-of-its-work.md) | A supervisor reports each step of its work, with its outcome and output (protocol 1.14) | Complete | [#87](https://github.com/cogitosystems/supervisors/issues/87) |
| [0088](0088-a-supervisor-fetches-a-machines-latest-logs-when-asked.md) | A supervisor fetches a machine's latest logs when it is asked to (protocol 1.15, launcher 2.8) | Complete | [#88](https://github.com/cogitosystems/supervisors/issues/88) |
| [0089](0089-a-supervisor-sends-its-own-latest-log-lines-when-asked.md) | A supervisor sends its own latest log lines when it is asked to (protocol 1.16) | Complete | [#89](https://github.com/cogitosystems/supervisors/issues/89) |
