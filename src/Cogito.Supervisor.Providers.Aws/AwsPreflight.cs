namespace Cogito.Supervisor.Providers.Aws;

// The aws provider's own checks (R17, ADR-0329), beside the ones every provider shares: each reads, lists or simulates,
// changes nothing, and is given 10 seconds.
internal sealed class AwsPreflight(IAwsCloud cloud, AwsOptions options, CatalogueOptions catalogue, AwsSizes sizes, TimeProvider time)
{
    public const string Identity = "aws-identity";

    public const string Permissions = "aws-permissions";

    public const string Regions = "aws-regions";

    public const string Sizes = "aws-sizes";

    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    // What the provider does in the account (Design's policy, ADR-0050): run, power and terminate its instances, make its
    // regions' networks and its images, run commands on its instances, read Debian's AMI, keep its store and its harnesses'
    // keys, and pass its harnesses' role. The template's policy allows them all, scoped by the group's tag.
    public static readonly IReadOnlyList<string> Actions =
    [
        "ec2:RunInstances",
        "ec2:CreateTags",
        "ec2:StartInstances",
        "ec2:StopInstances",
        "ec2:RebootInstances",
        "ec2:TerminateInstances",
        "ec2:CreateVpc",
        "ec2:CreateSubnet",
        "ec2:CreateInternetGateway",
        "ec2:CreateRouteTable",
        "ec2:CreateSecurityGroup",
        "ec2:AttachInternetGateway",
        "ec2:CreateRoute",
        "ec2:AssociateRouteTable",
        "ec2:ModifySubnetAttribute",
        "ec2:CopyImage",
        "ec2:RegisterImage",
        "ec2:DeregisterImage",
        "ec2:DeleteSnapshot",
        "ec2:DescribeInstances",
        "ec2:DescribeImages",
        "ec2:DescribeInstanceTypes",
        "ec2:DescribeInstanceTypeOfferings",
        "ssm:SendCommand",
        "ssm:GetCommandInvocation",
        "ssm:DescribeInstanceInformation",
        "ssm:GetParameter",
        "secretsmanager:CreateSecret",
        "secretsmanager:TagResource",
        "secretsmanager:GetSecretValue",
        "secretsmanager:PutSecretValue",
        "secretsmanager:ListSecrets",
        "secretsmanager:DescribeSecret",
        "secretsmanager:RestoreSecret",
        "secretsmanager:DeleteSecret",
        "iam:PassRole",
    ];

    public async Task<IReadOnlyList<PreflightCheck>> RunAsync(CancellationToken cancellationToken)
    {
        var identity = await this.CheckAsync(Identity, this.IdentityAsync, cancellationToken);
        if (identity.Status == PreflightStatus.Failed)
        {
            // every other check asks AWS as the role, which has no credentials
            var notChecked = $"Not checked: the supervisor has no AWS credentials ({Identity}).";
            return
            [
                identity,
                PreflightCheck.Failed(Permissions, notChecked),
                PreflightCheck.Failed(Regions, notChecked),
                PreflightCheck.Failed(Sizes, notChecked),
            ];
        }

        return
        [
            identity,
            await this.CheckAsync(Permissions, this.PermissionsAsync, cancellationToken),
            await this.CheckAsync(Regions, this.RegionsAsync, cancellationToken),
            await this.CheckAsync(Sizes, this.SizesAsync, cancellationToken),
        ];
    }

    private async Task<PreflightCheck> IdentityAsync(CancellationToken cancellationToken)
    {
        await cloud.AuthenticateAsync(cancellationToken);
        return PreflightCheck.Passed(Identity, "STS knows the supervisor's role.");
    }

    private async Task<PreflightCheck> PermissionsAsync(CancellationToken cancellationToken)
    {
        var denied = await cloud.DeniedAsync(Actions, cancellationToken);
        return denied.Count == 0
            ? PreflightCheck.Passed(Permissions, $"The role may make, run commands on and remove group {options.Group}'s instances, networks and images, and keep its harnesses' keys.")
            : PreflightCheck.Failed(
                Permissions,
                $"The role's policies don't allow {string.Join(", ", denied)}: give it the policy deploy/aws/supervisor.yaml gives, for group {options.Group} (ADR-0050).");
    }

    private async Task<PreflightCheck> RegionsAsync(CancellationToken cancellationToken)
    {
        var unknown = new List<string>();
        foreach (var environment in catalogue.Environments)
        {
            if (!await cloud.IsRegionAsync(environment.Key, cancellationToken))
            {
                unknown.Add(environment.Key);
            }
        }

        return unknown.Count == 0
            ? PreflightCheck.Passed(Regions, $"Each environment is a region enabled for the account: {string.Join(", ", catalogue.Environments.Select(environment => environment.Key))}.")
            : PreflightCheck.Failed(
                Regions,
                $"{string.Join(", ", unknown)} {(unknown.Count == 1 ? "is not a region" : "are not regions")} enabled for the account: an environment's Key is an AWS region's name, such as eu-west-1, which the account has enabled.");
    }

    // R17: each listed type offered in its region; one without NitroTPM 2.0 passes, named as a weak host (ADR-0058).
    private async Task<PreflightCheck> SizesAsync(CancellationToken cancellationToken)
    {
        var missing = new List<string>();
        var weak = new List<string>();
        foreach (var environment in catalogue.Environments)
        {
            foreach (var size in environment.Sizes)
            {
                if (await sizes.TypeAsync(environment.Key, size.Type, cancellationToken) is not { } offered)
                {
                    missing.Add($"{size.Type} in {environment.Key}");
                }
                else if (!offered.Tpm)
                {
                    weak.Add($"{size.Key} ({size.Type}) in {environment.Key}");
                }
            }
        }

        if (missing.Count > 0)
        {
            return PreflightCheck.Failed(
                Sizes,
                $"AWS doesn't offer {string.Join(", ", missing)}: list types the region offers (aws ec2 describe-instance-type-offerings --region <region>) (ADR-0034).");
        }

        return weak.Count == 0
            ? PreflightCheck.Passed(Sizes, "AWS offers every type listed in its region, each with NitroTPM.")
            : PreflightCheck.Passed(
                Sizes,
                $"AWS offers every type listed in its region. {string.Join(", ", weak)} {(weak.Count == 1 ? "has" : "have")} no NitroTPM: a harness there is a weak host, whose disk alone opens its store (ADR-0058).");
    }

    // A check given its 10 seconds; what AWS refused, or its silence, is the check's failure.
    private async Task<PreflightCheck> CheckAsync(string name, Func<CancellationToken, Task<PreflightCheck>> check, CancellationToken cancellationToken)
    {
        using var limit = new CancellationTokenSource(Limit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            return await check(linked.Token).WaitAsync(Limit, time, cancellationToken);
        }
        catch (Exception exception) when (exception is OperationCanceledException or TimeoutException && !cancellationToken.IsCancellationRequested)
        {
            return PreflightCheck.Failed(name, $"AWS did not answer within {Limit.TotalSeconds:0} seconds.");
        }
        catch (WorkFailedException exception)
        {
            return PreflightCheck.Failed(name, exception.Message);
        }
    }
}
