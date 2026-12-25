using System.Globalization;
using Cogito.Supervisor.Host.Catalogue;
using Cogito.Supervisor.Host.Logs;
using Cogito.Supervisor.Host.Machines;
using Cogito.Supervisor.Host.Preflight;
using Cogito.Supervisor.Host.Work;
using Cogito.Supervisor.Connection;
using Cogito.Supervisor.Secrets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Serilog.Sinks.SystemConsole.Themes;

namespace Cogito.Supervisor.Host;

/// <summary>
/// The supervisor, given its one provider by a variant's <c>Main</c> (ADR-0009): it names no provider, and asks the
/// registration for everything it needs of one (ADR-0008).
/// </summary>
public static class SupervisorProgram
{
    /// <summary>The exit code for a store key that is missing or does not open the store (ADR-0263).</summary>
    public const int NoStoreKey = 2;

    /// <summary>The prefix of the supervisor's connection's entries in its store.</summary>
    public const string ConnectionPrefix = "supervisor";

    /// <summary>Where <c>--on-refusal exit|wait</c> is read from configuration (ADR-0333).</summary>
    internal const string OnRefusalKey = "OnRefusal";

    /// <summary>Where <c>--name</c>, what the supervisor is called at enrolment, is read from configuration (ADR-0067).</summary>
    internal const string NameKey = "Connection:Name";

    /// <summary>The exit code for an argument, or a provider's option, that is not one the supervisor takes.</summary>
    public const int BadArgument = 1;

    // the exit code for a Catalogue section that is not one it can declare (R1)
    internal const int BadCatalogue = 2;

    // the exit code for a settings file that isn't JSON, or a Log that is neither file nor console (feature 0009 R15, R16)
    internal const int BadSettings = 2;

    /// <summary>The setting naming one more JSON settings file, read after the executable's own (ADR-0033).</summary>
    internal const string SettingsFileKey = "SettingsFile";

    /// <summary>The setting saying where the log goes, <c>file</c> or <c>console</c>; <c>--log</c> (ADR-0037).</summary>
    internal const string LogKey = "Log";

