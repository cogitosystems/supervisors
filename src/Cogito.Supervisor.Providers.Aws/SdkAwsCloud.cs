using System.Collections.Concurrent;
using System.Text;
using Amazon;
using Amazon.EC2;
using Amazon.EC2.Model;
using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;
using Amazon.Runtime;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;
using Amazon.SecurityToken;
using Amazon.SecurityToken.Model;
using Amazon.ServiceQuotas;
using Amazon.ServiceQuotas.Model;
using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;
using Microsoft.Extensions.Logging;
using Ec2Filter = Amazon.EC2.Model.Filter;
using ResourceType = Amazon.EC2.ResourceType;
using Ec2Tag = Amazon.EC2.Model.Tag;
using SecretTag = Amazon.SecretsManager.Model.Tag;
using SsmInstanceInformationFilter = Amazon.SimpleSystemsManagement.Model.InstanceInformationStringFilter;

namespace Cogito.Supervisor.Providers.Aws;

// IAwsCloud over the AWS SDK, as its default credentials: the task role in ECS (ADR-0050). EC2, SSM and Service Quotas
// clients per region, Secrets Manager in the store's region, STS and IAM global. What AWS refuses is a WorkFailedException
// carrying AWS's error code and message, which never carry a secret's value. Built here and proven by Procedure A (feature
// 0010 session 3).
internal sealed class SdkAwsCloud(AwsOptions options, string keysRegion, ILogger<SdkAwsCloud> logger) : IAwsCloud
{
    // How long a state change is waited for, and how often it is asked; how often a command is asked after.
    public static readonly TimeSpan StateTimeout = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan StatePoll = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan CommandPoll = TimeSpan.FromSeconds(2);

    // Debian's public parameters naming its current AMIs (ADR-0057).
    public static string DebianParameter(string arch) => $"/aws/service/debian/release/13/latest/{arch}";

    // R6: the region's network's address space, its subnet's, and its security group's name.
    public const string VpcCidr = "10.0.0.0/16";

    public const string SubnetCidr = "10.0.0.0/20";

    public const string SecurityGroupName = "cogito-harnesses";

    public const string NetworkTag = "cogito-network";

    public const string SourceImageTag = "cogito-source-image";

    // R5: the root volume.
    public const int RootVolumeGib = 64;

    private static readonly string[] Live = ["pending", "running", "stopping", "stopped", "shutting-down"];

    private readonly ConcurrentDictionary<string, AmazonEC2Client> ec2 = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, AmazonSimpleSystemsManagementClient> ssm = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, AmazonServiceQuotasClient> serviceQuotas = new(StringComparer.Ordinal);
    private readonly Lazy<AmazonSecretsManagerClient> secrets = new(() => new AmazonSecretsManagerClient(RegionEndpoint.GetBySystemName(keysRegion)));
    private readonly Lazy<AmazonSecurityTokenServiceClient> sts = new(() => new AmazonSecurityTokenServiceClient(RegionEndpoint.GetBySystemName(keysRegion)));
    private readonly Lazy<AmazonIdentityManagementServiceClient> iam = new(() => new AmazonIdentityManagementServiceClient());

    public Task AuthenticateAsync(CancellationToken ct) =>
        AskAsync("say who the supervisor is", async () => await this.sts.Value.GetCallerIdentityAsync(new GetCallerIdentityRequest(), ct));

    public Task<string> AccountAsync(CancellationToken ct) =>
        AskAsync("say which account the supervisor is in", async () => (await this.sts.Value.GetCallerIdentityAsync(new GetCallerIdentityRequest(), ct)).Account);

    // R3: the region's offerings, then their types, 100 at a time; none when the region can't be asked.
    public async Task<IReadOnlyList<AwsType>> TypesAsync(string region, CancellationToken ct)
    {
        var client = this.Ec2(region);
        var offered = new List<string>();
        try
        {
            string? next = null;
            do
            {
                var page = await client.DescribeInstanceTypeOfferingsAsync(
                    new DescribeInstanceTypeOfferingsRequest { LocationType = LocationType.Region, NextToken = next }, ct);
                offered.AddRange((page.InstanceTypeOfferings ?? []).Select(offering => offering.InstanceType.Value));
                next = page.NextToken;
            }
            while (!string.IsNullOrEmpty(next));
        }
        catch (Exception exception) when (exception is AmazonServiceException or AmazonClientException or HttpRequestException)
        {
            logger.LogWarning("AWS lists no instance types in {Region} ({Message}): a region AWS doesn't know, or the account hasn't enabled, offers none.", region, exception.Message);
            return [];
        }

        var types = new List<AwsType>();
        foreach (var chunk in offered.Distinct(StringComparer.Ordinal).Chunk(100))
        {
            string? next = null;
            do
            {
                var page = await AskAsync($"describe instance types in {region}", () => client.DescribeInstanceTypesAsync(
                    new DescribeInstanceTypesRequest { InstanceTypes = [.. chunk], NextToken = next }, ct));
                types.AddRange((page.InstanceTypes ?? []).Select(TypeOf).OfType<AwsType>());
                next = page.NextToken;
            }
            while (!string.IsNullOrEmpty(next));
        }

        return [.. types.OrderBy(type => type.Type.Type, StringComparer.Ordinal)];
    }

