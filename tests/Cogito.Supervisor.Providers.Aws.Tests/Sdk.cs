using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Aws.Tests;

// A reporter that records what the provider reports, and gives a key when asked.
internal sealed class FakeWork(WorkAssignment assignment) : IWorkReporter
{
    public const string Key = "the-connection-key";

    public WorkAssignment Assignment => assignment;

    // the environment the assignment's location names, as the supervisor resolves it before its provider acts (ADR-0064):
    // these tests name an environment by its region, of those the provider's tests declare
    public ConfiguredEnvironment? Environment { get; set; } =
        assignment.Location is { } region ? AwsProviderTests.Catalogue.Environments.FirstOrDefault(declared => declared.Region == region) : null;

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

// A reporter that records the phases a provider reports of a piece of machine work (feature 0029).
internal sealed class FakeMachineWork(MachineAssignment assignment) : IMachineWorkReporter
{
    public MachineAssignment Assignment => assignment;

    public List<(string Phase, string? Message)> Reports { get; } = [];

    // A machine's work, as the platform gives it: by default, the harness's of Assignments.
    public static MachineAssignment Of(string action, string? harness = "", string? environment = null, string? maintenance = "managed") =>
        new(environment, harness == string.Empty ? Assignments.Harness : harness, 1, DateTimeOffset.UtcNow.AddMinutes(5), action, maintenance);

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

// The assignments the tests are given, and the bundles of their releases.
internal static class Assignments
{
    public static readonly string Harness = Guid.NewGuid().ToString("N");

    public static string Instance => $"harness-{Harness}";

    public static string Sha256(string version, string rid) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{version}-{rid}")));

    public static string Address(string version, string rid) => $"https://releases.example/echo/{version}/echo-{version}-{rid}.tar.gz";

    public static WorkAssignment Of(
        string action,
        string? version = "1.2.0",
        string run = "running",
        bool keepData = true,
        string? environment = "eu-west-1",
        string? size = "small",
        string? harness = null,
        string? custody = null,
        bool keepKey = false,
        string? keyOf = null) =>
        new(
            harness ?? Harness,
            1,
            DateTimeOffset.UtcNow.AddMinutes(5),
            action,
            keepData,
            version,
            new WorkTarget(1, run),
            "echo",
            version is null ? null : [new WorkBundle("linux-x64", Address(version, "linux-x64"), Sha256(version, "linux-x64")), new WorkBundle("linux-arm64", Address(version, "linux-arm64"), Sha256(version, "linux-arm64"))],
            environment,
            size,
            custody,
            keepKey,
            keyOf);
}
