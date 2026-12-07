using Microsoft.Extensions.Time.Testing;
using TUnit.Assertions.Enums;

namespace Cogito.Supervisor.Providers.Aws.Tests;

/// <summary>The aws provider's preflight (R17): the identity, the role's permissions, the regions and the sizes, each changing nothing.</summary>
public sealed class AwsPreflightTests
{
    private static readonly AwsOptions Options = new(FakeAwsCloud.Group);

    private static readonly CatalogueOptions Catalogue = new(
    [
        new ConfiguredEnvironment("eu-west-1", null, null, [new ConfiguredSize("small", null, null, "t3.medium", false), new ConfiguredSize("arm", null, null, "t4g.medium", true)]),
    ]);

    private readonly FakeAwsCloud cloud = new();
    private readonly FakeTimeProvider time = new();

    public AwsPreflightTests()
    {
        this.cloud.Types["eu-west-1"] =
        [
            new AwsType(new ProviderType("t3.medium", new SizeSpecification(2, 4096, 64, null, "x64", "linux")), NitroTpm2: false, Uefi: true),
            new AwsType(new ProviderType("t4g.medium", new SizeSpecification(2, 4096, 64, null, "arm64", "linux")), NitroTpm2: true, Uefi: true),
        ];
    }

    [Test]
    public async Task EveryCheckPassesForARoleThatMayDoEverythingAndChangesNothing()
    {
        var checks = await this.Preflight(Catalogue).RunAsync(CancellationToken.None);

        await Assert.That(checks.Select(check => check.Name)).IsEquivalentTo(
            [AwsPreflight.Identity, AwsPreflight.Permissions, AwsPreflight.Regions, AwsPreflight.Sizes], CollectionOrdering.Matching);
        await Assert.That(checks.All(check => check.Status == PreflightStatus.Passed)).IsTrue();
        await Assert.That(this.cloud.Calls).IsEquivalentTo(
            [nameof(IAwsCloud.AuthenticateAsync), nameof(IAwsCloud.DeniedAsync), nameof(IAwsCloud.IsRegionAsync), nameof(IAwsCloud.TypesAsync)], CollectionOrdering.Matching);
    }

