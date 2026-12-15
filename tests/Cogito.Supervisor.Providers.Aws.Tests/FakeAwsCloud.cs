using System.Collections.Concurrent;

namespace Cogito.Supervisor.Providers.Aws.Tests;

// A command as the fake recorded it: the instance, what was sent, and its timeout.
internal sealed record SentCommand(string InstanceId, string Commands, TimeSpan Timeout);

// AWS, as the provider sees it through IAwsCloud: one group's instances, networks and images in each region, their
// states, the commands sent to them (recorded, answered by Runner), the types of each region, Debian's AMIs, the secrets
// in the store's region, and what the role may do. Every call is recorded by name, in order.
internal sealed class FakeAwsCloud : IAwsCloud
{
    public const string Group = "eu";

    private int ids;

    public ConcurrentDictionary<string, MachineInstance> Instances { get; } = new();

    public ConcurrentDictionary<string, IReadOnlyList<AwsType>> Types { get; } = new();

    public HashSet<string> Regions { get; } = ["eu-west-1", "eu-central-1"];

    public HashSet<string> Networks { get; } = [];

    public List<string> NetworksMade { get; } = [];

    public List<string> Calls { get; } = [];

    public List<SentCommand> Sent { get; } = [];

    public List<InstanceRequest> Run { get; } = [];

    public List<string> Rebooted { get; } = [];

    public List<string> Terminated { get; } = [];

    public ConcurrentDictionary<string, int> TypesAsked { get; } = new();

    // Of the probes, those the role is denied.
    public List<PermissionProbe> Denied { get; } = [];

    // How a command answers; by default, it succeeds and says nothing.
    public Func<SentCommand, RunResult> Runner { get; set; } = _ => new RunResult(0, string.Empty, false);

    // What RunAsync throws, as AWS refusing the instance.
    public Exception? RunFailure { get; set; }

    // What AuthenticateAsync throws: no credentials.
    public Exception? AuthenticationFailure { get; set; }

    // Whether an instance's agent is online; and whether it is once the instance has been rebooted (null: as before).
    public bool AgentOnline { get; set; } = true;

    public bool? AgentOnlineAfterReboot { get; set; }

    // What an instance's console holds; and what reading it throws, as AWS refusing it.
    public string ConsoleOutput { get; set; } = string.Empty;

    public Exception? ConsoleFailure { get; set; }

    // A call that never answers, by name, to test a check's limit.
    public string? Hang { get; set; }

    // Debian's AMI per region and architecture, and whether it has TpmSupport v2.0.
    public Dictionary<(string Region, string Arch), SourceImage> Debian { get; } = new()
    {
        [("eu-west-1", "amd64")] = new SourceImage("ami-d13x", "amd64", false),
        [("eu-west-1", "arm64")] = new SourceImage("ami-d13", "arm64", false),
    };

    // The group's images, by id; a new one is Pending for ImagePendingReads reads of its state, then Available.
    public ConcurrentDictionary<string, GroupImage> Images { get; } = new();

    public int ImagePendingReads { get; set; }

    // Whether an image never leaves Pending.
    public bool ImagesStayPending { get; set; }

    // Names another supervisor of the group registered first: RegisterTpmImageAsync finds them.
    public HashSet<string> RegisteredElsewhere { get; } = [];

    public List<string> Copied { get; } = [];

    public List<(string ImageId, bool DeleteSnapshot)> Deregistered { get; } = [];

    private readonly ConcurrentDictionary<string, int> imageReads = new();

    // The secrets in the store's region: their value, tags and state.
    public ConcurrentDictionary<string, (string Value, IReadOnlyDictionary<string, string> Tags, SecretState State)> Secrets { get; } = new();

    public List<string> SecretsRead { get; } = [];

    // EC2's quotas by region and code (null: Service Quotas holds none); one not set is QuotaDefault.
    public Dictionary<(string Region, string Code), double?> Quotas { get; } = [];

    public double QuotaDefault { get; set; } = 64;

    // What QuotaAsync throws, as Service Quotas refusing.
    public Exception? QuotaFailure { get; set; }

    // The instances counted against quotas, by region.
    public Dictionary<string, List<RunningInstance>> Running { get; } = [];

    public Task AuthenticateAsync(CancellationToken ct) => this.Call(nameof(this.AuthenticateAsync), ct, () => this.AuthenticationFailure is { } failure ? throw failure : 0);

    // The account the credentials are in.
    public string Account { get; set; } = "123456789012";

    public Task<string> AccountAsync(CancellationToken ct) => this.Call(nameof(this.AccountAsync), ct, () => this.AuthenticationFailure is { } failure ? throw failure : this.Account);

    public Task<IReadOnlyList<AwsType>> TypesAsync(string region, CancellationToken ct) =>
        this.Call(nameof(this.TypesAsync), ct, () =>
        {
            this.TypesAsked.AddOrUpdate(region, 1, (_, asked) => asked + 1);
            return this.Types.GetValueOrDefault(region) ?? [];
        });

    public Task<bool> IsRegionAsync(string region, CancellationToken ct) => this.Call(nameof(this.IsRegionAsync), ct, () => this.Regions.Contains(region));

