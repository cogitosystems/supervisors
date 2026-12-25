using System.Formats.Tar;
using System.Text;

namespace Cogito.Supervisor.Launcher.Tests;

/// <summary>
/// Feature 0040, R1 to R4 (ADR-0061, ADR-0062): <c>cogito-launcher</c> over a fake host, with bundles signed by a key the
/// tests' verifier trusts. What sudo and a real Setup do with it is the manual procedure's.
/// </summary>
public sealed class LauncherProgramTests : LauncherTest
{
    // Scenario: a first deploy on a new machine
    [Test]
    public async Task OnANewMachineStatusSaysNothingIsInstalledAndABundleIsVerifiedRunAndKept()
    {
        var status = await this.RunAsync("status", "--harness", Harness);

        await Assert.That(status).IsEqualTo(0);
        await Assert.That(this.LastLine).IsEqualTo(LauncherProgram.NothingInstalled);
        await Assert.That(this.Host.Runs).IsEmpty();

        var install = await this.RunAsync("install", "--bundle", this.Bundle("1.0.0"), "--key", "-", "--harness", Harness);

        await Assert.That(install).IsEqualTo(0);
        var run = this.Host.Runs.Single();
        await Assert.That(run.Contents).IsEqualTo("setup, 1.0.0");
        await Assert.That(run.File).EndsWith(Path.Join("setup", "Cogito2.Gateway.Setup"));
        await Assert.That(run.File).StartsWith(this.Paths.Staging);
        await Assert.That(run.Arguments).IsEquivalentTo(["install", "--key", "-", "--harness", Harness], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.Lines).Contains("cogito-launcher: verified 1.0.0 for linux-x64 with test-1");
        await Assert.That(this.Lines).Contains("cogito-launcher: running Setup 1.0.0");
        await Assert.That(this.LastLine).IsEqualTo("cogito-launcher: kept Setup 1.0.0 as resident");
        await Assert.That(File.ReadAllText(this.Paths.ResidentSetup)).IsEqualTo("setup, 1.0.0");
        await Assert.That(this.Host.Modes[this.Paths.ResidentSetup + ".new"]).IsEqualTo(Resident.Program);
        await Assert.That(new Resident(this.Paths, this.Host).Read()).IsEqualTo("1.0.0");
        await Assert.That(this.Staged).IsEmpty();
    }