    // Scenario: Preflight names what the role may not do
    [Test]
    public async Task ARoleThatMayNotRegisterImagesFailsThePermissionsCheckNamingIt()
    {
        this.cloud.Denied.AddRange(AwsPreflight.Probes.Where(probe => probe.Action == "ec2:RegisterImage"));

        var checks = await this.Preflight(Catalogue).RunAsync(CancellationToken.None);

        var permissions = checks.Single(check => check.Name == AwsPreflight.Permissions);
        await Assert.That(permissions.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(permissions.Message).Contains("don't allow ec2:RegisterImage:");
        await Assert.That(permissions.Message).Contains("deploy/aws/supervisor.yaml");
        await Assert.That(checks.Where(check => check.Name != AwsPreflight.Permissions).All(check => check.Status == PreflightStatus.Passed)).IsTrue();

        var sizes = checks.Single(check => check.Name == AwsPreflight.Sizes);
        await Assert.That(sizes.Message).Contains("small (t3.medium) in eu-west-1 has no NitroTPM: a harness there is a weak host");
    }

    [Test]
    public async Task ARoleThatMayNotCopyDebiansImageFailsThePermissionsCheckSayingFromWhat()
    {
        this.cloud.Denied.AddRange(AwsPreflight.Probes.Where(probe => probe.Action == "ec2:CopyImage" && probe.Owner == AwsPreflight.DebianOwner));

        var checks = await this.Preflight(Catalogue).RunAsync(CancellationToken.None);

        var permissions = checks.Single(check => check.Name == AwsPreflight.Permissions);
        await Assert.That(permissions.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(permissions.Message).Contains("don't allow ec2:CopyImage (from Debian's image):");
    }

    [Test]
    public async Task EveryActionThePolicyGivesIsChecked() =>
        await Assert.That(AwsPreflight.Probes.Select(probe => probe.Action)).Contains("ec2:RegisterImage").And.Contains("ssm:SendCommand").And.Contains("iam:PassRole").And.Contains("secretsmanager:GetSecretValue").And.Contains("secretsmanager:PutSecretValue");

    // CopyImage is authorized on its source as well as on the copy, and Debian's image carries no tag of the group's: it
    // is asked of an image Debian owns, without the group's tags, as AWS asks it.
    [Test]
    public async Task CopyingIsCheckedFromAnUntaggedImageDebianOwns() =>
        await Assert.That(AwsPreflight.Probes.Any(probe => probe is { Action: "ec2:CopyImage", Tagged: false, Owner: AwsPreflight.DebianOwner } && probe.Resource.Contains(":image/", StringComparison.Ordinal))).IsTrue();

    // AWS checks the source image alone, and IAM's simulator does not apply ec2:Owner to a snapshot, so a probe of
    // Debian's snapshot would fail under any policy.
    [Test]
    public async Task NoProbeAsksAboutDebiansSnapshot() =>
        await Assert.That(AwsPreflight.Probes.Any(probe => probe.Owner is not null && probe.Resource.Contains(":snapshot/", StringComparison.Ordinal))).IsFalse();

    [Test]
    public async Task TheTemplatesPolicyAllowsCopyingFromDebiansImages()
    {
        var template = File.ReadAllText(Path.Join(AppContext.BaseDirectory, "deploy", "aws", "supervisor.yaml"));

        await Assert.That(template).Contains($"StringEquals: {{ \"ec2:Owner\": {AwsPreflight.DebianOwner} }}");
    }

    // R22: the template's policy names every action aws-permissions asks about, as a list item or an Action of its own
    // (ec2's Describe actions by its wildcard), so that a supervisor deployed with it passes the check.
    [Test]
    public async Task TheTemplatesPolicyAllowsEveryActionChecked()
    {
        var lines = File.ReadAllLines(Path.Join(AppContext.BaseDirectory, "deploy", "aws", "supervisor.yaml"))
            .Select(line => line.Trim())
            .ToHashSet(StringComparer.Ordinal);

        var missing = AwsPreflight.Probes.Select(probe => probe.Action).Distinct()
            .Where(action => !lines.Contains($"- {action}") && !lines.Contains($"Action: {action}"))
            .Where(action => !(action.StartsWith("ec2:Describe", StringComparison.Ordinal) && lines.Contains("- ec2:Describe*")))
            .ToList();

        await Assert.That(missing).IsEmpty();
    }

    [Test]
    public async Task NoCredentialsFailEveryCheckAndAskNoMore()
    {
        this.cloud.AuthenticationFailure = new WorkFailedException("AWS could not be asked to say who the supervisor is: Failed to resolve AWS credentials.");

        var checks = await this.Preflight(Catalogue).RunAsync(CancellationToken.None);

        await Assert.That(checks.All(check => check.Status == PreflightStatus.Failed)).IsTrue();
        await Assert.That(checks[0].Message).Contains("Failed to resolve AWS credentials");
        await Assert.That(checks[1].Message).Contains("Not checked");
        await Assert.That(this.cloud.Calls).IsEquivalentTo([nameof(IAwsCloud.AuthenticateAsync)]);
    }

    [Test]
    public async Task ARegionNotEnabledFailsTheRegionsCheck()
    {
        var catalogue = new CatalogueOptions([.. Catalogue.Environments, new ConfiguredEnvironment("ap-east-2", null, null, [new ConfiguredSize("small", null, null, "t3.medium", true)])]);

        var regions = (await this.Preflight(catalogue).RunAsync(CancellationToken.None)).Single(check => check.Name == AwsPreflight.Regions);

        await Assert.That(regions.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(regions.Message).StartsWith("ap-east-2 is not a region enabled for the account");
    }

    [Test]
    public async Task ATypeTheRegionDoesNotOfferFailsTheSizesCheck()
    {
        var catalogue = new CatalogueOptions([new ConfiguredEnvironment("eu-west-1", null, null, [new ConfiguredSize("big", null, null, "m9.huge", true)])]);

        var sizes = (await this.Preflight(catalogue).RunAsync(CancellationToken.None)).Single(check => check.Name == AwsPreflight.Sizes);

        await Assert.That(sizes.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(sizes.Message).Contains("AWS doesn't offer m9.huge in eu-west-1");
    }

    [Test]
    public async Task ACheckAwsDoesNotAnswerWithinTenSecondsFails()
    {
        this.cloud.Hang = nameof(IAwsCloud.DeniedAsync);
        var running = this.Preflight(Catalogue).RunAsync(CancellationToken.None);
        while (!running.IsCompleted)
        {
            this.time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(1);
        }

        var permissions = (await running).Single(check => check.Name == AwsPreflight.Permissions);
        await Assert.That(permissions.Status).IsEqualTo(PreflightStatus.Failed);
        await Assert.That(permissions.Message).IsEqualTo("AWS did not answer within 10 seconds.");
    }

    private AwsPreflight Preflight(CatalogueOptions catalogue) =>
        new(this.cloud, Options, catalogue, new AwsSizes(this.cloud, this.time), this.time);
}
