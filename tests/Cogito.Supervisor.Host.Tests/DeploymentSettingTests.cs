using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Host.Tests;

/// <summary>
/// Where the supervisor is deployed, read from the setting <c>Deployment</c> (feature 0079 R1, ADR-0090): each key as
/// written, its value trimmed, and a key that breaks the protocol's rules left out with a warning naming it, never its
/// value.
/// </summary>
public sealed class DeploymentSettingTests
{
    [Test]
    public async Task EachKeyIsReportedAsWrittenWithItsValueTrimmed()
    {
        var logger = new RecordingLogger();

        var deployment = DeploymentSetting.Read(Configuration(("stack", "prod-supervisor"), ("region", "  eu-central-1 "), ("settings_parameter", "/cogito/settings")), logger);

        await Assert.That(deployment).IsNotNull();
        await Assert.That(deployment!["stack"]).IsEqualTo("prod-supervisor");
        await Assert.That(deployment["region"]).IsEqualTo("eu-central-1");
        await Assert.That(deployment["settings_parameter"]).IsEqualTo("/cogito/settings");
        await Assert.That(deployment.Count).IsEqualTo(3);
        await Assert.That(logger.Warnings).IsEmpty();
    }

    [Test]
    public async Task NoSettingIsNoDeployment()
    {
        var logger = new RecordingLogger();

        await Assert.That(DeploymentSetting.Read(Configuration(), logger)).IsNull();
        await Assert.That(logger.Warnings).IsEmpty();
    }

    // Scenario: an empty value is one the deployment didn't know, left out without a warning
    [Test]
    [Arguments("")]
    [Arguments("   ")]
    public async Task AnEmptyValueIsLeftOutSilently(string value)
    {
        var logger = new RecordingLogger();

        var deployment = DeploymentSetting.Read(Configuration(("project", value), ("region", "europe-west6")), logger);

        await Assert.That(deployment!.Keys).IsEquivalentTo(["region"]);
        await Assert.That(logger.Warnings).IsEmpty();
    }

    [Test]
    public async Task OnlyEmptyValuesAreNoDeployment()
    {
        await Assert.That(DeploymentSetting.Read(Configuration(("project", "")), new RecordingLogger())).IsNull();
    }

    // Scenario: a key that breaks the protocol's rules is left out, named in a warning, and the rest are reported
    [Test]
    [Arguments("Stack")]
    [Arguments("store-name")]
    [Arguments("_region")]
    [Arguments("store__name")]
    [Arguments("abcdefghijklmnopqrstuvwxyz0123456")]
    public async Task AKeyThatBreaksTheRuleIsLeftOutWithAWarning(string key)
    {
        var logger = new RecordingLogger();

        var deployment = DeploymentSetting.Read(Configuration((key, "a-value"), ("region", "eu-central-1")), logger);

        await Assert.That(deployment!.Keys).IsEquivalentTo(["region"]);
        await Assert.That(logger.Warnings.Single()).Contains($"Deployment:{key} is not reported");
        await Assert.That(logger.Warnings.Single()).DoesNotContain("a-value");
    }

    [Test]
    public async Task AKeyOf32CharactersIsReported()
    {
        var key = new string('a', 32);

        var deployment = DeploymentSetting.Read(Configuration((key, "x")), new RecordingLogger());

        await Assert.That(deployment!.Keys).IsEquivalentTo([key]);
    }

    // Scenario: a value over 256 characters (an AWS settings parameter may be 2048) is left out, its value never logged
    [Test]
    public async Task AValueOver256CharactersIsLeftOutWithAWarningThatDoesNotQuoteIt()
    {
        var logger = new RecordingLogger();
        var parameter = "/" + new string('p', 299);

        var deployment = DeploymentSetting.Read(Configuration(("settings_parameter", parameter), ("stack", "prod-supervisor")), logger);

        await Assert.That(deployment!.Keys).IsEquivalentTo(["stack"]);
        await Assert.That(logger.Warnings.Single()).Contains("Deployment:settings_parameter is not reported: its value is over 256 characters");
        await Assert.That(logger.Warnings.Single()).DoesNotContain(parameter);
    }

    [Test]
    public async Task AValueOf256CharactersIsReported()
    {
        var value = new string('v', 256);

        var deployment = DeploymentSetting.Read(Configuration(("stack", value)), new RecordingLogger());

        await Assert.That(deployment!["stack"]).IsEqualTo(value);
    }

    [Test]
    public async Task ASectionIsLeftOutWithAWarning()
    {
        var logger = new RecordingLogger();

        var deployment = DeploymentSetting.Read(Configuration(("region:primary", "eu-central-1"), ("stack", "prod-supervisor")), logger);

        await Assert.That(deployment!.Keys).IsEquivalentTo(["stack"]);
        await Assert.That(logger.Warnings.Single()).Contains("Deployment:region is not reported: it is a section, not a value");
    }

    // Scenario: more than 16 keys is no deployment at all, since the platform would drop it whole
    [Test]
    public async Task SeventeenKeysAreNoDeploymentWithAWarning()
    {
        var logger = new RecordingLogger();
        var keys = Enumerable.Range(1, 17).Select(index => ($"key{index}", "value")).ToArray();

        await Assert.That(DeploymentSetting.Read(Configuration(keys), logger)).IsNull();
        await Assert.That(logger.Warnings.Single()).Contains("has 17 keys, over 16, so no deployment is reported");
    }

    [Test]
    public async Task SixteenKeysAreReported()
    {
        var keys = Enumerable.Range(1, 16).Select(index => ($"key{index}", "value")).ToArray();

        await Assert.That(DeploymentSetting.Read(Configuration(keys), new RecordingLogger())!.Count).IsEqualTo(16);
    }

    // the keys a template sets in the environment, Deployment__<key>, arrive as the section's children
    [Test]
    public async Task TheEnvironmentsDoubleUnderscoresNameTheSection()
    {
        var name = "Deployment__resource_group";
        Environment.SetEnvironmentVariable(name, "supervisor");
        try
        {
            var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();

            var deployment = DeploymentSetting.Read(configuration, new RecordingLogger());

            await Assert.That(deployment!["resource_group"]).IsEqualTo("supervisor");
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(setting => new KeyValuePair<string, string?>($"Deployment:{setting.Key}", setting.Value)))
            .Build();

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                this.Warnings.Add(formatter(state, exception));
            }
        }
    }
}