    /// <summary>
    /// Runs the supervisor with <paramref name="provider"/> until it is stopped, or its preflight alone when the first
    /// argument is <c>check</c> (ADR-0332), answering the exit code.
    /// </summary>
    public static int Run(string[] args, ProviderRegistration provider, TextWriter output)
    {
        // `check` runs the preflight alone, with the same settings the supervisor runs with, and starts no host (ADR-0332)
        var checking = CheckCommand.Handles(args);
        if (checking)
        {
            args = args[1..];
        }

        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(args);

        // `--data <folder>` keeps each supervisor's secret store and logs apart, so that several run on one machine;
        // `--key <connection key>` gives it a key without asking, and replaces one it already holds (#138);
        // `Connection:InitialKey` gives it one only while it holds none, for a runtime that starts it with the same
        // settings every time (ADR-0023);
        // `--key-source <source>` says where the store's key comes from, and is required (ADR-0263), unless
        // `--store <store>` keeps the store in a vault its variant has, at `--store-uri`, which needs no key (ADR-0035,
        // ADR-0055).
        builder.Configuration.AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.json", optional: true);

        // R16, ADR-0033: `SettingsFile` names one more settings file, read after the executable's own and before the
        // environment and command line, which are added again below; one that isn't there is skipped.
        if (builder.Configuration[SettingsFileKey] is { Length: > 0 } settingsFile)
        {
            var path = Path.GetFullPath(settingsFile);
            try
            {
                builder.Configuration.AddJsonFile(path, optional: true, reloadOnChange: false);
            }
            catch (Exception exception) when (exception is InvalidDataException or FormatException)
            {
                // the parser's own message is not repeated: it can quote the file, which can hold a connection key
                output.WriteLine($"The settings file {path} (SettingsFile) is not JSON.");
                return BadSettings;
            }
        }

        if (builder.Environment.IsDevelopment())
        {
            builder.Configuration.AddUserSecrets("cogito-supervisor-host");
        }

        // the provider's own switches join the supervisor's (ADR-0008)
        var switches = new Dictionary<string, string>(StoreKeyOptions.SwitchMappings)
        {
            ["--key"] = "Connection:Key",
            ["--name"] = NameKey,
            ["--data"] = "DataDirectory",
            ["--on-refusal"] = OnRefusalKey,
            ["--log"] = LogKey,
        };
        foreach (var (name, key) in StoreOptions.SwitchMappings)
        {
            switches.Add(name, key);
        }

        foreach (var (name, key) in provider.Switches)
        {
            switches.Add(name, key);
        }

        builder.Configuration
            .AddEnvironmentVariables()
            .AddCommandLine(args, switches);

        // `--on-refusal exit|wait` says what it does when the platform refuses it (ADR-0333): a supervisor run by a person
        // exits, by default, and one run unattended, under a runtime that starts it again whatever its exit code, waits.
        if (OnRefusalOf(builder.Configuration[OnRefusalKey]) is not { } onRefusal)
        {
            output.WriteLine($"--on-refusal is exit or wait, not '{builder.Configuration[OnRefusalKey]}'.");
            return BadArgument;
        }

        // R15, ADR-0037: `--log file|console`, file by default
        if (LogOf(builder.Configuration[LogKey]) is not { } toConsole)
        {
            output.WriteLine($"Log is file or console, not '{builder.Configuration[LogKey]}'.");
            return BadSettings;
        }

        // the provider's own options, checked before any store opens
        try
        {
            provider.Validate(builder.Configuration);
        }
        catch (ProviderOptionsException exception)
        {
            output.WriteLine(exception.Message);
            return BadArgument;
        }
        catch (CatalogueException exception)
        {
            // an environment the provider cannot tell where it is, as local without a machine id (ADR-0065)
            output.WriteLine(exception.Message);
            return BadCatalogue;
        }

        // the environments and sizes it declares (R1, ADR-0459): a machine-bound provider's machine, or a cloud's regions
        CatalogueOptions catalogue;
        try
        {
            catalogue = CatalogueOptions.Read(builder.Configuration, provider.MachineBound);
        }
        catch (CatalogueException exception)
        {
            output.WriteLine(exception.Message);
            return BadCatalogue;
        }

        var dataDirectory = Path.GetFullPath(builder.Configuration["DataDirectory"] ?? ".");

        IHarnessProvider Provide(ILoggerFactory factory) => provider.Create(new ProviderContext(builder.Configuration, dataDirectory, factory, catalogue));
        Directory.CreateDirectory(dataDirectory);

        // Logs go to the data folder, a file a day for two weeks, and not to the console, which is the prompt's; or, with
        // Log=console, the same lines to standard output and no file, for a runtime that collects only that (ADR-0037).
        // Either way they also go to logs/recent as JSON lines, 10 files of 1 MiB, which the supervisor reads back when
        // the platform asks for its own log (ADR-0099, amending ADR-0037).
        var logs = Path.Combine(dataDirectory, "logs");

        // The logger is made here, not by the container, because the key source logs before there is one.
        var configuration = new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
            .MinimumLevel.Override("System.Net.Http", LogEventLevel.Warning);
        using var serilog = RecentLog.Writing(toConsole
            ? configuration.WriteTo.Console(outputTemplate: LogTemplate, formatProvider: CultureInfo.InvariantCulture, theme: ConsoleTheme.None)
            : configuration.WriteTo.File(
                Path.Combine(logs, "supervisor-.log"),
                outputTemplate: LogTemplate,
                formatProvider: CultureInfo.InvariantCulture,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14), logs)
            .CreateLogger();
        builder.Logging.ClearProviders();
        builder.Services.AddSerilog(serilog, dispose: false);
        using var loggers = new SerilogLoggerFactory(serilog, dispose: false);
        var logger = loggers.CreateLogger("Cogito.Supervisor.Host");

        // It reports the provider it runs harnesses on when it enrolls, which its environment takes as its kind
        // (ADR-0254), and what the kind means (ADR-0012), and what it is called: `--name`, or the host name (ADR-0067).
        var connector = provider.Connector with { Name = Connector.NameOf(builder.Configuration[NameKey], Environment.MachineName) };

        // Where it is deployed, as its deployment says (feature 0079, ADR-0090): read once, and reported with its host.
        var deployment = DeploymentSetting.Read(builder.Configuration, logger);

        // With the key source cogito2 the platform releases the key at every start, so the identity and the connection
        // it is asked with live beside the store, not in it (ADR-0276): the source settles both before the store opens.
        ReleasedStoreKey? released = null;

        // its own keys, which no step of its work ever carries (feature 0087 R9, ADR-0095)
        var stepSecrets = new StepSecrets();
        builder.Services.AddSingleton(stepSecrets);
        try
        {
            Func<ISecretsStore> open;
            if (StoreOptions.Resolve(builder.Configuration, provider.Stores) is { } vault)
            {
                // R14, ADR-0035, ADR-0046, ADR-0055: the store is the supervisor's entries in a vault its organization's
                // supervisors share, of a kind its variant gives it, read when it opens; there is no store key, so
                // KeySource is not read.
                logger.LogInformation("The secret store is {Name} in the {Store} store {Vault}.", vault.StoreName, vault.Kind.Name, vault.Uri);
                open = vault.Open;
                connector = connector with { Host = Reported(builder.Configuration, null, deployment) };
            }
            else
            {
                // The store is opened with the key its named source gives (ADR-0263): nothing is guessed, and with
                // no key, or one that does not open the store, nothing starts.
                var source = StoreKeyOptions.Resolve(
                    builder.Configuration,
                    builder.Environment,
                    logger,
                    named => named switch
                    {
                        // it enrols before the store opens, so the connector it takes already reports its source and
                        // what protects the store (ADR-0038)
                        StoreKeySource.Cogito2 => released = new ReleasedStoreKey(
                            connector = connector with
                            {
                                Host = HostReport.Current with { KeySource = StoreKeyOptions.NameOf(builder.Configuration), KeyProtection = KeyProtection.Platform, Deployment = deployment },
                            },
                            checking ? null : GivenKey(builder.Configuration["Connection:Key"], ConnectionKey.AddressOf(builder.Configuration["Connection:PlatformBaseUrl"])),
                            checking ? () => null : () => InitialKey(builder.Configuration) ?? AskIfThereIsAConsole(ConnectionKey.AddressOf(builder.Configuration["Connection:PlatformBaseUrl"])),
                            logger,
                            onRefusal: checking ? OnRefusal.Exit : onRefusal,
                            refusedRetry: builder.Configuration.GetValue<TimeSpan?>("Connection:RefusedRetry"),
                            // an installed weak host's identity is sealed, and its unit decrypts it here (Feature 0030)
                            credentialsDirectory: builder.Configuration[SystemdCredentialStoreKey.CredentialsDirectoryVariable]),
                        _ => null,
                    });
                open = () => SecretStoreComposition.Open(dataDirectory, new RememberedStoreKey(source, stepSecrets));

                // It reports the source it was named and what that source says protects the store (ADR-0038).
                connector = connector with { Host = Reported(builder.Configuration, source, deployment) };
            }

            if (checking)
            {
                return CheckCommand.RunAsync(
                    open,
                    released,
                    dataDirectory,
                    Provide(loggers),
                    builder.Configuration["Connection:PlatformBaseUrl"],
                    loggers,
                    output,
                    catalogue).GetAwaiter().GetResult();
            }

            // Opened here, not on first use, so that a store that can't be opened stops the host before anything else
            // starts. The container disposes the store.
            var opened = open();
            builder.Services.AddSingleton(_ => opened);
        }
        catch (StoreKeyException ex)
        {
            // A refusal by the platform ends with the beat's code, so that a service manager does not start it again.
            var code = ex is RefusedStoreKeyException refused ? refused.ExitCode : NoStoreKey;
            logger.LogError("{Refusal} Stopping with exit code {ExitCode}.", ex.Message, code);
            output.WriteLine(ex.Message);
            return code;
        }

        // The identity key, enrollment, and the heartbeat loop (Feature 0006), as a supervisor: a distinct
        // principal from the harness, over its own /supervisors/* endpoints (ADR-0008). The client owns no
        // secret store: the host loads or generates the private key against its own store, or takes the one that
        // lives beside it.
        builder.Services.AddConnection(
            builder.Configuration,
            connector,
            sp =>
            {
                var identity = released?.Identity;
                if (identity is null)
                {
                    var store = sp.GetRequiredService<ISecretsStore>();
                    identity = IdentityKey.LoadOrCreate(
                        () => store.Get(connector.IdentityKeyName),
                        key => store.Set(connector.IdentityKeyName, key));
                }

                stepSecrets.AddBase64(identity.ExportPrivateKey());
                return identity;
            });

        // Its work: the assignments the platform gives it, carried out through its provider (ADR-0300, ADR-0305).
        builder.Services.AddSingleton(sp => Provide(sp.GetRequiredService<ILoggerFactory>()));

        // Its preflight (ADR-0329): run at start and printed, below, then by PreflightService once the host runs, on its
        // timer, on the stream's preflight and after a failed action, and reported. It reads; it changes nothing.
        var every = builder.Configuration.GetValue<TimeSpan?>(PreflightTimings.EveryKey) ?? PreflightTimings.DefaultEvery;
        builder.Services.AddSingleton(new PreflightTimings(every));
        builder.Services.AddSingleton<PreflightSignal>();
        builder.Services.AddSingleton(catalogue);
        builder.Services.AddSingleton<CatalogueSignal>();
        builder.Services.AddSingleton(sp => new CatalogueSource(sp.GetRequiredService<IHarnessProvider>(), catalogue, sp.GetRequiredService<ILogger<CatalogueSource>>()));
        builder.Services.AddSingleton<IPreflightMachine, PreflightMachine>();
        builder.Services.AddSingleton(sp =>
        {
            var store = sp.GetRequiredService<ISecretsStore>();
            var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ConnectionOptions>>();
            return new SupervisorPreflight(
                sp.GetRequiredService<IHarnessProvider>(),
                dataDirectory,
                () => Uri.TryCreate(options.Value.PlatformBaseUrl, UriKind.Absolute, out var address) ? address : null,
                () => IdentityOf(store, released),
                sp.GetRequiredService<IPreflightMachine>(),
                new HttpClient(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<SupervisorPreflight>>(),
                sp.GetRequiredService<CatalogueSource>(),
                sp.GetRequiredService<CatalogueSignal>());
        });

        // Its machines (feature 0029, ADR-0043), where its provider has any: each read and reported at start, daily, and
        // after any harness action on it, which the work loop asks for.
        builder.Services.AddSingleton<MachineReadSignal>();
        builder.Services.AddSingleton<HeldMachines>();
        builder.Services.AddSingleton<LogSignal>();
        builder.Services.AddSingleton(new RecentLog(logs));

        builder.Services.AddHostedService<WorkService>();
        builder.Services.AddHostedService<PreflightService>();
        builder.Services.AddHostedService<CatalogueService>();
        builder.Services.AddHostedService<MachineReportService>();
        builder.Services.AddHostedService<LogService>();

        // The connection is settled once the store is open, below, and before anything reads the options.
        ConnectionKey? connection = null;
        builder.Services.PostConfigure<ConnectionOptions>(options =>
        {
            options.OnRefusal = onRefusal;
            // the connection's address always, a bare token's having been resolved to the configured one (ADR-0074)
            options.PlatformBaseUrl = connection!.PlatformBaseUrl.ToString();
            options.NodeId = string.IsNullOrEmpty(options.NodeId) ? connection!.NodeId : options.NodeId;
            options.EnrollmentToken = string.IsNullOrEmpty(options.EnrollmentToken) ? connection!.EnrollmentToken : options.EnrollmentToken;
        });

        using var host = builder.Build();

        var store = host.Services.GetRequiredService<ISecretsStore>();
        try
        {
            connection = released?.Connection ?? Connection(builder.Configuration["Connection:Key"], () => InitialKey(builder.Configuration), ConnectionKey.AddressOf(builder.Configuration["Connection:PlatformBaseUrl"]), store);
        }
        catch (StoreKeyException ex)
        {
            // an initial key that is not one: said as the key source cogito2 says it, before the store opens
            output.WriteLine(ex.Message);
            return NoStoreKey;
        }

        output.WriteLine($"Supervisor {connection.NodeId} is connecting to {connection.PlatformBaseUrl}.");

        // What it is short of, where the person setting it up is (ADR-0332); it starts regardless, and the platform
        // decides whether it is given work. The identity key is made when it first connects, so it is not yet expected.
        var checks = host.Services.GetRequiredService<SupervisorPreflight>().RunAsync(identityExpected: false, CancellationToken.None).GetAwaiter().GetResult();
        foreach (var check in checks.Where(check => check.Status != PreflightStatus.Passed))
        {
            output.WriteLine(check);
        }

        output.WriteLine(toConsole ? "Logs are written to standard output. Press Ctrl+C to stop." : $"Logs are written to {logs}. Press Ctrl+C to stop.");

        // read before it runs: running disposes the host
        var refusals = host.Services.GetRequiredService<IRefusalState>();

        host.Run();

        // The platform refused it and it stopped itself (ADR-0255, ADR-0334): say why, and end with the code that tells a
        // service manager not to start it again (systemd: RestartPreventExitStatus=2 3 4 5): 3 until it is let back in,
        // 5 for good.
        var exitCode = System.Environment.ExitCode;
        switch (exitCode)
        {
            case ExitCodes.Disabled or ExitCodes.Replaced:
                var refusal = refusals.Current ?? Refusal.Disabled;
                output.WriteLine($"Supervisor {connection.NodeId} was refused: {refusal.Reason()}, so it has stopped (exit code {exitCode}). {Capitalized(refusal.Remedy())}.");
                break;
            case ExitCodes.WrongKind:
                output.WriteLine(refusals.WrongKind is { } detail
                    ? $"Supervisor {connection.NodeId} was refused: {detail} It has stopped (exit code {ExitCodes.WrongKind})."
                    : $"Supervisor {connection.NodeId} is of kind '{provider.Kind}' and its environment is of another kind, so it has stopped (exit code {ExitCodes.WrongKind}). Add a supervisor to an environment of its own kind.");
                break;
        }

        return exitCode;
    }

    /// <summary>What <c>--on-refusal</c> names, <see cref="OnRefusal.Exit"/> when nothing does, or none for anything else.</summary>
    internal static OnRefusal? OnRefusalOf(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            null or "" or "exit" => OnRefusal.Exit,
            "wait" => OnRefusal.Wait,
            _ => null,
        };

    // the file sink's own default, which the console's takes too, so that both write the same lines (ADR-0037)
    private const string LogTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}";