    public Task<MachineInstance?> FindAsync(string region, string machine, CancellationToken ct) =>
        this.Call(nameof(this.FindAsync), ct, () =>
            this.Instances.Values.Where(instance => instance.Region == region && instance.State != InstanceState.Other).FirstOrDefault(instance => instance.Group == Group && instance.Machine == machine)
            ?? this.Instances.Values.FirstOrDefault(instance => instance.Region == region && instance.State != InstanceState.Other && instance.Name == $"machine-{machine}"));

    public Task<HarnessNetwork> EnsureNetworkAsync(string region, CancellationToken ct) =>
        this.Call(nameof(this.EnsureNetworkAsync), ct, () =>
        {
            var made = this.Networks.Add(region);
            if (made)
            {
                this.NetworksMade.Add(region);
            }

            return new HarnessNetwork($"subnet-{region}", $"sg-{region}", made);
        });

    public Task<MachineInstance> RunAsync(InstanceRequest request, CancellationToken ct) =>
        this.Call(nameof(this.RunAsync), ct, () =>
        {
            if (this.RunFailure is { } failure)
            {
                throw failure;
            }

            this.Run.Add(request);
            var instance = new MachineInstance(
                $"i-{Interlocked.Increment(ref this.ids):D4}", request.Region, $"machine-{request.Machine}", Group, request.Machine, request.Type, request.Architecture, request.ImageId, InstanceState.Pending);
            this.Instances[instance.Id] = instance;
            return instance;
        });

    public Task StartAsync(MachineInstance instance, CancellationToken ct) => this.Call(nameof(this.StartAsync), ct, () => this.State(instance, InstanceState.Running));

    public Task StopAsync(MachineInstance instance, CancellationToken ct) => this.Call(nameof(this.StopAsync), ct, () => this.State(instance, InstanceState.Stopped));

    public Task RebootAsync(MachineInstance instance, CancellationToken ct) =>
        this.Call(nameof(this.RebootAsync), ct, () =>
        {
            this.Rebooted.Add(instance.Id);
            this.AgentOnline = this.AgentOnlineAfterReboot ?? this.AgentOnline;
            return 0;
        });

    public Task TerminateAsync(MachineInstance instance, CancellationToken ct) =>
        this.Call(nameof(this.TerminateAsync), ct, () =>
        {
            this.Terminated.Add(instance.Id);
            return this.Instances.TryRemove(instance.Id, out _);
        });

    public Task<string> ConsoleOutputAsync(MachineInstance instance, CancellationToken ct) =>
        this.Call(nameof(this.ConsoleOutputAsync), ct, () => this.ConsoleFailure is { } failure ? throw failure : this.ConsoleOutput);

    public Task<bool> AgentOnlineAsync(MachineInstance instance, DateTimeOffset? since, CancellationToken ct) =>
        this.Call(nameof(this.AgentOnlineAsync), ct, () =>
        {
            if (this.AgentOnline && this.Instances.TryGetValue(instance.Id, out var held) && held.State == InstanceState.Pending)
            {
                this.Instances[instance.Id] = held with { State = InstanceState.Running };
            }

            return this.AgentOnline;
        });

    public Task<RunResult> SendAsync(MachineInstance instance, string commands, TimeSpan timeout, CancellationToken ct) =>
        this.Call(nameof(this.SendAsync), ct, () =>
        {
            var sent = new SentCommand(instance.Id, commands, timeout);
            lock (this.Sent)
            {
                this.Sent.Add(sent);
            }

            return this.Runner(sent);
        });

    public Task<IReadOnlyList<PermissionProbe>> DeniedAsync(IReadOnlyList<PermissionProbe> probes, CancellationToken ct) =>
        this.Call(nameof(this.DeniedAsync), ct, () => (IReadOnlyList<PermissionProbe>)[.. probes.Where(this.Denied.Contains)]);

    public Task<double?> QuotaAsync(string region, string code, CancellationToken ct) =>
        this.Call(nameof(this.QuotaAsync), ct, () =>
            this.QuotaFailure is { } failure ? throw failure : this.Quotas.TryGetValue((region, code), out var value) ? value : this.QuotaDefault);

    public Task<IReadOnlyList<RunningInstance>> RunningAsync(string region, CancellationToken ct) =>
        this.Call(nameof(this.RunningAsync), ct, () => (IReadOnlyList<RunningInstance>)[.. this.Running.GetValueOrDefault(region) ?? []]);

    public Task<SourceImage> DebianImageAsync(string region, string arch, CancellationToken ct) =>
        this.Call(nameof(this.DebianImageAsync), ct, () => this.Debian[(region, arch)]);

    public Task<GroupImage?> FindImageAsync(string region, string name, CancellationToken ct) =>
        this.Call(nameof(this.FindImageAsync), ct, () => this.Images.Values.FirstOrDefault(image => image.Region == region && image.Name == name));

