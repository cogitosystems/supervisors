using System.Text.RegularExpressions;
using Cogito.Supervisor.Connection;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Setup;

// The assignment's bundle for a harness's machine the supervisor reaches by its provider's scripts (feature 0009 R9,
// ADR-0030; feature 0010 R11, ADR-0048): of its release's bundles, the one for the machine's runtime identifier, fetched
// by the machine itself through a fixed script the provider runs (IMachineScripts, ADR-0063) into
// /var/lib/cogito/bundles/<sha256>.tar.gz, its SHA-256 checked, one already there and whole used as it is; deleted once
// Setup has installed from it. The supervisor never holds the bundle: the launcher checks its signature before anything
// in it runs (cogito2 ADR-0282).
// What it needs of the machine: /var/lib/cogito/bundles writable by whoever runs its script (made theirs when the
// provider sets the machine up, unless they are root), and curl and sha256sum. A fetch by a runner that can't write the
// folder is refused (exit 2) before anything is downloaded, naming the folder and the runner.
public sealed partial class VmBundles(IMachineScripts scripts, string rid, ILogger logger) : IBundleSource
{
    public const string Folder = "/var/lib/cogito/bundles";

    public const string ActionParameter = "BUNDLE_ACTION";

    public const string Sha256Parameter = "BUNDLE_SHA256";

    public const string AddressParameter = "BUNDLE_URL";

    // The only script fetching or deleting runs: a folder its runner can't write is refused before anything is downloaded,
    // and a download cut short, or not the bundle assigned, is removed and fails.
    public static readonly string Script =
        """
        set -eu
        dir=/var/lib/cogito/bundles; file="$dir/$BUNDLE_SHA256.tar.gz"
        case "$BUNDLE_ACTION" in
        fetch)
          if [ -f "$file" ] && echo "$BUNDLE_SHA256  $file" | sha256sum -c --status; then echo "$file"; exit 0; fi
          mkdir -p "$dir" 2>/dev/null || true
          if [ ! -d "$dir" ] || [ ! -w "$dir" ]; then echo "$dir is not writable by $(id -un): the provider makes it its runner's when it sets the machine up."; exit 2; fi
          chmod 0700 "$dir"; part="$file.part"; rm -f "$part"
          if ! curl -fsSL --retry 5 --retry-all-errors --retry-delay 5 -o "$part" "$BUNDLE_URL"; then
            rm -f "$part"; echo "The bundle could not be downloaded from $BUNDLE_URL."; exit 1
          fi
          actual=$(sha256sum "$part" | cut -d' ' -f1)
          if [ "$actual" != "$BUNDLE_SHA256" ]; then
            rm -f "$part"; echo "The bundle downloaded from $BUNDLE_URL is not the one assigned: its SHA-256 is $actual, not $BUNDLE_SHA256."; exit 1
          fi
          mv -f "$part" "$file"; echo "$file";;
        delete) rm -f "$file";;
        *) echo "Unknown action $BUNDLE_ACTION."; exit 2;;
        esac
        """.ReplaceLineEndings("\n");

    public string Rid => rid;

    // Of a version's bundles, the one for the server's runtime identifier, checked as AssignmentBundles checks it, before
    // the server is asked: a harness deploy's, or a provision's, which bootstraps the server (ADR-0077).
    // runtime: the release's runtime, which a message names; none for a provision's.
    public static WorkBundle Choose(string version, IReadOnlyList<WorkBundle>? bundles, string rid, string? runtime = null)
    {
        var release = $"{runtime ?? "The release"} {version}";
        var assigned = bundles?.FirstOrDefault(bundle => bundle.Rid == rid)
            ?? throw new WorkFailedException($"{release} has no bundle for {rid}.");
        if (!Uri.TryCreate(assigned.Address, UriKind.Absolute, out var address) || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp))
        {
            throw new WorkFailedException($"{release}'s bundle for {rid} has no address to download it from: '{assigned.Address}'.");
        }

        if (!Sha256().IsMatch(assigned.Sha256?.ToLowerInvariant() ?? string.Empty))
        {
            throw new WorkFailedException($"{release}'s bundle for {rid} has no SHA-256 to check it by: '{assigned.Sha256}'.");
        }

        return assigned with { Address = address.AbsoluteUri, Sha256 = assigned.Sha256!.ToLowerInvariant() };
    }

    public async Task<Bundle> GetAsync(IWorkReporter work, string version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        var bundle = Choose(version, work.Assignment.Bundles, rid, work.Assignment.Runtime);
        var vm = scripts.Machine;
        var result = await this.RunAsync(
            "fetch bundle",
            new Dictionary<string, string> { [ActionParameter] = "fetch", [Sha256Parameter] = bundle.Sha256, [AddressParameter] = bundle.Address },
            SetupActions.ChangeTimeout,
            cancellationToken);

        var path = $"{Folder}/{bundle.Sha256}.tar.gz";
        if (result.TimedOut)
        {
            throw new WorkFailedException($"{vm} did not fetch the bundle for {rid} from {bundle.Address} within {SetupActions.ChangeTimeout}.");
        }

        if (result.ExitCode != 0)
        {
            var said = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "it said nothing";
            throw new WorkFailedException($"{vm} could not fetch the bundle for {rid} (exit code {result.ExitCode}): {said}");
        }

        logger.LogInformation("{Vm} fetched the bundle for {Rid} from {Address}, SHA-256 {Sha256}.", vm, rid, bundle.Address, bundle.Sha256);
        return new Bundle(path);
    }

    // Setup has installed from it, or failed to: it is deleted. A delete that fails leaves it for the next fetch to reuse,
    // and must not hide how the install went, so it is logged and not thrown.
    public async Task InstalledAsync(Bundle bundle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        var name = bundle.Path[(bundle.Path.LastIndexOf('/') + 1)..];
        var sha256 = name.EndsWith(".tar.gz", StringComparison.Ordinal) ? name[..^".tar.gz".Length] : name;
        if (!Sha256().IsMatch(sha256))
        {
            return;
        }

        var vm = scripts.Machine;
        try
        {
            var result = await this.RunAsync(
                "delete bundle",
                new Dictionary<string, string> { [ActionParameter] = "delete", [Sha256Parameter] = sha256 },
                SetupActions.ReadTimeout,
                cancellationToken);
            if (result.ExitCode != 0 || result.TimedOut)
            {
                logger.LogWarning("{Vm} did not delete the bundle {Path} (exit code {ExitCode}).", vm, bundle.Path, result.ExitCode);
            }
        }
        catch (WorkFailedException exception)
        {
            logger.LogWarning("{Vm} did not delete the bundle {Path}: {Message}", vm, bundle.Path, exception.Message);
        }
    }

    // The script run, recorded as a script step of the attempt (feature 0087 R4), with its environment as its arguments;
    // one the cloud refused to run is a failed step, and the exception goes on.
    private async Task<ScriptResult> RunAsync(string name, Dictionary<string, string> environment, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var arguments = StepOutput.Environment(environment);
        var started = Steps.Now;
        ScriptResult result;
        try
        {
            result = await scripts.RunAsync(Script, environment, timeout, cancellationToken);
        }
        catch (Exception exception)
        {
            Steps.Threw(Steps.Script, name, arguments, started, exception);
            throw;
        }

        Steps.ScriptRan(name, arguments, started, result.ExitCode, result.Output, result.TimedOut, result.Cut);
        return result;
    }

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256();
}
