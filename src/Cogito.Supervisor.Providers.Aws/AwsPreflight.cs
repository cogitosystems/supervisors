namespace Cogito.Supervisor.Providers.Aws;

// The aws provider's own checks (R17, ADR-0329), beside the ones every provider shares: each reads, lists or simulates,
// changes nothing, and is given 10 seconds.
internal sealed class AwsPreflight(IAwsCloud cloud, AwsOptions options, CatalogueOptions catalogue, AwsSizes sizes, TimeProvider time)
{
    public const string Identity = "aws-identity";

    public const string Permissions = "aws-permissions";

    public const string Regions = "aws-regions";

    public const string Sizes = "aws-sizes";

    public const string Quota = "aws-quota";

    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    // The owner IAM sees for the public AMIs Debian's parameter names (R25): Debian publishes as a verified provider, so
    // ec2:Owner is the alias amazon, not its account 136693071363.
    public const string DebianOwner = "amazon";

    private const string Ec2 = "arn:{partition}:ec2:{region}:{account}:";

    private const string Instance = Ec2 + "instance/i-00000000000000000";

    private const string Vpc = Ec2 + "vpc/vpc-00000000000000000";

    private const string Subnet = Ec2 + "subnet/subnet-00000000000000000";

    private const string Gateway = Ec2 + "internet-gateway/igw-00000000000000000";

    private const string RouteTable = Ec2 + "route-table/rtb-00000000000000000";

    private const string SecurityGroup = Ec2 + "security-group/sg-00000000000000000";

    private const string Image = "arn:{partition}:ec2:{region}::image/ami-00000000000000000";

    private const string Snapshot = "arn:{partition}:ec2:{region}::snapshot/snap-00000000000000000";

    private const string Secret = "arn:{partition}:secretsmanager:{region}:{account}:secret:harness-00000000000000000000000000000000-AbCdEf";