    public Task<IReadOnlyList<GroupImage>> GroupImagesAsync(string region, CancellationToken ct) =>
        this.Call(nameof(this.GroupImagesAsync), ct, () => (IReadOnlyList<GroupImage>)[.. this.Images.Values.Where(image => image.Region == region).OrderBy(image => image.Name, StringComparer.Ordinal)]);

    public Task<GroupImage> CopyImageAsync(string region, SourceImage source, string name, CancellationToken ct) =>
        this.Call(nameof(this.CopyImageAsync), ct, () =>
        {
            this.Copied.Add(source.ImageId);
            return this.AddImage(region, name, source.ImageId, $"snap-{name}", ImageState.Pending);
        });

    public Task<GroupImage> RegisterTpmImageAsync(string region, GroupImage copy, SourceImage source, string name, CancellationToken ct) =>
        this.Call(nameof(this.RegisterTpmImageAsync), ct, () =>
            this.RegisteredElsewhere.Contains(name)
                ? this.Images.Values.FirstOrDefault(image => image.Name == name) ?? this.AddImage(region, name, source.ImageId, copy.SnapshotId, ImageState.Pending)
                : this.AddImage(region, name, source.ImageId, copy.SnapshotId, ImageState.Pending));

    public Task<ImageState> ImageStateAsync(string region, string imageId, CancellationToken ct) =>
        this.Call(nameof(this.ImageStateAsync), ct, () =>
        {
            var reads = this.imageReads.AddOrUpdate(imageId, 1, (_, read) => read + 1);
            var image = this.Images[imageId];
            if (image.State == ImageState.Pending && !this.ImagesStayPending && reads > this.ImagePendingReads)
            {
                this.Images[imageId] = image with { State = ImageState.Available };
            }

            return this.Images[imageId].State;
        });

    public Task<bool> ImageInUseAsync(string region, string imageId, CancellationToken ct) =>
        this.Call(nameof(this.ImageInUseAsync), ct, () => this.Instances.Values.Any(instance => instance.ImageId == imageId && instance.State != InstanceState.Other));

    public Task DeregisterImageAsync(GroupImage image, bool deleteSnapshot, CancellationToken ct) =>
        this.Call(nameof(this.DeregisterImageAsync), ct, () =>
        {
            this.Deregistered.Add((image.ImageId, deleteSnapshot));
            return this.Images.TryRemove(image.ImageId, out _);
        });

    public Task<SecretState> SecretAsync(string name, CancellationToken ct) =>
        this.Call(nameof(this.SecretAsync), ct, () => this.Secrets.TryGetValue(name, out var secret) ? secret.State : SecretState.Missing);

    public Task CreateSecretAsync(string name, string value, IReadOnlyDictionary<string, string> tags, CancellationToken ct) =>
        this.Call(nameof(this.CreateSecretAsync), ct, () => this.Secrets[name] = (value, tags, SecretState.Present));

    public Task<string> ReadSecretAsync(string name, CancellationToken ct) =>
        this.Call(nameof(this.ReadSecretAsync), ct, () =>
        {
            this.SecretsRead.Add(name);
            return this.Secrets[name].Value;
        });

    public Task RestoreSecretAsync(string name, CancellationToken ct) =>
        this.Call(nameof(this.RestoreSecretAsync), ct, () => this.Secrets[name] = this.Secrets[name] with { State = SecretState.Present });

    public Task<bool> DeleteSecretAsync(string name, CancellationToken ct) =>
        this.Call(nameof(this.DeleteSecretAsync), ct, () =>
        {
            if (!this.Secrets.TryGetValue(name, out var secret) || secret.State != SecretState.Present)
            {
                return false;
            }

            this.Secrets[name] = secret with { State = SecretState.ScheduledForDeletion };
            return true;
        });

    // A machine's instance in a region, named machine-<id> and tagged as the group's and the machine's unless told otherwise.
    public MachineInstance Add(
        string machine,
        InstanceState state = InstanceState.Running,
        string? group = Group,
        string? tag = "",
        string region = "eu-west-1",
        string type = "t4g.medium",
        string architecture = "arm64",
        string image = "ami-d13")
    {
        var instance = new MachineInstance(
            $"i-{Interlocked.Increment(ref this.ids):D4}", region, $"machine-{machine}", group, tag == string.Empty ? machine : tag, type, architecture, image, state);
        this.Instances[instance.Id] = instance;
        return instance;
    }

    public GroupImage AddImage(string region, string name, string source, string? snapshot, ImageState state)
    {
        var image = new GroupImage(region, $"ami-{Interlocked.Increment(ref this.ids):D4}", name, source, snapshot, state);
        this.Images[image.ImageId] = image;
        return image;
    }

    private int State(MachineInstance instance, InstanceState state)
    {
        this.Instances[instance.Id] = this.Instances[instance.Id] with { State = state };
        return 0;
    }

    private async Task<T> Call<T>(string name, CancellationToken ct, Func<T> answer)
    {
        lock (this.Calls)
        {
            this.Calls.Add(name);
        }

        if (this.Hang == name)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        ct.ThrowIfCancellationRequested();
        return answer();
    }

    private async Task Call(string name, CancellationToken ct, Func<object> answer) => await this.Call<object>(name, ct, answer);
}
