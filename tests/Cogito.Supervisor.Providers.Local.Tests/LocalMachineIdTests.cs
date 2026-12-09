namespace Cogito.Supervisor.Providers.Local.Tests;

/// <summary>Feature 0048, F2 (ADR-0065): a local supervisor's location is its machine id's, app-specific to the supervisors.</summary>
public sealed class LocalMachineIdTests : IDisposable
{
    private readonly string file = Path.Combine(Path.GetTempPath(), $"machine-id-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (File.Exists(this.file))
        {
            File.Delete(this.file);
        }
    }

    // the value systemd-id128 machine-id --app-specific=<context> printed for this machine id (vectors/locations.json)
    [Test]
    public async Task ItsLocationIsSystemdsAppSpecificId()
    {
        await File.WriteAllTextAsync(this.file, "4b1d5c3a2e6f47a8b9c0d1e2f3a4b5c6\n");

        await Assert.That(LocalMachineId.Location(this.file)).IsEqualTo("c93af13b7a01449a86dbfab4b3f7b0ec");
    }

    [Test]
    public async Task TheSameMachineHasTheSameLocation()
    {
        await File.WriteAllTextAsync(this.file, "4B1D5C3A2E6F47A8B9C0D1E2F3A4B5C6");

        await Assert.That(LocalMachineId.Location(this.file)).IsEqualTo(LocalMachineId.Location(this.file));
        await Assert.That(LocalMachineId.Location(this.file)).IsEqualTo("c93af13b7a01449a86dbfab4b3f7b0ec");
    }

    // Scenario: a machine without a machine id cannot run local
    [Test]
    [Arguments("", "is missing or empty")]
    [Arguments("uninitialized\n", "holds no machine id")]
    [Arguments("4b1d5c3a2e6f47a8", "holds no machine id")]
    public async Task AMachineIdThatIsNotOneIsRefusedSayingHowToMakeOne(string held, string why)
    {
        await File.WriteAllTextAsync(this.file, held);

        var refusal = await Assert.That(() => LocalMachineId.Location(this.file)).Throws<CatalogueException>();

        await Assert.That(refusal!.Message).Contains(why);
        await Assert.That(refusal.Message).Contains("systemd-machine-id-setup");
    }

    [Test]
    public async Task NoFileIsNoMachineId()
    {
        var refusal = await Assert.That(() => LocalMachineId.Location(this.file)).Throws<CatalogueException>();

        await Assert.That(refusal!.Message).Contains("is missing or empty");
    }
}