    // What the provider does in the account (Design's policy, ADR-0050), each on an example of what it does it to: run,
    // power and terminate its instances, make its regions' networks and its images (copied from Debian's), run commands
    // on its instances, read Debian's AMI, keep its store and its harnesses' keys, pass its harnesses' role, and read EC2's
    // vCPU quotas (feature 0075). The template's policy allows them all, scoped by resource and the group's tag, so an
    // action asked of no resource looks denied: each is asked of the kind the policy names.
    public static readonly IReadOnlyList<PermissionProbe> Probes =
    [
        new("ec2:RunInstances", Instance),
        new("ec2:RunInstances", Subnet),
        new("ec2:RunInstances", SecurityGroup),
        new("ec2:RunInstances", Image, Tagged: false, Owner: DebianOwner),
        new("ec2:CreateTags", Instance),
        new("ec2:StartInstances", Instance),
        new("ec2:StopInstances", Instance),
        new("ec2:RebootInstances", Instance),
        new("ec2:TerminateInstances", Instance),
        new("ec2:GetConsoleOutput", Instance),
        new("ec2:CreateVpc", Vpc),
        new("ec2:CreateSubnet", Subnet),
        new("ec2:CreateInternetGateway", Gateway),
        new("ec2:CreateRouteTable", RouteTable),
        new("ec2:CreateSecurityGroup", SecurityGroup),
        new("ec2:AttachInternetGateway", Gateway),
        new("ec2:CreateRoute", RouteTable),
        new("ec2:AssociateRouteTable", RouteTable),
        new("ec2:ModifySubnetAttribute", Subnet),
        new("ec2:CopyImage", Image),
        new("ec2:CopyImage", Image, Tagged: false, Owner: DebianOwner),
        new("ec2:RegisterImage", Image),
        new("ec2:RegisterImage", Snapshot),
        new("ec2:DeregisterImage", Image),
        new("ec2:DeleteSnapshot", Snapshot),
        new("ec2:DescribeInstances", "*"),
        new("ec2:DescribeImages", "*"),
        new("ec2:DescribeInstanceTypes", "*"),
        new("ec2:DescribeInstanceTypeOfferings", "*"),
        new("ssm:SendCommand", Instance),
        new("ssm:SendCommand", "arn:{partition}:ssm:{region}::document/AWS-RunShellScript"),
        new("ssm:GetCommandInvocation", "*"),
        new("ssm:DescribeInstanceInformation", "*"),
        new("ssm:GetParameter", "arn:{partition}:ssm:{region}::parameter/aws/service/debian/release/13/latest/amd64"),
        new("secretsmanager:CreateSecret", Secret),
        new("secretsmanager:TagResource", Secret),
        new("secretsmanager:GetSecretValue", Secret),
        new("secretsmanager:PutSecretValue", Secret),
        new("secretsmanager:ListSecrets", "*"),
        new("secretsmanager:DescribeSecret", Secret),
        new("secretsmanager:RestoreSecret", Secret),
        new("secretsmanager:DeleteSecret", Secret),
        new("iam:PassRole", "arn:{partition}:iam::{account}:role/cogito-{group}-harness"),
        new("servicequotas:GetServiceQuota", "*", Tagged: false),
        new("servicequotas:GetAWSDefaultServiceQuota", "*", Tagged: false),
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
                PreflightCheck.Failed(Quota, notChecked),
            ];
        }

        return
        [
            identity,
            await this.CheckAsync(Permissions, this.PermissionsAsync, cancellationToken),
            await this.CheckAsync(Regions, this.RegionsAsync, cancellationToken),
            await this.CheckAsync(Sizes, this.SizesAsync, cancellationToken),
            await this.CheckAsync(Quota, this.QuotaAsync, cancellationToken),
        ];
    }

    private async Task<PreflightCheck> IdentityAsync(CancellationToken cancellationToken)
    {
        await cloud.AuthenticateAsync(cancellationToken);
        return PreflightCheck.Passed(Identity, "STS knows the supervisor's role.");
    }

    private async Task<PreflightCheck> PermissionsAsync(CancellationToken cancellationToken)
    {
        var denied = await cloud.DeniedAsync(Probes, cancellationToken);
        var names = denied.Select(probe => probe.Owner == DebianOwner ? $"{probe.Action} (from Debian's image)" : probe.Action).Distinct();
        return denied.Count == 0
            ? PreflightCheck.Passed(Permissions, $"The role may make, run commands on and remove group {options.Group}'s instances, networks and images, and keep its harnesses' keys.")
            : PreflightCheck.Failed(
                Permissions,
                $"The role's policies don't allow {string.Join(", ", names)}: give it the policy deploy/aws/supervisor.yaml gives, for group {options.Group} (ADR-0050).");
    }

    private async Task<PreflightCheck> RegionsAsync(CancellationToken cancellationToken)
    {
        var unknown = new List<string>();
        foreach (var environment in catalogue.Environments)
        {
            if (!await cloud.IsRegionAsync(environment.Region!, cancellationToken))
            {
                unknown.Add(environment.Region!);
            }
        }

        return unknown.Count == 0
            ? PreflightCheck.Passed(Regions, $"Each environment is a region enabled for the account: {string.Join(", ", catalogue.Environments.Select(environment => environment.Region!))}.")
            : PreflightCheck.Failed(
                Regions,
                $"{string.Join(", ", unknown)} {(unknown.Count == 1 ? "is not a region" : "are not regions")} enabled for the account: an environment's Region is an AWS region's name, such as eu-west-1, which the account has enabled.");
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
                if (await sizes.TypeAsync(environment.Region!, size.Type, cancellationToken) is not { } offered)
                {
                    missing.Add($"{size.Type} in {environment.Region!}");
                }
                else if (!offered.Tpm)
                {
                    weak.Add($"{size.Key} ({size.Type}) in {environment.Region!}");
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

    // Feature 0075 R1: room under the account's on-demand vCPU quotas for one more instance of each listed type, each alone.
    // A type the region doesn't offer is aws-sizes'; one in no group, or whose quota Service Quotas doesn't hold, passes,
    // named as not checked (ADR-0088).
    private async Task<PreflightCheck> QuotaAsync(CancellationToken cancellationToken)
    {
        var noRoom = new List<string>();
        var notChecked = new List<string>();
        foreach (var environment in catalogue.Environments)
        {
            var region = environment.Region!;
            IReadOnlyList<RunningInstance>? running = null;
            var limits = new Dictionary<string, double?>(StringComparer.Ordinal);
            foreach (var size in environment.Sizes)
            {
                if (await sizes.TypeAsync(region, size.Type, cancellationToken) is not { } offered)
                {
                    continue;
                }

                if (AwsQuotas.Of(offered.Type.Type) is not { } group)
                {
                    notChecked.Add($"{size.Type} in {region}");
                    continue;
                }

                if (!limits.TryGetValue(group.Code, out var limit))
                {
                    limit = await cloud.QuotaAsync(region, group.Code, cancellationToken);
                    limits[group.Code] = limit;
                }

                if (limit is not { } value)
                {
                    notChecked.Add($"{size.Type} in {region}");
                    continue;
                }

                running ??= await cloud.RunningAsync(region, cancellationToken);
                var used = 0;
                foreach (var instance in running.Where(instance => AwsQuotas.Of(instance.Type) == group))
                {
                    used += (await sizes.TypeAsync(region, instance.Type, cancellationToken))?.Type.Specification.Vcpu ?? instance.Vcpu;
                }

                var vcpu = offered.Type.Specification.Vcpu;
                var whole = (long)Math.Floor(value);
                if (whole - used < vcpu)
                {
                    noRoom.Add($"{size.Type} in {region} ({vcpu} vCPUs; {group.Code}: {used} of {whole} used)");
                }
            }
        }

        if (noRoom.Count > 0)
        {
            return PreflightCheck.Failed(
                Quota,
                $"The account's vCPU quotas leave no room for {string.Join(", ", noRoom)}: ask AWS for more (aws service-quotas request-service-quota-increase --service-code ec2 --quota-code <code> --desired-value <vCPUs> --region <region>), as deploy/aws/README.md says.");
        }

        var passed = "The account's vCPU quotas leave room for one more instance of every type listed.";
        return notChecked.Count == 0
            ? PreflightCheck.Passed(Quota, passed)
            : PreflightCheck.Passed(
                Quota,
                $"{passed} {string.Join(", ", notChecked)} {(notChecked.Count == 1 ? "is" : "are")} in no quota the supervisor knows, and not checked.");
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