    public async Task<bool> IsRegionAsync(string region, CancellationToken ct)
    {
        var regions = await AskAsync("list the account's regions", () => this.Ec2(keysRegion).DescribeRegionsAsync(new DescribeRegionsRequest { AllRegions = false }, ct));
        return (regions.Regions ?? []).Any(enabled => enabled.RegionName == region);
    }

    // Feature 0061 R11: by the group's and the machine's tags, else by the name alone, for the provider to refuse.
    public async Task<MachineInstance?> FindAsync(string region, string machine, CancellationToken ct)
    {
        var tagged = await this.InstancesAsync(region, [Tagged(AwsProvider.GroupTag, options.Group), Tagged(AwsProvider.MachineTag, machine)], ct);
        if (tagged.FirstOrDefault() is { } found)
        {
            return found;
        }

        return (await this.InstancesAsync(region, [Tagged("Name", AwsProvider.NameOf(machine))], ct)).FirstOrDefault();
    }

    // R6: each part found by its tags, and made or completed when missing; never deleted.
    public Task<HarnessNetwork> EnsureNetworkAsync(string region, CancellationToken ct) =>
        AskAsync($"keep group {options.Group}'s network in {region}", async () =>
        {
            var client = this.Ec2(region);
            var made = false;
            List<Ec2Filter> ours() => [Tagged(AwsProvider.GroupTag, options.Group), Tagged(NetworkTag, region)];
            var name = $"cogito-{options.Group}-{region}";

            var vpc = (await client.DescribeVpcsAsync(new DescribeVpcsRequest { Filters = ours() }, ct)).Vpcs?.FirstOrDefault()?.VpcId;
            if (vpc is null)
            {
                vpc = (await client.CreateVpcAsync(new CreateVpcRequest { CidrBlock = VpcCidr, TagSpecifications = [this.Tags(ResourceType.Vpc, name, region)] }, ct)).Vpc.VpcId;
                made = true;
            }

            var gateway = (await client.DescribeInternetGatewaysAsync(new DescribeInternetGatewaysRequest { Filters = ours() }, ct)).InternetGateways?.FirstOrDefault();
            if (gateway is null)
            {
                gateway = (await client.CreateInternetGatewayAsync(
                    new CreateInternetGatewayRequest { TagSpecifications = [this.Tags(ResourceType.InternetGateway, name, region)] }, ct)).InternetGateway;
                made = true;
            }

            if (!(gateway.Attachments ?? []).Any(attachment => attachment.VpcId == vpc))
            {
                await client.AttachInternetGatewayAsync(new AttachInternetGatewayRequest { InternetGatewayId = gateway.InternetGatewayId, VpcId = vpc }, ct);
                made = true;
            }

            var table = (await client.DescribeRouteTablesAsync(new DescribeRouteTablesRequest { Filters = ours() }, ct)).RouteTables?.FirstOrDefault();
            if (table is null)
            {
                table = (await client.CreateRouteTableAsync(
                    new CreateRouteTableRequest { VpcId = vpc, TagSpecifications = [this.Tags(ResourceType.RouteTable, name, region)] }, ct)).RouteTable;
                made = true;
            }

            if (!(table.Routes ?? []).Any(route => route.DestinationCidrBlock == "0.0.0.0/0" && route.GatewayId == gateway.InternetGatewayId))
            {
                await client.CreateRouteAsync(
                    new CreateRouteRequest { RouteTableId = table.RouteTableId, DestinationCidrBlock = "0.0.0.0/0", GatewayId = gateway.InternetGatewayId }, ct);
                made = true;
            }

            var subnet = (await client.DescribeSubnetsAsync(new DescribeSubnetsRequest { Filters = ours() }, ct)).Subnets?.FirstOrDefault()?.SubnetId;
            if (subnet is null)
            {
                var zones = await client.DescribeAvailabilityZonesAsync(
                    new DescribeAvailabilityZonesRequest { Filters = [new Ec2Filter { Name = "state", Values = ["available"] }, new Ec2Filter { Name = "zone-type", Values = ["availability-zone"] }] }, ct);
                var zone = (zones.AvailabilityZones ?? []).Select(zone => zone.ZoneName).Order(StringComparer.Ordinal).FirstOrDefault()
                    ?? throw new WorkFailedException($"{region} has no availability zone available: nothing was made.");
                subnet = (await client.CreateSubnetAsync(
                    new CreateSubnetRequest { VpcId = vpc, CidrBlock = SubnetCidr, AvailabilityZone = zone, TagSpecifications = [this.Tags(ResourceType.Subnet, name, region)] }, ct)).Subnet.SubnetId;
                made = true;
            }

            if (!(table.Associations ?? []).Any(association => association.SubnetId == subnet))
            {
                await client.AssociateRouteTableAsync(new AssociateRouteTableRequest { RouteTableId = table.RouteTableId, SubnetId = subnet }, ct);
                made = true;
            }

            var group = (await client.DescribeSecurityGroupsAsync(
                new DescribeSecurityGroupsRequest { Filters = [.. ours(), new Ec2Filter { Name = "vpc-id", Values = [vpc] }] }, ct)).SecurityGroups?.FirstOrDefault()?.GroupId;
            if (group is null)
            {
                // a new security group admits nothing inbound, and lets everything out: the agent and the gateway reach out
                group = (await client.CreateSecurityGroupAsync(
                    new CreateSecurityGroupRequest
                    {
                        GroupName = SecurityGroupName,
                        Description = "Cogito harnesses: no inbound rule (ADR-0051)",
                        VpcId = vpc,
                        TagSpecifications = [this.Tags(ResourceType.SecurityGroup, SecurityGroupName, region)],
                    },
                    ct)).GroupId;
                made = true;
            }

            return new HarnessNetwork(subnet, group, made);
        });

