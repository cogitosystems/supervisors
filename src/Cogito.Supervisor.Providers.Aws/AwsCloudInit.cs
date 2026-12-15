using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Providers.Aws;

// aws's step before the bundle's in a machine's instance's user data (R8, ADR-0057): Debian's AMIs carry no SSM Agent, so
// the agent's package for the region and architecture is fetched from AWS's regional bucket with retries, its signature
// checked with gpgv against AWS's signing key, carried here, and only then installed with dpkg -i, enabled and started.
// Debian 13 doesn't carry gpgv (its apt checks with sqv), and sqv's policy refuses AWS's key, whose self-signature is
// SHA-1: gpgv is installed first from Debian's archive, which apt verifies.
// A signature that doesn't check installs nothing and fails the bootstrap (set -eu). It holds no credential.
internal static class AwsCloudInit
{
    // AWS's key for the SSM Agent's packages, "SSM Agent <ssm-agent-signer@amazon.com>", as AWS's documentation publishes it
    // (Systems Manager, "Verifying the signature of SSM Agent", read 2026-12-06), unarmored: the OpenPGP key gpgv takes as
    // its keyring. Its fingerprint, checked against that page, is 1C5B 395C BE5E 74E2 F1CA 2159 2784 DBF3 88D1 9D46. It
    // expires 2027-11-25: AWS publishes its successor before then, and this must carry it.
    public const string SigningKeyFingerprint = "1C5B395CBE5E74E2F1CA21592784DBF388D19D46";

    public const string SigningKey =
        """
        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
        M98H0Sl+MxUsAg==
        """;

    // The shell lines run before the bundle's, for an instance in region of architecture x64 or arm64.
    public static string Steps(string region, string architecture)
    {
        ArgumentException.ThrowIfNullOrEmpty(region);
        var arch = architecture switch
        {
            "x64" => "amd64",
            "arm64" => "arm64",
            _ => throw new ArgumentException($"Harnesses run on x64 or arm64 instances, not {architecture}.", nameof(architecture)),
        };

        var package = $"https://s3.{region}.amazonaws.com/amazon-ssm-{region}/latest/debian_{arch}/amazon-ssm-agent.deb";
        return $$"""
            # the SSM Agent, its signature checked against AWS's key before it is installed (ADR-0057)
            apt-get -o DPkg::Lock::Timeout=300 -o Acquire::Retries=10 -q update
            DEBIAN_FRONTEND=noninteractive apt-get -o DPkg::Lock::Timeout=300 -o Acquire::Retries=10 -q install -y --no-install-recommends gpgv
            ssm=$(mktemp -d)
            curl -fsSL --retry 10 --retry-all-errors --retry-delay 5 -o "$ssm/amazon-ssm-agent.deb" {{package}}
            curl -fsSL --retry 10 --retry-all-errors --retry-delay 5 -o "$ssm/amazon-ssm-agent.deb.sig" {{package}}.sig
            base64 -d > "$ssm/ssm-agent.gpg" <<'KEY'
            {{SigningKey}}
            KEY
            gpgv --keyring "$ssm/ssm-agent.gpg" "$ssm/amazon-ssm-agent.deb.sig" "$ssm/amazon-ssm-agent.deb"
            dpkg -i "$ssm/amazon-ssm-agent.deb"
            systemctl enable --now amazon-ssm-agent
            rm -rf "$ssm"
            """.ReplaceLineEndings("\n");
    }

    // The instance's user data: the agent, then the assignment's bundle for its runtime identifier.
    public static string Render(WorkBundle bundle, string region, string architecture) =>
        MachineBootstrap.Render(bundle, Steps(region, architecture));
}
