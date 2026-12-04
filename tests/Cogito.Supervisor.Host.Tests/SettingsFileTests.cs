using Microsoft.Extensions.Configuration;

namespace Cogito.Supervisor.Host.Tests;

/// <summary>
/// <c>SettingsFile</c> (feature 0009 R16, ADR-0033): one more JSON settings file, read after the executable's own and
/// before the environment and command line; one that isn't there is skipped, and one that isn't JSON stops the
/// supervisor, exit 2, naming it. Each run is stopped by its provider's options, once it has read them.
/// </summary>
public sealed class SettingsFileTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "cogito-supervisor-settings-" + Guid.NewGuid().ToString("N"));

    // a setting of this test's own, so that the environment variable it sets reaches no other test
    private readonly string section = "Probe" + Guid.NewGuid().ToString("N");

    public SettingsFileTests()
    {
        Directory.CreateDirectory(this.folder);
    }

    private string Data => Path.Combine(this.folder, "data");

    private string Settings => Path.Combine(this.folder, "settings", "appsettings.json");

    [Test]
    public async Task TheFileIsReadBetweenTheExecutablesAndTheEnvironment()
    {
        this.Write($$"""{ "{{this.section}}": { "Target": "a" } }""");

        var (_, fromFile, _) = this.Run("--SettingsFile", this.Settings);

        var variable = $"{this.section}__Target";
        System.Environment.SetEnvironmentVariable(variable, "b");
        string? fromEnvironment;
        try
        {
            (_, fromEnvironment, _) = this.Run("--SettingsFile", this.Settings);
        }
        finally
        {
            System.Environment.SetEnvironmentVariable(variable, null);
        }

        await Assert.That(fromFile).IsEqualTo("a");
        await Assert.That(fromEnvironment).IsEqualTo("b");
    }

    [Test]
    public async Task TheCommandLineBeatsTheFile()
    {
        this.Write($$"""{ "{{this.section}}": { "Target": "a" } }""");

        var (_, read, _) = this.Run("--SettingsFile", this.Settings, $"--{this.section}:Target", "c");

        await Assert.That(read).IsEqualTo("c");
    }

    [Test]
    public async Task AFileThatIsNotThereIsSkipped()
    {
        var (exitCode, read, output) = this.Run("--SettingsFile", this.Settings);

        await Assert.That(exitCode).IsEqualTo(SupervisorProgram.BadArgument).Because(output);
        await Assert.That(read).IsNull();
        await Assert.That(output).Contains(Probe.Stop);
    }

    [Test]
    public async Task AFileThatIsNotJsonExitsWithTwoNamingItAndNotItsContent()
    {
        this.Write("Connection:InitialKey = certainly-not-json");

        var (exitCode, read, output) = this.Run("--SettingsFile", this.Settings);

        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output).Contains(this.Settings);
        await Assert.That(output).Contains("is not JSON");
        await Assert.That(output).DoesNotContain("certainly-not-json");
        await Assert.That(read).IsNull();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(this.folder, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }
    }

    private void Write(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(this.Settings)!);
        File.WriteAllText(this.Settings, content);
    }

    /// <summary>Runs the supervisor as Production until its provider has read its options.</summary>
    private (int ExitCode, string? Read, string Output) Run(params string[] args)
    {
        var output = new StringWriter();
        var probe = new Probe($"{this.section}:Target");
        var exitCode = SupervisorProgram.Run(["--environment", "Production", "--data", this.Data, .. args], probe, output);
        return (exitCode, probe.Read, output.ToString());
    }

    /// <summary>A provider that reads one setting as it is validated, and stops the supervisor there.</summary>
    private sealed class Probe(string key) : ProviderRegistration
    {
        public const string Stop = "The probe has read its setting.";

        public override string Kind => "probe";

        public string? Read { get; private set; }

        public override void Validate(IConfiguration configuration)
        {
            this.Read = configuration[key];
            throw new ProviderOptionsException(Stop);
        }

        public override IHarnessProvider Create(ProviderContext context) => throw new InvalidOperationException("Never created.");
    }
}