    // R5: one instance, its root volume gp3, encrypted, deleted with it; IMDSv2 alone, one hop; no key pair; a public IPv4.
    // Named machine-<id> and tagged cogito-machine=<id> (feature 0061 R11), its volume and interface too.
    public Task<MachineInstance> RunAsync(InstanceRequest request, CancellationToken ct) =>
        AskAsync($"run machine {request.Machine}'s instance in {request.Region}", async () =>
        {
            var client = this.Ec2(request.Region);
            var image = (await client.DescribeImagesAsync(new DescribeImagesRequest { ImageIds = [request.ImageId] }, ct)).Images?.FirstOrDefault()
                ?? throw new WorkFailedException($"The image {request.ImageId} is not in {request.Region}: nothing was run.");
            var tags = new List<Ec2Tag>
            {
                new() { Key = "Name", Value = AwsProvider.NameOf(request.Machine) },
                new() { Key = AwsProvider.GroupTag, Value = options.Group },
                new() { Key = AwsProvider.MachineTag, Value = request.Machine },
                new() { Key = AwsProvider.EnvironmentTag, Value = request.Region },
            };

            var run = await client.RunInstancesAsync(
                new RunInstancesRequest
                {
                    ImageId = request.ImageId,
                    InstanceType = InstanceType.FindValue(request.Type),
                    MinCount = 1,
                    MaxCount = 1,
                    UserData = Convert.ToBase64String(Encoding.UTF8.GetBytes(request.UserData)),
                    IamInstanceProfile = new IamInstanceProfileSpecification { Name = options.InstanceProfile },
                    MetadataOptions = new InstanceMetadataOptionsRequest
                    {
                        HttpEndpoint = InstanceMetadataEndpointState.Enabled,
                        HttpTokens = HttpTokensState.Required,
                        HttpPutResponseHopLimit = 1,
                    },
                    NetworkInterfaces =
                    [
                        new InstanceNetworkInterfaceSpecification
                        {
                            DeviceIndex = 0,
                            SubnetId = request.Network.SubnetId,
                            Groups = [request.Network.SecurityGroupId],
                            AssociatePublicIpAddress = true,
                            DeleteOnTermination = true,
                        },
                    ],
                    BlockDeviceMappings =
                    [
                        new BlockDeviceMapping
                        {
                            DeviceName = image.RootDeviceName,
                            Ebs = new EbsBlockDevice { VolumeSize = RootVolumeGib, VolumeType = VolumeType.Gp3, Encrypted = true, DeleteOnTermination = true },
                        },
                    ],
                    TagSpecifications =
                    [
                        new TagSpecification { ResourceType = ResourceType.Instance, Tags = tags },
                        new TagSpecification { ResourceType = ResourceType.Volume, Tags = tags },
                        new TagSpecification { ResourceType = ResourceType.NetworkInterface, Tags = tags },
                    ],
                },
                ct);
            return InstanceOf(request.Region, run.Reservation.Instances.Single());
        });

    // R13: stopping waited out, then started, then running waited for.
    public Task StartAsync(MachineInstance instance, CancellationToken ct) =>
        AskAsync($"start {AwsProvider.NameOf(instance)} ({instance.Id})", async () =>
        {
            await this.WaitAsync(instance, state => state != InstanceState.Stopping && state != InstanceState.Pending, ct);
            await this.Ec2(instance.Region).StartInstancesAsync(new StartInstancesRequest { InstanceIds = [instance.Id] }, ct);
            await this.WaitAsync(instance, state => state == InstanceState.Running, ct);
            return 0;
        });

    public Task StopAsync(MachineInstance instance, CancellationToken ct) =>
        AskAsync($"stop {AwsProvider.NameOf(instance)} ({instance.Id})", async () =>
        {
            await this.Ec2(instance.Region).StopInstancesAsync(new StopInstancesRequest { InstanceIds = [instance.Id] }, ct);
            await this.WaitAsync(instance, state => state == InstanceState.Stopped, ct);
            return 0;
        });

    public Task RebootAsync(MachineInstance instance, CancellationToken ct) =>
        AskAsync($"reboot {AwsProvider.NameOf(instance)} ({instance.Id})", async () =>
            await this.Ec2(instance.Region).RebootInstancesAsync(new RebootInstancesRequest { InstanceIds = [instance.Id] }, ct));

