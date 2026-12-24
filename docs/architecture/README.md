# Architecture Decision Records

Every material choice made in [refinement](../methodology/Refinement.md) is recorded here with the
[ADR template](0000-adr-template.md).

- **Numbered sequentially in this repository**, in the order they are written, not by issue number.
- **Superseded, not edited.** A revisited decision gets a new ADR; both link to each other.
- **cogito2's ADRs are cited qualified** (`cogito2 ADR-0474`). Where an ADR here replaces one of cogito2's for the
  supervisors, it says so in *Supersedes*, and cogito2 marks its own.

## Index

| # | Decision | Status | Issue |
|---|----------|--------|-------|
| [0001](0001-the-supervisors-start-here-standalone-without-hetzner-or-process.md) | The supervisors start here standalone, without `hetzner` or `process`; no dependency either way until settled | Accepted | #4 |
| [0002](0002-the-code-arrives-as-a-fresh-import.md) | The code arrives as a fresh import, naming its cogito2 commit, without history | Accepted | #4 |
| [0003](0003-a-build-program-of-its-own.md) | A build program of its own (Bullseye, nuget.org only); CI runs its targets | Accepted | #4 |
| [0004](0004-the-secret-store-is-copied-from-cogito-extensions-secrets.md) | The secret store is copied in from `Cogito.Extensions.Secrets`, same format, its origin recorded; it drifts | Accepted | #1 |
| [0005](0005-cogito2-does-not-consume-this-repository.md) | cogito2 never consumes this repository; only private supervisor hosts do; the libraries here are named `Cogito.Supervisor.*` | Accepted — superseded in part by [0006](0006-nothing-is-published-as-a-package-supervisors-are-extended-by-forking.md) | #1 |
| [0006](0006-nothing-is-published-as-a-package-supervisors-are-extended-by-forking.md) | Nothing is published as a package; supervisors with providers of their own are built from forks; the private host tracks this repository | Accepted | #1 |
| [0007](0007-the-bundle-check-is-copied-from-setup.md) | The bundle check is copied in from Setup as `Cogito.Supervisor.Bundles`, free of Setup's host; a second copy of the trust root | Accepted | #1 |
| [0008](0008-providers-register-through-a-descriptor-in-one-list.md) | Providers register through a descriptor, in one list the host asks; no provider name in the host | Accepted — superseded in part by [0009](0009-each-provider-is-a-variant-with-its-own-executable.md) | #3 |
| [0009](0009-each-provider-is-a-variant-with-its-own-executable.md) | Each provider is a variant with its own thin executable over the host library, released on its own | Accepted | #3 |
| [0010](0010-the-protocol-is-written-down-here.md) | The supervisor protocol is written down here (`protocol/`: prose, schemas, vectors); cogito2 checks against a copy | Accepted | #2 |
| [0011](0011-the-protocol-is-versioned-by-its-rules-not-on-the-wire.md) | The protocol is versioned by its rules: additive within a major; a new major under a new route prefix, the old served twelve months | Accepted | #2 |
| [0012](0012-a-supervisor-reports-what-its-kind-means.md) | A supervisor reports what its kind means (`machine_bound`; `holds_one_harness` until ADR-0029) at enrolment; the platform stops inferring them from the name | Accepted | #2 |
| [0013](0013-the-supervisor-is-tested-end-to-end-against-a-stand-in-platform.md) | The supervisor is tested end to end against a stand-in platform speaking `protocol/`; the system end to end stays in cogito2 | Accepted | #5 |
| [0014](0014-each-tag-publishes-the-supervisors-builds-as-unsigned-inputs.md) | Each tag publishes the supervisors' builds as unsigned inputs (a GitHub Release) for the releases repository | Accepted | #12, #14 |
| [0015](0015-official-supervisors-are-signed-as-bundles-are.md) | Official supervisors are signed as bundles are, with the bundle key; checked by the installer or by hand | Accepted | #12, #14 |
| [0016](0016-a-supervisor-release-is-the-supervisors-version.md) | A supervisor release is the supervisor's version, published beside the harnesses under `supervisor/`, with an index | Accepted | #12, #14 |
| [0017](0017-the-installer-is-written-here-and-published-by-releases.md) | The one-line installer is written here, checks against keys written into it, and is published by the releases repository | Accepted | #12, #14 |
| [0018](0018-a-supervisor-reports-its-build-digest.md) | A supervisor reports its build digest; the platform labels it Official or Custom against the index, and nothing depends on the label | Accepted | #12, #14 |
| [0019](0019-local-takes-the-assignments-bundle.md) | `local` takes the assignment's bundle, checking its SHA-256; the derived address and `--releases` go | Accepted | #7 |
| [0020](0020-the-official-local-archive-carries-setup.md) | The official `local` archive carries Setup, added by the releases repository from a pinned gateway version; other archives place the launcher by hand | Superseded by [0061](0061-local-runs-bundles-through-a-launcher-of-its-own.md) | #7 |
| [0021](0021-container-variants-images-are-pushed-to-ghcr-per-tag.md) | Container variants' images are pushed to GHCR per tag; the test variant's never; official when the supervisor index lists them | Accepted | #8 |
| [0022](0022-an-image-runs-the-archives-executable.md) | An image runs the archive's self-contained single-file executable on `runtime-deps`, so its build digest labels it | Accepted | #8 |
| [0023](0023-an-initial-key-is-used-only-when-none-is-held.md) | `Connection:InitialKey` is used only when no connection is held, so a container is deployed in one step; `--key` still replaces | Accepted | #8 |
| [0024](0024-a-variant-is-declared-by-its-own-project.md) | A variant is declared by its own project (`SupervisorVariant`, `SupervisorContainer`); MSBuild checks it and tells the build program, so nothing in `build/` lists variants | Accepted | #17 |
| [0025](0025-only-this-repository-publishes-a-fork-publishes-its-own.md) | Only this repository's tags publish; a fork publishes its own variants from a workflow of its own, with `images-push --variant` | Accepted | #17 |
| [0026](0026-a-forks-rules-are-in-claude-rules-and-win.md) | A fork's own rules are in `.claude/rules/`, which this repository leaves empty, and win where they differ | Accepted | #17 |
| [0027](0027-the-catalogue-is-the-providers-and-their-context-carries-it.md) | The catalogue's types move to `Cogito.Supervisor.Providers`, and `ProviderContext` carries the catalogue the host read, so a cloud provider finds its type with `CatalogueComposer.TypeOf` | Accepted | #18 |
| [0028](0028-setup-holds-a-gateway-per-harness.md) | Setup holds a gateway per harness (launcher `2.0`, `--harness`), each with its own folder, ports and credential; `local` drives each by its harness, honours `KeepData` per harness, one action at a time | Accepted | #20 |
| [0029](0029-no-kind-holds-one-harness.md) | No kind holds one harness: `holds_one_harness` and `too-many-harnesses` go, and a machine-bound environment's `Capacity` says how many harnesses its machine takes | Accepted | #20 |
| [0030](0030-an-azure-harness-is-a-vm-driven-by-run-command.md) | An Azure harness is a VM of its own; the supervisor runs its launcher through managed Run Command, the connection key a protected parameter | Accepted | #9 |
| [0031](0031-an-azure-supervisor-acts-in-one-resource-group-it-is-given.md) | An Azure supervisor acts in one resource group it is given (*Contributor* there), on VMs named and tagged by harness, deleted with what they were made with | Accepted | #9 |
| [0032](0032-an-azure-harness-vm-has-a-public-address-and-admits-nothing.md) | An Azure harness's VM reaches out through a public IPv4 of its own and admits nothing; the supervisor makes a network per region | Accepted | #9 |
| [0033](0033-an-azure-supervisor-is-deployed-to-container-apps-with-its-key-in-key-vault.md) | An Azure supervisor is deployed to Container Apps by a template: one replica, its own identity and Key Vault, its settings mounted from a secret | Accepted; in part superseded by 0046 | #9 |
| [0034](0034-an-azure-environment-lists-its-sizes.md) | An Azure environment lists its sizes, required; Azure says what each is | Accepted | #9 |
| [0035](0035-a-supervisors-store-may-be-a-key-vault.md) | A supervisor's store may be a Key Vault, chosen by `Store` and `StoreUri`; no store key, no file | Accepted; in part superseded by 0046, 0055 | #9 |
| [0036](0036-a-stopped-azure-harness-vm-is-deallocated.md) | A stopped Azure harness's VM is deallocated, and started again by any action that runs it | Superseded by ADR-0075 | #9 |
| [0037](0037-a-container-logs-to-the-console.md) | A supervisor logs to files or the console, chosen by `Log`; the image chooses the console | Accepted | #9 |
| [0038](0038-a-supervisor-reports-its-key-source-and-what-it-means.md) | A supervisor reports its key source and what protects its store (`key_source`, `key_protection`, protocol 1.4); each source says its protection | Accepted | #24 |
| [0039](0039-the-installer-records-how-it-sealed-the-store-key.md) | The installer runs `has-tpm2` before sealing, seals explicitly, and records `--key-protection hardware` or `disk` in the unit | Accepted | #24 |
| [0040](0040-a-supervisor-without-a-tpm-installs-as-a-weak-host.md) | A supervisor on a machine without a TPM installs as a weak host (`install --key-source` overrides), connected at install as a gateway is | Accepted; its choice by machine superseded by 0045 | #25 |
| [0041](0041-launcher-contract-2-1-adds-the-runtime-and-the-sandbox.md) | Launcher contract 2.1 adds `runtime` and `sandbox` to `status`; a started harness's report names them, and they fail nothing | Accepted | #27 |
| [0042](0042-the-contracts-versions-are-in-protocol-versions-json.md) | The contracts' versions are in `protocol/versions.json`, and the prose agrees with it | Accepted | #27 |
| [0043](0043-a-provider-that-has-machines-reports-them-daily.md) | A provider that has machines lists and reads them (`IMachineProvider`); the supervisor reports each daily, after work, and at start | Accepted | #29 |
| [0044](0044-machine-work-is-carried-out-through-the-machine-provider.md) | Machine work is carried out through the machine provider; `local` reboots through Setup, `azure` through Azure | Accepted | #29 |
| [0045](0045-a-weak-hosts-identity-is-sealed-and-cogito2-is-the-default.md) | A weak host's identity is sealed with `systemd-creds`, never written in the clear, and `cogito2` is `install`'s default on every machine | Accepted | #30 |
| [0046](0046-an-organizations-azure-supervisors-share-one-vault-for-their-stores-and-harness-keys.md) | An organization's Azure supervisors share one vault for their stores (entries named apart by `StoreName`) and their harnesses' keys; `azure` holds keys and needs a vault store | Accepted | #31 |
| [0047](0047-a-supervisor-held-key-is-made-before-provisioning-and-read-by-the-vms-own-identity.md) | A supervisor-held key is made before provisioning, read by the VM's own identity alone, and deleted with the VM; protocol 1.7, launcher contract 2.4 | Accepted; in part superseded by 0056, 0059 | #31 |
| [0048](0048-an-aws-harness-is-an-ec2-instance-driven-by-ssm-run-command.md) | An AWS harness is an EC2 instance of its own, and the supervisor runs its launcher through SSM Run Command | Accepted | #10 |
| [0049](0049-an-aws-harnesss-connection-key-is-a-one-time-secret-setup-reads-as-its-machine.md) | An AWS harness's connection key is a one-time Secrets Manager secret that Setup reads as its machine (launcher contract 2.5) | Superseded by ADR-0056 | #10 |
| [0050](0050-an-aws-supervisor-acts-only-on-what-carries-its-groups-tag.md) | An AWS supervisor acts only on what carries its group's tag (`Aws:Group`), and IAM enforces it | Accepted | #10 |
| [0051](0051-an-aws-harness-instance-has-a-public-address-in-a-vpc-the-supervisor-makes.md) | An AWS harness's instance has a public address, in a VPC the supervisor makes per region, and admits nothing | Accepted | #10 |
| [0052](0052-an-aws-supervisor-is-deployed-to-ecs-on-fargate.md) | An AWS supervisor is deployed to ECS on Fargate by a CloudFormation template, one task at a time, its settings from an SSM parameter | Accepted | #10 |
| [0053](0053-a-supervisors-store-may-be-secrets-manager.md) | A supervisor's store may be Secrets Manager (`Store=secretsmanager`), shared as `keyvault` is | Accepted | #10 |
| [0054](0054-an-aws-harnesss-secrets-are-readable-by-its-instance-alone.md) | An AWS harness's secrets are readable by its instance alone, through one role and a resource policy on each secret | Superseded by ADR-0056 | #10 |
| [0055](0055-a-variant-gives-the-host-its-stores-and-the-host-carries-no-cloud.md) | A variant gives the host the stores it opens, and the host carries no cloud's code; the key source `keyvault` is removed | Accepted; in part superseded by 0060 | #10 |
| [0056](0056-a-harnesss-keys-are-sealed-to-its-machine-by-its-supervisor-and-setup-knows-no-cloud.md) | A harness's keys are sealed to its machine by its supervisor (HPKE, `install-key`, launcher `2.4` rewritten), and Setup and the gateway know no cloud | Accepted; in part superseded by 0059 | #10 |
| [0057](0057-a-harnesss-machine-runs-debian-13.md) | A harness's machine made by `aws` or `azure` runs Debian 13; `aws` installs the SSM Agent at bootstrap | Accepted | #10 |
| [0058](0058-a-harnesss-machine-has-a-tpm-wherever-its-cloud-offers-one.md) | A harness's machine has a TPM wherever its cloud offers one: Trusted Launch on `azure`, an image of its own with NitroTPM on `aws` | Accepted | #10 |
| [0059](0059-a-harnesss-key-is-kept-while-the-platform-says-and-a-restore-reads-the-key-it-names.md) | A harness's key is kept while the platform says (`keep_key`), and a restore reads the key it names (`key_of`, on every assignment); a missing or deleted one fails before a machine is made (protocol 1.8) | Accepted | #36 |
| [0060](0060-a-variant-declares-the-clouds-whose-packages-it-carries.md) | A variant declares the clouds whose packages it carries (`<SupervisorClouds>`), with no default from its name | Accepted | #38 |
| [0061](0061-local-runs-bundles-through-a-launcher-of-its-own.md) | `local` runs bundles through `cogito-launcher`, its own, at `/usr/local/sbin/cogito-launcher`: it verifies a bundle and runs its Setup, keeping the newest Setup it verified as resident; 0.1.x machines are reinstalled | Accepted | #40 |
| [0062](0062-a-bundle-states-the-launcher-contracts-its-setup-speaks.md) | A bundle's manifest states the launcher contracts its Setup speaks; `local` refuses one of another major before running it (launcher contract 2.5) | Accepted | #40 |
| [0063](0063-a-providers-machine-scripts-run-through-its-own-channel-with-the-rights-they-need.md) | A provider's machine scripts (`IMachineScripts`) run through its own channel with the rights they need; `VmBundles` states its needs and refuses a folder its runner can't write | Accepted | #41 |
| [0064](0064-an-environment-is-named-by-a-location-its-supervisor-derives.md) | An environment is named by a `location` its supervisor derives from where it acts, replacing `key` everywhere; a cloud's region stays configured (`Region`) | Accepted | #48 |
| [0065](0065-a-location-is-an-app-specific-id-under-one-published-uuid.md) | A location is an app-specific id under one published UUID: systemd's on a machine, an HMAC of the scope in a cloud | Accepted | #48 |
| [0066](0066-protocol-1-9-breaks-version-1-outright-as-1-2-did.md) | Protocol `1.9` breaks version 1 outright, as `1.2` did, because nothing that depends on it is live | Accepted | #48 |
| [0067](0067-a-supervisor-names-itself-at-enrolment-and-stops-on-the-plan-limit.md) | A supervisor names itself at enrolment (`--name`, its host name unless set; `local`'s unit is `--unit`), and stops when the plan limit refuses it | Accepted | #48 |
| [0068](0068-a-gcp-harness-is-a-vm-the-supervisor-reaches-over-ssh-from-inside-its-vpc.md) | A GCP harness is a Compute Engine VM of its own, which the supervisor reaches over SSH from inside its VPC, as its own service account through OS Login | Accepted | #51 |
| [0069](0069-a-gcp-supervisor-acts-in-a-project-of-its-groups-own.md) | A GCP supervisor acts in a project of its group's own (`Gcp:Project`), and the project is the boundary | Accepted | #51 |
| [0070](0070-a-gcp-harness-vm-has-no-public-address-and-reaches-out-through-cloud-nat.md) | A GCP harness's VM has no public address and reaches out through Cloud NAT, which the supervisor makes per region in an auto-mode VPC | Accepted | #51 |
| [0071](0071-a-gcp-supervisor-is-deployed-as-a-cloud-run-worker-pool.md) | A GCP supervisor is deployed as a Cloud Run worker pool of one instance, in the VPC, its settings a mounted secret; the template is Terraform, deployed by Infrastructure Manager | Accepted | #51 |
| [0072](0072-a-gcp-vm-is-made-in-its-regions-zones-in-turn-and-never-outside-its-region.md) | A GCP harness's VM is made in its environment's region alone, trying the region's zones that offer its type in turn | Accepted | #51 |
| [0073](0073-a-plan-may-require-the-official-label-which-still-proves-nothing.md) | A plan may require the Official label, judged at enrolment, and the label still proves nothing | Accepted | #52 |
| [0074](0074-a-bare-token-connects-to-the-variants-configured-platform-and-a-keys-address-wins.md) | A bare token connects to the variant's configured platform, and an address a key names always wins | Accepted | #59 |
| [0075](0075-the-platform-runs-each-machines-lifecycle-and-harness-work-acts-on-gateways-alone.md) | The platform runs each machine's lifecycle through machine work, and harness work acts on gateways alone | Accepted | #61 |
| [0076](0076-get-work-lists-the-machines-a-supervisor-holds.md) | `GET work` lists the machines a supervisor holds, and it reports those alone | Accepted | #61 |
| [0077](0077-a-provision-carries-the-versions-bundles-which-bootstrap-the-server.md) | A `provision` carries the version's bundles, which bootstrap the server | Accepted | #61 |
| [0078](0078-launcher-contract-2-6-a-stopped-gateway-stays-stopped-across-boots.md) | Launcher contract `2.6`: a stopped gateway stays stopped across boots | Accepted | #61 |
| [0079](0079-protocol-1-12-breaks-version-1-outright-and-cloud-harnesses-are-deployed-again.md) | Protocol `1.12` breaks version 1 outright, and cloud harnesses are deployed again | Accepted | #61 |
| [0080](0080-the-repository-is-made-public-with-its-history-after-an-audit.md) | The repository is made public with its whole history, after an audit, and forking is enabled | Accepted | #13 |
| [0081](0081-contributions-come-in-under-mit-with-no-cla-or-sign-off.md) | Contributions come in under MIT, with no CLA or sign-off | Accepted | #13 |
| [0082](0082-the-licence-is-stated-once-at-the-root-not-in-each-file.md) | The licence is stated once, in `LICENSE` at the root, not in each file | Accepted | #13 |
| [0083](0083-main-changes-by-pull-request-with-ci-and-release-tags-never-move.md) | `main` changes by pull request with CI green, and release tags never move | Accepted | #13 |
| [0084](0084-vulnerabilities-are-reported-privately-through-github.md) | Vulnerabilities are reported privately through GitHub; secret scanning, push protection and Dependabot are on | Accepted | #13 |
| [0085](0085-a-redeploy-takes-no-connection-key-and-azure-reads-its-settings-back.md) | A redeploy takes no connection key, and Azure reads its settings back from the running app | Accepted | #72 |
| [0086](0086-a-template-change-applies-as-an-upgrade-and-a-build-target-checks-it.md) | A template change applies as an upgrade, and a build target checks that no resource goes | Accepted | #72 |
| [0087](0087-a-deploy-reports-each-wait-it-begins-with-its-limit-in-the-message.md) | A deploy reports each wait it begins, with its limit, in the report's message | Accepted | #73 |
| [0088](0088-aws-and-gcp-check-their-vcpu-quotas-as-azure-does-and-name-a-size-they-cant-check.md) | aws and gcp check their vCPU quotas as azure does, and name a size they can't check | Accepted | #75 |
| [0089](0089-a-harnesss-machine-records-its-bootstrap-and-gcp-runs-it-as-the-startup-script.md) | A harness's machine records its own bootstrap, and `gcp` runs it as the startup script | Accepted | #80 |
| [0090](0090-a-supervisor-reports-its-deployment-setting-whole.md) | A supervisor reports its `Deployment` setting whole, and its deployment sets it | Accepted | #79 |
| [0091](0091-only-this-repository-gathers-inputs.md) | Only this repository's build gathers inputs, so a fork may version its own variants apart | Accepted | #82 |
| [0092](0092-a-step-is-recorded-into-its-attempts-ambient-scope.md) | A step is recorded into its attempt's ambient scope, at the callers of the seams | Accepted | #87 |
| [0093](0093-protocol-1-14-adds-steps-sent-by-each-attempt-without-holding-its-work.md) | Protocol `1.14` adds steps, sent by each attempt's own sender without holding its work | Accepted | #87 |
| [0094](0094-a-launcher-returns-what-it-read-when-it-runs-out-of-time-and-aws-keeps-the-end.md) | A launcher returns what it read when it runs out of time, and `aws` keeps the end of its output | Accepted | #87 |
| [0095](0095-a-steps-output-is-redacted-of-the-attempts-secrets-and-address-passwords-then-cut.md) | A step's output is redacted of its attempt's secrets and of passwords in addresses, then cut | Accepted | #87 |
| [0096](0096-a-machines-logs-are-read-through-an-optional-imachinelogs-outside-its-lock.md) | A machine's logs are read through an optional `IMachineLogs`, outside its lock and on a channel of their own | Accepted | #88 |
| [0097](0097-launcher-contract-2-7-adds-logs-read-only-and-beside-another-target.md) | Launcher contract `2.7` adds `logs`, read-only, which may run beside another target | Accepted | #88 |
| [0098](0098-protocol-1-15-asks-for-logs-by-an-event-a-take-and-an-answer.md) | Protocol `1.15` asks for logs by an event, a take and an answer, outside work | Accepted | #88 |
| [0099](0099-a-supervisor-also-writes-its-recent-log-as-json-lines-wherever-it-runs.md) | A supervisor also writes its recent log as JSON lines, wherever it runs (amends ADR-0037) | Accepted | #89 |
| [0100](0100-protocol-1-16-adds-the-scope-supervisor-answered-from-its-own-recent-log.md) | Protocol `1.16` adds the scope `supervisor`, answered from its own recent log | Accepted | #89 |
| [0101](0101-the-local-installer-refuses-a-machine-without-the-sandboxs-controllers.md) | The `local` installer refuses a machine without the sandbox's controllers, by its own copy of the rule | Accepted | #86 |
| [0102](0102-on-a-raspberry-pi-the-installer-offers-to-enable-the-controller-and-then-to-reboot.md) | On a Raspberry Pi the installer offers to enable the controller at the terminal, then to reboot | Accepted | #86 |