    /// <summary>Whether <c>Log</c> names the console: false for <c>file</c> or nothing, none for anything else (ADR-0037).</summary>
    internal static bool? LogOf(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            null or "" or "file" => false,
            "console" => true,
            _ => null,
        };

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>
    /// The host the supervisor reports once its store is settled (ADR-0038): with a vault store, which has no
    /// key and so no <paramref name="source"/>, the store is protected by the vault; otherwise by what the source it was
    /// named says, under the name it was given; and where it is deployed (feature 0079, ADR-0090).
    /// </summary>
    internal static HostReport Reported(IConfiguration configuration, IStoreKeySource? source, IReadOnlyDictionary<string, string>? deployment = null) =>
        source is null
            ? HostReport.Current with { KeyProtection = KeyProtection.Vault, Deployment = deployment }
            : HostReport.Current with { KeySource = StoreKeyOptions.NameOf(configuration), KeyProtection = source.Protection, Deployment = deployment };

    /// <summary>
    /// The supervisor's identity key as the preflight reads it back (R1): from the store, which is read whichever key
    /// source opened it, or, with the key source <c>cogito2</c>, from beside it (ADR-0276).
    /// </summary>
    internal static string? IdentityOf(ISecretsStore store, ReleasedStoreKey? released)
    {
        var stored = store.Get(Connector.Supervisor.IdentityKeyName);
        return released?.Identity is not null ? released.Identity.PublicKeySpki : stored;
    }

