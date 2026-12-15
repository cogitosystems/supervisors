using System.Text.RegularExpressions;
using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Providers.Setup;

// A harness machine's bootstrap in a cloud (feature 0009 R6, ADR-0030; feature 0010 R8, ADR-0057; feature 0080,
// ADR-0089), run as root by the cloud's boot system: cloud-init's user data on aws and azure, the guest agent's
// startup-script on gcp. The provider's own steps first (aws's SSM Agent), then the assignment's bundle for the machine's
// runtime identifier fetched with retries, its SHA-256 checked, and its Setup placed as the launcher, root's, 0755. It
// holds no credential: only the bundle's address and SHA-256, and what the provider's steps carry.
// It records how it ended (ADR-0089): the steps' output in LogPath, then StatusPath written in one rename, "done" or
// "failed: <exit code>: <the log's last line>", which every provider's ready check reads. It runs once to done: a later
// boot (gcp runs its startup script at every boot) exits at once; one after a failure, or a run cut off, runs it again.
// The outer shell runs without set -e, and the subshell stands alone as a command: one on the left of && or ||, or in an
// if, has set -e ignored throughout (POSIX), so its steps would not stop at their first failure.
// The bundle is fetched and unpacked under /var/tmp, on the disk: Debian 13 mounts /tmp as tmpfs of half the memory,
// which a 1 GiB machine fills before the bundle (about 210 MB, 380 MB unpacked) is out.
public static partial class MachineBootstrap
{
    // The bundle's Setup, and where it is placed (ADR-0278).
    public const string SetupInBundle = "setup/Cogito2.Gateway.Setup";

    // How the bootstrap ended: Done, or "failed: …"; absent while it runs, or when it was cut off.
    public const string StatusPath = "/var/lib/cogito/bootstrap";

    // The steps' standard output and error, replaced at each run.
    public const string LogPath = "/var/log/cogito/bootstrap.log";

    public const string Done = "done";

    // R3: run through the provider's channel within its BootstrapTimeout; waits for the status file, prints it, and exits
    // 0 for done, 1 otherwise. Both files are readable by any user: no sudo.
    public const string ReadyScript =
        "while [ ! -s " + StatusPath + " ]; do sleep 5; done; cat " + StatusPath + "; [ \"$(cat " + StatusPath + ")\" = " + Done + " ]";

    // R4 (#44): run when a bootstrap failed or ran out of time: the end of its log, where the step that failed wrote.
    public const string LogScript = "tail -n 200 " + LogPath;

    // before: shell lines run first, under the same set -eu, each failing the bootstrap; none for azure and gcp.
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
            # cogito: the harness's bootstrap (ADR-0030, ADR-0089); it holds no credential
            umask 022
            status={{StatusPath}}
            log={{LogPath}}
            if [ -f "$status" ] && [ "$(cat "$status")" = {{Done}} ]; then exit 0; fi
            mkdir -p /var/lib/cogito /var/log/cogito
            rm -f "$status"
            (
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
            ) >"$log" 2>&1
            ended=$?
            if [ "$ended" -eq 0 ]; then said={{Done}}
            elif last=$(tail -n 1 "$log") && [ -n "$last" ]; then said="failed: $ended: $last"
            else said="failed: $ended"; fi
            printf '%s\n' "$said" >"$status.new"
            mv "$status.new" "$status"
            echo "cogito bootstrap: $said"
            exit "$ended"
            """.ReplaceLineEndings("\n") + "\n";
    }

    // A word the shell reads as it is: single-quoted, each quote closed, escaped and reopened.
    private static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256();
}