    // Scenario: the resident only moves forward
    [Test]
    public async Task AnOlderBundleRunsItsOwnSetupAndTheResidentStays()
    {
        await this.RunAsync("install", "--bundle", this.Bundle("1.2.0"), "--harness", Harness);

        var exitCode = await this.RunAsync("install", "--bundle", this.Bundle("1.1.0"), "--harness", "6f0c7f2e4a1b4c3d8e9f0a1b2c3d4e5f");

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Runs[^1].Contents).IsEqualTo("setup, 1.1.0");
        await Assert.That(File.ReadAllText(this.Paths.ResidentSetup)).IsEqualTo("setup, 1.2.0");
        await Assert.That(new Resident(this.Paths, this.Host).Read()).IsEqualTo("1.2.0");
        await Assert.That(this.Lines).DoesNotContain("cogito-launcher: kept Setup 1.1.0 as resident");
    }

    [Test]
    [Arguments("1.2.0", "1.10.0")]
    [Arguments("1.2.0-rc.1", "1.2.0")]
    public async Task ANewerBundlesSetupReplacesTheResident(string first, string newer)
    {
        await this.RunAsync("install", "--bundle", this.Bundle(first), "--harness", Harness);

        await this.RunAsync("upgrade", "--bundle", this.Bundle(newer), "--harness", Harness);

        await Assert.That(File.ReadAllText(this.Paths.ResidentSetup)).IsEqualTo($"setup, {newer}");
        await Assert.That(new Resident(this.Paths, this.Host).Read()).IsEqualTo(newer);
    }

    [Test]
    public async Task SetupsExitCodeIsTheLaunchersAndItsSetupIsKeptWhateverItAnswered()
    {
        this.Host.ExitCode = 4;

        var exitCode = await this.RunAsync("install", "--bundle", this.Bundle("1.0.0"), "--key", "-", "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(4);
        await Assert.That(File.Exists(this.Paths.ResidentSetup)).IsTrue();
        await Assert.That(this.Staged).IsEmpty();
    }

    // Scenario: a kept connection is still seen
    [Test]
    public async Task WithoutABundleTheResidentRunsTheTargetAndItsExitCodeIsTheLaunchers()
    {
        await this.RunAsync("install", "--bundle", this.Bundle("1.0.0"), "--harness", Harness);
        this.Host.ExitCode = 3;

        var exitCode = await this.RunAsync("status", "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(3);
        var run = this.Host.Runs[^1];
        await Assert.That(run.File).IsEqualTo(this.Paths.ResidentSetup);
        await Assert.That(run.Arguments).IsEquivalentTo(["status", "--harness", Harness], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(this.LastLine).IsEqualTo("cogito-launcher: running Setup 1.0.0");
    }

    // Scenario: a bundle not signed by a key the supervisor holds
    [Test]
    public async Task ABundleNoKeyItHoldsSignedIsRefusedAndNothingIsRunKeptOrLeft()
    {
        var bundle = TestBundles.Write(this.BundlePath("stranger.tar.gz"), TestBundles.Files("1.0.0"), TestBundles.Stranger);

        var exitCode = await this.RunAsync("install", "--bundle", bundle, "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.LastLine).StartsWith("cogito-launcher: The bundle's signature is not Cogito's");
        await this.RanNothingAsync();
    }

    [Test]
    public async Task AFileChangedAfterSigningIsRefused()
    {
        var bundle = TestBundles.Write(
            this.BundlePath("changed.tar.gz"),
            TestBundles.Files("1.0.0"),
            more: tar => tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "setup/also-run-me.sh") { DataStream = new MemoryStream([1]) }));

        var exitCode = await this.RunAsync("install", "--bundle", bundle, "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.LastLine).Contains("also-run-me.sh is not listed in SHA256SUMS");
        await this.RanNothingAsync();
    }

    [Test]
    [Arguments(TarEntryType.SymbolicLink, "setup/elsewhere", "a SymbolicLink entry")]
    [Arguments(TarEntryType.RegularFile, "../outside", "not a path inside a bundle")]
    [Arguments(TarEntryType.RegularFile, "/etc/passwd", "not a path inside a bundle")]
    public async Task AnEntryThatIsNotAFileInsideTheBundleIsRefusedBeforeItIsWritten(TarEntryType type, string name, string reason)
    {
        var bundle = TestBundles.Write(
            this.BundlePath("odd.tar.gz"),
            TestBundles.Files("1.0.0"),
            more: tar => tar.WriteEntry(type == TarEntryType.SymbolicLink
                ? new PaxTarEntry(type, name) { LinkName = "/usr/bin/sh" }
                : new PaxTarEntry(type, name) { DataStream = new MemoryStream([1]) }));

        var exitCode = await this.RunAsync("install", "--bundle", bundle, "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.LastLine).Contains(reason);
        await this.RanNothingAsync();
    }

    [Test]
    public async Task WhatIsNotATarGzIsRefused()
    {
        var bundle = this.BundlePath("not.tar.gz");
        Directory.CreateDirectory(Path.GetDirectoryName(bundle)!);
        File.WriteAllText(bundle, "not gzip");

        var exitCode = await this.RunAsync("install", "--bundle", bundle, "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.LastLine).Contains("is not a .tar.gz");
        await this.RanNothingAsync();
    }

    [Test]
    public async Task ABundleThatIsNotThereIsRefused()
    {
        var exitCode = await this.RunAsync("install", "--bundle", this.BundlePath("missing.tar.gz"), "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.LastLine).StartsWith("cogito-launcher: there is no bundle at");
        await Assert.That(this.Host.Runs).IsEmpty();
    }

    [Test]
    public async Task ABundleForAnotherMachineIsRefused()
    {
        var exitCode = await this.RunAsync("install", "--bundle", this.Bundle("1.0.0", rid: "linux-arm64"), "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.LastLine).IsEqualTo("cogito-launcher: the bundle of 1.0.0 is for linux-arm64, and this machine is linux-x64.");
        await this.RanNothingAsync();
    }

    // Scenario: a Setup of another major (the launcher's second line, R3)
    [Test]
    public async Task ABundleWhoseSetupSpeaksAnotherMajorIsRefusedByName()
    {
        var exitCode = await this.RunAsync("install", "--bundle", this.Bundle("1.4.0", launcher: """["3.0"]"""), "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.LastLine).IsEqualTo(
            "cogito-launcher: Harness release 1.4.0's Setup speaks launcher contract 3.0, and this supervisor speaks 2.8: a supervisor release that speaks 3 installs it.");
        await this.RanNothingAsync();
    }

    // Scenario: a Setup stating two majors, and one stating none
    [Test]
    [Arguments("""["2.6", "3.0"]""")]
    [Arguments(null)]
    public async Task ABundleStatingTheMajorOrNoneIsRun(string? launcher)
    {
        var exitCode = await this.RunAsync("install", "--bundle", this.Bundle("1.4.0", launcher: launcher), "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(this.Host.Runs).Count().IsEqualTo(1);
    }

    // Scenario: no resident
    [Test]
    [Arguments("machine-status")]
    [Arguments("check")]
    [Arguments("start")]
    public async Task WithNoResidentEveryTargetButStatusIsRefused(string target)
    {
        var exitCode = await this.RunAsync(target);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.LastLine).IsEqualTo(
            $"cogito-launcher: no harness bundle has been run on this machine yet, so there is no Setup to run {target} with: deploying a harness brings one.");
        await Assert.That(this.Host.Runs).IsEmpty();
    }

    [Test]
    public async Task WithoutATargetItSaysHowItIsRunEvenToAnotherThanRoot()
    {
        this.Host.IsRoot = false;

        var exitCode = await this.RunAsync();

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.LastLine).IsEqualTo("cogito-launcher: no target was given. Usage: cogito-launcher <target> [--bundle <path>] [options]");
    }

    [Test]
    public async Task AnotherThanRootIsRefused()
    {
        this.Host.IsRoot = false;

        var exitCode = await this.RunAsync("install", "--bundle", this.Bundle("1.0.0"), "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.LastLine).Contains("must be run as root");
        await this.RanNothingAsync();
    }

    // Scenario: the launcher's file is writable by another
    [Test]
    [Arguments(0u, UnixFileMode.GroupWrite, "is writable by its group")]
    [Arguments(0u, UnixFileMode.OtherWrite, "is writable by anyone")]
    [Arguments(1000u, (UnixFileMode)0, "is not root's (its owner is user 1000)")]
    public async Task ALauncherFileAnotherCouldChangeRunsNothing(uint owner, UnixFileMode extra, string reason)
    {
        this.Host.Statuses[this.Self] = new FileStatus(owner, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | extra, FileKind.File);

        var exitCode = await this.RunAsync("status", "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.LastLine).IsEqualTo($"cogito-launcher: {this.Self} {reason}: it runs only what is root's alone.");
        await Assert.That(this.Host.Runs).IsEmpty();
    }

    [Test]
    public async Task AFolderAboveTheLauncherAnotherCouldChangeRunsNothing()
    {
        var folder = Path.GetDirectoryName(this.Self)!;
        this.Host.Statuses[folder] = new FileStatus(0, (UnixFileMode)0b111_111_111, FileKind.Directory);

        var exitCode = await this.RunAsync("status", "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.LastLine).IsEqualTo($"cogito-launcher: {folder} is writable by anyone: it runs only what is root's alone.");
    }

    [Test]
    public async Task ALauncherThatIsALinkRunsNothing()
    {
        this.Host.Statuses[this.Self] = new FileStatus(0, (UnixFileMode)0b111_111_111, FileKind.Link);

        var exitCode = await this.RunAsync("status", "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.LastLine).IsEqualTo($"cogito-launcher: {this.Self} is a link, not a file: it runs only what is root's alone.");
    }

    [Test]
    public async Task AResidentAnotherCouldChangeIsNotRun()
    {
        await this.RunAsync("install", "--bundle", this.Bundle("1.0.0"), "--harness", Harness);
        this.Host.Statuses[this.Paths.ResidentSetup] = new FileStatus(0, (UnixFileMode)0b111_111_101, FileKind.File);

        var exitCode = await this.RunAsync("status", "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.LastLine).IsEqualTo($"cogito-launcher: {this.Paths.ResidentSetup} is writable by its group: it runs only what is root's alone.");
        await Assert.That(this.Host.Runs).Count().IsEqualTo(1);
    }

    [Test]
    public async Task ALaunchersFolderAnotherCouldChangeRunsNoBundle()
    {
        Directory.CreateDirectory(this.Paths.Root);
        this.Host.Statuses[this.Paths.Root] = new FileStatus(1000, Resident.Private, FileKind.Directory);

        var exitCode = await this.RunAsync("install", "--bundle", this.Bundle("1.0.0"), "--harness", Harness);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(this.LastLine).Contains($"{this.Paths.Root} is not root's");
        await this.RanNothingAsync();
    }

    // Non-functional, reliability: a run cut short leaves a staging folder, which the next bundled run deletes
    [Test]
    public async Task WhatARunCutShortLeftIsDeletedByTheNext()
    {
        var left = Path.Join(this.Paths.Staging, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Join(left, "setup"));
        File.WriteAllText(Path.Join(left, "setup", "Cogito2.Gateway.Setup"), "setup, 0.9.0");

        await this.RunAsync("install", "--bundle", this.Bundle("1.0.0"), "--harness", Harness);

        await Assert.That(this.Staged).IsEmpty();
        await Assert.That(this.Host.Modes[this.Paths.Staging]).IsEqualTo(Resident.Private);
    }

    [Test]
    public async Task StandardInputIsNeverReadByTheLauncher()
    {
        // the host runs Setup with the launcher's own standard input: the launcher reads none, and has none to write
        await this.RunAsync("install", "--bundle", this.Bundle("1.0.0"), "--key", "-", "--harness", Harness);

        await Assert.That(this.Output.ToString()).DoesNotContain("--key");
        await Assert.That(Encoding.UTF8.GetString(File.ReadAllBytes(this.Paths.Record))).IsEqualTo("{\"version\":\"1.0.0\"}\n");
    }

    private async Task RanNothingAsync()
    {
        await Assert.That(this.Host.Runs).IsEmpty();
        await Assert.That(File.Exists(this.Paths.ResidentSetup)).IsFalse();
        await Assert.That(File.Exists(this.Paths.Record)).IsFalse();
        await Assert.That(this.Staged).IsEmpty();
    }
}
