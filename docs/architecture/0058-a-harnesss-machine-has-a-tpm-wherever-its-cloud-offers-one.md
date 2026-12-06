# ADR-0058: A harness's machine has a TPM wherever its cloud offers one: Trusted Launch on `azure`, an image of its own with NitroTPM on `aws`

| Field         | Value      |
|---------------|------------|
| Status        | Accepted   |
| Date          | 2026-12-06 |
| Issue         | #10        |
| Supersedes    | —          |
| Superseded by | —          |

## Context

Under ADR-0056 a machine keeps its harness's store key sealed by `systemd-creds`. With a TPM, a copied disk opens
nothing. Without one, the key is sealed by a host key on the same disk, and the machine is a weak host. Both clouds
offer a virtual TPM at no charge, but neither gives one by default to what the providers make:

- **Azure:** Trusted Launch (`securityType: TrustedLaunch`) gives a Gen2 VM a vTPM and Secure Boot. `ArmAzureCloud`
  asks for neither today. A few sizes don't support it: their SKU carries the capability `TrustedLaunchDisabled`.
- **AWS:** NitroTPM needs an AMI registered with `TpmSupport=v2.0` and UEFI boot, on an instance type whose
  `NitroTpmInfo` lists `2.0` and whose boot modes include `uefi`. No Linux AMI, Debian's included, is registered that
  way. An AMI's TPM support can only be set at `RegisterImage`, so making one means copying the AMI and registering the
  copy's snapshot (Canonical's guide does the same for Ubuntu). NitroTPM isn't offered in Local Zones, Outposts or
  Wavelength.

## Decision

- **`azure`** makes a VM with Trusted Launch: vTPM and Secure Boot on. A size whose SKU says `TrustedLaunchDisabled` is
  made without, and the machine is a weak host (ADR-0056).
- **`aws` registers an image of its own per region and architecture**, from Debian's current AMI (ADR-0057):
  - If Debian's AMI is already registered with `TpmSupport=v2.0`, it is used as it is, and nothing is made.
  - Otherwise: `CopyImage` into the account; `RegisterImage` from the copy's root snapshot with `BootMode=uefi`,
    `TpmSupport=v2.0`, ENA and the architecture, named `cogito-<group>-debian-13-<arch>-<source AMI id>`, tagged
    `cogito-group` and `cogito-source-image=<source AMI id>`; then the intermediate copy is deregistered, keeping the
    snapshot the new image uses.
  - It is made by the first deploy in the region that needs it, found by its name and tags afterwards, and made again
    when Debian's parameter names a newer AMI. Two supervisors of the group making it at once is safe: the name is
    unique, and the one that loses finds the other's. A deploy waits up to 20 minutes for the image to be `available`.
    Past that, the action fails, and the next attempt finds the image and waits again.
  - **An image no longer current, and used by no instance of the group** that isn't `terminated`, is deregistered, and
    its snapshot deleted. This is checked after a new image is made, and at most once a day per region.
  - **The instance** is made from that image when its type supports NitroTPM `2.0` and UEFI boot. Otherwise it is made
    from Debian's AMI as it is, and is a weak host.
  - No Secure Boot on `aws`: it needs a variable store of its own, and sealing to the TPM doesn't need it.
- **Neither provider refuses a machine without a TPM** (feature 0010 D17). The gateway reports it as a weak host
  (cogito2 ADR-0540), and the owner was told at the harness's creation (ADR-0056).

## Consequences

- Most current Azure sizes and most Nitro instance types give a TPM, so a copied disk opens nothing.
- `aws` needs `ec2:CopyImage`, `RegisterImage`, `DeregisterImage` and `DeleteSnapshot`, and tags on create for images
  and snapshots, all scoped by the group's tag (ADR-0050). Preflight's `aws-permissions` checks them.
- Each region and architecture in use keeps one image's snapshot, a few GB, under $0.50 a month. For an hour or so
  after Debian publishes a new AMI, there may be two.
- The first deploy of an architecture in a region, and the first after a new Debian AMI, waits for a copy: some minutes.
- Which PCRs `systemd-creds` binds to is cogito2's (Setup's sealing). One that changes with a firmware or Secure Boot
  update (Azure's) would leave a gateway unable to read its key after the update. cogitosystems/cogito2#285 names it.
- `aws`'s reference names the image used, so an operator can see which machines are weak hosts.

## Alternatives Considered

- **The operator names an AMI per architecture** (`Aws:Images`): no image code here, but every operator keeps their
  images current, and a stale one is a machine without updates.
- **No TPM on `aws` for now**: simplest, but every `aws` machine is a weak host. `supervisor` custody would then be
  weaker there than `cogito2` custody, whose release the platform can revoke.
- **A provisional issue for `azure`'s Trusted Launch**: it is one property on the VM, so it is done here.
- **Refuse a machine without a TPM under `supervisor` custody**: keeps the promise that a copied disk opens nothing,
  but the owner discovers it only when a deploy fails. The owner chose to accept the weak host, and say so (D17).
