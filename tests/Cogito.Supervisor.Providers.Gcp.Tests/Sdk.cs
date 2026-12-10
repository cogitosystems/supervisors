using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Gcp.Tests;

// A reporter that records what the provider reports, and gives a key when asked.
internal sealed class FakeWork(WorkAssignment assignment) : IWorkReporter
{
    public const string Key = "the-connection-key";

    public WorkAssignment Assignment => assignment;

    // the machine the assignment names, as the supervisor holds it (protocol 1.12, ADR-0076): at the location of the
    // provider's tests' one environment
    public Machine Machine { get; } = Machine.Of(assignment.Machine, Assignments.Location);

    // the environment the machine's location names, as the supervisor resolves it before its provider acts (ADR-0064)
    public ConfiguredEnvironment? Environment { get; set; } = GcpProviderTests.Catalogue.Environments[0];

    public List<(string Phase, string? Message, string? Reference)> Reports { get; } = [];

    public int KeysAsked { get; private set; }

    public Task ReportAsync(string phase, string? message = null, string? reference = null, CancellationToken cancellationToken = default)
    {
        lock (this.Reports)
        {
            this.Reports.Add((phase, message, reference));
        }

        return Task.CompletedTask;
    }

    public Task<string> GetConnectionKeyAsync(CancellationToken cancellationToken = default)
    {
        this.KeysAsked++;
        return Task.FromResult(Key);
    }
}

// A reporter that records the phases a provider reports of a piece of machine work (feature 0029, feature 0061).
internal sealed class FakeMachineWork(MachineAssignment assignment) : IMachineWorkReporter
{
    public MachineAssignment Assignment => assignment;

    public Machine Machine { get; } = Machine.Of(assignment.Machine, Assignments.Location);

    public ConfiguredEnvironment? Environment { get; set; } = GcpProviderTests.Catalogue.Environments[0];

    public List<(string Phase, string? Message)> Reports { get; } = [];

    // A machine's work, as the platform gives it: by default, Assignments' machine's; a provision at the size small with
    // version 1.2.0's bundles (ADR-0077).
    public static MachineAssignment Of(string action, string? machine = null, string? maintenance = "managed", string? size = "small", string? version = "1.2.0") =>
        new(
            machine ?? Assignments.Machine,
            1,
            DateTimeOffset.UtcNow.AddMinutes(5),
            action,
            maintenance,
            action == MachineAssignment.Provision ? size : null,
            action == MachineAssignment.Provision ? version : null,
            action == MachineAssignment.Provision ? Assignments.BundlesOf(version) : null);

    public Task ReportAsync(string phase, string? message = null, CancellationToken cancellationToken = default)
    {
        lock (this.Reports)
        {
            this.Reports.Add((phase, message));
        }

        return Task.CompletedTask;
    }
}

// A logger that keeps each line, "Level: message".
internal sealed class ListLogger : ILogger, ILoggerFactory
{
    public List<string> Lines { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (this.Lines)
        {
            this.Lines.Add($"{logLevel}: {formatter(state, exception)}");
        }
    }

    public ILogger CreateLogger(string categoryName) => this;

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Dispose()
    {
    }
}

// The assignments the tests are given, the machine they name, and the bundles of their releases.
internal static class Assignments
{
    public static readonly string Harness = Guid.NewGuid().ToString("N");

    public static readonly string Machine = Guid.NewGuid().ToString("N");

    // The location of the tests' one environment, europe-west6 of FakeGcpCloud's project (ADR-0065).
    public static readonly string Location = Locations.OfScope(GcpRegistration.Name, FakeGcpCloud.Number, "europe-west6");

    public static string Vm => $"machine-{Machine}";

    public static string Sha256(string version, string rid) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{version}-{rid}")));

    public static string Address(string version, string rid) => $"https://releases.example/echo/{version}/echo-{version}-{rid}.tar.gz";

    public static IReadOnlyList<WorkBundle>? BundlesOf(string? version) =>
        version is null ? null : [new WorkBundle("linux-x64", Address(version, "linux-x64"), Sha256(version, "linux-x64")), new WorkBundle("linux-arm64", Address(version, "linux-arm64"), Sha256(version, "linux-arm64"))];

    public static WorkAssignment Of(
        string action,
        string? version = "1.2.0",
        string run = "running",
        bool keepData = true,
        string? harness = null,
        string? machine = null,
        string? custody = null,
        bool keepKey = false,
        string? keyOf = null) =>
        new(
            harness ?? Harness,
            machine ?? Machine,
            1,
            DateTimeOffset.UtcNow.AddMinutes(5),
            action,
            keepData,
            version,
            new WorkTarget(1, run),
            "echo",
            BundlesOf(version),
            custody,
            keepKey,
            keyOf);
}