    // The latest output, which only a Nitro instance offers: on any other, what EC2 kept at its last boot.
    public Task<string> ConsoleOutputAsync(MachineInstance instance, CancellationToken ct) =>
        AskAsync($"read {AwsProvider.NameOf(instance)}'s console output ({instance.Id})", async () =>
        {
            var ec2 = this.Ec2(instance.Region);
            GetConsoleOutputResponse response;
            try
            {
                response = await ec2.GetConsoleOutputAsync(new GetConsoleOutputRequest { InstanceId = instance.Id, Latest = true }, ct);
            }
            catch (AmazonEC2Exception exception) when (exception.ErrorCode == "UnsupportedOperation")
            {
                response = await ec2.GetConsoleOutputAsync(new GetConsoleOutputRequest { InstanceId = instance.Id }, ct);
            }

            return string.IsNullOrEmpty(response.Output) ? string.Empty : Encoding.UTF8.GetString(Convert.FromBase64String(response.Output));
        });

    public Task TerminateAsync(MachineInstance instance, CancellationToken ct) =>
        AskAsync($"terminate {AwsProvider.NameOf(instance)} ({instance.Id})", async () =>
        {
            try
            {
                await this.Ec2(instance.Region).TerminateInstancesAsync(new TerminateInstancesRequest { InstanceIds = [instance.Id] }, ct);
            }
            catch (AmazonEC2Exception exception) when (exception.ErrorCode == "InvalidInstanceID.NotFound")
            {
                return 0;
            }

            await this.WaitAsync(instance, state => state == InstanceState.Other, ct);
            return 0;
        });

    public Task<bool> AgentOnlineAsync(MachineInstance instance, DateTimeOffset? since, CancellationToken ct) =>
        AskAsync($"ask whether {AwsProvider.NameOf(instance)}'s SSM Agent is online", async () =>
        {
            var information = await this.Ssm(instance.Region).DescribeInstanceInformationAsync(
                new DescribeInstanceInformationRequest { Filters = [new SsmInstanceInformationFilter { Key = "InstanceIds", Values = [instance.Id] }] }, ct);
            return (information.InstanceInformationList ?? []).FirstOrDefault() is { } agent
                && agent.PingStatus == PingStatus.Online
                && (since is null || (agent.LastPingDateTime is { } pinged && new DateTimeOffset(DateTime.SpecifyKind(pinged, DateTimeKind.Utc)) >= since));
        });

