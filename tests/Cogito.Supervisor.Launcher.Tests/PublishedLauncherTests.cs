using System.Diagnostics;

namespace Cogito.Supervisor.Launcher.Tests;

/// <summary>
/// Feature 0040, R1 and R3, Integration: the built launcher, run on Linux as a user who isn't root, refuses (exit
/// <c>2</c>) before reading or running anything. Skipped elsewhere, and where the tests run as root.
/// </summary>
public sealed class PublishedLauncherTests
{
    [Test]
    public async Task RunAsAnotherThanRootItRefuses()
    {
        if (!OperatingSystem.IsLinux() || Environment.IsPrivilegedProcess)
        {
            Skip.Test("The launcher is refused by another than root on Linux: this is not Linux, or runs as root.");
        }

        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { Path.Join(AppContext.BaseDirectory, "cogito-launcher.dll"), "status", "--harness", "5f0c7f2e4a1b4c3d8e9f0a1b2c3d4e5f" })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();

        await Assert.That(process.ExitCode).IsEqualTo(2);
        await Assert.That(output.TrimEnd().Split('\n')[^1]).Contains("cogito-launcher: it runs Setup, which changes the machine, and must be run as root");
    }
}
