namespace Cogito.Supervisor.Providers.Tests;

/// <summary>
/// The shared bootstrap (feature 0010 R8, feature 0080 R1): a provider's steps run first, under the same set -eu, in a
/// subshell whose output is the bootstrap's log; it records how it ended, and a later boot after done runs nothing.
/// </summary>
public sealed class MachineBootstrapTests
{
    private static readonly WorkBundle Bundle = new("linux-arm64", "https://releases.example/echo-1.2.0-linux-arm64.tar.gz", new string('a', 64));

    [Test]
    public async Task AProvidersStepsRunBeforeTheBundles()
    {
        var script = MachineBootstrap.Render(Bundle, "echo first\r\necho second\n");

        var lines = script.Split('\n');
        await Assert.That(script).DoesNotContain("\r");
        await Assert.That(Array.IndexOf(lines, "set -eu")).IsLessThan(Array.IndexOf(lines, "echo first"));
        await Assert.That(Array.IndexOf(lines, "echo second")).IsLessThan(Array.FindIndex(lines, line => line.StartsWith("url=", StringComparison.Ordinal)));
    }

    // Debian 13's /tmp is tmpfs of half the memory, too small on a 1 GiB machine for the bundle unpacked.
    [Test]
    public async Task TheBundleIsUnpackedOnTheDiskNotInTmp() =>
        await Assert.That(MachineBootstrap.Render(Bundle).Split('\n')).Contains("work=$(mktemp -d -p /var/tmp)");

    [Test]
    public async Task WithoutStepsItIsTheBundlesAlone()
    {
        var lines = MachineBootstrap.Render(Bundle).Split('\n');

        await Assert.That(lines[Array.IndexOf(lines, "set -eu") + 1]).StartsWith("url='https://releases.example/");
    }

    // R5: a later boot (gcp's startup script runs at every boot) exits before it touches anything.
    [Test]
    public async Task TheGuardIsTheFirstCommandAfterTheUmask()
    {
        var commands = Commands(MachineBootstrap.Render(Bundle));

        await Assert.That(commands[0]).IsEqualTo("umask 022");
        await Assert.That(commands[3]).IsEqualTo($"if [ -f \"$status\" ] && [ \"$(cat \"$status\")\" = {MachineBootstrap.Done} ]; then exit 0; fi");
        await Assert.That(commands[1]).IsEqualTo($"status={MachineBootstrap.StatusPath}");
        await Assert.That(commands[2]).IsEqualTo($"log={MachineBootstrap.LogPath}");
    }

    // R1: the steps' output is the log, and set -eu holds for every one of them.
    [Test]
    public async Task TheStepsRunInASubshellUnderSetEuWrittenToTheLog()
    {
        var lines = MachineBootstrap.Render(Bundle, "echo first").Split('\n');
        var opens = Array.IndexOf(lines, "(");
        var closes = Array.IndexOf(lines, ") >\"$log\" 2>&1");

        await Assert.That(opens).IsGreaterThan(0);
        await Assert.That(lines[opens + 1]).IsEqualTo("set -eu");
        await Assert.That(closes).IsGreaterThan(Array.FindIndex(lines, line => line.StartsWith("install ", StringComparison.Ordinal)));
        await Assert.That(lines.Count(line => line == "set -eu")).IsEqualTo(1);
    }

    // A subshell taken by &&, || or if has set -e ignored throughout (POSIX): it must stand alone as a command.
    [Test]
    public async Task NoAndOrOrIfTakesTheSubshell()
    {
        var lines = MachineBootstrap.Render(Bundle).Split('\n');
        var opens = Array.IndexOf(lines, "(");
        var closes = Array.IndexOf(lines, ") >\"$log\" 2>&1");

        await Assert.That(lines[opens - 1]).DoesNotEndWith("&&").And.DoesNotEndWith("||").And.DoesNotEndWith("then");
        await Assert.That(lines[closes + 1]).IsEqualTo("ended=$?");
        await Assert.That(lines.Take(opens).Count(line => line.StartsWith("set -e", StringComparison.Ordinal))).IsEqualTo(0);
    }

    // R1: the status file is written in one rename, done or failed with the exit code and the log's last line.
    [Test]
    public async Task ItRecordsHowItEndedInOneRename()
    {
        var lines = MachineBootstrap.Render(Bundle).Split('\n');

        await Assert.That(lines).Contains("printf '%s\\n' \"$said\" >\"$status.new\"");
        await Assert.That(Array.IndexOf(lines, "mv \"$status.new\" \"$status\"")).IsGreaterThan(Array.IndexOf(lines, "printf '%s\\n' \"$said\" >\"$status.new\""));
        await Assert.That(lines).Contains("elif last=$(tail -n 1 \"$log\") && [ -n \"$last\" ]; then said=\"failed: $ended: $last\"");
        await Assert.That(lines).Contains("echo \"cogito bootstrap: $said\"");
        await Assert.That(lines[^2]).IsEqualTo("exit \"$ended\"");
    }

    [Test]
    public async Task TheReadyScriptWaitsForTheStatusFileAndPassesOnlyDone() =>
        await Assert.That(MachineBootstrap.ReadyScript).IsEqualTo(
            "while [ ! -s /var/lib/cogito/bootstrap ]; do sleep 5; done; cat /var/lib/cogito/bootstrap; [ \"$(cat /var/lib/cogito/bootstrap)\" = done ]");

    [Test]
    public async Task TheLogScriptReadsTheBootstrapsOwnLog() =>
        await Assert.That(MachineBootstrap.LogScript).IsEqualTo("tail -n 200 /var/log/cogito/bootstrap.log");

    // The script's commands: its lines without the shebang and comments.
    private static string[] Commands(string script) =>
        [.. script.Split('\n').Where(line => line.Length > 0 && !line.StartsWith('#'))];
}
