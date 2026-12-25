using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using TUnit.Core.Enums;

namespace Cogito.Supervisor.Providers.Aws.Tests;

// The SSM command wrapper (feature 0087 R7, ADR-0094): the command kept whole inside it; its answer read back without the
// wrapper's lines, saying whether it was cut or ran out of its time.
public sealed class SsmCommandTests
{
    [Test]
    public async Task TheCommandIsKeptWholeAndItsTimeLimited()
    {
        var wrapped = SsmCommand.Wrap("set -eu\r\nexec /usr/local/sbin/cogito-gateway-setup status\n", TimeSpan.FromSeconds(90));

        await Assert.That(wrapped).Contains("<<'COGITO_SSM_COMMAND'\nset -eu\nexec /usr/local/sbin/cogito-gateway-setup status\nCOGITO_SSM_COMMAND\n");
        await Assert.That(wrapped).Contains("timeout -k 10 90 sh \"$s\"");
        await Assert.That(wrapped).DoesNotContain("\r");
        await Assert.That(wrapped).EndsWith("exit $c");
    }

    [Test]
    [Arguments("{\"exists\":false}\n", "{\"exists\":false}\n", false, false)]
    [Arguments("[cut: 1200 bytes left out]\nthe end\n", "the end\n", true, false)]
    [Arguments("[timed out]\nhalf\n", "half\n", false, true)]
    [Arguments("[timed out]\n[cut: 9 bytes left out]\nlast\n", "last\n", true, true)]
    [Arguments("output that says [timed out]\n", "output that says [timed out]\n", false, false)]
    public async Task AnAnswerIsReadWithoutTheWrappersLines(string answered, string output, bool cut, bool timedOut)
    {
        await Assert.That(SsmCommand.Unwrap(answered)).IsEqualTo((output, cut, timedOut));
    }
}

// The wrapper run by a real sh, as SSM's agent runs it.
[RunOn(OS.Linux)]
[UnsupportedOSPlatform("windows")]
public sealed class SsmCommandScriptTests
{
    [Test]
    public async Task ShortOutputIsAnsweredByteForByteWithItsExitCode()
    {
        var (code, output) = await RunAsync("printf 'one\\n'; printf 'two\\n' >&2; exit 3", TimeSpan.FromMinutes(1));

        await Assert.That(code).IsEqualTo(3);
        await Assert.That(output).IsEqualTo("one\ntwo\n");
        await Assert.That(SsmCommand.Unwrap(output)).IsEqualTo(("one\ntwo\n", false, false));
    }

    [Test]
    public async Task LongOutputIsCutToItsEndWithItsExitCode()
    {
        var (code, output) = await RunAsync("i=0; while [ $i -lt 4000 ]; do echo \"line $i of the install\"; i=$((i+1)); done; echo 'E: the end'; exit 1", TimeSpan.FromMinutes(1));

        await Assert.That(code).IsEqualTo(1);
        await Assert.That(Encoding.UTF8.GetByteCount(output)).IsLessThanOrEqualTo(SsmCommand.Limit);
        var (kept, cut, timedOut) = SsmCommand.Unwrap(output);
        await Assert.That(cut).IsTrue();
        await Assert.That(timedOut).IsFalse();
        await Assert.That(kept).EndsWith("line 3999 of the install\nE: the end\n");
        await Assert.That(Encoding.UTF8.GetByteCount(kept)).IsEqualTo(SsmCommand.Kept);
    }

    // a command that never ends by itself, given a second, answers what it wrote, saying it ran out of its time
    [Test]
    public async Task ACommandThatRunsOutOfItsTimeAnswersWhatItWrote()
    {
        var (_, output) = await RunAsync("echo 'started'; exec sleep infinity", TimeSpan.FromSeconds(1));

        await Assert.That(SsmCommand.Unwrap(output)).IsEqualTo(("started\n", false, true));
    }

    private static async Task<(int Code, string Output)> RunAsync(string commands, TimeSpan timeout)
    {
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync(SsmCommand.Wrap(commands, timeout));
        process.StandardInput.Close();
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, output);
    }
}
