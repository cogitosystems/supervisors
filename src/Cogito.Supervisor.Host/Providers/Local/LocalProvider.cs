using Cogito.Supervisor.Host.Catalogue;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Host.Providers.Local;

/// <summary>
/// The provider <c>local</c>, the default (feature 0171): the machine's one harness (ADR-0281), installed and run under
/// systemd by Setup from signed bundles, reached as root only through the launcher (<see cref="ILauncher"/>, ADR-0278,
/// ADR-0340). Each action first asks the machine what it holds (Setup's <c>status</c>, ADR-0343) and the decisions
/// both Setup-driven providers share (<see cref="SetupActions"/>, ADR-0471) decide every step from that. One action
/// runs at a time, since the machine is one.
/// </summary>
public sealed class LocalProvider(ILauncher launcher, Bundles bundles, ILogger<LocalProvider> logger, HttpClient? http = null, Func<SizeSpecification>? machine = null) : IHarnessProvider
{
    public const string Name = "local";

    /// <summary>The check that <c>sudo</c> runs the launcher and its <c>check</c> passes (R7).</summary>
    public const string SetupCheck = "setup";

    /// <summary>The check that the releases answer, or the folder holding bundles is there (R7).</summary>
    public const string ReleasesCheck = "releases";

    /// <summary>What a refusal by <c>sudo</c> says to do.</summary>
    public const string SudoRefused = "sudo refused the launcher: reinstall the supervisor with --provider local, which writes its sudoers rule.";

    /// <summary>How long the releases have to answer the preflight.</summary>
    private static readonly TimeSpan ReachTimeout = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim acting = new(1, 1);
    private readonly HttpClient reach = http ?? new HttpClient();
    private readonly SetupActions actions = new(launcher, bundles, logger, SudoRefused);

    public string Kind => Name;

    // its one type, the machine it runs on (R2)
    public Task<IReadOnlyList<ProviderType>> TypesAsync(string environment, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProviderType>>(
            [new ProviderType(CatalogueOptions.DefaultKey, (machine ?? (() => HostSpecification.Read(AppContext.BaseDirectory)))(), "Default")]);

    public Task DeployAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.actions.DeployAsync, cancellationToken);

    public Task UpdateAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.actions.UpdateAsync, cancellationToken);

    public Task RestartAsync(IWorkReporter work, CancellationToken cancellationToken) =>
        this.ActAsync(work, (assigned, status, ct) => this.actions.ServiceAsync(assigned, status, "restart", ct), cancellationToken);

    public Task StopAsync(IWorkReporter work, CancellationToken cancellationToken) =>
        this.ActAsync(work, (assigned, status, ct) => this.actions.ServiceAsync(assigned, status, "stop", ct), cancellationToken);

    public Task StartAsync(IWorkReporter work, CancellationToken cancellationToken) =>
        this.ActAsync(work, (assigned, status, ct) => this.actions.ServiceAsync(assigned, status, "start", ct), cancellationToken);

    public Task RemoveAsync(IWorkReporter work, CancellationToken cancellationToken) => this.ActAsync(work, this.actions.RemoveAsync, cancellationToken);

    /// <summary>
    /// <c>setup</c>: <c>sudo -n</c> runs the launcher and its <c>check</c> passes; <c>releases</c>: the releases answer
    /// within 10 s, or the folder of bundles is there. Neither changes anything.
    /// </summary>
    public async Task<IReadOnlyList<PreflightCheck>> PreflightAsync(CancellationToken cancellationToken) =>
        [await this.SetupCheckAsync(cancellationToken), await this.ReleasesCheckAsync(cancellationToken)];

    private async Task ActAsync(IWorkReporter work, Func<IWorkReporter, MachineStatus, CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        await this.acting.WaitAsync(cancellationToken);
        try
        {
            await action(work, await this.actions.StatusAsync(cancellationToken), cancellationToken);
        }
        finally
        {
            this.acting.Release();
        }
    }

    private async Task<PreflightCheck> SetupCheckAsync(CancellationToken cancellationToken)
    {
        if (bundles.Rid is null)
        {
            return PreflightCheck.Failed(
                SetupCheck,
                "The local provider runs harnesses on Linux, x64 or arm64, under systemd, which this machine is not.");
        }

        if (!File.Exists(launcher.Path))
        {
            return PreflightCheck.Failed(
                SetupCheck,
                $"There is no launcher at {launcher.Path}: install the supervisor with 'sudo ./supervisor.sh install … --provider local', which places it and its sudoers rule.");
        }

        var check = await launcher.RunAsync(["check"], null, SetupActions.ReadTimeout, cancellationToken);
        if (check.Succeeded)
        {
            return PreflightCheck.Passed(SetupCheck, $"sudo runs {launcher.Path}, and its check passed.");
        }

        if (check.RefusedBySudo)
        {
            return PreflightCheck.Failed(SetupCheck, SudoRefused);
        }

        var failing = check.Lines.Where(line => !line.StartsWith("ok:", StringComparison.Ordinal)).ToList();
        return PreflightCheck.Failed(
            SetupCheck,
            $"The launcher's check failed (exit code {check.ExitCode}): {(failing.Count > 0 ? string.Join(" ", failing) : "it said nothing")}");
    }

    private async Task<PreflightCheck> ReleasesCheckAsync(CancellationToken cancellationToken)
    {
        if (bundles.FromFolder)
        {
            return Directory.Exists(bundles.Releases)
                ? PreflightCheck.Passed(ReleasesCheck, $"Bundles are read from {Path.GetFullPath(bundles.Releases)}.")
                : PreflightCheck.Failed(ReleasesCheck, $"There is no folder {bundles.Releases} to read bundles from: --releases names an address or a folder of bundles.");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ReachTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, bundles.Releases);
            using var response = await this.reach.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            return (int)response.StatusCode < 500
                ? PreflightCheck.Passed(ReleasesCheck, $"The releases at {bundles.Releases} answer.")
                : PreflightCheck.Failed(ReleasesCheck, $"The releases at {bundles.Releases} answered {(int)response.StatusCode}: bundles cannot be fetched until they answer.");
        }
        catch (Exception exception) when (exception is HttpRequestException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return PreflightCheck.Failed(ReleasesCheck, $"The releases at {bundles.Releases} could not be reached within {ReachTimeout.TotalSeconds:0} s: bundles cannot be fetched until they can.");
        }
    }
}
