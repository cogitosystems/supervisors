using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Cogito.Supervisor.Sealing;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Tests;

// A reporter that records what is reported, and gives a key when asked.
internal sealed class FakeWork(WorkAssignment assignment) : IWorkReporter
{
    public const string Key = "the-connection-key";

    public WorkAssignment Assignment => assignment;

    public Machine Machine { get; set; } = Machine.Of("3f8e7d6c5b4a49388271605f4e3d2c1b", "c93af13b7a01449a86dbfab4b3f7b0ec");

    public ConfiguredEnvironment? Environment { get; set; }

    public List<(string Phase, string? Message, string? Reference)> Reports { get; } = [];

    public int KeysAsked { get; private set; }

    public static WorkAssignment Deploy(string harness, string version = "1.2.0") =>
        new(harness, "3f8e7d6c5b4a49388271605f4e3d2c1b", 1, DateTimeOffset.UtcNow.AddMinutes(5), WorkAssignment.Deploy, true, version, new WorkTarget(1, "running"), "echo", [], null);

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

// A bundle in hand once asked for, and deleted once installed.
internal sealed class FakeBundles : IBundleSource
{
    public List<string> Deleted { get; } = [];

    // What each bundle's manifest says its Setup speaks (ADR-0062): none, by default, as every bundle before the field.
    public IReadOnlyList<string>? LauncherContracts { get; set; }

    public Task<Bundle> GetAsync(IWorkReporter work, string version, CancellationToken cancellationToken) =>
        Task.FromResult(new Bundle($"/bundles/{version}.tar.gz", this.LauncherContracts));

    public Task InstalledAsync(Bundle bundle, CancellationToken cancellationToken)
    {
        this.Deleted.Add(bundle.Path);
        return Task.CompletedTask;
    }
}

// Setup behind a launcher that carries standard input secretly or doesn't (ADR-0056): every run recorded; install-key a
// real P-256 pair (or what PublicKey says), and an install that opens the values sealed to it, as Setup does.
internal sealed class FakeLauncher(bool carriesSecretInput) : ILauncher
{
    public bool CarriesSecretInput => carriesSecretInput;

    public string Path => SetupActions.LauncherPath;

    public List<(IReadOnlyList<string> Arguments, string? Input)> Runs { get; } = [];

    // Whether Setup knows install-key (launcher contract 2.4).
    public bool KnowsInstallKey { get; set; } = true;

    // What install-key answers in place of a real public key.
    public string? PublicKey { get; set; }

    // The install key Setup last made, kept after install for tests of what it opens.
    public ECDiffieHellman? InstallKey { get; private set; }

    // What install opened, by option.
    public Dictionary<string, string> Opened { get; } = [];

    // The value given for an option to install.
    public string? Given(string option) =>
        this.Runs.LastOrDefault(run => run.Arguments[0] == "install").Arguments is { } install && install.ToList().IndexOf(option) is var at and >= 0
            ? install[at + 1]
            : null;

    public IEnumerable<string> Targets => this.Runs.Select(run => run.Arguments[0]);

    // What a target answers in place of its usual answer, by target.
    public Dictionary<string, LauncherResult> Answers { get; } = [];

    public Task<LauncherResult> RunAsync(IReadOnlyList<string> arguments, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (standardInput is not null && !carriesSecretInput)
        {
            throw new InvalidOperationException("This launcher refuses standard input: it would keep it.");
        }

        this.Runs.Add((arguments, standardInput));
        if (this.Answers.TryGetValue(arguments[0], out var answer))
        {
            return Task.FromResult(answer);
        }

        var harness = arguments.SkipWhile(argument => argument != "--harness").Skip(1).FirstOrDefault() ?? string.Empty;
        switch (arguments[0])
        {
            case "install-key" when !this.KnowsInstallKey:
                return Task.FromResult(new LauncherResult(2, "error: unknown target 'install-key'.\nUsage: cogito-gateway-setup <target> [options]"));
            case "install-key":
                this.InstallKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
                var point = this.PublicKey ?? Base64Url.EncodeToString(Hpke.PointOf(this.InstallKey));
                return Task.FromResult(new LauncherResult(0, $"Made an install key.\n{{\"public_key\":\"{point}\"}}"));
            case "install":
                foreach (var (option, info) in new[] { ("--key-sealed", $"cogito-gateway:connection:{harness}"), ("--store-key-sealed", $"cogito-gateway:store:{harness}") })
                {
                    if (this.Given(option) is { } value)
                    {
                        this.Opened[option] = Encoding.UTF8.GetString(Hpke.Open(this.InstallKey!, Encoding.UTF8.GetBytes(info), [], Base64Url.DecodeFromChars(value)));
                    }
                }

                break;
            case "status":
                return Task.FromResult(new LauncherResult(0, "{\"installed\":\"1.2.0\",\"key_source\":\"systemd\",\"connected\":true,\"active\":true}"));
        }

        return Task.FromResult(new LauncherResult(0, "ok"));
    }
}

// A logger that keeps each line, "Level: message".
internal sealed class ListLogger : ILogger
{
    public List<string> Lines { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        this.Lines.Add($"{logLevel}: {formatter(state, exception)}");
}
