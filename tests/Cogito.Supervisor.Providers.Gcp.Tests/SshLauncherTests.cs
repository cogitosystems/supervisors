namespace Cogito.Supervisor.Providers.Gcp.Tests;

/// <summary>
/// The launcher over SSH (R7, ADR-0068) and the scripts beside it (R11): Setup through sudo as the supervisor's OS Login
/// user, its standard input carried by the session, an argument the shell would read otherwise refused before anything is
/// sent, and a script given on sh's standard input after its environment.
/// </summary>
public sealed class SshLauncherTests
{
    private readonly FakeGcpCloud cloud = new();
    private readonly FakeSsh ssh = new();
    private readonly ListLogger logger = new();
    private readonly MachineVm vm;

    public SshLauncherTests()
    {
        this.cloud.HostKeyOf = this.ssh.HostKeyOf;
        this.vm = this.cloud.Add(Assignments.Machine);
    }

    [Test]
    public async Task ACallRunsSetupThroughSudoWithItsStandardInputAndCarriesSecretInput()
    {
        var launcher = new SshLauncher(this.Channel(), this.vm);

        var result = await launcher.RunAsync(["status", "--harness", Assignments.Harness], "the input", TimeSpan.FromMinutes(1), CancellationToken.None);

        await Assert.That(launcher.CarriesSecretInput).IsTrue();
        await Assert.That(result.ExitCode).IsEqualTo(0);
        var session = this.ssh.Sessions.Single();
        await Assert.That(session.Command).IsEqualTo($"sudo -n /usr/local/sbin/cogito-gateway-setup status --harness {Assignments.Harness}");
        await Assert.That(session.Input).IsEqualTo("the input");
        await Assert.That(session.User).IsEqualTo(FakeGcpCloud.User);
        await Assert.That(this.logger.Lines.Any(line => line.StartsWith($"Debug: SSH Setup's status on {this.vm.Name} (10.172.0.9) exited with code 0 after", StringComparison.Ordinal))).IsTrue();
        await Assert.That(this.logger.Lines.Any(line => line.Contains("the input", StringComparison.Ordinal))).IsFalse();
    }

    // Scenario: An argument the shell would read otherwise is refused
    [Test]
    [Arguments("a b")]
    [Arguments("$(id)")]
    [Arguments("a;b")]
    [Arguments("'quoted'")]
    public async Task AnArgumentTheShellWouldReadOtherwiseIsRefused(string argument)
    {
        var launcher = new SshLauncher(this.Channel(), this.vm);

        var refused = await Assert.ThrowsAsync<WorkFailedException>(() => launcher.RunAsync(["install", argument], null, TimeSpan.FromMinutes(1), CancellationToken.None));

        await Assert.That(refused!.Message).Contains($"'{argument}'");
        await Assert.That(this.ssh.Sessions).IsEmpty();
        await Assert.That(this.cloud.LoginKeys).IsEmpty();
    }

    [Test]
    public async Task AScriptIsGivenOnShsStandardInputAfterItsEnvironment()
    {
        var scripts = new GcpScripts(this.Channel(), this.vm);

        await scripts.RunAsync("echo \"$GREETING\"", new Dictionary<string, string> { ["GREETING"] = "it's" }, TimeSpan.FromMinutes(1), CancellationToken.None);

        var session = this.ssh.Sessions.Single();
        await Assert.That(session.Command).IsEqualTo("sudo -n /bin/sh -s");
        await Assert.That(session.Input).IsEqualTo("export GREETING='it'\\''s'\necho \"$GREETING\"\n");
    }

    [Test]
    public async Task BundlesAreFetchedThroughTheScripts()
    {
        var bundles = new VmBundles(new GcpScripts(this.Channel(), this.vm), "linux-x64", this.logger);
        var work = new FakeWork(Assignments.Of(WorkAssignment.Deploy));

        var bundle = await bundles.GetAsync(work, "1.2.0", CancellationToken.None);

        await Assert.That(bundle.Path).IsEqualTo($"{VmBundles.Folder}/{Assignments.Sha256("1.2.0", "linux-x64")}.tar.gz");
        await Assert.That(this.ssh.Fetched).IsEquivalentTo([Assignments.Sha256("1.2.0", "linux-x64")]);
    }

    [Test]
    public async Task AVmWithNoInternalAddressIsSentNothing()
    {
        var launcher = new SshLauncher(this.Channel(), this.vm with { InternalAddress = null });

        var refused = await Assert.ThrowsAsync<WorkFailedException>(() => launcher.RunAsync(["status"], null, TimeSpan.FromMinutes(1), CancellationToken.None));

        await Assert.That(refused!.Message).IsEqualTo($"{this.vm.Name} has no internal address: nothing was sent.");
    }

    [Test]
    [Arguments("ssh-ed25519 AAAAC3Nz cogito", "AAAAC3Nz")]
    [Arguments("AAAAC3Nz", "AAAAC3Nz")]
    [Arguments("  ", null)]
    [Arguments(null, null)]
    public async Task APublishedHostKeysBase64IsReadWithOrWithoutItsType(string? published, string? base64) =>
        await Assert.That(LoginKey.Base64Of(published)).IsEqualTo(base64);

    private GcpSsh Channel() => new(this.cloud, this.ssh, new OsLoginKeys(this.cloud, this.logger, TimeProvider.System), this.logger);
}