    /// <summary>
    /// The key given with <c>--key</c>, which is saved; or else the one saved by an earlier run; or else, on the first
    /// run, the initial key (ADR-0023) or one asked for. A supervisor that has connected once therefore needs nothing
    /// more than its data folder.
    /// </summary>
    private static ConnectionKey Connection(string? configuredKey, Func<ConnectionKey?> initialKey, Uri? address, ISecretsStore store)
    {
        ConnectionKey? given = null;
        if (!string.IsNullOrWhiteSpace(configuredKey) && !ConnectionKey.TryParse(configuredKey, address, out given, out var refusal))
        {
            throw new InvalidOperationException(refusal ?? "That is not a connection key: copy it again from the web app.");
        }

        return SavedConnection.LoadOrSave(given, store.Get, store.Set, ConnectionPrefix)
            ?? SavedConnection.LoadOrSave(initialKey() ?? Ask(address), store.Get, store.Set, ConnectionPrefix)!;
    }

    /// <summary>
    /// <c>Connection:InitialKey</c> (ADR-0023), read only while no connection is held: none when it isn't set. It is
    /// never logged, nor repeated when it isn't a connection key.
    /// </summary>
    /// <exception cref="StoreKeyException">What was set is not a connection key.</exception>
    private static ConnectionKey? InitialKey(IConfiguration configuration)
    {
        var initial = configuration["Connection:InitialKey"];
        if (string.IsNullOrWhiteSpace(initial))
        {
            return null;
        }

        return ConnectionKey.TryParse(initial, ConnectionKey.AddressOf(configuration["Connection:PlatformBaseUrl"]), out var key, out var refusal)
            ? key
            : throw new StoreKeyException(refusal is null
                ? "Connection:InitialKey is not a connection key: copy it again from the web app."
                : $"Connection:InitialKey: {refusal}");
    }

