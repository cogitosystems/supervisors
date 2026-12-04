using System.Text.RegularExpressions;
using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Providers.Azure;

// A harness VM's user data (R6, ADR-0030), run once by cloud-init at its first boot: the assignment's bundle for the VM's
// runtime identifier fetched with retries, its SHA-256 checked, and its Setup placed as the launcher, root's, 0755.
// It holds no credential: only the bundle's address and SHA-256. A bootstrap that fails leaves cloud-init in error,
// which the provider reads (R7).
internal static partial class CloudInit
{
    // The bundle's Setup, and where it is placed (ADR-0278).
    public const string SetupInBundle = "setup/Cogito2.Gateway.Setup";

    public static string Render(WorkBundle bundle)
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

        return $$"""
            #!/bin/sh
            # cogito: the harness's bootstrap (ADR-0030); it holds no credential
            set -eu
            url={{Quote(address.AbsoluteUri)}}
            sha256={{bundle.Sha256}}
            work=$(mktemp -d)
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
