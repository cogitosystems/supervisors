using System.Text.RegularExpressions;
using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Providers.Setup;

// A harness machine's user data in a cloud (feature 0009 R6, ADR-0030; feature 0010 R8, ADR-0057), run once by
// cloud-init at its first boot: the provider's own steps first (aws's SSM Agent), then the assignment's bundle for the
// machine's runtime identifier fetched with retries, its SHA-256 checked, and its Setup placed as the launcher, root's,
// 0755. It holds no credential: only the bundle's address and SHA-256, and what the provider's steps carry. A bootstrap
// that fails leaves cloud-init in error, which the provider reads (R7).
// The bundle is fetched and unpacked under /var/tmp, on the disk: Debian 13 mounts /tmp as tmpfs of half the memory,
// which a 1 GiB machine fills before the bundle (about 210 MB, 380 MB unpacked) is out.
public static partial class CloudInit
{
    // The bundle's Setup, and where it is placed (ADR-0278).
    public const string SetupInBundle = "setup/Cogito2.Gateway.Setup";

    // before: shell lines run first, under the same set -eu, each failing the bootstrap; none for azure.
    public static string Render(WorkBundle bundle, string? before = null)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        if (!Sha256().IsMatch(bundle.Sha256))
        {
            throw new ArgumentException($"'{bundle.Sha256}' is not a SHA-256.", nameof(bundle));
        }

        if (!Uri.TryCreate(bundle.Address, UriKind.Absolute, out var address) || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp))
        {
            throw new ArgumentException($"'{bundle.Address}' is not an address to download from.", nameof(bundle));
        }

        var steps = string.IsNullOrWhiteSpace(before) ? string.Empty : before.ReplaceLineEndings("\n").TrimEnd('\n') + "\n";
        return $$"""
            #!/bin/sh
            # cogito: the harness's bootstrap (ADR-0030); it holds no credential
            set -eu
            {{steps}}url={{Quote(address.AbsoluteUri)}}
            sha256={{bundle.Sha256}}
            work=$(mktemp -d -p /var/tmp)
            trap 'rm -rf "$work"' EXIT
            curl -fsSL --retry 10 --retry-all-errors --retry-delay 5 -o "$work/bundle.tar.gz" "$url"
            echo "$sha256  $work/bundle.tar.gz" | sha256sum -c --status
            mkdir "$work/bundle"
            tar -xzf "$work/bundle.tar.gz" -C "$work/bundle"
            install -o root -g root -m 0755 "$work/bundle/{{SetupInBundle}}" {{SetupActions.LauncherPath}}
            """.ReplaceLineEndings("\n") + "\n";
    }

    // A word the shell reads as it is: single-quoted, each quote closed, escaped and reopened.
    private static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256();
}