    // R7: AWS-RunShellScript, one line per element of commands, wrapped to keep the end of its output and its own time
    // (feature 0087, ADR-0094, SsmCommand), its execution timed out by SSM a margin later; then the invocation asked every
    // 2 seconds until it ends.
    public Task<RunResult> SendAsync(MachineInstance instance, string commands, TimeSpan timeout, CancellationToken ct) =>
        AskAsync($"run a command on {AwsProvider.NameOf(instance)} ({instance.Id})", async () =>
        {
            var client = this.Ssm(instance.Region);
            var sent = await client.SendCommandAsync(
                new SendCommandRequest
                {
                    DocumentName = "AWS-RunShellScript",
                    InstanceIds = [instance.Id],
                    Parameters = new Dictionary<string, List<string>>
                    {
                        ["commands"] = [.. SsmCommand.Wrap(commands, timeout).Split('\n')],
                        ["executionTimeout"] = [((int)Math.Ceiling((timeout + SsmCommand.Margin).TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture)],
                    },
                    TimeoutSeconds = 120,
                },
                ct);
            var id = sent.Command.CommandId;
            logger.LogDebug("Sent command {CommandId} to {Instance} ({InstanceId}).", id, AwsProvider.NameOf(instance), instance.Id);

            var deadline = DateTimeOffset.UtcNow + timeout + SsmCommand.Margin + TimeSpan.FromMinutes(3);
            while (true)
            {
                await Task.Delay(CommandPoll, ct);
                GetCommandInvocationResponse invocation;
                try
                {
                    invocation = await client.GetCommandInvocationAsync(new GetCommandInvocationRequest { CommandId = id, InstanceId = instance.Id }, ct);
                }
                catch (InvocationDoesNotExistException) when (DateTimeOffset.UtcNow < deadline)
                {
                    continue;
                }

                var status = invocation.Status;
                if (status == CommandInvocationStatus.Pending || status == CommandInvocationStatus.InProgress || status == CommandInvocationStatus.Delayed || status == CommandInvocationStatus.Cancelling)
                {
                    if (DateTimeOffset.UtcNow >= deadline)
                    {
                        return new RunResult(-1, string.Empty, TimedOut: true);
                    }

                    continue;
                }

                var (written, cut, timedOut) = SsmCommand.Unwrap(invocation.StandardOutputContent ?? string.Empty);
                var output = string.Join('\n', new[] { written, invocation.StandardErrorContent }.Where(text => !string.IsNullOrEmpty(text)));
                logger.LogDebug("Command {CommandId} on {InstanceId} ended {Status}, exit code {ExitCode}.", id, instance.Id, status.Value, invocation.ResponseCode);
                if (status == CommandInvocationStatus.TimedOut || timedOut)
                {
                    return new RunResult(invocation.ResponseCode ?? -1, output, TimedOut: true, cut);
                }

                if (invocation.ResponseCode is not { } code || code < 0)
                {
                    throw new WorkFailedException(
                        $"SSM didn't run command {id} on {AwsProvider.NameOf(instance)} ({instance.Id}): {status.Value} ({invocation.StatusDetails}).");
                }

                return new RunResult(code, output, TimedOut: false, cut);
            }
        });

    // R17: the role the task's session is, simulated over each probe on its resource, in the context the provider acts
    // in, so that the policy's conditions on the group's tag and on Debian's ownership are met as they are when it acts.
    public Task<IReadOnlyList<PermissionProbe>> DeniedAsync(IReadOnlyList<PermissionProbe> probes, CancellationToken ct) =>
        AskAsync("simulate the role's policies", async () =>
        {
            var caller = await this.sts.Value.GetCallerIdentityAsync(new GetCallerIdentityRequest(), ct);
            var role = RoleOf(caller.Arn);
            var arn = caller.Arn.Split(':', 6);
            var denied = new List<PermissionProbe>();
            foreach (var asked in probes.GroupBy(probe => (probe.Resource, probe.Tagged, probe.Owner)))
            {
                var resource = asked.Key.Resource
                    .Replace("{partition}", arn[1], StringComparison.Ordinal)
                    .Replace("{account}", arn[4], StringComparison.Ordinal)
                    .Replace("{region}", keysRegion, StringComparison.Ordinal)
                    .Replace("{group}", options.Group, StringComparison.Ordinal);
                var context = new List<(string Key, string Value)>
                {
                    ("ec2:CreateAction", "RunInstances"),
                    ("iam:PassedToService", "ec2.amazonaws.com"),
                };
                if (asked.Key.Tagged)
                {
                    context.Add(($"aws:RequestTag/{AwsProvider.GroupTag}", options.Group));
                    context.Add(($"ec2:ResourceTag/{AwsProvider.GroupTag}", options.Group));
                    context.Add(($"ssm:resourceTag/{AwsProvider.GroupTag}", options.Group));
                }

                if (asked.Key.Owner is { } owner)
                {
                    context.Add(("ec2:Owner", owner));
                }

                var refused = new HashSet<string>(StringComparer.Ordinal);
                string? marker = null;
                do
                {
                    var page = await this.iam.Value.SimulatePrincipalPolicyAsync(
                        new SimulatePrincipalPolicyRequest
                        {
                            PolicySourceArn = role,
                            ActionNames = [.. asked.Select(probe => probe.Action).Distinct()],
                            ResourceArns = resource == "*" ? null : [resource],
                            ContextEntries = [.. context.Select(entry => new ContextEntry { ContextKeyName = entry.Key, ContextKeyType = ContextKeyTypeEnum.String, ContextKeyValues = [entry.Value] })],
                            Marker = marker,
                        },
                        ct);
                    refused.UnionWith((page.EvaluationResults ?? []).Where(result => result.EvalDecision != PolicyEvaluationDecisionType.Allowed).Select(result => result.EvalActionName));
                    marker = page.IsTruncated == true ? page.Marker : null;
                }
                while (marker is not null);

                denied.AddRange(asked.Where(probe => refused.Contains(probe.Action)));
            }

            return (IReadOnlyList<PermissionProbe>)[.. probes.Where(denied.Contains)];
        });

    // Feature 0075 R2: the account's value, or AWS's default where Service Quotas holds none of the account's.
    public Task<double?> QuotaAsync(string region, string code, CancellationToken ct) =>
        AskAsync($"read EC2's quota {code} in {region}", async () =>
        {
            var client = this.ServiceQuotas(region);
            try
            {
                var applied = await client.GetServiceQuotaAsync(new GetServiceQuotaRequest { ServiceCode = "ec2", QuotaCode = code }, ct);
                return (double?)applied.Quota?.Value;
            }
            catch (NoSuchResourceException)
            {
            }

            try
            {
                var standing = await client.GetAWSDefaultServiceQuotaAsync(new GetAWSDefaultServiceQuotaRequest { ServiceCode = "ec2", QuotaCode = code }, ct);
                return (double?)standing.Quota?.Value;
            }
            catch (NoSuchResourceException)
            {
                return null;
            }
        });

    // Feature 0075 R1: every owner's, as the quota is the account's; spot instances count against quotas of their own.
    public Task<IReadOnlyList<RunningInstance>> RunningAsync(string region, CancellationToken ct) =>
        AskAsync($"list the instances running in {region}", async () =>
        {
            var running = new List<RunningInstance>();
            string? next = null;
            do
            {
                var page = await this.Ec2(region).DescribeInstancesAsync(
                    new DescribeInstancesRequest { Filters = [new Ec2Filter { Name = "instance-state-name", Values = ["pending", "running"] }], NextToken = next }, ct);
                running.AddRange((page.Reservations ?? [])
                    .SelectMany(reservation => reservation.Instances ?? [])
                    .Where(instance => instance.InstanceLifecycle != InstanceLifecycleType.Spot)
                    .Select(instance => new RunningInstance(
                        instance.InstanceType?.Value ?? string.Empty,
                        (instance.CpuOptions?.CoreCount ?? 0) * (instance.CpuOptions?.ThreadsPerCore ?? 1))));
                next = page.NextToken;
            }
            while (!string.IsNullOrEmpty(next));

            return (IReadOnlyList<RunningInstance>)running;
        });

    public Task<SourceImage> DebianImageAsync(string region, string arch, CancellationToken ct) =>
        AskAsync($"find Debian 13's {arch} AMI in {region}", async () =>
        {
            var parameter = await this.Ssm(region).GetParameterAsync(new GetParameterRequest { Name = DebianParameter(arch) }, ct);
            var id = parameter.Parameter.Value;
            var image = (await this.Ec2(region).DescribeImagesAsync(new DescribeImagesRequest { ImageIds = [id] }, ct)).Images?.FirstOrDefault()
                ?? throw new WorkFailedException($"Debian's parameter {DebianParameter(arch)} names {id}, which is not an image in {region}.");
            return new SourceImage(id, arch, image.TpmSupport == TpmSupportValues.V20);
        });

    public async Task<GroupImage?> FindImageAsync(string region, string name, CancellationToken ct) =>
        (await this.ImagesAsync(region, [new Ec2Filter { Name = "name", Values = [name] }], ct)).FirstOrDefault();

    public Task<IReadOnlyList<GroupImage>> GroupImagesAsync(string region, CancellationToken ct) => this.ImagesAsync(region, [], ct);

    public Task<GroupImage> CopyImageAsync(string region, SourceImage source, string name, CancellationToken ct) =>
        AskAsync($"copy {source.ImageId} in {region}", async () =>
        {
            try
            {
                var copy = await this.Ec2(region).CopyImageAsync(
                    new CopyImageRequest
                    {
                        Name = name,
                        SourceImageId = source.ImageId,
                        SourceRegion = region,
                        TagSpecifications = [this.ImageTags(ResourceType.Image, source), this.ImageTags(ResourceType.Snapshot, source)],
                    },
                    ct);
                return new GroupImage(region, copy.ImageId, name, source.ImageId, null, ImageState.Pending);
            }
            catch (AmazonEC2Exception exception) when (exception.ErrorCode == "InvalidAMIName.Duplicate")
            {
                return await this.FindImageAsync(region, name, ct)
                    ?? throw new WorkFailedException($"An image named {name} is in {region}, but not group {options.Group}'s: nothing was made.");
            }
        });

    public Task<GroupImage> RegisterTpmImageAsync(string region, GroupImage copy, SourceImage source, string name, CancellationToken ct) =>
        AskAsync($"register {name} in {region}", async () =>
        {
            var client = this.Ec2(region);
            var described = (await client.DescribeImagesAsync(new DescribeImagesRequest { ImageIds = [copy.ImageId] }, ct)).Images?.FirstOrDefault()
                ?? throw new WorkFailedException($"The copy {copy.ImageId} of {source.ImageId} is not in {region}: the next attempt copies it again.");
            var root = (described.BlockDeviceMappings ?? []).FirstOrDefault(mapping => mapping.DeviceName == described.RootDeviceName)?.Ebs?.SnapshotId
                ?? throw new WorkFailedException($"The copy {copy.ImageId} of {source.ImageId} has no root snapshot.");
            try
            {
                var registered = await client.RegisterImageAsync(
                    new RegisterImageRequest
                    {
                        Name = name,
                        Description = $"Debian 13 ({source.ImageId}) with UEFI and NitroTPM 2.0, for group {options.Group}'s harnesses (ADR-0058)",
                        Architecture = described.Architecture,
                        RootDeviceName = described.RootDeviceName,
                        VirtualizationType = "hvm",
                        EnaSupport = true,
                        BootMode = BootModeValues.Uefi,
                        TpmSupport = TpmSupportValues.V20,
                        ImdsSupport = ImdsSupportValues.V20,
                        BlockDeviceMappings =
                        [
                            new BlockDeviceMapping
                            {
                                DeviceName = described.RootDeviceName,
                                Ebs = new EbsBlockDevice { SnapshotId = root, VolumeType = VolumeType.Gp3, DeleteOnTermination = true },
                            },
                        ],
                        TagSpecifications = [this.ImageTags(ResourceType.Image, source)],
                    },
                    ct);
                return new GroupImage(region, registered.ImageId, name, source.ImageId, root, ImageState.Pending);
            }
            catch (AmazonEC2Exception exception) when (exception.ErrorCode == "InvalidAMIName.Duplicate")
            {
                return await this.FindImageAsync(region, name, ct)
                    ?? throw new WorkFailedException($"An image named {name} is in {region}, but not group {options.Group}'s: nothing was made.");
            }
        });

    public Task<ImageState> ImageStateAsync(string region, string imageId, CancellationToken ct) =>
        AskAsync($"read the image {imageId} in {region}", async () =>
        {
            var image = (await this.Ec2(region).DescribeImagesAsync(new DescribeImagesRequest { ImageIds = [imageId] }, ct)).Images?.FirstOrDefault();
            return image is null ? ImageState.Failed : StateOf(image.State);
        });

    public async Task<bool> ImageInUseAsync(string region, string imageId, CancellationToken ct) =>
        (await this.InstancesAsync(region, [new Ec2Filter { Name = "image-id", Values = [imageId] }], ct)).Count > 0;

    public Task DeregisterImageAsync(GroupImage image, bool deleteSnapshot, CancellationToken ct) =>
        AskAsync($"deregister {image.Name} ({image.ImageId}) in {image.Region}", async () =>
        {
            var client = this.Ec2(image.Region);
            try
            {
                await client.DeregisterImageAsync(new DeregisterImageRequest { ImageId = image.ImageId }, ct);
            }
            catch (AmazonEC2Exception exception) when (exception.ErrorCode is "InvalidAMIID.NotFound" or "InvalidAMIID.Unavailable")
            {
                // gone already
            }

            if (deleteSnapshot && image.SnapshotId is { } snapshot)
            {
                try
                {
                    await client.DeleteSnapshotAsync(new DeleteSnapshotRequest { SnapshotId = snapshot }, ct);
                }
                catch (AmazonEC2Exception exception) when (exception.ErrorCode == "InvalidSnapshot.NotFound")
                {
                    // gone already
                }
            }

            return 0;
        });

    public Task<SecretState> SecretAsync(string name, CancellationToken ct) =>
        AskAsync($"read the secret {name}'s state", async () =>
        {
            try
            {
                var secret = await this.secrets.Value.DescribeSecretAsync(new DescribeSecretRequest { SecretId = name }, ct);
                return secret.DeletedDate is null ? SecretState.Present : SecretState.ScheduledForDeletion;
            }
            catch (Amazon.SecretsManager.Model.ResourceNotFoundException)
            {
                return SecretState.Missing;
            }
        });

    public Task CreateSecretAsync(string name, string value, IReadOnlyDictionary<string, string> tags, CancellationToken ct) =>
        AskAsync($"make the secret {name}", async () =>
            await this.secrets.Value.CreateSecretAsync(
                new CreateSecretRequest { Name = name, SecretString = value, Tags = [.. tags.Select(tag => new SecretTag { Key = tag.Key, Value = tag.Value })] }, ct));

    public Task<string> ReadSecretAsync(string name, CancellationToken ct) =>
        AskAsync($"read the secret {name}", async () =>
            (await this.secrets.Value.GetSecretValueAsync(new GetSecretValueRequest { SecretId = name }, ct)).SecretString);

    public Task RestoreSecretAsync(string name, CancellationToken ct) =>
        AskAsync($"restore the secret {name}", async () => await this.secrets.Value.RestoreSecretAsync(new RestoreSecretRequest { SecretId = name }, ct));

    public async Task<bool> DeleteSecretAsync(string name, CancellationToken ct)
    {
        if (await this.SecretAsync(name, ct) != SecretState.Present)
        {
            return false;
        }

        await AskAsync($"delete the secret {name}", async () =>
            await this.secrets.Value.DeleteSecretAsync(new DeleteSecretRequest { SecretId = name, RecoveryWindowInDays = 30 }, ct));
        return true;
    }

    // An assumed role's session (arn:aws:sts::<account>:assumed-role/<role>/<session>) as its role's ARN; a user or role as it
    // is. The template's role has no path.
    public static string RoleOf(string arn)
    {
        var parts = arn.Split(':', 6);
        if (parts.Length == 6 && parts[2] == "sts" && parts[5].StartsWith("assumed-role/", StringComparison.Ordinal))
        {
            var role = parts[5].Split('/')[1];
            return $"arn:{parts[1]}:iam::{parts[4]}:role/{role}";
        }

        return arn;
    }

    private static Ec2Filter Tagged(string key, string value) => new() { Name = $"tag:{key}", Values = [value] };

    private TagSpecification Tags(ResourceType type, string name, string region) =>
        new()
        {
            ResourceType = type,
            Tags =
            [
                new() { Key = "Name", Value = name },
                new() { Key = AwsProvider.GroupTag, Value = options.Group },
                new() { Key = NetworkTag, Value = region },
            ],
        };

    private TagSpecification ImageTags(ResourceType type, SourceImage source) =>
        new()
        {
            ResourceType = type,
            Tags =
            [
                new() { Key = AwsProvider.GroupTag, Value = options.Group },
                new() { Key = SourceImageTag, Value = source.ImageId },
            ],
        };

    private AmazonEC2Client Ec2(string region) => this.ec2.GetOrAdd(region, name => new AmazonEC2Client(RegionEndpoint.GetBySystemName(name)));

    private AmazonServiceQuotasClient ServiceQuotas(string region) =>
        this.serviceQuotas.GetOrAdd(region, name => new AmazonServiceQuotasClient(RegionEndpoint.GetBySystemName(name)));

    private AmazonSimpleSystemsManagementClient Ssm(string region) =>
        this.ssm.GetOrAdd(region, name => new AmazonSimpleSystemsManagementClient(RegionEndpoint.GetBySystemName(name)));

    // The region's instances matching filters, not terminated.
    private Task<IReadOnlyList<MachineInstance>> InstancesAsync(string region, IReadOnlyList<Ec2Filter> filters, CancellationToken ct) =>
        AskAsync($"list instances in {region}", async () =>
        {
            var instances = new List<MachineInstance>();
            string? next = null;
            do
            {
                var page = await this.Ec2(region).DescribeInstancesAsync(
                    new DescribeInstancesRequest { Filters = [.. filters, new Ec2Filter { Name = "instance-state-name", Values = [.. Live] }], NextToken = next }, ct);
                instances.AddRange((page.Reservations ?? []).SelectMany(reservation => reservation.Instances ?? []).Select(instance => InstanceOf(region, instance)));
                next = page.NextToken;
            }
            while (!string.IsNullOrEmpty(next));

            return (IReadOnlyList<MachineInstance>)instances;
        });

    // The group's images in the region matching filters, with the source each was made from.
    private Task<IReadOnlyList<GroupImage>> ImagesAsync(string region, IReadOnlyList<Ec2Filter> filters, CancellationToken ct) =>
        AskAsync($"list group {options.Group}'s images in {region}", async () =>
        {
            var images = await this.Ec2(region).DescribeImagesAsync(
                new DescribeImagesRequest { Owners = ["self"], Filters = [.. filters, Tagged(AwsProvider.GroupTag, options.Group)] }, ct);
            return (IReadOnlyList<GroupImage>)
            [
                .. (images.Images ?? []).Select(image => new GroupImage(
                    region,
                    image.ImageId,
                    image.Name,
                    TagOf(image.Tags, SourceImageTag) ?? string.Empty,
                    (image.BlockDeviceMappings ?? []).FirstOrDefault(mapping => mapping.DeviceName == image.RootDeviceName)?.Ebs?.SnapshotId,
                    StateOf(image.State))),
            ];
        });

    // Waits, up to StateTimeout, for the instance's state to be one wanted; Other is terminated, or gone.
    private async Task WaitAsync(MachineInstance instance, Func<InstanceState, bool> wanted, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + StateTimeout;
        while (true)
        {
            var described = await this.Ec2(instance.Region).DescribeInstancesAsync(new DescribeInstancesRequest { InstanceIds = [instance.Id] }, ct);
            var state = (described.Reservations ?? []).SelectMany(reservation => reservation.Instances ?? []).FirstOrDefault() is { } found
                ? StateOf(found.State.Name)
                : InstanceState.Other;
            if (wanted(state))
            {
                return;
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new WorkFailedException($"{AwsProvider.NameOf(instance)} ({instance.Id}) is still {state.ToString().ToLowerInvariant()} after {StateTimeout.TotalMinutes:0} minutes.");
            }

            await Task.Delay(StatePoll, ct);
        }
    }

    private static MachineInstance InstanceOf(string region, Instance instance) =>
        new(
            instance.InstanceId,
            region,
            TagOf(instance.Tags, "Name"),
            TagOf(instance.Tags, AwsProvider.GroupTag),
            TagOf(instance.Tags, AwsProvider.MachineTag),
            instance.InstanceType.Value,
            instance.Architecture == ArchitectureValues.Arm64 ? "arm64" : "x64",
            instance.ImageId,
            StateOf(instance.State?.Name));

    private static string? TagOf(List<Ec2Tag>? tags, string key) => (tags ?? []).FirstOrDefault(tag => tag.Key == key)?.Value;

    private static InstanceState StateOf(InstanceStateName? state) =>
        state?.Value switch
        {
            "pending" => InstanceState.Pending,
            "running" => InstanceState.Running,
            "stopping" => InstanceState.Stopping,
            "stopped" => InstanceState.Stopped,
            "shutting-down" => InstanceState.ShuttingDown,
            _ => InstanceState.Other,
        };

    private static ImageState StateOf(Amazon.EC2.ImageState? state) =>
        state?.Value switch
        {
            "available" => ImageState.Available,
            "pending" => ImageState.Pending,
            _ => ImageState.Failed,
        };

    // R3: a type of x86_64 or arm64 that supports HVM and EBS, with NitroTPM 2.0 and UEFI as it says.
    private static AwsType? TypeOf(InstanceTypeInfo info)
    {
        var architectures = info.ProcessorInfo?.SupportedArchitectures ?? [];
        var architecture = architectures.Contains("arm64") ? "arm64" : architectures.Contains("x86_64") ? "x64" : null;
        if (architecture is null
            || !(info.SupportedVirtualizationTypes ?? []).Contains("hvm")
            || !(info.SupportedRootDeviceTypes ?? []).Contains("ebs")
            || info.VCpuInfo?.DefaultVCpus is not { } vcpu
            || info.MemoryInfo?.SizeInMiB is not { } memory)
        {
            return null;
        }

        var tpm = info.NitroTpmSupport == NitroTpmSupport.Supported && (info.NitroTpmInfo?.SupportedVersions ?? []).Contains("2.0");
        var uefi = (info.SupportedBootModes ?? []).Contains("uefi");
        return new AwsType(new ProviderType(info.InstanceType.Value, new SizeSpecification(vcpu, (int)memory, 64, null, architecture, "linux")), tpm, uefi);
    }

    // A call to AWS, its refusal a WorkFailedException carrying AWS's code and message.
    private static async Task<T> AskAsync<T>(string doing, Func<Task<T>> ask)
    {
        try
        {
            return await ask();
        }
        catch (AmazonServiceException exception)
        {
            throw new WorkFailedException($"AWS refused to {doing}: {exception.ErrorCode}: {exception.Message}", exception);
        }
        catch (AmazonClientException exception)
        {
            throw new WorkFailedException($"AWS could not be asked to {doing}: {exception.Message}", exception);
        }
        catch (HttpRequestException exception)
        {
            throw new WorkFailedException($"AWS could not be reached to {doing}: {exception.Message}", exception);
        }
    }
}
