namespace Cogito.Supervisor.Providers.Tests;

/// <summary>What a machine wrote, ending a failure (#44): within 500 characters, its last lines first.</summary>
public sealed class MachineOutputTests
{
    private static readonly string Failure = new('f', 400);

    [Test]
    public async Task AFailureEndsWithTheLastLinesThatFit()
    {
        var fitted = MachineOutput.EndingWith(Failure, string.Join('\n', Enumerable.Range(1, 50).Select(line => $"line {line:00}")));

        await Assert.That(fitted.Length).IsLessThanOrEqualTo(MachineOutput.MaxFailureMessage);
        await Assert.That(fitted).EndsWith("line 49 | line 50");
        await Assert.That(fitted).DoesNotContain("line 01");
    }

    [Test]
    public async Task ALastLineTooLongAloneIsCutFromItsStart()
    {
        var cut = MachineOutput.EndingWith(Failure, "first\n" + new string('x', 200) + "END");

        await Assert.That(cut.Length).IsEqualTo(MachineOutput.MaxFailureMessage);
        await Assert.That(cut).EndsWith("xxEND");
        await Assert.That(cut).Contains(" It ended: …x");
    }

    [Test]
    [Arguments("")]
    [Arguments(" \n \r\n")]
    public async Task NothingWrittenLeavesTheFailureAsItIs(string written)
    {
        await Assert.That(MachineOutput.EndingWith(Failure, written)).IsEqualTo(Failure);
        await Assert.That(MachineOutput.Written(written)).IsEqualTo("(nothing)");
    }

    [Test]
    public async Task AFailureWithNoRoomIsLeftAsItIs()
    {
        var full = new string('f', MachineOutput.MaxFailureMessage);

        await Assert.That(MachineOutput.EndingWith(full, "a line")).IsEqualTo(full);
    }
}
