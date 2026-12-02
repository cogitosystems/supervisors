using System.Net;
using TUnit.Core.Enums;

namespace Cogito.Supervisor.EndToEnd;

/// <summary>A supervisor that is refused, or can't start, says why and ends with its code (refusals.md).</summary>
[RunOn(OS.Linux)]
public sealed class RefusalTests : EndToEndTest
{
    [Test]
    public async Task RefusedAtEnrolmentItExitsWithTheRefusalsCodeSayingWhy()
    {
        const string detail = "Its environment is of kind local, so a supervisor of kind echo-test can't join it.";
        this.Platform.RefuseEnrolment(HttpStatusCode.Conflict, "urn:cogito2:supervisor:kind", detail);

        var run = this.Start();

        await Assert.That(await run.ExitedAsync(Within)).IsEqualTo(4).Because(run.Said());
        await Assert.That(run.Said()).Contains(detail);
    }

    [Test]
    public async Task WithoutItsHarnessesFolderItExitsOneAndSaysSo()
    {
        var run = this.Run(["--data", this.Data, "--key-source", "cogito2", "--key", this.Platform.IssueSupervisorKey()]);

        await Assert.That(await run.ExitedAsync(Within)).IsEqualTo(1).Because(run.Said());
        await Assert.That(run.Said()).Contains("needs --harnesses <folder>");
        await Assert.That(this.Platform.Seen).IsEmpty();
    }
}