    /// <summary>The key given with <c>--key</c>, for the source that needs it before the store opens.</summary>
    /// <exception cref="StoreKeyException">What was given is not a connection key.</exception>
    private static ConnectionKey? GivenKey(string? configuredKey, Uri? address)
    {
        if (string.IsNullOrWhiteSpace(configuredKey))
        {
            return null;
        }

        return ConnectionKey.TryParse(configuredKey, address, out var given, out var refusal)
            ? given
            : throw new StoreKeyException(refusal ?? "That is not a connection key: copy it again from the web app.");
    }

    /// <summary>Asks for a key at the console, or answers none when there is no console to ask at.</summary>
    private static ConnectionKey? AskIfThereIsAConsole(Uri? address) => Console.IsInputRedirected ? null : Ask(address);

    /// <summary>Asks for a key until one is given; with no one to ask, as under a service manager, it refuses to start.</summary>
    private static ConnectionKey Ask(Uri? address)
    {
        if (Console.IsInputRedirected)
        {
            throw new InvalidOperationException(
                "This supervisor has no connection key: run it once interactively, pass its key with --key <key>, or set Connection:InitialKey.");
        }

        Console.WriteLine("This supervisor has not connected before. Add a supervisor in the web app, then paste its connection key.");
        while (true)
        {
            Console.Write("Connection key: ");
            var line = Console.ReadLine() ?? throw new InvalidOperationException("No connection key was given.");

            if (ConnectionKey.TryParse(line, address, out var key, out var refusal))
            {
                return key;
            }

            Console.WriteLine(refusal ?? "That is not a connection key. Copy it again from the web app.");
        }
    }
}
