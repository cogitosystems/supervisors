using Cogito.Supervisor.Host.Work;
using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Host.Tests.Work;

/// <summary>A reporter that records what a provider reports, and gives a key when asked, or refuses as told.</summary>
internal sealed class FakeReporter(WorkAssignment assignment) : IWorkReporter
{
    public const string Key = "the-connection-key";

    public WorkAssignment Assignment => assignment;

    public ConfiguredEnvironment? Environment { get; set; }

    public List<(string Phase, string? Message, string? Reference)> Reports { get; } = [];

    public int KeysAsked { get; private set; }

    public Task ReportAsync(string phase, string? message = null, string? reference = null, CancellationToken cancellationToken = default)
    {
        this.Reports.Add((phase, message, reference));
        return Task.CompletedTask;
    }

    public Task<string> GetConnectionKeyAsync(CancellationToken cancellationToken = default)
    {
        this.KeysAsked++;
        return Task.FromResult(Key);
    }
}
