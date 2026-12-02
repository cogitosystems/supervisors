using System.Runtime.InteropServices;

namespace Cogito.Supervisor.Providers.Local.Tests;

// The machine a local supervisor declares as its one environment's one size (feature 0244, R2; ADR-0459).
public sealed class HostSpecificationTests
{
    // Scenario: A self-hosted supervisor declares its machine.
    [Test]
    public async Task TheMachineIsItsOwnSpecification()
    {
        var folder = Path.GetTempPath();
        var drive = new DriveInfo(Path.GetPathRoot(folder)!);

        var machine = HostSpecification.Read(folder);

        await Assert.That(machine.Vcpu).IsEqualTo(System.Environment.ProcessorCount);
        await Assert.That(machine.MemoryMib).IsGreaterThan(0);
        await Assert.That(machine.DiskGib).IsEqualTo((int)(drive.TotalSize / (1024L * 1024 * 1024)));
        await Assert.That(machine.DiskFreeGib).IsNotNull();
        await Assert.That(machine.Architecture).IsEqualTo(HostSpecification.ArchitectureOf(RuntimeInformation.OSArchitecture));
        await Assert.That(machine.Os).IsEqualTo(RuntimeInformation.OSDescription);
        await Assert.That(HostSpecification.ArchitectureOf(Architecture.Arm64)).IsEqualTo("arm64");
        await Assert.That(HostSpecification.ArchitectureOf(Architecture.X64)).IsEqualTo("x64");
    }
}
